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
    /// <summary>An executable and its arguments.</summary>
    Command,
}

/// <summary>One setting: where it lives in config.json, what it is called, and which values it takes.</summary>
/// <param name="Path">The keys from the file's root, e.g. <c>auto_record.start_delay_seconds</c>.</param>
/// <param name="Label">Its name in the settings window, or null for a setting only config.json has.</param>
/// <param name="Help">One short sentence, only where the name leaves a question open.</param>
/// <param name="EmptyMeans">The value an unset setting stands for, when it has no default of its own.</param>
public sealed record SettingEntry(
    string Path,
    SettingKind Kind,
    string? Label = null,
    string? Help = null,
    IReadOnlyList<string>? Options = null,
    IReadOnlyList<SettingOption>? Presets = null,
    string? EmptyMeans = null)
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
        new("auto_record.enabled", SettingKind.Toggle, T("Detected calls", "Erkannte Calls")),
        new("meeting_prompts.ask_before_recording", SettingKind.Toggle),
        new("meeting_prompts.start_if_unanswered", SettingKind.Toggle),
        new("meeting_prompts.ask_after_meeting", SettingKind.Toggle,
            T("Prompt after the meeting", "Rückfrage nach dem Meeting"),
            T("At the end you name the meeting or throw it away", "Am Ende benennst du das Meeting oder wirfst es weg")),
        new("dock.remember_button", SettingKind.Toggle,
            T("Remember button on the bar", "Merken-Knopf in der Leiste"),
            T("Marks a moment while recording, visible in the transcript", "Markiert beim Aufnehmen eine Stelle, sichtbar im Transkript")),
        new("guest.enabled", SettingKind.Toggle,
            T("Visible guest", "Sichtbarer Gast"),
            T("On trial: a guest named kritzel, which you let into the call yourself, shows the others that notes are being taken and needs over 1 GB of memory",
              "Im Test: Ein Gast namens kritzel, den du selbst in den Call lässt, zeigt den anderen, dass mitgeschrieben wird, und braucht über 1 GB Arbeitsspeicher")),
        new("guest.name", SettingKind.Text),
        new("start_at_login", SettingKind.Toggle, T("Start with Windows", "Start mit Windows")),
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
            T("A fixed language helps the cloud service in short or noisy meetings", "Eine feste Sprache hilft dem Cloud-Dienst bei kurzen oder lauten Meetings"),
            EmptyMeans: ""),
        new("transcription.tell_voices_apart", SettingKind.Toggle,
            T("Tell voices apart", "Stimmen unterscheiden"),
            T("Everyone on the call gets their own label, worked out on this computer", "Jede Person im Call bekommt eine eigene Bezeichnung, ermittelt auf diesem Rechner")),
        new("live_transcription.enabled", SettingKind.Toggle),
        new("transcription.assemblyai.speech_model", SettingKind.Text),
        new("transcription.openai.model", SettingKind.Text),

        new("recordings_dir", SettingKind.Text, T("Recordings folder", "Aufnahmeordner")),
        new("keep_audio", SettingKind.Toggle,
            T("Audio retention", "Aufbewahrung des Tons"),
            T("Off, the audio goes once the transcript is written", "Ausgeschaltet wird der Ton nach dem Transkript gelöscht")),
        new("export.folder", SettingKind.Text,
            T("Copies in another folder", "Kopien in einem weiteren Ordner"),
            T("Transcript and summary also land in a folder of your choice", "Transkript und Zusammenfassung landen zusätzlich in einem Ordner deiner Wahl")),
        new("export.summary_folder", SettingKind.Text),
        new("export.onenote", SettingKind.Toggle,
            T("Page in OneNote", "Seite in OneNote"),
            T("Each meeting gets its own page in the section you pick", "Jedes Meeting bekommt eine eigene Seite im gewählten Abschnitt")),
        new("export.onenote_section", SettingKind.Text),

        new("dock.always_visible", SettingKind.Toggle,
            T("Bar at the screen edge", "Leiste am Bildschirmrand"),
            T("A thin strip that opens to start a recording", "Ein schmaler Streifen, der sich zum Aufnehmen öffnet")),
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
            T("Language", "Sprache"),
            T("Takes effect at the next start of kritzel", "Gilt ab dem nächsten Start von kritzel"),
            Options: ConfiguredValues,
            Presets: Named(ConfiguredValues, value => value switch
            {
                "en" => "English",
                "de" => "Deutsch",
                _ => T("As in Windows", "Wie in Windows"),
            })),
        new("updates.enabled", SettingKind.Toggle, T("Automatic updates", "Automatische Updates")),
        new("on_stop", SettingKind.Command),

        new("summary.enabled", SettingKind.Toggle),
        new("summary.backend", SettingKind.Choice, T("Service", "Dienst"), Options: SummarySettings.Backends),
        new("summary.model", SettingKind.Text, T("Model", "Modell"), EmptyMeans: SummarySettings.DefaultAnthropicModel, Presets: ClaudeModelOptions),
        new("summary.openai_model", SettingKind.Text, T("Model", "Modell")),
        new("summary.ollama_model", SettingKind.Text, T("Model", "Modell")),
        new("summary.effort", SettingKind.Choice, Options: SummarySettings.Efforts),
        new("summary.openai_base_url", SettingKind.Text, T("Server address", "Adresse des Servers")),
        new("summary.openai_compatible", SettingKind.Toggle),
        new("summary.ollama_base_url", SettingKind.Text),
        new("summary.language", SettingKind.Text,
            T("Language of the summary", "Sprache der Zusammenfassung"),
            EmptyMeans: "",
            Presets: [new("", T("As in the meeting", "Wie im Meeting")),
                new("German", "Deutsch"), new("English", "English"), new("French", "Français"), new("Spanish", "Español")]),
        new("summary.template", SettingKind.Text),
        new("summary.meeting_types", SettingKind.Toggle,
            T("Summary by meeting type", "Zusammenfassung nach Meeting-Typ"),
            T("Client, interview and weekly meetings each get their own structure", "Kundentermin, Interview und Weekly bekommen je einen eigenen Aufbau")),
        new("summary.context_files", SettingKind.List),
        new("summary.context_folders", SettingKind.List,
            T("Folder with background knowledge", "Ordner mit Hintergrundwissen"),
            T("Names and terms from its text files are spelled right in the summary", "Namen und Begriffe aus den Textdateien darin stehen richtig in der Zusammenfassung")),

        // What the switch says beneath depends on the service that would read along, so the window words it.
        new("private_talk.enabled", SettingKind.Toggle, T("Remove private talk", "Privates entfernen")),
        new("private_talk.backend", SettingKind.Choice, Options: PrivateTalkSettings.Backends),

        new("user_name", SettingKind.Text, T("Your name", "Dein Name")),
        // One switch on screen for the three things kritzel reads from Outlook and Teams.
        new("meeting_prompts.outlook_calendar", SettingKind.Toggle,
            T("Names from Outlook and Teams", "Namen aus Outlook und Teams"),
            T("Meeting and speakers are called as in the appointment and the live captions, read on this computer only",
              "Meeting und Sprecher heißen wie im Termin und in den Live-Untertiteln, gelesen nur auf diesem Rechner")),
        new("meeting_prompts.outlook_attendees", SettingKind.Toggle),
        new("speaker_names.teams_captions", SettingKind.Toggle),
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
            items.Add(new SettingMenuItem(Store(value), value, T($"Own value: {value}", $"Eigener Wert: {value}")));
            selected = items.Count - 1;
        }
        return (items, selected);
    }

    private static IReadOnlyList<SettingOption> Named(IEnumerable<string> values, Func<string, string> name) =>
        values.Select(value => new SettingOption(value, name(value))).ToArray();

    /// <summary>The Claude models by the names Anthropic gives them, with what each is for.</summary>
    public static IReadOnlyList<SettingOption> ClaudeModelOptions => Named(SummarySettings.ClaudeModels, id => id switch
    {
        "claude-opus-5-5" => "Claude Opus 5.5",
        "claude-sonnet-5-5" => T("Claude Sonnet 5.5, faster and cheaper", "Claude Sonnet 5.5, schneller und günstiger"),
        "claude-haiku-5-5" => T("Claude Haiku 5.5, fastest and cheapest", "Claude Haiku 5.5, am schnellsten und günstigsten"),
        "claude-fable-5-2" => T("Claude Fable 5.2, most capable and most expensive", "Claude Fable 5.2, am stärksten und teuersten"),
        _ => id,
    });
}
