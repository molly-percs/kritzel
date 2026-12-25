using System.Text.Json.Nodes;
using Kritzel.Core.Localization;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Configuration;

public enum SettingKind
{
    Toggle,
    Choice,
    Number,
    /// <summary>A share from 0 to 1, decimals allowed.</summary>
    Fraction,
    Text,
    List,
    /// <summary>Words, each with the one that takes its place.</summary>
    Words,
    /// <summary>An executable and its arguments.</summary>
    Command,
}

/// <summary>One setting: where it lives in config.json, what it is called, and which values it takes.</summary>
/// <param name="Path">The keys from the file's root, e.g. <c>auto_record.start_delay_seconds</c>.</param>
/// <param name="Label">Its name in the settings window, or null for a setting only config.json has.</param>
/// <param name="Help">One short sentence, only where the name leaves a question open.</param>
/// <param name="HelpOff">What holds while a switch is off, where <paramref name="Help"/> is true only while it is on.</param>
/// <param name="EmptyMeans">The value an unset setting stands for, when it has no default of its own.</param>
public sealed record SettingEntry(
    string Path,
    SettingKind Kind,
    string? Label = null,
    string? Help = null,
    IReadOnlyList<string>? Options = null,
    IReadOnlyList<SettingOption>? Presets = null,
    string? EmptyMeans = null,
    string? HelpOff = null)
{
    public string[] Keys => Path.Split('.');
}

/// <summary>One value a dropdown offers: what is stored, and what a person reads.</summary>
public sealed record SettingOption(string Value, string Label);

/// <summary>One line of a dropdown as drawn: the value to write (null clears the setting) and its words.</summary>
public sealed record SettingMenuItem(JsonNode? Store, string Value, string Label);

