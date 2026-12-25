using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kritzel.App.Speech;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace Kritzel.App;

internal enum SettingsPage
{
    /// <summary>The first run: only what a new installation has to decide.</summary>
    Setup,
    /// <summary>Recording, transcription, files and display.</summary>
    General,
    /// <summary>The summary and the names in it.</summary>
    Notes,
}

/// <summary>
/// The settings, drawn by hand: a dropdown or a switch for the few things
/// people really decide. One form for the first run and both tabs, so they
/// never offer different things. Every control takes effect the moment it is
/// changed, and everything shown is read back from the settings, the keys and
/// the disk, never from what a control last said.
/// </summary>
internal sealed partial class SettingsForm
{
    private readonly KritzelRuntime runtime;
    private readonly SettingsPage page;
    private readonly List<Action> refreshers = [];
    private readonly Surroundings around;
    private bool refreshing;

    /// <summary>What the form asks of the computer beyond its settings: a test answers for it.</summary>
    internal sealed record Surroundings
    {
        public Func<bool> OneNoteInstalled { get; init; } = () => OneNoteNotebook.Installed;
        public Func<Task<IReadOnlyList<string>>> OneNoteSections { get; init; } = OneNoteNotebook.SectionsAsync;
        /// <summary>Asks for a folder, given a title and the one there is now.</summary>
        public Func<string, string?, string?>? PickFolder { get; init; }
        /// <summary>Shows a dialog until it is closed.</summary>
        public Action<Window> ShowDialog { get; init; } = dialog => dialog.ShowDialog();
    }

    public StackPanel View { get; } = new() { Margin = new Thickness(Ui.Gutter, 20, Ui.Gutter, 8) };

    /// <summary>What is left to do may have changed.</summary>
    public event EventHandler? StateChanged;

    public SettingsForm(KritzelRuntime runtime, SettingsPage page, Surroundings? around = null)
    {
        this.around = around ?? new Surroundings();
        this.runtime = runtime;
        this.page = page;
        // A page is one column of buttons, whatever the other pages have on theirs.
        Grid.SetIsSharedSizeScope(View, true);
        if (page == SettingsPage.Setup) View.Children.Add(LanguageCorner());
        if (page != SettingsPage.Notes) View.Children.Add(MicrophoneNotice());
        switch (page)
        {
            case SettingsPage.Setup:
                Section(T("Transcription", "Transkription"), [Transcription(), TranscriptionServer(), CloudKey(), Accelerator()]);
                Section(T("Summary", "Zusammenfassung"), [SummaryService(), ServiceState(), SummaryKey(), SummaryServer()]);
                Section(T("Recording", "Aufnahme"), [DetectedCalls(), Switch("start_at_login", settings => settings.StartAtLogin, (settings, on) => settings.StartAtLogin = on)]);
                break;
            case SettingsPage.General:
                Section(T("Recording", "Aufnahme"),
                [
                    DetectedCalls(),
                    Switch("meeting_prompts.ask_after_meeting", settings => settings.MeetingPrompts.AskAfterMeeting, (settings, on) => settings.MeetingPrompts.AskAfterMeeting = on),
                    Remember(),
                    Guest(),
                    Switch("start_at_login", settings => settings.StartAtLogin, (settings, on) => settings.StartAtLogin = on),
                ]);
                Section(T("Transcription", "Transkription"), [Transcription(), TranscriptionServer(), CloudKey(), CloudLanguage(), Accelerator(), Voices(), WordBookRow()]);
                Section(T("Files", "Ablage"),
                [
                    RecordingsFolder(),
                    Switch("keep_audio", settings => settings.KeepAudio, (settings, on) => settings.KeepAudio = on),
                    ExportTarget(),
                    ExportFolder(),
                    OneNoteSection(),
                ]);
                Section(T("Display", "Anzeige"),
                [
                    Switch("dock.always_visible", settings => settings.Dock.AlwaysVisible, (settings, on) => settings.Dock.AlwaysVisible = on),
                    SoundChoice(),
                    Segments("appearance", "\uE793", settings => settings.Appearance),
                    Segments("interface_language", "\uE774", _ => Code),
                    Switch("updates.enabled", settings => settings.Updates.Enabled, (settings, on) => settings.Updates.Enabled = on),
                ]);
                break;
            case SettingsPage.Notes:
                Section(T("Summary", "Zusammenfassung"),
                    [SummaryService(), ServiceState(), SummaryKey(), SummaryServer(), Model(), Listed("summary.language", "\uE774", settings => settings.Summary.IsOn), Background(), Template(), MeetingTypes()]);
                Section(T("Names", "Namen"), [OwnName(), NamesFromOutlook()]);
                Section(T("Private talk", "Privates"), [PrivateTalk()]);
                break;
        }
        runtime.SettingsChanged += OnChanged;
        runtime.ModelCatalog.Changed += OnChanged;
        runtime.DownloadProgressChanged += OnDownload;
        runtime.AcceleratorChanged += OnChanged;
        Refresh();
    }

