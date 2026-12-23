using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using PasswordBox = System.Windows.Controls.PasswordBox;
using ProgressBar = System.Windows.Controls.ProgressBar;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Kritzel.App;

/// <summary>Which of the form's pages a window shows.</summary>
internal enum FormScope
{
    /// <summary>The first-run setup: only what a new installation has to decide, in one page.</summary>
    FirstRun,
    /// <summary>The first tab of Settings: recording, transcription and display, with the rest folded away.</summary>
    General,
    /// <summary>The second tab of Settings: everything about the summary.</summary>
    Notes,
}

/// <summary>
/// The hand-built settings pages: the first-run setup and the General and Notes
/// tabs of Settings. One form, so the setup and Settings never drift into
/// disagreeing about what kritzel offers. Every control takes effect the moment it
/// is changed — there is no Save button, because a switch that does nothing until
/// another button is found is a switch that lies about the state it shows.
/// </summary>
/// <remarks>
/// Each setting is drawn once in a window: what this form draws is marked
/// <see cref="SettingEntry.AskedInSetup"/> in the schema, and the rest comes from
/// <see cref="AdvancedSettings"/>, embedded where it belongs.
/// </remarks>
internal sealed class SetupForm
{
    private readonly KritzelRuntime runtime;
    private readonly FormScope scope;
    private readonly AdvancedSettings? listed;
    private bool refreshing;
    /// <summary>
    /// Makes this form's radio groups its own. The form is filled in before it
    /// has a window, and WPF groups radio buttons without a window by name alone:
    /// with Setup and Settings both open, choosing a card in one emptied the other.
    /// </summary>
    private readonly string group = "-" + Guid.NewGuid().ToString("N");

    private readonly TextBlock configProblem = Ui.Status("", Ui.Caution);

    private readonly TextBlock micIcon = StateIcon();
    private readonly TextBlock micStatus = Ui.Status();
    private readonly System.Windows.Controls.Button micSettings;

    private readonly CheckBox autoRecord = Ui.Switch(T("Automatic meeting recording", "Automatische Meeting-Aufnahme"));
    private readonly ComboBox callStart = new() { MinWidth = 260 };
    private readonly TextBlock callStartDetail = Ui.Detail("");
    private Grid? callStartRow;
    private readonly CheckBox askAfter = Ui.Switch(T("Prompt after the meeting", "Rückfrage nach dem Meeting"));
    private readonly CheckBox launch = Ui.Switch(T("Start at sign-in", "Start beim Anmelden"));