/// <summary>
/// Every setting kritzel has, described once: the config reader checks values
/// against it and the settings window takes its words from it. Most settings
/// have a default that suits everybody and are in the file alone, listed in the
/// README; only what people really decide has a name here and a place on screen.
/// </summary>
/// <remarks>
/// Built on each use rather than once: the words depend on the interface
/// language, which is settled at startup after anything static might have run.
/// Defaults are the initializers of <see cref="AppSettings"/>, read through
/// <see cref="DefaultFor"/>, so there is one place a default lives.
/// </remarks>
public static class SettingsSchema
{
    public static IReadOnlyList<SettingEntry> Entries =>
    [
        // What happens at a call is one dropdown on screen, written into these three.
        new("auto_record.enabled", SettingKind.Toggle, T("When a call starts", "Bei Call-Beginn")),
        new("meeting_prompts.ask_before_recording", SettingKind.Toggle),
        new("meeting_prompts.start_if_unanswered", SettingKind.Toggle),
        new("meeting_prompts.ask_after_meeting", SettingKind.Toggle,
            T("Prompt when a call ends", "Nachfrage am Call-Ende"),
            T("Name or discard the meeting", "Meeting benennen oder verwerfen"),
            HelpOff: T("Every recording is kept automatically", "Jede Aufnahme wird automatisch behalten")),
        new("dock.remember_button", SettingKind.Toggle,
            T("Bookmark button", "Merken-Taste"),
            T("Marks important moments in the transcript with one click", "Markiert wichtige Stellen per Klick im Transkript")),
        new("guest.enabled", SettingKind.Toggle,
            "kritzel-Bot",
            T("Beta: visibly joins Teams calls and identifies speakers",
              "Beta: tritt Teams-Calls sichtbar bei und erkennt Sprecher")),
        new("guest.name", SettingKind.Text),
        new("start_at_login", SettingKind.Toggle, T("Start with Windows", "Autostart mit Windows")),
        new("auto_record.start_delay_seconds", SettingKind.Number),
        new("auto_record.stop_delay_seconds", SettingKind.Number),
        new("auto_record.min_duration_seconds", SettingKind.Number),
        new("auto_record.silence_stop_minutes", SettingKind.Number),
        new("auto_record.max_duration_minutes", SettingKind.Number),
        new("auto_record.apps", SettingKind.List),
        new("system_audio", SettingKind.Choice, Options: ["app", "all"]),

        new("transcription.enabled", SettingKind.Toggle),
        new("transcription.engine", SettingKind.Choice,
            T("Service", "Dienst"),
            Options: ["auto", .. TranscriptionSettings.LocalEngines, .. TranscriptionSettings.CloudEngines]),
        new("transcription.cloud", SettingKind.Choice, Options: TranscriptionSettings.CloudEngines),
        new("transcription.language", SettingKind.Text,
            T("Meeting language", "Meeting-Sprache"),
            T("Improves cloud recognition in short or noisy calls", "Verbessert die Cloud-Erkennung bei kurzen oder lauten Calls"),
            EmptyMeans: ""),
        new("transcription.tell_voices_apart", SettingKind.Toggle,
            T("Speaker separation", "Stimmunterscheidung"),
            T("Separates voices locally by person during transcription", "Trennt Stimmen im Call lokal nach Personen")),
        new("transcription.corrections", SettingKind.Words,
            T("Dictionary", "Wörterbuch"),
            T("Remembers names and terms for new transcripts", "Merkt sich Namen und Begriffe für neue Transkripte")),
        new("transcription.words", SettingKind.List),
        new("transcription.learn_corrections", SettingKind.Toggle),
        new("live_transcription.enabled", SettingKind.Toggle),
        new("transcription.assemblyai.speech_model", SettingKind.Text),
        new("transcription.openai.model", SettingKind.Text),
        new("transcription.own_server.base_url", SettingKind.Text, T("Server URL", "Server-Adresse")),
        new("transcription.own_server.model", SettingKind.Text),

        new("recordings_dir", SettingKind.Text, T("Recordings folder", "Aufnahmeordner")),
        new("keep_audio", SettingKind.Toggle,
            T("Audio file", "Audiodatei"),
            T("Stays in the recording folder until you delete it", "Bleibt dauerhaft im Aufnahmeordner bis zum manuellen Löschen"),
            HelpOff: T("Deleted once the transcript is ready", "Wird direkt nach dem Transkribieren gelöscht")),
        // Where copies go is one dropdown on screen, written into this and the switch for OneNote.
        new("export.to_folder", SettingKind.Toggle, T("Export", "Export")),
        new("export.folder", SettingKind.Text, T("Export folder", "Exportordner")),
        new("export.summary_folder", SettingKind.Text),
        new("export.onenote", SettingKind.Toggle),
        new("export.onenote_section", SettingKind.Text, T("OneNote section", "OneNote-Abschnitt")),

        new("dock.always_visible", SettingKind.Toggle,
            T("Screen-edge bar", "Leiste am Bildschirmrand"),
            T("Always visible", "Immer sichtbar"),
            HelpOff: T("Shown only during recordings and prompts", "Nur bei Aufnahmen und Rückfragen sichtbar")),
        new("dock.sounds", SettingKind.Toggle, T("Sounds", "Signaltöne")),
        new("dock.sound_start", SettingKind.Toggle),
        new("dock.sound_stop", SettingKind.Toggle),
        new("dock.sound_done", SettingKind.Toggle),
        new("dock.hide_from_screen_share", SettingKind.Toggle),
        // Both set by dragging the bar.
        new("dock.vertical_position", SettingKind.Fraction),
        new("dock.edge", SettingKind.Choice, Options: Dock.DockGeometry.Names),
        new("tray_icon", SettingKind.Toggle),
        new("taskbar_icon", SettingKind.Toggle),
        new("interface_language", SettingKind.Choice,
            T("App language", "App-Sprache"),
            Options: ConfiguredValues,
            Presets: [new("en", "EN"), new("de", "DE")]),
        new("appearance", SettingKind.Choice,
            T("Theme", "Design"),
            Options: ["system", "light", "dark"],
            Presets: [new("system", T("System", "System")), new("light", T("Light", "Hell")), new("dark", T("Dark", "Dunkel"))]),
        new("updates.enabled", SettingKind.Toggle, T("Automatic updates", "Automatische Updates")),
        new("on_stop", SettingKind.Command),

        new("summary.enabled", SettingKind.Toggle),
        new("summary.backend", SettingKind.Choice, T("Service", "Dienst"), Options: SummarySettings.Backends),
        new("summary.model", SettingKind.Text, T("Model", "Modell"), EmptyMeans: SummarySettings.DefaultAnthropicModel, Presets: ClaudeModelOptions),
        new("summary.openai_model", SettingKind.Text, T("Model", "Modell")),
        new("summary.ollama_model", SettingKind.Text, T("Model", "Modell")),
        new("summary.effort", SettingKind.Choice, Options: [.. SummarySettings.Efforts, Processing.ModelChoices.NoEffort]),
        new("summary.openai_effort", SettingKind.Text),
        new("summary.codex_model", SettingKind.Text),
        new("summary.codex_effort", SettingKind.Text),
        new("summary.gemini_model", SettingKind.Text),
        new("summary.gemini_effort", SettingKind.Text),
        new("summary.gemini_api_model", SettingKind.Text),
        new("summary.gemini_api_effort", SettingKind.Text),
        new("summary.server_model", SettingKind.Text),
        new("summary.server", SettingKind.Text),
        new("summary.access", SettingKind.Words),
        new("summary.favourites", SettingKind.List),
        new("summary.openai_base_url", SettingKind.Text, T("Server URL", "Server-Adresse")),
        new("summary.openai_compatible", SettingKind.Toggle),
        new("summary.ollama_base_url", SettingKind.Text),
        new("summary.language", SettingKind.Text,
            T("Output language", "Ausgabesprache"),
            EmptyMeans: "",
            Presets: [new("", T("Match meeting language", "Wie im Meeting")),
                new("German", "Deutsch"), new("English", "English"), new("French", "Français"), new("Spanish", "Español")]),
        new("summary.template", SettingKind.Text, T("Standard template", "Standardvorlage")),
        new("summary.meeting_types", SettingKind.Toggle,
            T("Meeting types", "Meeting-Typen"),
            T("Each kind of meeting uses its own summary structure", "Jede Art von Meeting nutzt einen eigenen Aufbau der Zusammenfassung"),
            HelpOff: T("All meetings use the standard template", "Alle Meetings nutzen die Standardvorlage")),
        new("summary.context_files", SettingKind.List),
        new("summary.context_folders", SettingKind.List,
            T("Context folder", "Kontextordner"),
            T("Uses text files for accurate spelling of names and terms", "Nutzt Textdateien für korrekte Namen und Fachbegriffe")),

        // What the switch says beneath depends on the service that would read along, so the window words it.
        new("private_talk.enabled", SettingKind.Toggle, T("Private content filter", "Privates entfernen")),
        new("private_talk.backend", SettingKind.Choice, Options: PrivateTalkSettings.Backends),

        new("user_name", SettingKind.Text, T("Own name", "Eigener Name")),
        // One switch on screen for the two things kritzel reads from Outlook.
        new("meeting_prompts.outlook_calendar", SettingKind.Toggle,
            T("Outlook names", "Namen aus Outlook"),
            T("Reads meeting titles and attendees locally",
              "Übernimmt lokal Meetingtitel und Eingeladene")),
        new("meeting_prompts.outlook_attendees", SettingKind.Toggle),
        new("speaker_names.live_captions", SettingKind.Toggle),
        new("speaker_names.enabled", SettingKind.Toggle),
        new("speaker_names.backend", SettingKind.Choice, Options: SpeakerNameSettings.Backends),
        new("speaker_names.model", SettingKind.Text),
    ];

