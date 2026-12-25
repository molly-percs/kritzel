using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kritzel.Core;
using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using Kritzel.App.Speech;
using Microsoft.Win32;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// Everything that runs whether or not a window is open: the recorder, the call
/// monitor, the processing queue, and the settings they all read.
/// </summary>
/// <remarks>
/// Settings change in one place, <see cref="Update"/>, which writes the file and
/// then applies the change to every part that depends on it — the auto-record
/// switch, the recordings folder, the call-app lists, the tray icon — so a
/// switch flipped in any window or in the tray takes effect at once and every
/// other surface shows the same answer.
/// </remarks>
public sealed class KritzelRuntime : IAsyncDisposable
{
    private readonly AppSettingsStore store;
    private readonly SessionStore sessions;
    private readonly RecordingCoordinator coordinator;
    private readonly CallActivityMonitor activityMonitor;
    private readonly HttpClient httpClient;
    private readonly SecretStore secrets;
    private readonly ModelManager models;
    private readonly ProcessingCoordinator processing;
    private readonly WindowsAudioCapture capture;
    private readonly SpeechService speech;
    private readonly CallTranscriber callTranscriber;
    private readonly VoiceService voices;
    private readonly CallVoices callVoices;
    private readonly TeamsCaptionWatch teamsCaptions;
    private readonly RemovedTalkStore removedTalk;
    private readonly CancellationTokenSource lifetime = new();
    private readonly FileSystemWatcher? configWatcher;
    private readonly Lock settingsLock = new();
    private AppSettings settings;
    private IReadOnlyList<ConfigProblem> problems;
    private CancellationTokenSource? reloadDebounce;
    private bool disposed;

    private KritzelRuntime(AppSettingsStore store, SettingsLoad load, string dataDirectory)
    {
        this.store = store;
        settings = load.Settings;
        problems = load.Problems;
        DataDirectory = dataDirectory;
        SetupPath = Path.Combine(dataDirectory, "setup.json");

        TryCreateDirectory(settings.RecordingsDirectory);
        sessions = new SessionStore(settings.RecordingsDirectory, Environment.ProcessId);
        var recovered = sessions.RecoverInterrupted(DateTimeOffset.Now, ProcessIsAlive);
        foreach (var directory in recovered)
        {
            AudioPreprocessor.RepairHeader(Path.Combine(directory, "mic.wav"));
            AudioPreprocessor.RepairHeader(Path.Combine(directory, "system.wav"));
            CallTrackSettler.RecoverAfterCrash(directory);
        }
        RecoveredSessionCount = recovered.Count;

        capture = new WindowsAudioCapture();
        activityMonitor = new CallActivityMonitor(Matcher(settings));
        coordinator = new RecordingCoordinator(sessions, new AutoRecordPolicy(Options(settings)), capture,
            () => Settings.SystemAudio == "all", activityMonitor.DescribeMicrophoneUse);
        httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"kritzel/{AppVersion}");
        secrets = new SecretStore();
        models = new ModelManager(dataDirectory, httpClient);
        speech = new SpeechService(models, () => capture.IsRunning);
        voices = new VoiceService(models, () => Settings.Transcription.TellVoicesApart, () => capture.IsRunning);
        // Not in the recordings folder, which may be one that a cloud service syncs.
        removedTalk = new RemovedTalkStore(Path.Combine(dataDirectory, "removed"), TimeProvider.System);
        processing = new ProcessingCoordinator(() => Settings, () => !ConfigUnreadable, secrets, models, httpClient, speech, voices: voices,
            templates: TemplatesFolder, removed: removedTalk);
        callTranscriber = new CallTranscriber(capture, speech, TranscribesDuringCalls);
        callVoices = new CallVoices(capture, voices, TranscribesDuringCalls);
        ModelCatalog = new ModelCatalogService(httpClient, secrets, dataDirectory, lifetime.Token);

        coordinator.StateChanged += (_, state) => StateChanged?.Invoke(this, state);
        coordinator.StartAsked += (_, ask) => RecordingAsked?.Invoke(this, ask);
        // Teams captions as a speaker track: read while a Teams recording runs, see TeamsCaptionWatch.
        teamsCaptions = new TeamsCaptionWatch(() => Settings);
        coordinator.StateChanged += (_, state) => teamsCaptions.Observe(state);
        teamsCaptions.HintRequested += (_, text) => TeamsCaptionsHintRequested?.Invoke(this, text);
        coordinator.AskWithdrawn += (_, _) => RecordingAskWithdrawn?.Invoke(this, EventArgs.Empty);
        coordinator.RecordingCompleted += (_, recording) =>
        {
            if (!recording.Discarded && recording.Settled) Settle(recording);
            SessionsChanged?.Invoke(this, EventArgs.Empty);
        };
        coordinator.AutomaticStartFailed += (_, failure) =>
            Notify(T("Start failed", "Aufnahmestart fehlgeschlagen"),
                failure.Error.Message.TrimEnd('.', ' ') + T($" (retry in {(int)failure.RetryIn.TotalSeconds} s)", $" (neuer Versuch in {(int)failure.RetryIn.TotalSeconds} s)"),
                NotificationKind.Error);