    private readonly CheckBox local = Ui.Switch(T("Transcription on this computer", "Transkription auf diesem Rechner"));
    private readonly TextBlock localDetail = Ui.Detail("");
    private readonly TextBlock localIcon = StateIcon();
    private readonly TextBlock localStatus = Ui.Status();
    private readonly System.Windows.Controls.Button downloadLocal;
    private readonly StackPanel progress = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(16 + Ui.Indent, 0, 16, 12) };
    private readonly ProgressBar downloadBar = new() { Width = 120, Height = 4, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock downloadStatus = Ui.Status();
    private readonly Dictionary<string, string> downloadErrors = [];

    private readonly ComboBox language = new() { MinWidth = 220 };
    private readonly CheckBox live = Ui.Switch(T("Live transcript", "Live-Transkript"));
    private readonly TextBlock liveModelStatus = Ui.Status();
    private readonly System.Windows.Controls.Button downloadLive;

    private readonly CheckBox cloud = Ui.Switch(T("Cloud transcription", "Cloud-Transkription"));
    private readonly StackPanel providerOptions = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly Dictionary<string, RadioButton> providerCards = [];
    private readonly Dictionary<string, TextBlock> providerStatus = [];
    private readonly StackPanel keyLine = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
    private readonly PasswordBox cloudKey;
    private readonly TextBlock cloudKeyStatus = Ui.Status();
    private readonly StackPanel keySaved = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock keySavedText = Ui.Status();
    private string? pendingProvider;
    private bool replacingKey;

    private readonly CheckBox summaries = Ui.Switch(T("Summary", "Zusammenfassung"));
    private readonly Dictionary<string, RadioButton> summaryCards = [];
    private readonly Dictionary<string, TextBlock> summaryStatus = [];
    private readonly Dictionary<string, (TextBlock Install, Button SignIn)> cliActions = [];
    private readonly ComboBox keyProvider = new() { MinWidth = 150, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly PasswordBox summaryKey;
    private readonly FrameworkElement summaryKeyView;
    private readonly TextBlock summaryKeyStatus = Ui.Status();
    private TextBlock? summaryKeyLink;
    private readonly TextBlock summaryAuto = Ui.Status();

    private readonly CheckBox alwaysVisible = Ui.Switch(T("Bar at the screen edge", "Leiste am Bildschirmrand"));
    private readonly CheckBox sounds = Ui.Switch(T("Sounds", "Signaltöne"));
    private readonly CheckBox soundStart = Ui.Switch(T("Recording start", "Start der Aufnahme"));
    private readonly CheckBox soundStop = Ui.Switch(T("Recording stop", "Stopp der Aufnahme"));
    private readonly CheckBox soundDone = Ui.Switch(T("Transcript ready", "Transkript fertig"));
    private readonly StackPanel soundChoices = new();
    private readonly CheckBox tray = Ui.Switch(T("Icon next to the clock", "Symbol neben der Uhr"));
    private readonly TextBlock noIconsNote = Ui.Status();

    public StackPanel View { get; } = new() { Margin = new Thickness(Ui.Gutter, 20, Ui.Gutter, 8) };

    /// <summary>Anything a host shows about the form may have changed — what is left to do.</summary>
    public event EventHandler? StateChanged;

    public SetupForm(KritzelRuntime runtime, FormScope scope)
    {
        this.runtime = runtime;
        this.scope = scope;
        micSettings = Ui.Button(T("Open Windows settings", "Windows-Einstellungen öffnen"), MicrophoneAccess.OpenSettings);
        downloadLocal = Ui.Button(T("Download language model", "Sprachmodell herunterladen"),
            () => _ = DownloadAsync(runtime.Settings.Transcription.LocalEngine), accent: scope == FormScope.FirstRun);
        downloadLive = Ui.Button(T("Download live model…", "Live-Modell herunterladen…"), () => _ = DownloadAsync(LiveModel));
        (var cloudKeyView, cloudKey) = Ui.Secret(T("paste key", "Schlüssel einfügen"), 260);
        (summaryKeyView, summaryKey) = Ui.Secret(T("API key", "API-Schlüssel"));

        // Problems with config.json are said in the Settings window's footer, once
        // for all its tabs; the first-run window has no such footer.
        configProblem.Margin = new Thickness(0, 0, 0, 16);
        configProblem.Visibility = Visibility.Collapsed;
        View.Children.Add(configProblem);

        switch (scope)
        {
            case FormScope.FirstRun:
                // In the order a new installation needs them: what kritzel may hear,
                // what turns the audio into text, what turns the text into notes,
                // and only then how it behaves day to day.
                View.Children.Add(AccessSection());
                View.Children.Add(Ui.Section(T("Transcription", "Transkription"), Ui.Box(LocalBlock(), LanguageRow())));
                View.Children.Add(SummarySection(standalone: true));
                View.Children.Add(Ui.Section(T("Recording", "Aufnahme"), Ui.Box(AutoRecordRow(), LaunchRow())));
                View.Children.Add(Ui.Section(T("Display", "Anzeige"), Ui.Box(BarRow(), SoundsRow())));
                break;
            case FormScope.General:
                View.Children.Add(AccessSection());
                View.Children.Add(Ui.Section(T("Recording", "Aufnahme"), Ui.Box(AutoRecordRow(), CallStartRow(), AskAfterRow(), LaunchRow())));
                View.Children.Add(Ui.Section(T("Transcription", "Transkription"), Ui.Box(LocalBlock(), LanguageRow(), LiveRow())));
                noIconsNote.Margin = new Thickness(0, Ui.HeaderGap, 0, 0);
                View.Children.Add(Ui.Section(T("Display", "Anzeige"), Ui.Group(0, Ui.Box(BarRow(), SoundsRow(), TrayRow()), noIconsNote)));
                listed = new AdvancedSettings(runtime, SettingsSchema.AdvancedSections, new Dictionary<string, SectionAddition>
                {
                    ["transcription"] = new(Tail: [CloudRow(cloudKeyView)]),
                    ["program"] = new(Tail: [ConfigFileRow()]),
                });
                // The title says what is inside, so a line under it would only
                // repeat it.
                View.Children.Add(Ui.Disclosure(T("Advanced settings", "Einstellungen für Fortgeschrittene"), null, listed.View));
                break;
            case FormScope.Notes:
                listed = new AdvancedSettings(runtime, SettingsSchema.NotesSections, new Dictionary<string, SectionAddition>
                {
                    ["summary"] = new(Head: SummarySection(standalone: false)),
                });
                View.Children.Add(listed.View);
                break;
        }

        Wire();
        runtime.SettingsChanged += OnSettingsChanged;
        runtime.DownloadProgressChanged += OnDownloadProgress;
        Refresh();
        // The summary services are looked for only where they are shown: each
        // probe starts a program or knocks on a server.
        if (scope != FormScope.General) _ = DetectToolsAsync();
    }

    public void Detach()
    {
        runtime.SettingsChanged -= OnSettingsChanged;
        runtime.DownloadProgressChanged -= OnDownloadProgress;
        listed?.Detach();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => View.Dispatcher.InvokeAsync(Refresh);

    private Window? Owner => Ui.OwnerOf(View);

    private const string LiveModel = "nemotron-live";

    // MARK: building

    private FrameworkElement AccessSection()
    {
        // Access is what Windows decides and kritzel only reads, so its rows carry a
        // state with an icon and words where a switch would otherwise sit: rows that
        // looked like options and did nothing when clicked left people wondering
        // what they were for.
        var accessIntro = Ui.Detail(T("kritzel hears your microphone and the call app so both sides reach the transcript",
            "kritzel hört dein Mikrofon und die Call-App, damit beide Seiten ins Transkript kommen"));
        accessIntro.Margin = new Thickness(0, 0, 0, Ui.HeaderGap);
        return Ui.Section(T("Access", "Zugriff"), Ui.Group(0, accessIntro, Ui.Box(
            Ui.Row(Ui.Symbol("\uE720"),
                Ui.Title(T("Microphone", "Mikrofon")),
                Ui.Detail(T("Your own voice reaches the transcript once allowed under Windows › Privacy › Microphone",
                    "Deine eigene Stimme kommt ins Transkript, freigegeben unter Windows › Datenschutz › Mikrofon")),
                StateLine(micIcon, micStatus), micSettings),
            Ui.Row(Ui.Symbol("\uE767"),
                Ui.Title(T("Call audio", "Ton der Gegenseite")),
                Ui.Detail(T("The other side reaches the transcript straight from the call app with no permission to give",
                    "Die Gegenseite kommt direkt aus der Call-App ins Transkript und braucht keine Freigabe")),
                StateLine(StateIcon(AllowedGlyph, Ui.Good), Ui.Status(T("always available", "immer verfügbar"), Ui.Good))))));
    }

    /// <summary>A switch row whose words come from the schema, so the form and the file's description say the same.</summary>
    private static Grid SwitchRow(CheckBox toggle, string path) =>
        Ui.Row(toggle, Ui.Title(SettingsSchema.Find(path)!.Label), Ui.Detail(SettingsSchema.Find(path)!.Help));

    private Grid AutoRecordRow() => SwitchRow(autoRecord, "auto_record.enabled");

    private Grid AskAfterRow() => SwitchRow(askAfter, "meeting_prompts.ask_after_meeting");

    private Grid LaunchRow() => SwitchRow(launch, "start_at_login");

    private Grid BarRow() => SwitchRow(alwaysVisible, "dock.always_visible");

    /// <summary>
    /// The sounds switch with one switch per tone right under it, shown only
    /// while sounds are on: the tones are a refinement of that one choice, and
    /// three switches that do nothing while it is off would only be noise.
    /// </summary>
    private StackPanel SoundsRow()
    {
        soundChoices.Children.Clear();
        foreach (var (toggle, path) in new[] { (soundStart, "dock.sound_start"), (soundStop, "dock.sound_stop"), (soundDone, "dock.sound_done") })
        {
            var row = SwitchRow(toggle, path);
            // Indented to where the words of the row above start, so the tones read
            // as part of it, and tighter, so the three read as one group.
            row.Margin = new Thickness(16 + Ui.Indent, 0, 16, 10);
            soundChoices.Children.Add(row);
        }
        var block = new StackPanel();
        block.Children.Add(SwitchRow(sounds, "dock.sounds"));
        block.Children.Add(soundChoices);
        return block;
    }

    private Grid TrayRow() => SwitchRow(tray, "tray_icon");

    /// <summary>
    /// The two prompt switches as the one choice they are to the person in the
    /// call, with a line under it that says what the chosen one does.
    /// </summary>
    private Grid CallStartRow()
    {
        foreach (var choice in CallStart.All)
            callStart.Items.Add(new ComboBoxItem { Content = CallStartName(choice), Tag = choice });
        // Named after the moment it is about, a call kritzel has just noticed, so
        // the row reads as the answer to "what happens then" rather than as an
        // abstract behaviour.
        var title = T("Start when a call is detected", "Start bei erkanntem Call");
        System.Windows.Automation.AutomationProperties.SetName(callStart, title);
        callStartRow = Ui.Row(Ui.Symbol("\uE717"), Ui.Title(title), callStartDetail, callStart);
        return callStartRow;
    }

    // Each choice is named by what the person sees happen, and the line under it
    // says what that buys them, because the earlier names described the mechanism
    // and left people guessing why they would pick one.
    private static string CallStartName(CallStartChoice choice) => choice switch
    {
        CallStartChoice.AskThenRecord => T("Ask briefly, then start on its own (default)", "Kurz fragen, dann automatisch starten (Standard)"),
        CallStartChoice.AskAndWait => T("Start only after Yes", "Nur nach Ja starten"),
        _ => T("Start without asking", "Ohne Frage starten"),
    };

    private static string CallStartMeaning(CallStartChoice choice) => choice switch
    {
        CallStartChoice.AskThenRecord => T("kritzel asks at the screen edge whether you want notes and starts on its own if you let it be, so no call goes unrecorded",
            "kritzel fragt am Bildschirmrand, ob du Notizen willst, und startet ohne Antwort von selbst, damit kein Call verloren geht"),
        CallStartChoice.AskAndWait => T("kritzel asks at the screen edge whether you want notes and records only after your Yes, so you stay in full control",
            "kritzel fragt am Bildschirmrand, ob du Notizen willst, und nimmt erst nach deinem Ja auf, so beh\u00E4ltst du die volle Kontrolle"),
        _ => T("kritzel records every call it spots straight away with no question at the screen edge",
            "kritzel nimmt jeden erkannten Call sofort auf, ganz ohne Frage am Bildschirmrand"),
    };

    /// <summary>
    /// Transcription on this computer, with the model it uses and whether that is
    /// here yet. The model is Parakeet unless the file names another: one model
    /// to download is a decision nobody has to make, and the others still work.
    /// </summary>
    private StackPanel LocalBlock()
    {
        downloadLocal.HorizontalAlignment = HorizontalAlignment.Left;
        var words = new StackPanel();
        words.Children.Add(localDetail);
        var state = StateLine(localIcon, localStatus);
        state.Margin = new Thickness(0, 6, 0, 0);
        state.HorizontalAlignment = HorizontalAlignment.Left;
        words.Children.Add(state);
        var row = Ui.Row(local, Ui.Title(T("Transcription on this computer", "Transkription auf diesem Rechner")), null, downloadLocal);
        // The title and the words under it, the state among them, go where a
        // row's detail would.
        ((StackPanel)row.Children.OfType<StackPanel>().First()).Children.Add(words);
        local.VerticalAlignment = VerticalAlignment.Top;
        downloadStatus.Margin = new Thickness(10, 0, 0, 0);
        progress.Children.Add(downloadBar);
        progress.Children.Add(downloadStatus);
        var block = new StackPanel();
        block.Children.Add(row);
        block.Children.Add(progress);
        return block;
    }

    private Grid LanguageRow()
    {
        language.Items.Add(new ComboBoxItem { Content = T("Automatic detection", "Automatische Erkennung"), Tag = "" });
        var menu = MeetingLanguages.Menu;
        for (var index = 0; index < menu.Count; index++)
        {
            if (index == MeetingLanguages.Pinned.Count) language.Items.Add(new Separator());
            language.Items.Add(new ComboBoxItem { Content = MeetingLanguages.Names[menu[index]], Tag = menu[index] });
        }
        var entry = SettingsSchema.Find("transcription.language")!;
        System.Windows.Automation.AutomationProperties.SetName(language, entry.Label);
        return Ui.Row(Ui.Symbol("\uE774"), Ui.Title(entry.Label), Ui.Detail(entry.Help), language);
    }

    private Grid LiveRow()
    {
        var entry = SettingsSchema.Find("live_transcription.enabled")!;
        liveModelStatus.TextWrapping = TextWrapping.NoWrap;
        return Ui.Row(live, Ui.Title(entry.Label), Ui.Detail(entry.Help), liveModelStatus, downloadLive);
    }

    /// <summary>
    /// The cloud services, as a row of the Advanced list: sending the audio away
    /// is for the few who need several speakers told apart, and the providers and
    /// the key field show once the switch is on.
    /// </summary>
    private Grid CloudRow(FrameworkElement cloudKeyView)
    {
        var providers = new (string Id, string Title, string Detail, string Url)[]
        {
            ("assemblyai", "AssemblyAI", T("$0.23 per hour for meetings of any length", "0,23 $ pro Stunde für Meetings jeder Länge"), "https://www.assemblyai.com/dashboard/signup"),
            ("openai", "OpenAI", T("$0.36 per hour with the same key as the summaries", "0,36 $ pro Stunde mit demselben Schlüssel wie die Zusammenfassungen"), "https://platform.openai.com/api-keys"),
            ("elevenlabs", "ElevenLabs", T("Scribe v2 for $0.44 per hour with two channels", "Scribe v2 für 0,44 $ pro Stunde bei zwei Kanälen"), "https://elevenlabs.io/app/developers/api-keys"),
        };
        foreach (var (id, title, detail, url) in providers)
        {
            var status = Ui.Status();
            providerStatus[id] = status;
            providerCards[id] = Ui.Card(id, title, detail, status, Ui.Link(T("Get a key", "Schlüssel holen"), url));
            providerCards[id].GroupName = "provider" + group;
        }
        keyLine.Children.Add(cloudKeyView);
        cloudKeyStatus.Margin = new Thickness(10, 0, 0, 0);
        keyLine.Children.Add(cloudKeyStatus);
        keySaved.Children.Add(keySavedText);
        var replace = Ui.Button(T("Replace key…", "Schlüssel ersetzen…"), () => { replacingKey = true; Refresh(); cloudKey.Focus(); });
        replace.Margin = new Thickness(10, 0, 0, 0);
        keySaved.Children.Add(replace);
        providerOptions.Children.Add(Ui.Cards([.. providerCards.Values]));
        providerOptions.Children.Add(keyLine);
        providerOptions.Children.Add(keySaved);
        cloud.HorizontalAlignment = HorizontalAlignment.Left;
        return AdvancedSettings.Shaped(SettingsSchema.Find("transcription.cloud")!.Label, cloud,
            SettingsSchema.Find("transcription.cloud")!.Help, providerOptions);
    }

    /// <summary>Where every setting lives, as the last row of the Advanced list rather than a footer under every tab.</summary>
    private Grid ConfigFileRow()
    {
        var reveal = Ui.Button(T("Show file", "Datei anzeigen"), () => SettingsWindow.RevealConfig(runtime));
        reveal.HorizontalAlignment = HorizontalAlignment.Left;
        reveal.ToolTip = runtime.ConfigPath;
        return AdvancedSettings.Shaped(T("Settings file", "Einstellungsdatei"), reveal,
            T("All settings are kept in one file on this computer", "Alle Einstellungen liegen in einer Datei auf diesem Rechner"));
    }

    /// <summary>
    /// The summary switch over the services that can write the notes. On the
    /// notes page it heads the list of the chosen service's settings; on its own,
    /// in the first run, it is a whole section.
    /// </summary>
    private FrameworkElement SummarySection(bool standalone)
    {
        var choices = SummaryChoices();
        if (standalone) return Ui.Section(T("Summary", "Zusammenfassung"), choices, summaries);
        var head = Ui.Section(T("Summary", "Zusammenfassung"), choices, summaries);
        head.Margin = new Thickness(0, 0, 0, Ui.CardGap);
        return head;
    }

    private StackPanel SummaryChoices()
    {
        var intro = Ui.Detail(SettingsSchema.Find("summary.enabled")!.Help);
        foreach (var id in new[] { "claude-cli", "codex-cli", "api-key", "ollama" }) summaryStatus[id] = Ui.Status();
        summaryCards["claude-cli"] = Ui.Card("claude-cli", "Claude Code",
            T("Uses your existing subscription without a key", "Nutzt dein bestehendes Abo ohne Schlüssel"),
            summaryStatus["claude-cli"], CliActions("claude-cli", "claude", "https://claude.com/product/claude-code"));
        summaryCards["codex-cli"] = Ui.Card("codex-cli", "Codex",
            T("Uses your OpenAI subscription without a key", "Nutzt dein OpenAI-Abo ohne Schlüssel"),
            summaryStatus["codex-cli"], CliActions("codex-cli", "codex", "https://developers.openai.com/codex/cli/"));

        keyProvider.Items.Add(new ComboBoxItem { Content = "OpenAI", Tag = "openai-api" });
        keyProvider.Items.Add(new ComboBoxItem { Content = "Anthropic", Tag = "anthropic-api" });
        keyProvider.Items.Add(new ComboBoxItem { Content = "OpenAI-compatible", Tag = "openai-compatible" });
        summaryKeyLink = Ui.Link(T("Get a key", "Schlüssel holen"), "https://console.anthropic.com/settings/keys");
        summaryCards["api-key"] = Ui.Card("api-key", T("Own key", "Eigener Schlüssel"),
            T("Billed per meeting through your own API key", "Abrechnung pro Meeting über deinen eigenen API-Schlüssel"),
            keyProvider, summaryKeyView, summaryKeyStatus, summaryKeyLink);

        summaryCards["ollama"] = Ui.Card("ollama", "Ollama",
            T("Runs on this computer and a remote address receives the transcript", "Läuft auf diesem Rechner und eine entfernte Adresse erhält das Transkript"),
            summaryStatus["ollama"], Ui.Link(T("Install Ollama", "Ollama installieren"), "https://ollama.com/download/windows"));

        foreach (var card in summaryCards.Values) card.GroupName = "summary" + group;
        var disclosure = Ui.Detail(T("Claude, Codex and API models read the meeting content and Ollama with a localhost address keeps it on this computer",
            "Claude, Codex und API-Modelle lesen die Meeting-Inhalte und Ollama mit localhost-Adresse behält sie auf diesem Rechner"));
        // The cloud services come first because most notes are written by one of
        // them, Claude by default, and Ollama follows as the way to keep a meeting
        // on this computer. Transcription keeps local first: there the service on
        // this computer is the usual choice. The order changes only what is seen
        // first, which service is chosen is still decided by the settings. Model,
        // server and thinking depth are rows of the list below the cards, shown
        // for the chosen service only, so each is drawn once.
        return Ui.Group(Ui.CardGap,
            intro,
            summaryAuto,
            Ui.Cards(summaryCards["claude-cli"], summaryCards["codex-cli"], summaryCards["api-key"]),
            summaryCards["ollama"],
            disclosure);
    }

    private const string AllowedGlyph = "\uE73E";
    private const string MissingGlyph = "\uE7BA";
    private const string UnknownGlyph = "\uE946";

    /// <summary>A small state symbol, a tick or a warning, in the colour of the words beside it.</summary>
    private static TextBlock StateIcon(string glyph = "", string color = Ui.Secondary) => new TextBlock
    {
        Text = glyph,
        FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 1, 6, 0),
    }.Brush(TextBlock.ForegroundProperty, color);

    /// <summary>
    /// A state said with a symbol and words, so it reads as something kritzel found
    /// out rather than something to click.
    /// </summary>
    private static StackPanel StateLine(TextBlock icon, TextBlock words)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        words.TextWrapping = TextWrapping.NoWrap;
        line.Children.Add(icon);
        line.Children.Add(words);
        return line;
    }

    // MARK: actions

    private void Wire()
    {
        autoRecord.Click += (_, _) => Change(settings => settings.AutoRecord.Switch(autoRecord.IsChecked == true));
        callStart.SelectionChanged += (_, _) =>
        {
            if (refreshing || callStart.SelectedItem is not ComboBoxItem { Tag: CallStartChoice choice }) return;
            Change(settings => choice.ApplyTo(settings.MeetingPrompts));
        };
        askAfter.Click += (_, _) => Change(settings => settings.MeetingPrompts.AskAfterMeeting = askAfter.IsChecked == true);
        launch.Click += (_, _) => Change(settings => settings.StartAtLogin = launch.IsChecked == true);
        alwaysVisible.Click += (_, _) => Change(settings => settings.Dock.AlwaysVisible = alwaysVisible.IsChecked == true);
        sounds.Click += (_, _) => Change(settings => settings.Dock.Sounds = sounds.IsChecked == true);
        soundStart.Click += (_, _) => Change(settings => settings.Dock.SoundStart = soundStart.IsChecked == true);
        soundStop.Click += (_, _) => Change(settings => settings.Dock.SoundStop = soundStop.IsChecked == true);
        soundDone.Click += (_, _) => Change(settings => settings.Dock.SoundDone = soundDone.IsChecked == true);
        tray.Click += (_, _) => Change(settings => settings.TrayIcon = tray.IsChecked == true);
        cloud.Click += (_, _) => ChangeTranscription(choice => choice with { Cloud = cloud.IsChecked == true });
        local.Click += (_, _) =>
        {
            ChangeTranscription(choice => choice with { Local = local.IsChecked == true });
            var model = runtime.Settings.Transcription.LocalEngine;
            if (local.IsChecked == true && !runtime.IsLocalModelReady(model)) _ = DownloadAsync(model);
        };
        foreach (var (id, card) in providerCards) card.Click += (_, _) => ProviderPicked(id);
        cloudKey.KeyDown += (_, args) => { if (args.Key == Key.Enter) _ = SaveCloudKeyAsync(); };
        cloudKey.LostKeyboardFocus += (_, _) => _ = SaveCloudKeyAsync();
        language.SelectionChanged += (_, _) =>
        {
            if (refreshing || language.SelectedItem is not ComboBoxItem { Tag: string code }) return;
            Set("transcription.language", code.Length == 0 ? null : JsonValue.Create(code));
        };
        live.Click += (_, _) => Change(settings => settings.LiveTranscription.Enabled = live.IsChecked == true);

        summaries.Click += (_, _) => Change(settings => settings.Summary.Enabled = summaries.IsChecked == true);
        foreach (var (id, card) in summaryCards)
            card.Click += (_, _) => Change(settings => settings.Summary.Backend = id == "api-key" ? SelectedKeyBackend : id);
        keyProvider.SelectionChanged += (_, _) =>
        {
            if (refreshing) return;
            summaryKey.Clear();
            var selected = SelectedKeyBackend;
            var compatible = keyProvider.SelectedIndex == 2;
            var ownKey = summaryCards["api-key"].IsChecked == true;
            Change(settings =>
            {
                if (selected == "openai-api") settings.Summary.OpenAiCompatible = compatible;
                if (ownKey) settings.Summary.Backend = selected;
            });
        };
        summaryKey.KeyDown += (_, args) => { if (args.Key == Key.Enter) _ = SaveSummaryKeyAsync(); };
        summaryKey.LostKeyboardFocus += (_, _) => _ = SaveSummaryKeyAsync();
    }

    private string SelectedKeyBackend => keyProvider.SelectedIndex == 1 ? "anthropic-api" : "openai-api";

    private void Change(Action<AppSettings> change)
    {
        if (!Ui.TryUpdate(Owner, () => runtime.Update(change))) Refresh();
    }

    private void Set(string path, JsonNode? value)
    {
        if (!Ui.TryUpdate(Owner, () => runtime.SetValue(path, value))) Refresh();
    }

    private void ChangeTranscription(Func<SetupChoice, SetupChoice> change) => Change(settings =>
    {
        var transcription = settings.Transcription;
        change(SetupChoice.Read(transcription.Enabled, transcription.Engine, transcription.Cloud, transcription.LocalEngine))
            .ApplyTo(transcription);
    });

    /// <summary>
    /// A provider with a key is taken up at once. One without a key opens the key
    /// field and leaves the provider in force alone until a key arrives, so a
    /// curious click cannot cost the next meeting its transcript.
    /// </summary>
    private void ProviderPicked(string id)
    {
        var current = runtime.Settings.Transcription.Cloud;
        if (HasKey(id) || !HasKey(current))
        {
            pendingProvider = null;
            ChangeTranscription(choice => choice with { Provider = id });
        }
        else
        {
            pendingProvider = id;
            Refresh();
            cloudKey.Focus();
        }
    }

    private bool HasKey(string name) => !string.IsNullOrWhiteSpace(runtime.GetSecret(name));

    private string ShownProvider => pendingProvider ?? runtime.Settings.Transcription.Cloud;

    private async Task SaveCloudKeyAsync()
    {
        var key = cloudKey.Password.Trim();
        if (key.Length == 0) return;
        var provider = ShownProvider;
        var saved = await CheckAndSaveAsync(provider, key, cloudKeyStatus);
        if (!saved) return;
        cloudKey.Clear();
        replacingKey = false;
        if (pendingProvider == provider)
        {
            pendingProvider = null;
            ChangeTranscription(choice => choice with { Provider = provider });
        }
        Refresh();
    }

    private string SummaryKeySlot => SelectedKeyBackend == "anthropic-api" ? SecretNames.Anthropic
        : keyProvider.SelectedIndex == 2 ? SecretNames.OpenAiCompatible : SecretNames.OpenAi;

    private async Task SaveSummaryKeyAsync()
    {
        var key = summaryKey.Password.Trim();
        if (key.Length == 0) return;
        var slot = SummaryKeySlot;
        bool saved;
        if (slot == SecretNames.OpenAiCompatible)
        {
            // A compatible server has no one place to check a key against.
            runtime.SetSecret(slot, key);
            summaryKeyStatus.Text = T("saved", "gespeichert");
            saved = true;
        }
        else saved = await CheckAndSaveAsync(slot, key, summaryKeyStatus);
        if (saved) summaryKey.Clear();
        Refresh();
    }

    private async Task<bool> CheckAndSaveAsync(string slot, string key, TextBlock status)
    {
        status.Text = T("checking…", "wird geprüft…");
        status.SetResourceReference(TextBlock.ForegroundProperty, Ui.Secondary);
        var (verdict, message) = await KeyCheck.CheckAsync(runtime.Http, slot, key, CancellationToken.None);
        status.Text = message;
        if (verdict == KeyVerdict.Refused)
        {
            status.SetResourceReference(TextBlock.ForegroundProperty, Ui.Critical);
            return false;
        }
        try
        {
            runtime.SetSecret(slot, key);
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            status.Text = T("couldn’t save the key: ", "Schlüssel konnte nicht gespeichert werden: ") + exception.Message;
            status.SetResourceReference(TextBlock.ForegroundProperty, Ui.Critical);
            return false;
        }
        status.SetResourceReference(TextBlock.ForegroundProperty, verdict == KeyVerdict.Works ? Ui.Good : Ui.Secondary);
        return true;
    }

    /// <summary>Said wherever a server address is typed.</summary>
    internal static void RefuseServer(Window? owner) =>
        Ui.ShowError(owner, T("Address needs https", "Adresse braucht https"),
            T("Addresses outside this computer need https because they receive the meeting",
              "Adressen außerhalb dieses Rechners brauchen https, weil sie das Meeting erhalten"));

    private System.Windows.Controls.Button DownloadButton(string model) => model == LiveModel ? downloadLive : downloadLocal;

    private async Task DownloadAsync(string model)
    {
        downloadErrors.Remove(model);
        downloadBar.Visibility = Visibility.Visible;
        downloadBar.Value = 0;
        downloadStatus.Text = T("preparing download…", "Download wird vorbereitet…");
        progress.Visibility = Visibility.Visible;
        DownloadButton(model).IsEnabled = false;
        try
        {
            await runtime.EnsureLocalModelAsync(model);
            downloadStatus.Text = "";
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException)
        {
            downloadErrors[model] = T("download failed: ", "Download fehlgeschlagen: ") + exception.Message;
            downloadStatus.Text = "";
        }
        finally
        {
            downloadBar.Visibility = Visibility.Collapsed;
            Refresh();
        }
    }

    private void OnDownloadProgress(object? sender, DownloadProgress progressed) => View.Dispatcher.InvokeAsync(() =>
    {
        downloadBar.Visibility = Visibility.Visible;
        progress.Visibility = Visibility.Visible;
        downloadBar.Value = progressed.Percentage;
        var name = EngineResolver.DisplayName(progressed.Item.Replace("Model ", "", StringComparison.Ordinal));
        downloadStatus.Text = $"{name}: {Ui.Megabytes(progressed.Received)} / {Ui.Megabytes(progressed.Total)}";
    });

    /// <summary>
    /// What a CLI card offers next: installing it while it is missing, signing in
    /// once it is here without an account — "not installed" was the wrong thing
    /// to say to someone whose claude only needed a sign-in — and nothing once it
    /// answers.
    /// </summary>
    private StackPanel CliActions(string id, string tool, string installUrl)
    {
        var install = Ui.Link(T("Install it", "Installieren"), installUrl);
        var signIn = Ui.Button(T("Sign in…", "Anmelden…"), () => _ = SignInAsync(id, tool));
        signIn.HorizontalAlignment = HorizontalAlignment.Left;
        signIn.Visibility = Visibility.Collapsed;
        cliActions[id] = (install, signIn);
        var panel = new StackPanel();
        panel.Children.Add(install);
        panel.Children.Add(signIn);
        return panel;
    }

    private async Task SignInAsync(string id, string tool)
    {
        var signIn = cliActions[id].SignIn;
        signIn.IsEnabled = false;
        summaryStatus[id].Text = T("sign-in in the browser…", "Anmeldung im Browser…");
        try
        {
            await CliProbe.SignInAsync(tool);
            await ShowToolAsync(id, tool);
        }
        finally
        {
            signIn.IsEnabled = true;
        }
    }

    private async Task ShowToolAsync(string id, string tool)
    {
        var status = await CliProbe.ProbeAsync(tool);
        summaryStatus[id].Text = status.Text;
        var (install, signIn) = cliActions[id];
        install.Visibility = status.State == CliState.Missing ? Visibility.Visible : Visibility.Collapsed;
        signIn.Visibility = status.State == CliState.SignedOut ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task DetectToolsAsync()
    {
        var claude = ShowToolAsync("claude-cli", "claude");
        var codex = ShowToolAsync("codex-cli", "codex");
        await claude;
        await codex;
        summaryStatus["ollama"].Text = await OllamaStatusAsync();
    }

    private async Task<string> OllamaStatusAsync()
    {
        var url = runtime.Settings.Summary.OllamaBaseUrl.TrimEnd('/');
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var response = await runtime.Http.GetAsync(url + "/api/tags", timeout.Token);
            var remote = Uri.TryCreate(url, UriKind.Absolute, out var uri) && !KeyRouting.IsLocal(uri);
            return T("running", "läuft") + (remote ? T(", remote", ", entfernt") : "");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return T("inactive here", "hier inaktiv");
        }
    }

    // MARK: refresh

    /// <summary>Everything redrawn from the settings, the keys and the disk — never from what the controls last said.</summary>
    public void Refresh()
    {
        refreshing = true;
        try
        {
            var settings = runtime.Settings;
            var problems = runtime.ConfigProblems;
            configProblem.Visibility = scope == FormScope.FirstRun && problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            configProblem.Text = string.Join(Environment.NewLine, problems.Select(problem => problem.Explanation));

            RefreshAccess();

            autoRecord.IsChecked = settings.AutoRecord.Active;
            var callChoice = CallStart.Read(settings.MeetingPrompts);
            callStart.SelectedItem = callStart.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (CallStartChoice)item.Tag == callChoice);
            callStartDetail.Text = CallStartMeaning(callChoice);
            if (callStartRow is not null)
            {
                // A question about calls kritzel would not record means nothing.
                callStartRow.IsEnabled = settings.AutoRecord.Active;
                callStartRow.Opacity = settings.AutoRecord.Active ? 1 : 0.45;
            }
            askAfter.IsChecked = settings.MeetingPrompts.AskAfterMeeting;
            launch.IsChecked = settings.StartAtLogin;

            RefreshTranscription(settings);
            RefreshSummary(settings);

            alwaysVisible.IsChecked = settings.Dock.AlwaysVisible;
            sounds.IsChecked = settings.Dock.Sounds;
            soundStart.IsChecked = settings.Dock.SoundStart;
            soundStop.IsChecked = settings.Dock.SoundStop;
            soundDone.IsChecked = settings.Dock.SoundDone;
            soundChoices.Visibility = settings.Dock.Sounds ? Visibility.Visible : Visibility.Collapsed;
            tray.IsChecked = settings.TrayIcon;
            noIconsNote.Text = settings.TrayIcon || settings.TaskbarIcon ? ""
                : T("Opening kritzel again from Start brings the window back",
                    "kritzel erneut über Start öffnen holt das Fenster zurück");
            noIconsNote.Visibility = noIconsNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            refreshing = false;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshAccess()
    {
        var mic = MicrophoneAccess.Read();
        micStatus.Text = mic switch
        {
            MicrophoneAccess.State.Allowed => T("allowed", "erlaubt"),
            MicrophoneAccess.State.DeniedForDesktopApps => T("missing for desktop apps", "fehlt für Desktop-Apps"),
            MicrophoneAccess.State.DeniedForEveryone => T("missing", "fehlt"),
            _ => T("unknown", "unbekannt"),
        };
        var (micGlyph, micColor) = mic switch
        {
            MicrophoneAccess.State.Allowed => (AllowedGlyph, Ui.Good),
            MicrophoneAccess.State.Unknown => (UnknownGlyph, Ui.Secondary),
            _ => (MissingGlyph, Ui.Critical),
        };
        micIcon.Text = micGlyph;
        micIcon.SetResourceReference(TextBlock.ForegroundProperty, micColor);
        micStatus.SetResourceReference(TextBlock.ForegroundProperty, micColor);
        // Windows alone grants the microphone: the button opens its page and
        // changes nothing itself.
        micSettings.Visibility = mic is MicrophoneAccess.State.Allowed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshTranscription(AppSettings settings)
    {
        var choice = SetupChoice.Read(settings.Transcription.Enabled, settings.Transcription.Engine, settings.Transcription.Cloud, settings.Transcription.LocalEngine);
        local.IsChecked = choice.Local;
        local.IsEnabled = runtime.LocalRuntimePresent;
        localDetail.Text = !runtime.LocalRuntimePresent
            ? T("No local engine in this build", "Keine lokale Engine in dieser Version")
            : choice.Cloud
                ? T("Cloud transcription is on under Advanced settings", "Cloud-Transkription ist unter Einstellungen für Fortgeschrittene aktiv")
                : T("Every recording becomes a text and everything stays on this computer",
                    "Aus jeder Aufnahme wird ein Text und alles bleibt auf diesem Rechner");
        var model = choice.LocalEngine;
        var name = EngineResolver.DisplayName(model);
        var ready = runtime.IsLocalModelReady(model);
        var failed = downloadErrors.GetValueOrDefault(model);
        localStatus.Text = !runtime.LocalRuntimePresent ? T($"{name} unavailable", $"{name} fehlt in dieser Version")
            : ready && runtime.LocalModelBytes(model) is { } size ? T($"{name} downloaded, ", $"{name} heruntergeladen, ") + Ui.Megabytes(size)
            : ready ? T($"{name} downloaded", $"{name} heruntergeladen")
            : failed is not null ? T($"{name}: download failed", $"{name}: Download fehlgeschlagen")
            : T($"{name} still to download", $"{name} noch herunterzuladen");
        var color = ready ? Ui.Good : failed is not null ? Ui.Critical : Ui.Secondary;
        localIcon.Text = ready ? AllowedGlyph : failed is not null ? MissingGlyph : UnknownGlyph;
        localIcon.SetResourceReference(TextBlock.ForegroundProperty, color);
        localStatus.SetResourceReference(TextBlock.ForegroundProperty, color);
        // The whole message of a failed download is on hover: it is too long for one line.
        localStatus.ToolTip = failed;
        // Without the engine the line above already says all there is.
        if (localStatus.Parent is FrameworkElement stateLine)
            stateLine.Visibility = runtime.LocalRuntimePresent ? Visibility.Visible : Visibility.Collapsed;
        var downloading = downloadBar.Visibility == Visibility.Visible;
        downloadLocal.Visibility = choice.Local && !ready && runtime.LocalRuntimePresent ? Visibility.Visible : Visibility.Collapsed;
        downloadLocal.IsEnabled = !downloading && !runtime.IsLocalModelDownloading(model);
        progress.Visibility = downloading || downloadStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        cloud.IsChecked = choice.Cloud;
        providerOptions.Visibility = choice.Cloud || pendingProvider is not null ? Visibility.Visible : Visibility.Collapsed;
        var shown = ShownProvider;
        foreach (var (id, card) in providerCards)
        {
            card.IsChecked = id == shown;
            providerStatus[id].Text = HasKey(id) ? T("key saved", "Schlüssel gespeichert") : T("no key yet", "noch kein Schlüssel");
            providerStatus[id].SetResourceReference(TextBlock.ForegroundProperty,
                !HasKey(id) && id == shown && choice.Cloud ? Ui.Caution : HasKey(id) ? Ui.Good : Ui.Secondary);
        }
        var shownHasKey = HasKey(shown);
        keyLine.Visibility = !shownHasKey || replacingKey ? Visibility.Visible : Visibility.Collapsed;
        keySaved.Visibility = keyLine.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        keySavedText.Text = T($"{EngineResolver.DisplayName(shown)} key in Windows Credential Manager",
            $"Schlüssel für {EngineResolver.DisplayName(shown)} in der Windows-Anmeldeinformationsverwaltung");
        if (pendingProvider is not null && cloudKeyStatus.Text.Length == 0)
            cloudKeyStatus.Text = T($"key needed for {EngineResolver.DisplayName(pendingProvider)}",
                $"Schlüssel für {EngineResolver.DisplayName(pendingProvider)} nötig");

        var code = settings.Transcription.Language ?? "";
        language.SelectedItem = language.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == code)
            ?? AddLanguage(code);

        live.IsChecked = settings.LiveTranscription.Enabled;
        live.IsEnabled = choice.Enabled;
        var liveReady = runtime.IsLocalModelReady(LiveModel);
        // The live model's state matters once live transcription is on; before
        // that it was a second download offered to people who never asked for it.
        liveModelStatus.Text = !settings.LiveTranscription.Enabled ? ""
            : liveReady ? T("Live model downloaded", "Live-Modell heruntergeladen")
            : downloadErrors.ContainsKey(LiveModel) ? T("Live model download failed", "Download des Live-Modells fehlgeschlagen")
            : T("Live model missing", "Live-Modell fehlt");
        liveModelStatus.ToolTip = downloadErrors.GetValueOrDefault(LiveModel);
        liveModelStatus.SetResourceReference(TextBlock.ForegroundProperty,
            liveReady ? Ui.Good : downloadErrors.ContainsKey(LiveModel) ? Ui.Critical : Ui.Secondary);
        liveModelStatus.Visibility = liveModelStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        downloadLive.Visibility = settings.LiveTranscription.Enabled && !liveReady ? Visibility.Visible : Visibility.Collapsed;
        downloadLive.IsEnabled = !runtime.IsLocalModelDownloading(LiveModel);
    }

    private void RefreshSummary(AppSettings settings)
    {
        summaries.IsChecked = settings.Summary.Enabled;
        var backend = settings.Summary.Backend;
        var chosen = backend is "anthropic-api" or "openai-api" ? "api-key" : backend;
        foreach (var (id, item) in summaryCards)
        {
            item.IsChecked = id == chosen;
            item.IsEnabled = settings.Summary.Enabled;
        }
        // "auto" is no card: it is the whole row, in order. Said, so that no
        // card being picked does not read as summaries going nowhere.
        summaryAuto.Text = backend switch
        {
            "auto" => T("kritzel picks the first working option of Claude Code, Anthropic key, Codex, OpenAI key and Ollama",
                "kritzel nimmt die erste funktionierende Wahl aus Claude Code, Anthropic-Schlüssel, Codex, OpenAI-Schlüssel und Ollama"),
            "none" => T("Summaries stay off until you pick a service", "Zusammenfassungen bleiben aus, bis du einen Dienst wählst"),
            _ => "",
        };
        summaryAuto.Visibility = summaryAuto.Text.Length > 0 && settings.Summary.Enabled ? Visibility.Visible : Visibility.Collapsed;
        if (backend is "anthropic-api" or "openai-api")
            keyProvider.SelectedIndex = backend == "anthropic-api" ? 1 : settings.Summary.UsesCompatibleOpenAi ? 2 : 0;
        else keyProvider.SelectedIndex = keyProvider.SelectedIndex < 0 ? 1 : keyProvider.SelectedIndex;
        var openAi = SelectedKeyBackend == "openai-api";
        if (summaryKeyLink is not null)
        {
            summaryKeyLink.Visibility = keyProvider.SelectedIndex == 2 ? Visibility.Collapsed : Visibility.Visible;
            if (summaryKeyLink.Inlines.OfType<System.Windows.Documents.Hyperlink>().FirstOrDefault() is { } keyLink)
                keyLink.NavigateUri = new Uri(openAi ? "https://platform.openai.com/api-keys" : "https://console.anthropic.com/settings/keys");
        }
        summaryKeyStatus.Text = HasKey(SummaryKeySlot) ? T("key saved", "Schlüssel gespeichert") : T("no key yet", "noch kein Schlüssel");
        summaryKeyStatus.SetResourceReference(TextBlock.ForegroundProperty, HasKey(SummaryKeySlot) ? Ui.Good : Ui.Secondary);
    }

    private ComboBoxItem AddLanguage(string code)
    {
        var item = new ComboBoxItem { Content = code, Tag = code };
        language.Items.Add(item);
        return item;
    }

    /// <summary>What still stands between this computer and a transcribed, summarized meeting.</summary>
    public IReadOnlyList<string> Outstanding()
    {
        var settings = runtime.Settings;
        var left = new List<string>();
        if (MicrophoneAccess.Read() is MicrophoneAccess.State.DeniedForDesktopApps or MicrophoneAccess.State.DeniedForEveryone)
            left.Add(T("the microphone", "das Mikrofon"));
        if (settings.Transcription.Enabled)
        {
            var plan = EngineResolver.Plan(settings.Transcription.Engine, settings.Transcription.Cloud, settings.Transcription.LocalEngine,
                HasKey, runtime.IsLocalModelReady);
            if (!plan.Usable) left.Add(T("a transcription key or model", "ein Transkriptions-Schlüssel oder -Modell"));
        }
        if (settings.Summary.Enabled && settings.Summary.Backend != "none" && runtime.LanguageModels.For(EgressPurpose.Summary).Count == 0)
            left.Add(T("a model for summaries", "ein Modell für Zusammenfassungen"));
        return left;
    }
}
