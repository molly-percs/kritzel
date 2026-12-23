using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kritzel.Core.Analytics;
using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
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
    private readonly LiveTranscriptionCoordinator liveTranscription;
    private readonly AnalyticsService analytics;
    private readonly TeamsCaptionWatch teamsCaptions;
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
        analytics = new AnalyticsService(dataDirectory, () => Settings, () => !ConfigUnreadable, httpClient);
        processing = new ProcessingCoordinator(() => Settings, () => !ConfigUnreadable, secrets, models, httpClient, analytics);
        liveTranscription = new LiveTranscriptionCoordinator(capture, models, () => Settings);
        ModelCatalog = new ModelCatalogService(httpClient, secrets, dataDirectory, lifetime.Token);

        coordinator.StateChanged += (_, state) =>
        {
            StateChanged?.Invoke(this, state);
            if (state.IsRecording)
                _ = analytics.RecordAsync("recording_started", new Dictionary<string, object?> { ["trigger"] = TriggerName(state.Trigger) });
        };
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
            if (recording.Discarded) return;
            _ = analytics.RecordAsync("recording_finished", new Dictionary<string, object?>
            {
                ["trigger"] = TriggerName(recording.Session.Trigger),
                ["duration_bucket"] = AnalyticsPolicy.DurationBucket((DateTimeOffset.Now - recording.Session.StartedAt).TotalSeconds),
                ["live_used"] = Settings.LiveTranscription.Enabled,
                ["system_audio"] = AudioPreprocessor.HasSamples(recording.Session.SystemTrack),
            });
        };
        coordinator.AutomaticStartFailed += (_, failure) =>
        {
            Notify(T("Couldn't start recording", "Aufnahme konnte nicht starten"),
                failure.Error.Message.TrimEnd('.', ' ') + T($", next attempt in {(int)failure.RetryIn.TotalSeconds} s", $", nächster Versuch in {(int)failure.RetryIn.TotalSeconds} s"),
                NotificationKind.Error);
            _ = analytics.RecordAsync("recording_start_failed", new Dictionary<string, object?>
            {
                ["trigger"] = "mic-activity", ["component"] = "capture", ["reason"] = "unknown",
            });
        };
        processing.StatusChanged += (_, status) =>
        {
            ProcessingStatusChanged?.Invoke(this, status);
            if (status.Stage == "complete" && status.SessionDirectory is not null)
                Notify("kritzel", status.Message, NotificationKind.Information);
            else if (status.Stage == "failed")
                Notify(T("Processing failed", "Verarbeitung fehlgeschlagen"), status.Message, NotificationKind.Error);
        };
        processing.SessionsChanged += (_, _) => SessionsChanged?.Invoke(this, EventArgs.Empty);
        processing.QueueChanged += (_, _) => ProcessingQueueChanged?.Invoke(this, EventArgs.Empty);
        processing.ExportFailed += (_, problem) => Notify(problem.Title, problem.Message, NotificationKind.Warning);
        models.Progress += (_, progress) => DownloadProgressChanged?.Invoke(this, progress);
        models.DownloadStarted += (_, item) => _ = analytics.RecordAsync("model_download_started", new Dictionary<string, object?> { ["asset"] = AnalyticsAsset(item) });
        models.DownloadFinished += (_, item) =>
        {
            _ = analytics.RecordAsync("model_download_finished", new Dictionary<string, object?> { ["asset"] = AnalyticsAsset(item) });
            Task.Run(processing.Rescan);
            if (item.Equals("Model nemotron-live", StringComparison.OrdinalIgnoreCase)) _ = liveTranscription.RefreshAsync();
        };
        models.DownloadFailed += (_, item) => _ = analytics.RecordAsync("model_download_failed", new Dictionary<string, object?> { ["asset"] = AnalyticsAsset(item), ["reason"] = "unknown" });
        liveTranscription.LineReady += (_, line) => LiveLineReady?.Invoke(this, line);
        capture.TrackLost += (_, track) => Notify(
            T("A recording device went away", "Ein Aufnahmegerät ist weg"),
            track == "mic"
                ? T("The recording goes on with the call audio alone",
                    "Die Aufnahme läuft mit dem Call-Ton allein weiter")
                : T("The recording goes on with the microphone and a new recording picks up the new device",
                    "Die Aufnahme läuft mit dem Mikrofon weiter und eine neue Aufnahme nutzt das neue Gerät"),
            NotificationKind.Warning);
        liveTranscription.StatusChanged += (_, status) => LiveStatusChanged?.Invoke(this, status);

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
    public bool IsProcessing => processing.IsBusy;
    public string LiveStatus => liveTranscription.Status;
    public LanguageModels LanguageModels => processing.LanguageModels;
    public HttpClient Http => httpClient;

    public event EventHandler<RecordingState>? StateChanged;
    public event EventHandler<ProcessingStatus>? ProcessingStatusChanged;
    public event EventHandler<DownloadProgress>? DownloadProgressChanged;
    public event EventHandler? SessionsChanged;
    public event EventHandler<LiveLine>? LiveLineReady;
    public event EventHandler<string>? LiveStatusChanged;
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
    /// Reads the config and settles the interface language before anything shows
    /// a word: every window reads its words once, when it is built.
    /// </summary>
    /// <summary>
    /// Settings, models and logs, under %LOCALAPPDATA%. Not %LOCALAPPDATA%\kritzel:
    /// that is where Velopack installs the program, and uninstalling removes the
    /// folder with everything in it.
    /// </summary>
    public const string DataFolderName = "kritzel Daten";

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);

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
        _ = liveTranscription.RefreshAsync();
        if (!ConfigUnreadable && !IsTestInstance)
        {
            try { StartupRegistration.SetEnabled(Settings.StartAtLogin); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        // Statistics send nothing; this only clears what an earlier version left.
        // Whatever it throws must not stop the queue or the call watcher.
        try { await analytics.StartAsync(lifetime.Token); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            App.WriteCrashLog(exception);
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

    public string DescribeDefault(SettingEntry entry) => SettingsSchema.DescribeDefault(entry, store.HomeDirectory);

    /// <summary>The models each summary service offers, asked of the provider in the background.</summary>
    public ModelCatalogService ModelCatalog { get; }

    /// <summary>
    /// A setting's dropdown. The Claude model lists what the provider offers now,
    /// and thinking depth only the depths the chosen model takes when Anthropic
    /// says which, so every window that shows them shows the same list.
    /// </summary>
    public (IReadOnlyList<SettingMenuItem> Items, int Selected) Menu(SettingEntry entry)
    {
        var summary = Settings.Summary;
        switch (entry.Path)
        {
            case SummaryOptions.ClaudeModel or "speaker_names.model":
                entry = entry with
                {
                    Presets =
                    [
                        // "Same as the summary" stays first for naming.
                        .. (entry.Presets ?? []).Where(preset => preset.Value.Length == 0),
                        .. ClaudeModels(summary).Select(model => new SettingOption(model.Id, model.Label)),
                    ],
                };
                break;
            case SummaryOptions.Effort when ClaudeEfforts(summary) is { Count: > 0 } efforts:
                entry = entry with { Presets = (entry.Presets ?? []).Where(preset => efforts.Contains(preset.Value)).ToArray() };
                break;
        }
        return SettingsSchema.Menu(entry, GetValue(entry.Path), store.HomeDirectory);
    }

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

    /// <summary>The model dropdown of a summary service, and a sentence on where its list came from.</summary>
    public (IReadOnlyList<SettingMenuItem> Items, int Selected, string Source) ModelMenu(SettingEntry entry)
    {
        var summary = Settings.Summary;
        var service = SummaryService();
        switch (entry.Path)
        {
            case SummaryOptions.ClaudeModel:
            {
                var claude = ClaudeService(summary);
                var (items, selected) = Menu(entry);
                return (items, selected, ModelCatalogService.Describe(claude, ModelCatalog.For(claude, summary)));
            }
            case SummaryOptions.OpenAiModel:
            {
                var openAi = service == "codex-cli" ? "codex-cli" : "openai-api";
                var list = ModelCatalog.For(openAi, summary);
                // codex is told no model while the default is stored, so there the
                // default is Codex's own choice rather than the API model's name.
                var (items, selected) = SummaryOptions.Menu(list.Models, summary.OpenAiModel, new SummarySettings().OpenAiModel,
                    openAi == "codex-cli" ? T("Codex’s own model", "Eigenes Modell von Codex") : null);
                return (items, selected, ModelCatalogService.Describe(openAi, list));
            }
            default:
            {
                var list = ModelCatalog.For("ollama", summary);
                var (items, selected) = SummaryOptions.Menu(list.Models, summary.OllamaModel, new SummarySettings().OllamaModel);
                return (items, selected, ModelCatalogService.Describe("ollama", list));
            }
        }
    }

    /// <summary>
    /// False only when Anthropic says the chosen Claude model takes no thinking
    /// depth; without word from Anthropic the setting stays, as it always did.
    /// </summary>
    public bool EffortApplies() => ClaudeEfforts(Settings.Summary) is not { Count: 0 };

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

    private IReadOnlyList<string>? ClaudeEfforts(SummarySettings summary) =>
        ClaudeModels(summary).FirstOrDefault(model => model.Id == summary.AnthropicModel)?.Efforts;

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
        coordinator.Policy.Update(Options(next));
        if (!string.Equals(previous.RecordingsDirectory, next.RecordingsDirectory, StringComparison.OrdinalIgnoreCase))
        {
            TryCreateDirectory(next.RecordingsDirectory);
            coordinator.SetSessionsRoot(next.RecordingsDirectory);
        }
        if (previous.LiveTranscription.Enabled != next.LiveTranscription.Enabled
            || previous.Transcription.Enabled != next.Transcription.Enabled
            || previous.Transcription.Language != next.Transcription.Language)
            _ = liveTranscription.RefreshAsync();
        activityMonitor.Matcher = Matcher(next);
        if (previous.StartAtLogin != next.StartAtLogin && !ConfigUnreadable && !IsTestInstance)
        {
            try { StartupRegistration.SetEnabled(next.StartAtLogin); }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }
        _ = analytics.SetEnabledAsync(next.Analytics && !ConfigUnreadable);
        if (previous.Analytics != next.Analytics || previous.AutoRecord.Enabled != next.AutoRecord.Enabled)
            _ = analytics.RecordAsync("setting_changed");
        Task.Run(processing.Rescan);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static AutoRecordOptions Options(AppSettings settings) => new(
        settings.AutoRecord.Active,
        TimeSpan.FromSeconds(Math.Max(0, settings.AutoRecord.StartDelaySeconds)),
        TimeSpan.FromSeconds(Math.Max(0, settings.AutoRecord.StopDelaySeconds)),
        TimeSpan.FromSeconds(Math.Max(0, settings.AutoRecord.MinimumDurationSeconds)),
        TimeSpan.FromMinutes(Math.Max(1, settings.AutoRecord.SilenceStopMinutes)),
        TimeSpan.FromMinutes(Math.Max(1, settings.AutoRecord.MaximumDurationMinutes)),
        settings.MeetingPrompts.AskBeforeRecording);

    private static CallProcessMatcher Matcher(AppSettings settings) =>
        new(settings.AutoRecord.CallProcesses, settings.AutoRecord.IgnoreProcesses);

    public string? GetSecret(string name) => secrets.Get(name);

    public void SetSecret(string name, string? value)
    {
        secrets.Set(name, value);
        Task.Run(processing.Rescan);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: recording

    public async Task StartManualAsync()
    {
        try
        {
            await coordinator.StartManualAsync(DateTimeOffset.Now);
        }
        catch
        {
            _ = analytics.RecordAsync("recording_start_failed", new Dictionary<string, object?>
            {
                ["trigger"] = "manual", ["component"] = "capture", ["reason"] = "unknown",
            });
            throw;
        }
    }

    public Task StopManualAsync() => coordinator.StopAsync(DateTimeOffset.Now, "manual");

    public Task TogglePauseAsync() => coordinator.TogglePauseAsync();

    public async Task StopForExitAsync()
    {
        if (State.IsRecording) await coordinator.StopAsync(DateTimeOffset.Now, "quit");
    }

    public void SetAutoRecord(bool enabled) => Update(settings => settings.AutoRecord.Switch(enabled));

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

    /// <summary>Moves a session to the Recycle Bin, where it can still be got back.</summary>
    public void DeleteSession(string directory)
    {
        if (State.SessionDirectory is { } recording && string.Equals(recording, directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(T("This recording is still running", "Diese Aufnahme läuft noch"));
        if (!processing.TryUseIdleSession(directory, () => Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(directory,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin)))
            throw new InvalidOperationException(T("This recording is queued or in processing", "Diese Aufnahme wartet auf die Verarbeitung oder ist gerade dran"));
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
            throw new InvalidOperationException(T("This recording is still running", "Diese Aufnahme läuft noch"));
        if (processing.IsHeld(directory))
            throw new InvalidOperationException(T("This meeting still waits for its name", "Dieses Meeting wartet noch auf seinen Namen"));
        var renamed = directory;
        if (!processing.TryUseIdleSession(directory, () => renamed = SessionStore.Rename(directory, title)))
            throw new InvalidOperationException(T("This recording is queued or in processing", "Diese Aufnahme wartet auf die Verarbeitung oder ist gerade dran"));
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        return renamed;
    }

    public Task EnsureLocalModelAsync(string model, CancellationToken cancellationToken = default) =>
        processing.EnsureLocalModelAsync(model, cancellationToken);

    public bool IsLocalModelReady(string model) => models.IsReady(model);
    public bool IsLocalModelDownloading(string model) => models.IsDownloading(model);
    public bool LocalRuntimePresent => models.CliPath is not null;
    public long? LocalModelBytes(string model) => models.DownloadedBytes(model);

    public Task CompleteSetupAsync(CancellationToken cancellationToken = default) =>
        AtomicFiles.WriteJsonAsync(SetupPath, new { version = 1, completed_at = DateTimeOffset.UtcNow }, cancellationToken);

    public void TrackArtifact(string artifact) =>
        _ = analytics.RecordAsync("artifact_opened", new Dictionary<string, object?> { ["artifact"] = artifact });

    public void TrackSettingsOpened() => _ = analytics.RecordAsync("settings_opened");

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
            Ui.ShowError(null, T("Couldn’t open it", "Konnte nicht geöffnet werden"), $"{target}\n{exception.Message}");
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

    private static string TriggerName(SessionTrigger? trigger) => trigger == SessionTrigger.Manual ? "manual" : "mic-activity";

    private static string AnalyticsAsset(string item) => item.ToLowerInvariant() switch
    {
        "model parakeet" => "parakeet-v3",
        "model gigaam" => "gigaam-v3",
        "model whisper" => "whisper-large-v3-turbo",
        "model nemotron-live" => "nemotron-live",
        _ => "runtime",
    };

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
        await liveTranscription.DisposeAsync();
        await processing.DisposeAsync();
        await coordinator.DisposeAsync();
        await analytics.DisposeAsync();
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