        processing.StatusChanged += (_, status) =>
        {
            ProcessingStatusChanged?.Invoke(this, status);
            if (status.Stage == "complete" && status.SessionDirectory is not null)
                Notify("kritzel", status.Message, NotificationKind.Information);
            else if (status.Stage == "failed")
                Notify(T("Processing failed", "Verarbeitung fehlgeschlagen"), status.Message, NotificationKind.Error);
            else if (status.Stage == "asked")
                Notify(status.Message, T("Choose in Recordings whether to remove it", "In den Aufnahmen über das Entfernen entscheiden"), NotificationKind.Warning);
        };
        processing.LiveTextRemoved += (_, directory) => LiveTextRemoved?.Invoke(this, directory);
        processing.SessionsChanged += (_, _) => SessionsChanged?.Invoke(this, EventArgs.Empty);
        processing.QueueChanged += (_, _) => ProcessingQueueChanged?.Invoke(this, EventArgs.Empty);
        processing.ExportFailed += (_, problem) => Notify(problem.Title, problem.Message, NotificationKind.Warning);
        models.Progress += (_, progress) => DownloadProgressChanged?.Invoke(this, progress);
        models.DownloadFinished += (_, item) =>
        {
            Task.Run(processing.Rescan);
            if (item == Npu.Model) speech.PrepareNpu();
        };
        callTranscriber.LineReady += (_, line) => LiveLineReady?.Invoke(this, line with { Text = new Corrections(Settings.Transcription.Corrections).Apply(line.Text) });
        capture.TrackLost += (_, track) => Notify(
            T("Audio device disconnected", "Audiogerät getrennt"),
            track == "mic"
                ? T("Recording continues with call audio only",
                    "Aufnahme läuft nur mit Call-Audio weiter")
                : T("Recording continues with microphone only",
                    "Aufnahme läuft nur mit Mikrofon weiter"),
            NotificationKind.Warning);

        try
        {
            configWatcher = new FileSystemWatcher(Path.GetDirectoryName(store.ConfigPath)!, Path.GetFileName(store.ConfigPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            configWatcher.Changed += (_, _) => ScheduleReload();
            configWatcher.Created += (_, _) => ScheduleReload();
            configWatcher.Renamed += (_, _) => ScheduleReload();
            configWatcher.Deleted += (_, _) => ScheduleReload();
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            configWatcher = null;
        }
    }

    public static string AppVersion =>
        typeof(KritzelRuntime).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public string DataDirectory { get; }
    public string ConfigPath => store.ConfigPath;
    public string SetupPath { get; }
    public bool IsSetupComplete => File.Exists(SetupPath);
    public int RecoveredSessionCount { get; }

    /// <summary>The settings in force. A snapshot: change them through <see cref="Update"/>.</summary>
    public AppSettings Settings
    {
        get { lock (settingsLock) return settings; }
    }

    public IReadOnlyList<ConfigProblem> ConfigProblems
    {
        get { lock (settingsLock) return problems; }
    }

    public bool ConfigUnreadable => ConfigProblems.Any(problem => problem.Unreadable);

    public RecordingState State => coordinator.State;
    public AutoRecordPolicy AutoRecord => coordinator.Policy;
    internal AcceleratorState Accelerator => speech.Accelerator;
    internal event EventHandler? AcceleratorChanged
    {
        add => speech.AcceleratorChanged += value;
        remove => speech.AcceleratorChanged -= value;
    }
    public LanguageModels LanguageModels => processing.LanguageModels;
    public HttpClient Http => httpClient;

    public event EventHandler<RecordingState>? StateChanged;
    public event EventHandler<ProcessingStatus>? ProcessingStatusChanged;
    public event EventHandler<DownloadProgress>? DownloadProgressChanged;
    public event EventHandler? SessionsChanged;
    public event EventHandler<LiveLine>? LiveLineReady;
    /// <summary>Private talk was taken out of this meeting, whose words may still be shown from the call.</summary>
    public event EventHandler<string>? LiveTextRemoved;
    /// <summary>Settings or their problems changed — here or in the file.</summary>
    public event EventHandler? SettingsChanged;
    public event EventHandler<(string Title, string Message, NotificationKind Kind)>? NotificationRequested;
    /// <summary>A call began and wants an answer: <see cref="AnswerRecordingAskAsync"/>.</summary>
    public event EventHandler<RecordingAsk>? RecordingAsked;
    public event EventHandler? RecordingAskWithdrawn;
    /// <summary>
    /// A recording ended and is held out of the queue until somebody says
    /// <see cref="KeepMeeting"/> or <see cref="DiscardMeeting"/>.
    /// </summary>
    public event EventHandler<FinishedMeeting>? MeetingFinished;
    /// <summary>
    /// A Teams recording has run without live captions; the text asks the person
    /// to switch them on and is meant for a one-time notice in the dock.
    /// </summary>
    public event EventHandler<string>? TeamsCaptionsHintRequested;

    /// <summary>
    /// Settings, models and logs, under %LOCALAPPDATA%. Not %LOCALAPPDATA%\kritzel:
    /// that is where Velopack installs the program, and uninstalling removes the
    /// folder with everything in it.
    /// </summary>
    public const string DataFolderName = "kritzel-data";

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);