    public static SettingEntry? Find(string path) => Entries.FirstOrDefault(entry => entry.Path == path);

    /// <summary>What a setting is when the file does not say.</summary>
    public static JsonNode? DefaultFor(string path, string homeDirectory) =>
        SettingsDocument.Get(SettingsDocument.ToNode(AppSettings.CreateDefault(homeDirectory)), path);

    /// <summary>
    /// A dropdown for a setting with presets: each preset by name with the
    /// default marked, and a value from the file that is no preset added as its
    /// own line, so opening the menu never silently replaces it. The default and
    /// what an empty setting means are stored as nothing at all.
    /// </summary>
    public static (IReadOnlyList<SettingMenuItem> Items, int Selected) Menu(SettingEntry entry, JsonNode? current, string homeDirectory)
    {
        var fallback = DefaultFor(entry.Path, homeDirectory)?.ToString() ?? entry.EmptyMeans ?? "";
        JsonNode? Store(string value) => value == fallback || value == entry.EmptyMeans ? null : JsonValue.Create(value);
        var items = (entry.Presets ?? []).Select(preset => new SettingMenuItem(Store(preset.Value), preset.Value,
            preset.Value == fallback ? preset.Label + T(" (default)", " (Standard)") : preset.Label)).ToList();
        var value = current?.ToString() is { Length: > 0 } text ? text : fallback;
        var selected = items.FindIndex(item => item.Value == value);
        if (selected < 0)
        {
            items.Add(new SettingMenuItem(Store(value), value, T($"Custom: {value}", $"Benutzerdefiniert: {value}")));
            selected = items.Count - 1;
        }
        return (items, selected);
    }

    private static IReadOnlyList<SettingOption> Named(IEnumerable<string> values, Func<string, string> name) =>
        values.Select(value => new SettingOption(value, name(value))).ToArray();

    /// <summary>The Claude models by the names Anthropic gives them, with what each is for.</summary>
    public static IReadOnlyList<SettingOption> ClaudeModelOptions => Named(SummarySettings.ClaudeModels, id => id switch
    {
        "claude-sonnet-5-6" => "Claude Sonnet 5.6",
        "claude-opus-5-6" => T("Claude Opus 5.6 (High quality)", "Claude Opus 5.6 (Hohe Qualität)"),
        "claude-haiku-5-5" => T("Claude Haiku 5.5 (Fast)", "Claude Haiku 5.5 (Schnell)"),
        "claude-fable-5-2" => T("Claude Fable 5.2 (Maximum)", "Claude Fable 5.2 (Maximal)"),
        "claude-sonnet-5-5" => "Claude Sonnet 5.5",
        "claude-opus-5-5" => "Claude Opus 5.5",
        _ => id,
    });
}