    public void Detach()
    {
        runtime.SettingsChanged -= OnChanged;
        runtime.ModelCatalog.Changed -= OnChanged;
        runtime.DownloadProgressChanged -= OnDownload;
        runtime.AcceleratorChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => View.Dispatcher.InvokeAsync(Refresh);

    private Window? Owner => Ui.OwnerOf(View);

    private void Refresh()
    {
        refreshing = true;
        try { foreach (var refresh in refreshers) refresh(); }
        finally { refreshing = false; }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Change(Action<AppSettings> change)
    {
        if (refreshing) return;
        if (!Ui.TryUpdate(Owner, () => runtime.Update(change))) Refresh();
    }

    // MARK: building blocks

    /// <summary>
    /// Rows on one card with hairlines between them. A row that does not apply
    /// at the moment is hidden together with its hairline. A null is a row this
    /// version does not have, and a section of nothing else is not there either.
    /// </summary>
    private void Section(string title, IReadOnlyList<FrameworkElement?> rows)
    {
        if (rows.All(row => row is null)) return;
        var stack = new StackPanel();
        var lines = new List<(FrameworkElement Line, FrameworkElement Row)>();
        foreach (var row in rows.OfType<FrameworkElement>())
        {
            var line = new Border { Height = 1, Margin = new Thickness(16, 0, 0, 0) }.Brush(Border.BackgroundProperty, Brand.Divider);
            stack.Children.Add(line);
            stack.Children.Add(row);
            lines.Add((line, row));
        }
        refreshers.Add(() =>
        {
            var first = true;
            foreach (var (line, row) in lines)
            {
                // Tag marks a row that belongs to the one above, such as the key
                // of the service just picked: no line comes between them.
                var visible = row.Visibility == Visibility.Visible;
                line.Visibility = visible && !first && row.Tag is not Belongs ? Visibility.Visible : Visibility.Collapsed;
                if (visible) first = false;
            }
        });
        var card = new GlassCard { Child = stack };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        View.Children.Add(Ui.Section(title, card));
    }

    private sealed record Belongs;

    /// <summary>A row under the one above it, indented to where that one's words start.</summary>
    private static TRow Below<TRow>(TRow row) where TRow : FrameworkElement
    {
        row.Tag = new Belongs();
        row.Margin = new Thickness(16 + Ui.Indent, 0, 16, 12);
        return row;
    }

    /// <summary>A line with a button at its end, in the column of those in the rows above and below.</summary>
    private static DockPanel WithAction(UIElement line, System.Windows.Controls.Button button)
    {
        var row = new DockPanel();
        var action = Ui.Actions(button);
        DockPanel.SetDock(action, Dock.Right);
        row.Children.Add(action);
        row.Children.Add(line);
        return row;
    }

    private static TextBlock? Help(string path) => SettingsSchema.Find(path)!.Help is { } help ? Ui.Detail(help) : null;

    private Grid Switch(string path, Func<AppSettings, bool> read, Action<AppSettings, bool> write, params UIElement[] trailing)
    {
        var label = SettingsSchema.Find(path)!.Label!;
        var toggle = Ui.Switch(label);
        refreshers.Add(() => toggle.IsChecked = read(runtime.Settings));
        toggle.Click += (_, _) => Change(settings => write(settings, toggle.IsChecked == true));
        var detail = Help(path);
        var row = Ui.Row(toggle, Ui.Title(label), detail, trailing);
        if (detail is not null) SayState(path, toggle, detail);
        return row;
    }

    /// <summary>
    /// Has the line under a switch say what holds now, for a switch with a hint for
    /// each state. Both take their room from the start, so the page never moves.
    /// </summary>
    private static void SayState(string path, CheckBox toggle, TextBlock detail)
    {
        if (SettingsSchema.Find(path) is not { Help: { } on, HelpOff: { } off }) return;
        var words = (StackPanel)detail.Parent;
        words.Children.Remove(detail);
        var room = new Grid();
        foreach (var help in new[] { on, off })
        {
            var twin = Ui.Detail(help);
            twin.Visibility = Visibility.Hidden;
            room.Children.Add(twin);
        }
        room.Children.Add(detail);
        words.Children.Add(room);
        void Say() => detail.Text = toggle.IsChecked == true ? on : off;
        toggle.Checked += (_, _) => Say();
        toggle.Unchecked += (_, _) => Say();
        Say();
    }

    /// <summary>A dropdown over fixed choices.</summary>
    /// <param name="read">The choice in force, or null when the file holds something the list does not offer.</param>
    /// <param name="offered">Whether a choice can be made on this computer. The one in force is always there.</param>
    /// <param name="choose">What a choice does, where that is more than to write it.</param>
    private Grid Choice<TValue>(string glyph, string label, TextBlock? detail, IReadOnlyList<(TValue Value, string Name)> choices,
        Func<AppSettings, TValue?> read, Action<AppSettings, TValue> write, Func<TValue, bool>? offered = null, Action<TValue>? choose = null) where TValue : struct
    {
        var combo = Combo(label);
        foreach (var (value, name) in choices) combo.Items.Add(new ComboBoxItem { Content = name, Tag = value });
        var own = new ComboBoxItem { Content = T("Custom (from config)", "Benutzerdefiniert (Datei)"), Visibility = Visibility.Collapsed };
        combo.Items.Add(own);
        refreshers.Add(() =>
        {
            var current = read(runtime.Settings);
            var selected = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => current is { } value && item.Tag is TValue tag && tag.Equals(value)) ?? own;
            own.Visibility = selected == own ? Visibility.Visible : Visibility.Collapsed;
            if (offered is not null)
                foreach (var item in combo.Items.OfType<ComboBoxItem>())
                    if (item.Tag is TValue tag) item.Visibility = item == selected || offered(tag) ? Visibility.Visible : Visibility.Collapsed;
            combo.SelectedItem = selected;
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (refreshing || combo.SelectedItem is not ComboBoxItem { Tag: TValue value }) return;
            if (choose is not null) choose(value);
            else Change(settings => write(settings, value));
        };
        return Ui.Row(Ui.Symbol(glyph), Ui.Title(label), detail, combo);
    }

    private static ComboBox Combo(string label)
    {
        var combo = new ComboBox { MinWidth = 280, MaxWidth = 340 };
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        return combo;
    }

    /// <summary>A dropdown over the choices the schema lists.</summary>
    private Grid Listed(string path, string glyph, Func<AppSettings, bool>? shown = null)
    {
        var entry = SettingsSchema.Find(path)!;
        var combo = Combo(entry.Label!);
        combo.DisplayMemberPath = nameof(SettingMenuItem.Label);
        var row = Ui.Row(Ui.Symbol(glyph), Ui.Title(entry.Label!), Help(path), combo);
        refreshers.Add(() =>
        {
            row.Visibility = shown?.Invoke(runtime.Settings) == false ? Visibility.Collapsed : Visibility.Visible;
            var (items, selected) = runtime.Menu(entry);
            combo.ItemsSource = items;
            combo.SelectedIndex = selected;
        });
        combo.SelectionChanged += (_, _) => Store(entry.Path, combo);
        return row;
    }

    /// <summary>A row with the schema's choices side by side.</summary>
    private Grid Segments(string path, string glyph, Func<AppSettings, string> read) =>
        Ui.Row(Ui.Symbol(glyph), Ui.Title(SettingsSchema.Find(path)!.Label!), null, SegmentsOnly(path, read));

    private Border SegmentsOnly(string path, Func<AppSettings, string> read)
    {
        var entry = SettingsSchema.Find(path)!;
        var (view, show) = Ui.Segments(entry.Label!, [.. entry.Presets!.Select(preset => (preset.Value, preset.Label))], value =>
        {
            if (!Ui.TryUpdate(Owner, () => runtime.SetValue(path, System.Text.Json.Nodes.JsonValue.Create(value)))) Refresh();
        });
        refreshers.Add(() => show(read(runtime.Settings)));
        return view;
    }

    /// <summary>EN or DE before anything else is read, in the corner beside the first heading rather than as a step of its own.</summary>
    private Border LanguageCorner()
    {
        var corner = SegmentsOnly("interface_language", _ => Code);
        corner.HorizontalAlignment = HorizontalAlignment.Right;
        corner.Height = 32;
        corner.Margin = new Thickness(0, -8, 0, -24);
        Panel.SetZIndex(corner, 1);
        return corner;
    }

    private void Store(string path, ComboBox combo)
    {
        if (refreshing || combo.SelectedItem is not SettingMenuItem item) return;
        if (!Ui.TryUpdate(Owner, () => runtime.SetValue(path, item.Store))) Refresh();
    }

    // MARK: recording

    /// <summary>Shown only while Windows keeps the microphone from kritzel: without it there is nothing to decide.</summary>
    private FrameworkElement MicrophoneNotice()
    {
        var row = Ui.Row(Ui.Symbol("\uE720").Brush(TextBlock.ForegroundProperty, Ui.Critical),
            Ui.Title(T("Microphone access blocked", "Mikrofonzugriff gesperrt")),
            Ui.Detail(T("Allow desktop apps to use the microphone in Windows settings",
                "Mikrofonzugriff für Desktop-Apps in Windows erlauben")),
            Ui.Button(T("Windows settings", "Windows-Einstellungen"), MicrophoneAccess.OpenSettings));
        var box = Ui.Box(row);
        box.Margin = new Thickness(0, 0, 0, Ui.SectionGap);
        refreshers.Add(() => box.Visibility = MicrophoneBlocked ? Visibility.Visible : Visibility.Collapsed);
        return box;
    }

    private static bool MicrophoneBlocked =>
        MicrophoneAccess.Read() is MicrophoneAccess.State.DeniedForDesktopApps or MicrophoneAccess.State.DeniedForEveryone;

    /// <summary>Each choice says what becomes of the call, the two that ask by what happens when nobody answers.</summary>
    private Grid DetectedCalls() => Choice<CallStartChoice>("\uE717", SettingsSchema.Find("auto_record.enabled")!.Label!, null,
    [
        (CallStartChoice.AskThenRecord, T("Ask: record without an answer (default)", "Fragen: ohne Antwort aufnehmen (Standard)")),
        (CallStartChoice.AskAndWait, T("Ask: don't record without an answer", "Fragen: ohne Antwort nicht aufnehmen")),
        (CallStartChoice.RecordAtOnce, T("Always record without asking", "Immer ohne Nachfrage aufnehmen")),
        (CallStartChoice.Never, T("Never record automatically", "Nie automatisch aufnehmen")),
    ], settings => CallStart.Read(settings), (settings, choice) => choice.ApplyTo(settings));

    private enum Tones { None, Done, All }

    private Grid SoundChoice() => Choice<Tones>("\uE767", SettingsSchema.Find("dock.sounds")!.Label!, null,
    [
        (Tones.None, T("Off (default)", "Aus (Standard)")),
        (Tones.Done, T("Finished transcript only", "Nur bei fertigem Transkript")),
        (Tones.All, T("Start / Stop / Finished transcript", "Start / Stopp / Fertiges Transkript")),
    ], settings => settings.Dock switch
    {
        { Sounds: false } => Tones.None,
        { SoundStart: true, SoundStop: true, SoundDone: true } => Tones.All,
        { SoundStart: false, SoundStop: false, SoundDone: true } => Tones.Done,
        _ => null,
    }, (settings, tones) =>
    {
        settings.Dock.Sounds = tones != Tones.None;
        if (tones == Tones.None) return;
        settings.Dock.SoundStart = settings.Dock.SoundStop = tones == Tones.All;
        settings.Dock.SoundDone = true;
    });

    // MARK: transcription

    private enum Transcriber { Computer, OwnServer, AssemblyAi, OpenAi, ElevenLabs, Off }

    private static string? Provider(AppSettings settings) =>
        settings.Transcription.Enabled && TranscriptionSettings.CloudEngines.Contains(settings.Transcription.Engine) ? settings.Transcription.Engine : null;

    private Grid Transcription()
    {
        var detail = Ui.Detail("");
        var download = Ui.Button(T("Download speech model", "Sprachmodell laden"), () => _ = DownloadSpeechAsync(), accent: page == SettingsPage.Setup);
        download.Margin = new Thickness(0, 8, 0, 0);
        download.HorizontalAlignment = HorizontalAlignment.Left;
        var row = Choice<Transcriber>("\uE8D2", SettingsSchema.Find("transcription.engine")!.Label!, detail,
        [
            (Transcriber.Computer, T("Local on this PC (default)", "Lokal auf diesem PC (Standard)")),
            (Transcriber.OwnServer, T("Own server (OpenAI-compatible)", "Eigener Server (OpenAI-kompatibel)")),
            (Transcriber.AssemblyAi, T("AssemblyAI (Cloud)", "AssemblyAI (Cloud)")),
            (Transcriber.OpenAi, T("OpenAI (Cloud)", "OpenAI (Cloud)")),
            (Transcriber.ElevenLabs, T("ElevenLabs (Cloud)", "ElevenLabs (Cloud)")),
            (Transcriber.Off, T("Off", "Aus")),
        ], settings => !settings.Transcription.Enabled ? Transcriber.Off : settings.Transcription.Engine switch
        {
            TranscriptionSettings.OnThisComputer => Transcriber.Computer,
            TranscriptionSettings.OwnServer => Transcriber.OwnServer,
            "assemblyai" => Transcriber.AssemblyAi,
            "openai" => Transcriber.OpenAi,
            "elevenlabs" => Transcriber.ElevenLabs,
            _ => null,
        }, (settings, choice) =>
        {
            settings.Transcription.Enabled = choice != Transcriber.Off;
            if (choice == Transcriber.Off) return;
            settings.Transcription.Engine = choice switch
            {
                Transcriber.OwnServer => TranscriptionSettings.OwnServer,
                Transcriber.AssemblyAi => "assemblyai",
                Transcriber.OpenAi => "openai",
                Transcriber.ElevenLabs => "elevenlabs",
                _ => TranscriptionSettings.OnThisComputer,
            };
        });
        ((StackPanel)detail.Parent).Children.Add(download);
        refreshers.Add(() =>
        {
            var settings = runtime.Settings;
            var model = TranscriptionSettings.OnThisComputer;
            var ready = runtime.IsLocalModelReady(model);
            var here = settings.Transcription.Enabled && Provider(settings) is null;
            var size = Ui.Megabytes(runtime.LocalModelSize(model) + (VoicesComeAlong ? runtime.LocalModelSize(SpeechModels.Voices) : 0));
            detail.Text = !settings.Transcription.Enabled ? T("Recordings are saved without a transcript", "Aufnahmen werden ohne Transkript gespeichert")
                : Provider(settings) == TranscriptionSettings.OwnServer ? T("Audio goes to this address", "Audio geht an diese Adresse")
                : !here ? T("Audio leaves this PC", "Audio verlässt diesen PC")
                : ready ? "" // The choice itself says where: "Local on this PC".
                : DownloadState(model) ?? T($"Requires a one-time speech model download ({size})", $"Benötigt einmalig das lokale Sprachmodell ({size})");
            download.Visibility = here && !ready ? Visibility.Visible : Visibility.Collapsed;
            download.IsEnabled = !runtime.IsLocalModelDownloading(model);
        });
        return row;
    }

    /// <summary>The optional second model for a computer with an NPU kritzel can use; there is no such row on others.</summary>
    private Grid Accelerator()
    {
        var model = Npu.Model ?? SpeechModels.ParakeetNpu;
        var detail = Ui.Detail("");
        var download = Ui.Button(T("Download", "Laden"), () => _ = DownloadAsync(model));
        var row = Ui.Row(Ui.Symbol("\uE945"), Ui.Title(T("NPU acceleration", "NPU-Beschleunigung")), detail, download);
        refreshers.Add(() =>
        {
            var state = runtime.Accelerator;
            var here = runtime.Settings.Transcription.Enabled && Provider(runtime.Settings) is null;
            row.Visibility = here && state != AcceleratorState.None ? Visibility.Visible : Visibility.Collapsed;
            detail.Text = state switch
            {
                AcceleratorState.Ready => T("Active on this PC's NPU to save CPU load", "Aktiv auf der NPU dieses PCs zur Entlastung der CPU"),
                AcceleratorState.Preparing => T("Setting up NPU model (takes a few minutes)", "NPU-Modell wird eingerichtet (dauert einige Minuten)"),
                AcceleratorState.Failed => T("NPU unavailable: using CPU instead", "NPU nicht verfügbar: CPU-Transkription aktiv"),
                _ => DownloadState(model)
                    ?? T($"Optional NPU model ({Ui.Megabytes(runtime.LocalModelSize(model))}) tested on {Npu.TestedOn}",
                        $"Zusätzliches NPU-Modell ({Ui.Megabytes(runtime.LocalModelSize(model))}) getestet auf {Npu.TestedOn}"),
            };
            download.Visibility = state == AcceleratorState.Available ? Visibility.Visible : Visibility.Collapsed;
            download.IsEnabled = !runtime.IsLocalModelDownloading(model);
        });
        return row;
    }

    private FrameworkElement CloudKey()
    {
        var key = new KeyField(this);
        var row = Below(key.View);
        refreshers.Add(() =>
        {
            var provider = Provider(runtime.Settings);
            row.Visibility = provider is null ? Visibility.Collapsed : Visibility.Visible;
            if (provider is null) return;
            key.Show(provider, provider switch
            {
                "openai" => "https://platform.openai.com/api-keys",
                "elevenlabs" => "https://elevenlabs.io/app/developers/api-keys",
                TranscriptionSettings.OwnServer => null,
                _ => "https://www.assemblyai.com/dashboard/signup",
            });
        });
        return row;
    }

    private Grid CloudLanguage()
    {
        var entry = SettingsSchema.Find("transcription.language")!;
        var combo = Combo(entry.Label!);
        combo.Items.Add(new ComboBoxItem { Content = T("Automatic (default)", "Automatisch (Standard)"), Tag = "" });
        foreach (var code in MeetingLanguages.Menu) combo.Items.Add(new ComboBoxItem { Content = MeetingLanguages.Names[code], Tag = code });
        var row = Ui.Row(Ui.Symbol("\uE774"), Ui.Title(entry.Label!), Ui.Detail(entry.Help!), combo);
        refreshers.Add(() =>
        {
            row.Visibility = Provider(runtime.Settings) is null ? Visibility.Collapsed : Visibility.Visible;
            var code = runtime.Settings.Transcription.Language ?? "";
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == code);
        });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string code }) Change(settings => settings.Transcription.Language = code.Length == 0 ? null : code);
        };
        return row;
    }

    /// <summary>What was learned is a list of its own length, so it has a window of its own.</summary>
    private Grid WordBookRow()
    {
        var entry = SettingsSchema.Find("transcription.corrections")!;
        return Ui.Row(Ui.Symbol("\uE82D"), Ui.Title(entry.Label!), Ui.Detail(entry.Help!),
            Ui.Button(T("Manage…", "Verwalten…"), () => DictionaryWindow.Open(runtime, Owner)));
    }

    // MARK: downloads

    private readonly Dictionary<string, string> downloads = [];

    private string? DownloadState(string model) => downloads.GetValueOrDefault(model);

    private async Task DownloadAsync(string model)
    {
        downloads[model] = T("Download starting…", "Download startet…");
        var running = runtime.EnsureLocalModelAsync(model);
        Refresh();
        try
        {
            await running;
            downloads.Remove(model);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException)
        {
            downloads[model] = T("Download failed: ", "Download fehlgeschlagen: ") + exception.Message;
        }
        Refresh();
    }

    private void OnDownload(object? sender, DownloadProgress progress) => View.Dispatcher.InvokeAsync(() =>
    {
        downloads[progress.Item] = T($"{Ui.Megabytes(progress.Received)} of {Ui.Megabytes(progress.Total)} downloaded",
            $"{Ui.Megabytes(progress.Received)} von {Ui.Megabytes(progress.Total)} geladen");
        if (progress.Received >= progress.Total) downloads.Remove(progress.Item);
        Refresh();
    });

    // MARK: files

    private Grid RecordingsFolder()
    {
        var detail = Ui.Detail("");
        refreshers.Add(() => detail.Text = runtime.Settings.RecordingsDirectory);
        var label = SettingsSchema.Find("recordings_dir")!.Label!;
        return Ui.Row(Ui.Symbol("\uE8B7"), Ui.Title(label), detail, Ui.Button(T("Choose…", "Auswählen…"), () =>
        {
            if (PickFolder(label, runtime.Settings.RecordingsDirectory) is { } folder) Change(settings => settings.RecordingsDirectory = folder);
        }));
    }

    private string? PickFolder(string title, string? current)
    {
        if (around.PickFolder is { } pick) return pick(title, current);
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Ui.Caption(title),
            InitialDirectory = Directory.Exists(current) ? current : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    // MARK: summary

    private enum Writer { None, Automatic, ClaudeCode, Codex, Anthropic, OpenAi, OwnServer, Ollama }

    private Grid SummaryService()
    {
        var detail = Ui.Detail("");
        var row = Choice<Writer>("\uE8A5", SettingsSchema.Find("summary.backend")!.Label!, detail,
        [
            (Writer.None, T("Off (default)", "Aus (Standard)")),
            (Writer.Automatic, T("Automatic", "Automatisch")),
            (Writer.ClaudeCode, T("Claude (Subscription)", "Claude (Abo)")),
            (Writer.Codex, T("ChatGPT (Subscription)", "ChatGPT (Abo)")),
            (Writer.Anthropic, T("Claude (API key)", "Claude (API-Schlüssel)")),
            (Writer.OpenAi, T("OpenAI (API key)", "OpenAI (API-Schlüssel)")),
            (Writer.OwnServer, T("Custom server (OpenAI-compatible)", "Eigener Server (OpenAI-kompatibel)")),
            (Writer.Ollama, T("Ollama (Local)", "Ollama (Lokal)")),
        ], settings => !settings.Summary.Enabled ? Writer.None : settings.Summary.Backend switch
        {
            "auto" => Writer.Automatic,
            "claude-cli" => Writer.ClaudeCode,
            "codex-cli" => Writer.Codex,
            "anthropic-api" => Writer.Anthropic,
            "openai-api" => settings.Summary.UsesCompatibleOpenAi ? Writer.OwnServer : Writer.OpenAi,
            "ollama" => Writer.Ollama,
            "none" => Writer.None,
            _ => null,
        }, (settings, writer) =>
        {
            settings.Summary.Enabled = writer != Writer.None;
            if (writer == Writer.None) return;
            settings.Summary.Backend = writer switch
            {
                Writer.ClaudeCode => "claude-cli",
                Writer.Codex => "codex-cli",
                Writer.Anthropic => "anthropic-api",
                Writer.OpenAi or Writer.OwnServer => "openai-api",
                Writer.Ollama => "ollama",
                _ => "auto",
            };
            if (writer is Writer.OpenAi or Writer.OwnServer) settings.Summary.OpenAiCompatible = writer == Writer.OwnServer;
        });
        refreshers.Add(() => detail.Text = runtime.Settings.Summary switch
        {
            { Enabled: false } or { Backend: "none" } => T("Summaries only: recording and transcripts work without an AI account",
                "Nur für Zusammenfassungen: Aufnahme und Transkript laufen ohne KI-Konto"),
            { Backend: "ollama" } summary when Uri.TryCreate(summary.OllamaBaseUrl, UriKind.Absolute, out var server) && KeyRouting.IsLocal(server) =>
                "",
            { Backend: "auto" } => T("First available service: transcript leaves this PC", "Erster verfügbarer Dienst: Transkript verlässt diesen PC"),
            _ => T("Transcript leaves this PC", "Transkript verlässt diesen PC"),
        });
        return row;
    }

    /// <summary>
    /// Whether the chosen program is here and signed in, with the one next step
    /// if it is not. Only the chosen one is looked for: each look starts a
    /// program or knocks on a server.
    /// </summary>
    private FrameworkElement ServiceState()
    {
        var words = Ui.Status();
        var install = new ContentControl { Margin = new Thickness(10, 0, 0, 0), Focusable = false };
        var signIn = Ui.Button(T("Sign in…", "Anmelden…"), () => { });
        var said = new StackPanel { Orientation = Orientation.Horizontal };
        said.Children.Add(words);
        said.Children.Add(install);
        var row = Below(WithAction(said, signIn));
        string? shown = null;

        async Task ShowAsync(string service)
        {
            words.Text = T("Checking…", "Suche läuft…");
            words.SetResourceReference(TextBlock.ForegroundProperty, Ui.Secondary);
            install.Visibility = signIn.Visibility = Visibility.Collapsed;
            var (good, text) = (false, "");
            if (service == "ollama") (good, text) = await OllamaAsync();
            else
            {
                var status = await CliProbe.ProbeAsync(Tool(service));
                (good, text) = (status.State == CliState.Ready, status.Text);
                if (shown == service) signIn.Visibility = status.State == CliState.SignedOut ? Visibility.Visible : Visibility.Collapsed;
            }
            if (shown != service) return;
            words.Text = text;
            words.SetResourceReference(TextBlock.ForegroundProperty, good ? Ui.Good : Ui.Caution);
            if (good || signIn.Visibility == Visibility.Visible) return;
            install.Content = Ui.Link(T("Install", "Installieren"), service switch
            {
                "claude-cli" => "https://claude.com/product/claude-code",
                "codex-cli" => "https://developers.openai.com/codex/cli/",
                _ => "https://ollama.com/download/windows",
            });
            install.Visibility = Visibility.Visible;
        }

        signIn.Click += async (_, _) =>
        {
            if (shown is not { } service) return;
            signIn.IsEnabled = false;
            words.Text = T("Sign in via browser…", "Anmeldung im Browser…");
            try { await CliProbe.SignInAsync(Tool(service)); }
            finally { signIn.IsEnabled = true; }
            await ShowAsync(service);
        };
        refreshers.Add(() =>
        {
            var summary = runtime.Settings.Summary;
            var service = summary is { Enabled: true, Backend: "claude-cli" or "codex-cli" or "ollama" } ? summary.Backend : null;
            row.Visibility = service is null ? Visibility.Collapsed : Visibility.Visible;
            if (service == shown) return;
            shown = service;
            if (service is not null) _ = ShowAsync(service);
        });
        return row;
    }

    private static string Tool(string service) => service == "codex-cli" ? "codex" : "claude";

    private async Task<(bool Good, string Text)> OllamaAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var response = await runtime.Http.GetAsync(runtime.Settings.Summary.OllamaBaseUrl.TrimEnd('/') + "/api/tags", timeout.Token);
            return (response.IsSuccessStatusCode, T("Running", "Aktiv"));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            return (false, T("Not reachable", "Nicht erreichbar"));
        }
    }

    private FrameworkElement SummaryKey()
    {
        var key = new KeyField(this);
        var row = Below(key.View);
        refreshers.Add(() =>
        {
            var summary = runtime.Settings.Summary;
            var slot = !summary.Enabled ? null
                : summary.Backend == "anthropic-api" ? SecretNames.Anthropic
                : summary.Backend != "openai-api" ? null
                : summary.UsesCompatibleOpenAi ? SecretNames.OpenAiCompatible : SecretNames.OpenAi;
            row.Visibility = slot is null ? Visibility.Collapsed : Visibility.Visible;
            if (slot is null) return;
            key.Show(slot, slot == SecretNames.Anthropic ? "https://console.anthropic.com/settings/keys"
                : slot == SecretNames.OpenAi ? "https://platform.openai.com/api-keys" : null);
        });
        return row;
    }

    private FrameworkElement SummaryServer() => Server("summary.openai_base_url",
        settings => settings.Summary is { Enabled: true, Backend: "openai-api", UsesCompatibleOpenAi: true },
        settings => settings.Summary.EffectiveOpenAiBaseUrl,
        (settings, address) => settings.Summary.OpenAiBaseUrl = address.Length > 0 ? address : new SummarySettings().OpenAiBaseUrl);

    private FrameworkElement TranscriptionServer() => Server("transcription.own_server.base_url",
        settings => Provider(settings) == TranscriptionSettings.OwnServer,
        settings => settings.Transcription.Server.BaseUrl,
        (settings, address) => settings.Transcription.Server.BaseUrl = address);

    /// <summary>The address of a server of the user's own, under the service that uses it.</summary>
    private FrameworkElement Server(string path, Func<AppSettings, bool> used, Func<AppSettings, string> read, Action<AppSettings, string> write)
    {
        var (view, box) = Ui.Field("https://server.example/v1", 340);
        System.Windows.Automation.AutomationProperties.SetName(box, SettingsSchema.Find(path)!.Label!);
        var row = Below(view);
        refreshers.Add(() =>
        {
            row.Visibility = used(runtime.Settings) ? Visibility.Visible : Visibility.Collapsed;
            if (!box.IsKeyboardFocusWithin) box.Text = read(runtime.Settings);
        });
        OnLeave(box, () =>
        {
            var address = box.Text.Trim();
            if (address == read(runtime.Settings)) return;
            if (address.Length > 0 && !KeyRouting.AcceptableServer(address))
            {
                Ui.ShowError(Owner, T("HTTPS required", "HTTPS erforderlich"),
                    T("Remote servers require HTTPS to protect meeting data",
                      "Externe Server erfordern HTTPS zum Schutz der Meeting-Daten"));
                return;
            }
            Change(settings => write(settings, address));
        });
        return row;
    }

    /// <summary>
    /// The model of the service that writes the notes, picked from what the
    /// provider offers now: a typed name only showed its typo after the next meeting.
    /// </summary>
    private Grid Model()
    {
        var label = SettingsSchema.Find(SummaryOptions.ClaudeModel)!.Label!;
        var combo = Combo(label);
        combo.DisplayMemberPath = nameof(SettingMenuItem.Label);
        var row = Ui.Row(Ui.Symbol("\uE950"), Ui.Title(label), null, combo);
        var path = SummaryOptions.ClaudeModel;
        refreshers.Add(() =>
        {
            row.Visibility = runtime.Settings.Summary.IsOn ? Visibility.Visible : Visibility.Collapsed;
            // A list that arrives while somebody looks through it would move the line under the pointer.
            if (row.Visibility != Visibility.Visible || combo.IsDropDownOpen) return;
            path = SummaryOptions.ModelPath(runtime.SummaryService());
            var (items, selected) = runtime.ModelMenu(path);
            combo.ItemsSource = items;
            combo.SelectedIndex = selected;
        });
        combo.SelectionChanged += (_, _) => Store(path, combo);
        return row;
    }

    /// <summary>One folder on screen; config.json takes more, and single files.</summary>
    private Grid Background()
    {
        var entry = SettingsSchema.Find("summary.context_folders")!;
        var toggle = Ui.Switch(entry.Label!);
        var detail = Ui.Detail("");
        void Choose()
        {
            if (PickFolder(entry.Label!, runtime.Settings.Summary.ContextFolders.FirstOrDefault()) is { } folder)
                Change(settings => settings.Summary.ContextFolders = [folder, .. settings.Summary.ContextFolders.Skip(1).Where(other => other != folder)]);
            else Refresh();
        }
        var row = Ui.Row(toggle, Ui.Title(entry.Label!), detail, Ui.Button(T("Choose…", "Auswählen…"), Choose));
        refreshers.Add(() =>
        {
            row.Visibility = runtime.Settings.Summary.IsOn ? Visibility.Visible : Visibility.Collapsed;
            var folders = runtime.Settings.Summary.ContextFolders;
            toggle.IsChecked = folders.Count > 0;
            detail.Text = folders.Count == 0 ? entry.Help! : string.Join(Environment.NewLine, folders);
        });
        toggle.Click += (_, _) =>
        {
            if (toggle.IsChecked == true) Choose();
            else Change(settings => settings.Summary.ContextFolders = []);
        };
        return row;
    }

    // MARK: names

    private Grid OwnName()
    {
        var label = SettingsSchema.Find("user_name")!.Label!;
        var (view, box) = Ui.Field(SpeakerNamingService.OwnName(new AppSettings()) ?? SpeakerLabels.Display(SpeakerLabels.Me), 280);
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        refreshers.Add(() => { if (!box.IsKeyboardFocusWithin) box.Text = runtime.Settings.UserName ?? ""; });
        OnLeave(box, () =>
        {
            var name = box.Text.Trim();
            if (name != (runtime.Settings.UserName ?? "")) Change(settings => settings.UserName = name.Length == 0 ? null : name);
        });
        return Ui.Row(Ui.Symbol("\uE77B"), Ui.Title(label), null, view);
    }

    private Grid NamesFromOutlook() => Switch("meeting_prompts.outlook_calendar",
        settings => settings.MeetingPrompts.OutlookCalendar || settings.MeetingPrompts.OutlookAttendees,
        (settings, on) => settings.MeetingPrompts.OutlookCalendar = settings.MeetingPrompts.OutlookAttendees = on);

    private static void OnLeave(System.Windows.Controls.TextBox box, Action leave)
    {
        box.LostKeyboardFocus += (_, _) => leave();
        box.KeyDown += (_, args) => { if (args.Key == Key.Enter) leave(); };
    }

    /// <summary>
    /// The key of the service just picked: a field while there is none, and one
    /// line once there is. A key is tried at its service before it is kept, so a
    /// typo is caught while its owner still looks at the field.
    /// </summary>
    private sealed class KeyField
    {
        private readonly SettingsForm form;
        private readonly System.Windows.Controls.PasswordBox box;
        private readonly FrameworkElement field;
        private readonly TextBlock status = Ui.Status();
        private readonly System.Windows.Controls.Button replace;
        private readonly ContentControl link = new() { Focusable = false };
        private string? slot;
        private bool replacing;

        public FrameworkElement View { get; }

        public KeyField(SettingsForm form)
        {
            this.form = form;
            (field, box) = Ui.Secret(T("Paste API key", "API-Schlüssel einfügen"), 260);
            replace = Ui.Button(T("Replace…", "Ändern…"), () => { replacing = true; form.Refresh(); box.Focus(); });
            foreach (var part in new FrameworkElement[] { status, link }) part.Margin = new Thickness(10, 0, 0, 0);
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(field);
            line.Children.Add(status);
            line.Children.Add(link);
            View = WithAction(line, replace);
            box.KeyDown += (_, args) => { if (args.Key == Key.Enter) _ = SaveAsync(); };
            box.LostKeyboardFocus += (_, _) => _ = SaveAsync();
        }

        public void Show(string wanted, string? url)
        {
            var saved = !string.IsNullOrWhiteSpace(form.runtime.GetSecret(wanted));
            if (slot != wanted)
            {
                (slot, replacing) = (wanted, false);
                box.Clear();
                status.Text = "";
                link.Content = url is null ? null : Ui.Link(T("Get API key", "Schlüssel erstellen"), url);
            }
            var asks = !saved || replacing;
            field.Visibility = asks ? Visibility.Visible : Visibility.Collapsed;
            replace.Visibility = asks ? Visibility.Collapsed : Visibility.Visible;
            link.Visibility = asks && url is not null ? Visibility.Visible : Visibility.Collapsed;
            if (asks) return;
            status.Text = T("Saved in Windows Credential Manager", "In Windows-Anmeldeinformationen gespeichert");
            status.SetResourceReference(TextBlock.ForegroundProperty, Ui.Good);
        }

        private async Task SaveAsync()
        {
            var key = box.Password.Trim();
            if (key.Length == 0 || slot is not { } target) return;
            box.Clear();
            Say(T("Checking…", "Prüfung läuft…"), Ui.Secondary);
            // An own server has no one place to check a key against.
            if (target is not (SecretNames.OpenAiCompatible or TranscriptionSettings.OwnServer))
            {
                var (verdict, message) = await KeyCheck.CheckAsync(form.runtime.Http, target, key, CancellationToken.None);
                if (verdict == KeyVerdict.Refused)
                {
                    Say(message, Ui.Critical);
                    return;
                }
            }
            try
            {
                form.runtime.SetSecret(target, key);
                replacing = false;
                form.Refresh();
            }
            catch (System.ComponentModel.Win32Exception exception)
            {
                Say(T("Save failed: ", "Speichern fehlgeschlagen: ") + exception.Message, Ui.Critical);
            }
        }

        private void Say(string words, string color)
        {
            status.Text = words;
            status.SetResourceReference(TextBlock.ForegroundProperty, color);
        }
    }

    /// <summary>What still stands between this computer and a transcribed, summarized meeting.</summary>
    public IReadOnlyList<string> Outstanding()
    {
        var settings = runtime.Settings;
        var left = new List<string>();
        if (MicrophoneBlocked) left.Add(T("microphone access", "Mikrofonzugriff"));
        if (settings.Transcription.Enabled && !runtime.TranscriptionPlan().Usable)
            left.Add(Provider(settings) is null ? T("speech model", "Sprachmodell")
                : Provider(settings) == TranscriptionSettings.OwnServer ? T("server URL", "Server-Adresse") : T("transcription API key", "Transkriptions-Schlüssel"));
        if (settings.Summary.IsOn && runtime.LanguageModels.For(EgressPurpose.Summary).Count == 0)
            left.Add(T("summary service", "Zusammenfassungsdienst"));
        return left;
    }
}