    /// <summary>
    /// Reads the config and settles the interface language before anything shows a word.
    /// </summary>
    public static KritzelRuntime Create()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataDirectory = DefaultDataDirectory;
#if DEBUG
        if (Environment.GetEnvironmentVariable("KRITZEL_TEST_DATA") is { Length: > 0 } testDirectory)
        {
            dataDirectory = Path.GetFullPath(testDirectory);
        }
#endif
        Directory.CreateDirectory(dataDirectory);
        var store = new AppSettingsStore(Path.Combine(dataDirectory, "config.json"), home);
        Current = Choose(store.Load().Settings.InterfaceLanguage, CultureInfo.CurrentUICulture.Name);
        // Read again now the language is settled, so what the file's problems
        // say is said in it.
        var load = store.Load();
        return new KritzelRuntime(store, load, dataDirectory);
    }

    public async Task StartAsync()
    {
        removedTalk.Start();
        speech.PrepareNpu();
        if (!ConfigUnreadable && !IsTestInstance)
        {
            try { StartupRegistration.SetEnabled(Settings.StartAtLogin); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        processing.Start();
        SystemEvents.PowerModeChanged += PowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged += NetworkAvailabilityChanged;
        // On the thread pool: a look at every audio session and process each
        // second is no work for the thread that draws the windows.
        _ = Task.Run(() => ObserveCallsAsync(lifetime.Token));
        _ = Task.Run(() => RescanPeriodicallyAsync(lifetime.Token));
        if (ConfigUnreadable)
            Notify("kritzel", ConfigProblems.First(problem => problem.Unreadable).Headline, NotificationKind.Warning);
    }

    // MARK: settings

    /// <summary>Changes settings, writes them, and applies them everywhere.</summary>
    /// <exception cref="ConfigUnreadableException">config.json cannot be read; nothing is written over it.</exception>
    public void Update(Action<AppSettings> change)
    {
        AppSettings previous, next;
        lock (settingsLock)
        {
            if (problems.FirstOrDefault(problem => problem.Unreadable) is { } problem) throw new ConfigUnreadableException(problem);
            previous = settings;
            next = settings.Clone();
            change(next);
            store.Save(next);
            settings = next;
        }
        Apply(previous, next);
    }

    /// <summary>One setting by its path in the file; null puts its default back.</summary>
    public void SetValue(string path, JsonNode? value) =>
        Update(target => Replace(target, SettingsDocument.With(target, path, value, store.HomeDirectory)));

    public JsonNode? GetValue(string path) => SettingsDocument.Get(SettingsDocument.ToNode(Settings), path);

    public JsonNode? DefaultFor(string path) => SettingsSchema.DefaultFor(path, store.HomeDirectory);

    /// <summary>The models each summary service offers, asked of the provider in the background.</summary>
    public ModelCatalogService ModelCatalog { get; }

    /// <summary>A provider's models in its own order, at once from memory; <see cref="ModelCatalogService.Changed"/> tells of a newer list.</summary>
    /// <remarks>A model in use or used last that the provider does not list stays at the end, so it is never lost by looking.</remarks>
    public IReadOnlyList<CatalogModel> Models(ModelProvider provider)
    {
        var summary = SettledAccess(Settings.Summary, provider);
        var models = ModelCatalog.For(ModelChoices.Service(summary, provider), ModelChoices.As(summary, provider)).Models;
        return ModelChoices.Remembered(summary, provider) is { } kept && !models.Any(model => model.Id == kept.ModelId)
            ? [.. models, ModelCatalogService.Unlisted(kept)]
            : models;
    }

    /// <summary>The model that writes the notes. Null: off, <c>auto</c> from the file, or nothing picked yet.</summary>
    public ModelChoice? CurrentModel => ModelChoices.Current(Settings.Summary);

    /// <summary>The model a provider was last used with, or null.</summary>
    public ModelChoice? RememberedModel(ModelProvider provider) => ModelChoices.Remembered(SettledAccess(Settings.Summary, provider), provider);

    /// <summary>Puts a model in use; null turns summaries off. Without an effort the last one is kept where the model has it, else its default.</summary>
    public void ChooseModel(ModelChoice? choice)
    {
        if (choice is not null && Models(choice.Provider).FirstOrDefault(model => model.Id == choice.ModelId) is { Efforts: not null } model)
            choice = choice with { Effort = ModelChoices.Effort(model, choice.Effort ?? RememberedModel(choice.Provider)?.Effort) };
        Update(settings =>
        {
            if (choice is not null) settings.Summary = SettledAccess(settings.Summary, choice.Provider);
            ModelChoices.Choose(settings.Summary, choice);
        });
    }

    public ModelAccess Access(ModelProvider provider) =>
        ModelChoices.Access(SettledAccess(Settings.Summary, provider), provider) ?? ModelAccess.Subscription;

    public void SetAccess(ModelProvider provider, ModelAccess access)
    {
        // What is on offer the other way decides whether the model in use can stay.
        var other = Settings.Summary.Clone();
        ModelChoices.SetAccess(other, provider, access, []);
        var offered = ModelCatalog.For(ModelChoices.Service(other, provider), ModelChoices.As(other, provider)).Models;
        Update(settings => ModelChoices.SetAccess(settings.Summary, provider, access, offered));
    }

    public IReadOnlyList<FavouriteModel> FavouriteModels => ModelChoices.Favourites(Settings.Summary);

    public void SetFavourite(FavouriteModel model, bool on) => Update(settings => ModelChoices.SetFavourite(settings.Summary, model, on));

    /// <summary>The address of the user's own server with <c>/v1</c>; the Ollama on this computer when none was given.</summary>
    public string ServerAddress => ModelChoices.ServerAddress(Settings.Summary);

    public void SetServerAddress(string address) => Update(settings => ModelChoices.SetServerAddress(settings.Summary, address));

    /// <summary>Where nobody has said how a provider is paid, a key without its program says it.</summary>
    private SummarySettings SettledAccess(SummarySettings summary, ModelProvider provider)
    {
        if (ModelChoices.Access(summary, provider) is not null) return summary;
        var (secret, tool) = provider switch
        {
            ModelProvider.Claude => (SecretNames.Anthropic, "claude"),
            _ => (SecretNames.OpenAi, "codex"),
        };
        if (string.IsNullOrWhiteSpace(secrets.Get(secret)) || CommandLineTools.Find(tool) is not null) return summary;
        var settled = summary.Clone();
        ModelChoices.SetAccess(settled, provider, ModelAccess.ApiKey, []);
        return settled;
    }

    /// <summary>A setting's dropdown.</summary>
    public (IReadOnlyList<SettingMenuItem> Items, int Selected) Menu(SettingEntry entry) =>
        SettingsSchema.Menu(entry, GetValue(entry.Path), store.HomeDirectory);

    /// <summary>
    /// The service whose model settings the windows show: the one chosen, or the
    /// one <c>auto</c> would hand the notes to now, resolved down the same chain
    /// the summary walks.
    /// </summary>
    public string SummaryService()
    {
        var summary = Settings.Summary;
        if (summary.Backend != "auto") return summary.Backend;
        var chain = LanguageModels.For(EgressPurpose.Summary).Select(backend => (backend.Name, backend.UnchosenFallback)).ToArray();
        var resolved = SummaryOptions.ResolveAuto(chain, ModelCatalog.OllamaAnswers(summary));
        // An Ollama nobody chose counts once it answers, which only asking it shows.
        if (resolved is null && chain.Any(backend => backend.Name == "ollama")) ModelCatalog.For("ollama", summary);
        return SummaryOptions.Shown(summary.Backend, resolved);
    }

    /// <summary>The model dropdown of a summary service, by the path of its model setting.</summary>
    public (IReadOnlyList<SettingMenuItem> Items, int Selected) ModelMenu(string path)
    {
        var summary = Settings.Summary;
        switch (path)
        {
            case SummaryOptions.ClaudeModel:
                return Menu(SettingsSchema.Find(path)! with
                {
                    Presets = ClaudeModels(summary).Select(model => new SettingOption(model.Id, model.Label)).ToArray(),
                });
            case SummaryOptions.OpenAiModel:
                var openAi = SummaryService() == "codex-cli" ? "codex-cli" : "openai-api";
                // codex is told no model while the default is stored, so there the
                // default is Codex's own choice rather than the API model's name.
                return SummaryOptions.Menu(ModelCatalog.For(openAi, summary).Models, summary.OpenAiModel, SummarySettings.DefaultOpenAiModel,
                    openAi == "codex-cli" ? T("Codex default model", "Codex-Standardmodell") : null);
            default:
                return SummaryOptions.Menu(ModelCatalog.For("ollama", summary).Models, summary.OllamaModel, new SummarySettings().OllamaModel);
        }
    }

    private static string ClaudeService(SummarySettings summary) => summary.Backend == "anthropic-api" ? "anthropic-api" : "claude-cli";

    /// <summary>
    /// The Claude models on offer, by the names kritzel gives the ones it knows,
    /// with the default always among them so it is never shown as an own value.
    /// </summary>
    private List<CatalogModel> ClaudeModels(SummarySettings summary)
    {
        var named = SettingsSchema.ClaudeModelOptions.ToDictionary(option => option.Value, option => option.Label, StringComparer.Ordinal);
        var models = ModelCatalog.For(ClaudeService(summary), summary).Models
            .Select(model => named.TryGetValue(model.Id, out var label) ? model with { Label = label } : model)
            .ToList();
        if (!models.Any(model => model.Id == SummarySettings.DefaultAnthropicModel))
            models.Insert(0, new CatalogModel(SummarySettings.DefaultAnthropicModel, named[SummarySettings.DefaultAnthropicModel]));
        return models;
    }

    private static void Replace(AppSettings target, AppSettings source)
    {
        foreach (var property in typeof(AppSettings).GetProperties().Where(property => property.CanWrite))
            property.SetValue(target, property.GetValue(source));
    }

    private void ScheduleReload()
    {
        var debounce = new CancellationTokenSource();
        Interlocked.Exchange(ref reloadDebounce, debounce)?.Cancel();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, debounce.Token);
                Reload();
            }
            catch (OperationCanceledException) { }
            catch (IOException) { ScheduleReload(); }
        });
    }

    /// <summary>
    /// Takes up what the file says now. While it cannot be read the settings last
    /// read stay in force; the moment it can, it is obeyed again and the work that
    /// waited for it resumes.
    /// </summary>
    private void Reload()
    {
        AppSettings previous;
        bool wasUnreadable;
        lock (settingsLock)
        {
            previous = settings;
            wasUnreadable = problems.Any(problem => problem.Unreadable);
            var load = store.Load(settings);
            if (JsonNode.DeepEquals(SettingsDocument.ToNode(load.Settings), SettingsDocument.ToNode(settings))
                && load.Problems.Select(problem => problem.Explanation).SequenceEqual(problems.Select(problem => problem.Explanation)))
                return;
            settings = load.Settings;
            problems = load.Problems;
        }
        Apply(previous, Settings);
        if (wasUnreadable && !ConfigUnreadable) processing.Rescan();
        if (!wasUnreadable && ConfigUnreadable)
            Notify("kritzel", ConfigProblems.First(problem => problem.Unreadable).Headline, NotificationKind.Warning);
    }

    private void Apply(AppSettings previous, AppSettings next)
    {
        // First, so that whoever hears of the change below already speaks it.
        if (previous.InterfaceLanguage != next.InterfaceLanguage) Current = Choose(next.InterfaceLanguage, CultureInfo.CurrentUICulture.Name);
        coordinator.Policy.Update(Options(next));
        if (!string.Equals(previous.RecordingsDirectory, next.RecordingsDirectory, StringComparison.OrdinalIgnoreCase))
        {
            TryCreateDirectory(next.RecordingsDirectory);
            coordinator.SetSessionsRoot(next.RecordingsDirectory);
        }
        activityMonitor.Matcher = Matcher(next);
        if (previous.StartAtLogin != next.StartAtLogin && !ConfigUnreadable && !IsTestInstance)
        {
            try { StartupRegistration.SetEnabled(next.StartAtLogin); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        Task.Run(processing.Rescan);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static AutoRecordOptions Options(AppSettings settings) => new(
        settings.AutoRecord.Enabled,
        TimeSpan.FromSeconds(Math.Max(0, settings.AutoRecord.StartDelaySeconds)),
        TimeSpan.FromSeconds(Math.Max(0, settings.AutoRecord.StopDelaySeconds)),
        TimeSpan.FromSeconds(Math.Max(0, settings.AutoRecord.MinimumDurationSeconds)),
        TimeSpan.FromMinutes(Math.Max(1, settings.AutoRecord.SilenceStopMinutes)),
        TimeSpan.FromMinutes(Math.Max(1, settings.AutoRecord.MaximumDurationMinutes)),
        settings.MeetingPrompts.AskBeforeRecording);

    private static CallProcessMatcher Matcher(AppSettings settings) =>
        new(settings.AutoRecord.CallProcesses);

    public string? GetSecret(string name) => secrets.Get(name);

    public void SetSecret(string name, string? value)
    {
        secrets.Set(name, value);
        Task.Run(processing.Rescan);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: recording

    public Task StartManualAsync() => coordinator.StartManualAsync(DateTimeOffset.Now);

    public Task StopManualAsync() => coordinator.StopAsync(DateTimeOffset.Now, "manual");

    public Task TogglePauseAsync() => coordinator.TogglePauseAsync();

    public async Task StopForExitAsync()
    {
        if (State.IsRecording) await coordinator.StopAsync(DateTimeOffset.Now, "quit");
    }

    public void SetAutoRecord(bool enabled) => Update(settings => settings.AutoRecord.Enabled = enabled);

    // MARK: meeting prompts

    public Task AnswerRecordingAskAsync(bool record) => coordinator.AnswerAskAsync(record, DateTimeOffset.Now);

    /// <summary>The appointment a call beginning at this moment most likely is, or null.</summary>
    public async Task<CalendarEvent?> MeetingAtAsync(DateTimeOffset moment)
    {
        if (!Settings.MeetingPrompts.OutlookCalendar) return null;
        var events = await OutlookCalendar.ReadAsync(moment - MeetingMatcher.DefaultTolerance, moment + MeetingMatcher.DefaultTolerance);
        return MeetingMatcher.At(events, moment);
    }

    /// <summary>The appointment a recording over this span was most likely of, or null.</summary>
    public async Task<CalendarEvent?> MeetingForAsync(DateTimeOffset start, DateTimeOffset end)
    {
        if (!Settings.MeetingPrompts.OutlookCalendar) return null;
        var events = await OutlookCalendar.ReadAsync(start - MeetingMatcher.DefaultTolerance, end + MeetingMatcher.DefaultTolerance);
        return MeetingMatcher.Best(events, start, end);
    }

    // MARK: meeting types

    /// <summary>Where somebody's own templates for the types of meetings are.</summary>
    public string TemplatesFolder => Path.Combine(DataDirectory, "templates");

    /// <summary>The types a summary can be written after, read from the folder each time: somebody may be editing one just now.</summary>
    public IReadOnlyList<MeetingType> MeetingTypes() => Kritzel.Core.Processing.MeetingTypes.Load(TemplatesFolder, Settings.Summary.Template);

    /// <summary>Keeps what somebody wrote for a type. The standard one is a setting, all the others are files.</summary>
    /// <param name="earlier">The type it was, or null for a new one.</param>
    internal void SaveMeetingType(string? earlier, string name, string text)
    {
        if (earlier != Kritzel.Core.Processing.MeetingTypes.Standard) MeetingTypeTexts.Save(TemplatesFolder, earlier, name, text);
        else
        {
            var template = MeetingTypeTexts.Whole(text);
            Update(settings => settings.Summary.Template = Kritzel.Core.Processing.MeetingTypes.IsBuiltInText(Kritzel.Core.Processing.MeetingTypes.Standard, template) ? null : template);
        }
    }

    /// <summary>Takes one of somebody's own types away.</summary>
    internal void RemoveMeetingType(string id) => MeetingTypeTexts.Remove(TemplatesFolder, id);

    /// <summary>The type of a meeting that just ended, as far as its title tells.</summary>
    public MeetingType SuggestMeetingType(string directory, string title) =>
        Kritzel.Core.Processing.MeetingTypes.Suggest(title, MeetingTypes(), name => MeetingTypeHistory.Last(Settings.RecordingsDirectory, name, directory));

    /// <summary>Writes down the type chosen in the question after a meeting, which is still held out of the queue.</summary>
    public void ChooseMeetingType(string directory, string id)
    {
        try { new MeetingTypeChoice(id, ByUser: true).Write(directory); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The summary is then written after the type the title speaks for, and can be written again from the recordings.
        }
    }

    /// <summary>Another type for a meeting that has its summary: it is written again.</summary>
    public void SetMeetingType(string directory, string id) => processing.SetMeetingType(directory, id);

    // MARK: private talk

    /// <summary>Whether something is switched on that looks for private talk.</summary>
    public bool CanLookForPrivateTalk => MeetingEgress.Route(EgressPurpose.PrivateTalk, Settings) is not null;

    /// <summary>What was taken out of a meeting and can still be put back until midnight.</summary>
    public IReadOnlyList<RemovedTalk> RemovedPrivateTalk(string directory) => processing.RemovedPrivateTalk(directory);

    public Task<int> BringBackPrivateTalkAsync(string directory, IReadOnlyCollection<int>? ids) => processing.BringBackPrivateTalkAsync(directory, ids);

    public void AnswerPrivateTalk(string directory, bool remove) => processing.AnswerPrivateTalk(directory, remove);

    public void RemovePrivateTalk(string directory) => processing.RemovePrivateTalk(directory);

    // MARK: the visible guest

    internal Guest.IGuestRecording RecordingForGuest() => new Guest.GuestRecording(coordinator);

    /// <summary>
    /// What becomes of a recording that just ended. Asked about, it waits out of
    /// the queue for the answer; not asked about, it still takes its name from
    /// the calendar before it is queued, because the transcript's heading and
    /// the folder are written from that name.
    /// </summary>
    private void Settle(CompletedRecording recording)
    {
        var directory = recording.Session.Directory;
        var prompts = Settings.MeetingPrompts;
        // Quitting: no card will be answered, and the next launch picks the
        // session up from its folder as it always has.
        if (recording.Reason == "quit" || (!prompts.AskAfterMeeting && !prompts.OutlookCalendar && !prompts.OutlookAttendees))
        {
            processing.Enqueue(directory);
            return;
        }
        processing.Hold(directory);
        var finished = new FinishedMeeting(directory, recording.Session.StartedAt, DateTimeOffset.Now, recording.Session.ProcessFamily);
        if (prompts.AskAfterMeeting && MeetingFinished is { } ask)
        {
            ask.Invoke(this, finished);
            return;
        }
        _ = Task.Run(async () => KeepMeeting(directory, (await MeetingForAsync(finished.StartedAt, finished.EndedAt))?.Subject));
    }

    /// <summary>Names the meeting, if a name was given, and hands it to transcription.</summary>
    public void KeepMeeting(string directory, string? title)
    {
        var kept = directory;
        if (!string.IsNullOrWhiteSpace(title))
        {
            try { kept = SessionStore.Retitle(directory, title.Trim()); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unnamed, the meeting is still a meeting; it keeps its timestamp.
            }
        }
        if (!Settings.MeetingPrompts.OutlookAttendees)
        {
            processing.Release(directory);
            processing.Enqueue(kept);
            SessionsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        // The people of the appointment are written before the meeting is queued,
        // so the transcript, the speaker names and the summary all find them.
        // A recording started by hand that overlaps an appointment comes this
        // way too. Outlook's answer is waited for at most its patience.
        _ = Task.Run(async () =>
        {
            try
            {
                if (SessionSpan(kept) is { } span)
                    await AttendeeFile.RecordAsync(new OutlookCalendar.Source(), kept, span.Started, span.Ended);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Without the list the meeting is transcribed as it always was.
            }
            processing.Release(directory);
            processing.Enqueue(kept);
            SessionsChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>When a session's recording began and ended, from its meta.json.</summary>
    private static (DateTimeOffset Started, DateTimeOffset Ended)? SessionSpan(string directory)
    {
        using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "meta.json")));
        var root = meta.RootElement;
        return root.TryGetProperty("started", out var started) && started.ValueKind == JsonValueKind.String && started.TryGetDateTimeOffset(out var from)
            && root.TryGetProperty("ended", out var ended) && ended.ValueKind == JsonValueKind.String && ended.TryGetDateTimeOffset(out var to)
            ? (from, to)
            : null;
    }

    /// <summary>Throws a finished recording away, into the Recycle Bin, without transcribing it.</summary>
    public void DiscardMeeting(string directory)
    {
        try
        {
            // While it is still held, so no rescan can queue it in between.
            DeleteSession(directory);
            processing.Release(directory);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // What could not be thrown away is kept, and said to have been.
            processing.Release(directory);
            processing.Enqueue(directory);
            Notify(T("Couldn’t discard the meeting", "Meeting konnte nicht verworfen werden"),
                exception.Message, NotificationKind.Warning);
        }
    }

    /// <summary>Sleep ends a recording cleanly: the devices go away under it, and a meeting does not survive a closed lid anyway.</summary>
    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend && State.IsRecording)
            Task.Run(() => coordinator.StopAsync(DateTimeOffset.Now, "sleep")).Wait(TimeSpan.FromSeconds(10));
        else if (e.Mode == PowerModes.Resume)
            Task.Run(processing.Rescan);
    }

    private void NetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable) Task.Run(processing.Rescan);
    }

    private async Task ObserveCallsAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var monitorFailing = false;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var now = DateTimeOffset.Now;
                try
                {
                    await coordinator.EnforceCeilingAsync(now, cancellationToken);
                    if (!coordinator.Policy.Enabled && !State.IsRecording && coordinator.Policy.Phase == AutoRecordPhase.Watching) continue;
                    var observation = activityMonitor.Observe(now);
                    // While the live check finds the call app's track silent, the
                    // call is judged by what the output devices play, so a call
                    // that is heard is never taken for a quiet one.
                    if (State.IsRecording && capture.CallSoundFromEndpoints)
                        observation = observation with { CallAudioHasSound = observation.CallAudioHasSound || capture.EndpointsHaveSound };
                    await coordinator.ObserveAsync(observation, cancellationToken);
                    monitorFailing = false;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    if (monitorFailing) continue;
                    monitorFailing = true;
                    Notify(T("Microphone app unknown", "Mikrofon-App unbekannt"),
                        exception.Message, NotificationKind.Warning);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task RescanPeriodicallyAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken)) processing.Rescan();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    // MARK: sessions

    public Task<IReadOnlyList<SessionListItem>> LoadSessionsAsync(CancellationToken cancellationToken = default) =>
        SessionInventory.ScanAsync(Settings.RecordingsDirectory, cancellationToken);

    public Task<string> ImportAsync(string source, CancellationToken cancellationToken = default) =>
        processing.ImportAsync(source, cancellationToken);

    public void FinishProcessing(string directory) => processing.Finish(directory);

    /// <summary>Stops the transcription under way; the recording stays and Finish resumes it.</summary>
    public bool CancelTranscription() => processing.Cancel();

    public Task RetranscribeAsync(string directory, string? engine) => processing.RetranscribeAsync(directory, engine);

    public ProcessingStatus? ProcessingStatusFor(string directory) => processing.StatusFor(directory);

    /// <summary>The meeting being processed and the ones waiting behind it, in order.</summary>
    public ProcessingQueue ProcessingQueue => processing.Queue;

    /// <summary>A meeting joined the processing queue, came up or left it; raised off the window thread.</summary>
    public event EventHandler? ProcessingQueueChanged;

    public Task SetSpeakerNameAsync(string directory, string label, string name, CancellationToken cancellationToken = default, string? title = null) =>
        processing.SetSpeakerNameAsync(directory, label, name, cancellationToken, title);

    /// <summary>
    /// Learns what was meant by a word the recogniser gets wrong, for this
    /// meeting and every transcript to come. Others there are stay as they are.
    /// </summary>
    internal async Task CorrectAsync(string directory, string heard, string meant)
    {
        await processing.TeachAsync(directory, rules => Corrections.Learn(rules, heard, meant));
        Update(settings => settings.Transcription.Corrections = Corrections.Learn(settings.Transcription.Corrections, heard, meant));
    }

    /// <summary>Puts an entry into the dictionary, in the place of an earlier one if there is one. It counts for transcripts to come.</summary>
    /// <param name="entry">A word with its misspelling, or with none.</param>
    internal void SetWord(WordChange? earlier, WordChange entry) => Update(settings =>
    {
        var (heard, meant) = (Corrections.Tidy(entry.Heard), Corrections.Tidy(entry.Meant));
        if (meant.Length == 0) return;
        if (earlier is not null) Remove(settings.Transcription, earlier);
        settings.Transcription.Words.Remove(meant);
        if (heard.Length == 0 || heard == meant) settings.Transcription.Words.Add(meant);
        else settings.Transcription.Corrections[heard] = meant;
    });

    /// <summary>Puts many entries into the dictionary at once. What is there already stays as it is.</summary>
    internal void AddWords(IEnumerable<WordChange> entries) => Update(settings =>
    {
        // Looked at again: the dictionary may have learned something since the list was read.
        foreach (var entry in WordList.Plan(entries, settings.Transcription.Corrections, settings.Transcription.Words).New)
            if (entry.Heard.Length == 0) settings.Transcription.Words.Add(entry.Meant);
            else settings.Transcription.Corrections[entry.Heard] = entry.Meant;
    });

    internal void RemoveWord(WordChange entry) => Update(settings => Remove(settings.Transcription, entry));

    private static void Remove(TranscriptionSettings transcription, WordChange entry)
    {
        if (entry.Heard.Length == 0) transcription.Words.Remove(entry.Meant);
        else transcription.Corrections.Remove(entry.Heard);
    }

    /// <summary>Writes other words into a line of a transcript, and learns from it what the recogniser gets wrong.</summary>
    /// <returns>What came of it; null when the line was not there any more.</returns>
    internal async Task<TranscriptEdit?> EditTranscriptAsync(string directory, SpokenLine line, string words, Func<string, bool?> isWord)
    {
        var dictionary = Settings.Transcription.Corrections;
        var (learned, offered) = (new List<WordChange>(), new List<WordChange>());
        if (Settings.Transcription.LearnCorrections)
        {
            var spoken = await processing.SpokenAsync(directory, line) ?? new TranscriptSegment(0, 0, line.Words);
            var changes = TranscriptEdits.Changes(spoken, line.Words, words);
            var names = changes.Count == 0 ? null : await KnownNamesAsync(directory, dictionary);
            foreach (var change in changes)
                (TranscriptEdits.Judge(change, isWord, names) switch { Lesson.Learn => learned, Lesson.Offer => offered, _ => null })?.Add(change);
        }
        IReadOnlyDictionary<string, string> rules = new Dictionary<string, string>();
        Dictionary<string, string> Taught(IReadOnlyDictionary<string, string> known) =>
            learned.Aggregate(new Dictionary<string, string>(known), (so, change) => Corrections.Learn(so, change.Heard, change.Meant));
        if (await processing.EditAsync(directory, line, words, learned.Count == 0 ? null : own => Taught(rules = own)) is not { } now) return null;
        if (learned.Count > 0)
        {
            await processing.TeachAsync(directory, Taught, done: true);
            Update(settings => settings.Transcription.Corrections = Taught(settings.Transcription.Corrections));
        }
        return new TranscriptEdit(directory, now, words, learned, offered, rules, dictionary);
    }

    /// <summary>Forgets what was learned from an edit, in the meeting and in the dictionary. The edit itself stays, as somebody made it.</summary>
    internal async Task UnlearnAsync(TranscriptEdit edit)
    {
        Dictionary<string, string> Without(IReadOnlyDictionary<string, string> rules) => Corrections.Unlearn(rules, edit.Learned, edit.Rules);
        await processing.EditAsync(edit.Directory, edit.Line, edit.Typed, Without, typedUnder: true);
        await processing.TeachAsync(edit.Directory, Without, done: true);
        Update(settings => settings.Transcription.Corrections = Corrections.Unlearn(settings.Transcription.Corrections, edit.Learned, edit.Dictionary));
    }

    private async Task<IReadOnlySet<string>> KnownNamesAsync(string directory, IReadOnlyDictionary<string, string> corrections) =>
        (await SpeakerFile.ReadAsync(directory, CancellationToken.None)).Names.Values
            .Concat(AttendeeFile.ReadIfEnabled(directory, Settings).Select(attendee => attendee.Name)).Concat(corrections.Values).Concat(Settings.Transcription.Words)
            .SelectMany(name => name.Split([' ', ',', '-'], StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Moves a session to the Recycle Bin, where it can still be got back.</summary>
    public void DeleteSession(string directory)
    {
        if (State.SessionDirectory is { } recording && string.Equals(recording, directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("Recording is still active", "Aufnahme läuft noch"));
        if (!processing.TryUseIdleSession(directory, () =>
        {
            var removed = PrivateTalkFiles.Read(directory)?.Store;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(directory,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            // Only once the folder is gone: one that could not be deleted keeps what it can put back.
            try { removedTalk.Delete(removed); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // It goes at midnight.
            }
        }))
            throw new InvalidOperationException(T("Recording is currently processing", "Aufnahme wird gerade verarbeitet"));
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gives a meeting a new name by hand: the headings of its transcripts and
    /// summaries, meta.json and the folder, as <see cref="SessionStore.Rename"/>
    /// does it. Not while it records, while it waits for the question after the
    /// meeting, which names it itself, or while it is processed, which writes
    /// the very files the rename rewrites.
    /// </summary>
    /// <returns>Where the session is now.</returns>
    public string RenameMeeting(string directory, string title)
    {
        if (State.SessionDirectory is { } recording && string.Equals(recording, directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("Recording is still active", "Aufnahme läuft noch"));
        if (processing.IsHeld(directory))
            throw new InvalidOperationException(T("Meeting awaits confirmation", "Meeting wartet auf Bestätigung"));
        var renamed = directory;
        if (!processing.TryUseIdleSession(directory, () => renamed = SessionStore.Rename(directory, title)))
            throw new InvalidOperationException(T("Recording is currently processing", "Aufnahme wird gerade verarbeitet"));
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        return renamed;
    }

    public Task EnsureLocalModelAsync(string model, CancellationToken cancellationToken = default) =>
        processing.EnsureLocalModelAsync(model, cancellationToken);

    public bool IsLocalModelReady(string model) => models.IsReady(model);
    public bool IsLocalModelDownloading(string model) => models.IsDownloading(model);
    public long LocalModelSize(string model) => models.Size(model);

    /// <summary>The engines the next recording would use, or what is missing.</summary>
    public EnginePlan TranscriptionPlan()
    {
        var transcription = Settings.Transcription;
        return EngineResolver.Plan(transcription.Engine, transcription.Cloud, provider => EngineResolver.ServiceReady(provider, transcription, secrets.Get), models.IsReady);
    }

    /// <summary>
    /// Whether a call is transcribed while it runs: only for a transcript that
    /// is made on this computer anyway. For one from a cloud service the work
    /// would be thrown away.
    /// </summary>
    private bool TranscribesDuringCalls()
    {
        var current = Settings;
        if (!current.Transcription.Enabled || !current.LiveTranscription.Enabled) return false;
        return TranscriptionPlan() is { Cloud: null, Usable: true };
    }

    public Task CompleteSetupAsync(CancellationToken cancellationToken = default) =>
        AtomicFiles.WriteJsonAsync(SetupPath, new { version = 1, completed_at = DateTimeOffset.UtcNow }, cancellationToken);

    public void Notify(string title, string message, NotificationKind kind) =>
        NotificationRequested?.Invoke(this, (title, message, kind));

    /// <summary>Opens a file, folder or link the way Explorer would, and says so when Windows can't.</summary>
    public static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Ui.ShowError(null, T("Open failed", "Öffnen fehlgeschlagen"), $"{target}\n{exception.Message}");
        }
    }

    private static void TryCreateDirectory(string path)
    {
        try { Directory.CreateDirectory(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private static bool ProcessIsAlive(int processId)
    {
        try { return !Process.GetProcessById(processId).HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static bool IsTestInstance
    {
        get
        {
#if DEBUG
            return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KRITZEL_TEST_DATA"));
#else
            return false;
#endif
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        SystemEvents.PowerModeChanged -= PowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged -= NetworkAvailabilityChanged;
        await lifetime.CancelAsync();
        configWatcher?.Dispose();
        activityMonitor.Dispose();
        teamsCaptions.Dispose();
        await callTranscriber.DisposeAsync();
        await callVoices.DisposeAsync();
        await processing.DisposeAsync();
        await coordinator.DisposeAsync();
        await speech.DisposeAsync();
        await voices.DisposeAsync();
        removedTalk.Dispose();
        httpClient.Dispose();
        lifetime.Dispose();
    }
}

/// <summary>A recording that ended, for the question whether to keep it.</summary>
public sealed record FinishedMeeting(string Directory, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string? ProcessFamily);

public enum NotificationKind
{
    Information,
    Warning,
    Error,
}
