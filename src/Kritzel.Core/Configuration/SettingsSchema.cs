using System.Text.Json.Nodes;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Configuration;

public enum SettingKind
{
    Toggle,
    Choice,
    Number,
    /// <summary>A share from 0 to 1, decimals allowed — a place along something, not a count.</summary>
    Fraction,
    Text,
    MultilineText,
    /// <summary>A list of strings, edited one per line.</summary>
    List,
    /// <summary>An executable and its arguments — the Windows shape of <c>on_stop</c>.</summary>
    Command,
}

/// <summary>One setting: where it lives in the file, what it does, and how it is edited.</summary>
/// <param name="Path">The keys from the file's root, e.g. <c>auto_record.start_delay_seconds</c>.</param>
/// <param name="DescribedAs">
/// For a setting whose absence is a behaviour rather than a value, the words for
/// that behaviour, shown in the grey of an empty field.
/// </param>
/// <param name="AskedInSetup">
/// True when a hand-built form (the general and notes pages, the Storage tab)
/// already draws this setting. Those are left out of the lists drawn from the
/// schema: asked twice in one window, in two vocabularies, they were two
/// controls a person had to work out were the same control.
/// </param>
/// <param name="Place">
/// Where a setting the hand-built forms leave out is drawn: under "Advanced"
/// on the general page, on the notes page, or nowhere at all.
/// </param>
/// <param name="Details">
/// A few plain sentences for a setting whose one-line help cannot say what it
/// changes, shown on request rather than in the list.
/// </param>
public sealed record SettingEntry(
    string Path,
    string Label,
    string Help,
    SettingKind Kind,
    IReadOnlyList<string>? Options = null,
    string? Unit = null,
    string? DescribedAs = null,
    bool AskedInSetup = false,
    bool NeedsRestart = false,
    IReadOnlyList<SettingOption>? Presets = null,
    string? EmptyMeans = null,
    string? Example = null,
    string? Details = null,
    SettingPlace Place = SettingPlace.Advanced)
{
    public string[] Keys => Path.Split('.');
}

/// <summary>Where a setting that no hand-built form draws appears.</summary>
public enum SettingPlace
{
    /// <summary>Under the collapsed "Advanced" part of the general page.</summary>
    Advanced,
    /// <summary>On the notes page, with the summary it shapes.</summary>
    Notes,
    /// <summary>
    /// In no window: still read, checked and obeyed from config.json, for the few
    /// people who need it, without being one more option everybody has to read past.
    /// </summary>
    FileOnly,
}

/// <summary>One value a dropdown offers: what is stored, and what a person reads.</summary>
public sealed record SettingOption(string Value, string Label);

/// <summary>One line of a dropdown as drawn: the value to write (null clears the setting) and its words.</summary>
public sealed record SettingMenuItem(JsonNode? Store, string Value, string Label);

/// <param name="Id">A name a window can attach its own controls to, the same in every language.</param>
public sealed record SettingSection(string Title, IReadOnlyList<SettingEntry> Entries, string Id = "");

/// <summary>
/// Every setting kritzel has, described once. The settings windows draw from it,
/// the config reader checks values against it, and the README is written against
/// it. Each setting has exactly one place: a hand-built form, the list under
/// "Advanced", the notes page, or the file alone. A setting shown in two places
/// was two controls to reconcile, and every option on screen is one more thing a
/// person has to read past to find the one they came for.
/// </summary>
/// <remarks>
/// Built on each use rather than once: the words depend on the interface
/// language, which is settled at startup after anything static might have run.
/// Defaults are not written here — they are the initializers of
/// <see cref="AppSettings"/>, read through <see cref="DefaultFor"/>, so there is
/// one place a default lives.
/// </remarks>
public static class SettingsSchema
{
    public static IReadOnlyList<SettingSection> Sections =>
    [
        // Labels are names, not sentences. Help is one short sentence without a
        // full stop that says what the setting means for the person using it:
        // the consequence when it is on, not the label again in other words. A
        // setting read in a list of forty is found by its noun, and help that
        // only repeats it was read past.
        new(T("Recording", "Aufnahme"),
        [
            new("auto_record.enabled",
                T("Automatic meeting recording", "Automatische Meeting-Aufnahme"),
                T("kritzel spots calls in Teams, Zoom or the browser and records them by itself",
                  "kritzel erkennt Calls in Teams, Zoom oder im Browser und nimmt sie von selbst auf"),
                SettingKind.Toggle, AskedInSetup: true),
            // The two prompt switches are one dropdown on the general page,
            // "Behaviour at call start", because only three of their four
            // combinations mean something different to the person in the call.
            new("meeting_prompts.ask_before_recording",
                T("Prompt before recording", "Rückfrage vor Aufnahme"),
                T("You decide with Yes or No at the screen edge whether a call gets notes",
                  "Du entscheidest mit Ja oder Nein am Bildschirmrand, ob ein Call Notizen bekommt"),
                SettingKind.Toggle, AskedInSetup: true),
            new("meeting_prompts.start_if_unanswered",
                T("Automatic start", "Automatischer Start"),
                T("An unanswered question starts the notes after 4 s", "Eine unbeantwortete Frage startet nach 4 s die Notizen"),
                SettingKind.Toggle, AskedInSetup: true),
            new("meeting_prompts.ask_after_meeting",
                T("Prompt after the meeting", "Rückfrage nach dem Meeting"),
                T("At the end you name the meeting or send it to the Recycle Bin",
                  "Am Ende benennst du das Meeting oder verschiebst es in den Papierkorb"),
                SettingKind.Toggle, AskedInSetup: true),
            new("start_at_login",
                T("Start at sign-in", "Start beim Anmelden"),
                T("kritzel runs from the moment Windows starts and so catches every meeting",
                  "kritzel läuft ab dem Windows-Start und verpasst so kein Meeting"),
                SettingKind.Toggle, AskedInSetup: true),
            new("auto_record.min_duration_seconds",
                T("Minimum length", "Mindestlänge"),
                T("Shorter calls drop out by themselves and your list stays tidy",
                  "Kürzere Calls fallen von selbst weg und die Liste bleibt übersichtlich"),
                SettingKind.Number, Unit: T("seconds", "Sekunden"), Presets: Seconds(0, 30, 45, 60, 120)),
            new("auto_record.silence_stop_minutes",
                T("Stop after silence", "Stopp nach Stille"),
                T("A recording ends by itself after this much silence on both sides",
                  "Die Aufnahme endet von selbst nach so langer Stille auf beiden Seiten"),
                SettingKind.Number, Unit: T("minutes", "Minuten"), Presets: Minutes(5, 10, 15, 30),
                Details: T("kritzel ends a recording when neither your microphone nor the other side has made a sound for this long. That way no recording runs on for hours when you forgot to leave a call. A call with long quiet stretches needs a higher value.",
                    "kritzel beendet eine Aufnahme, wenn so lange weder dein Mikrofon noch die Gegenseite etwas hören lässt. So läuft keine Aufnahme stundenlang weiter, wenn du vergessen hast, einen Call zu verlassen. Ein Call mit langen stillen Phasen braucht einen höheren Wert.")),
            new("auto_record.max_duration_minutes",
                T("Maximum length", "Höchstdauer"),
                T("Every recording ends after this long at the latest, manual ones included",
                  "Jede Aufnahme endet spätestens nach dieser Dauer, auch eine von Hand gestartete"),
                SettingKind.Number, Unit: T("minutes", "Minuten"), Presets: Hours(1, 2, 3, 5, 8)),
            new("auto_record.apps",
                T("Call apps", "Call-Apps"),
                T("These programs count as a call as soon as they use the microphone",
                  "Diese Programme gelten als Call, sobald sie das Mikrofon nutzen"),
                SettingKind.List, Example: "Zoom.exe"),
            new("system_audio",
                T("Recorded sound", "Aufgenommener Ton"),
                T("Only the call app keeps music and notification sounds out of your recordings",
                  "Nur die Call-App hält Musik und Hinweistöne aus deinen Aufnahmen heraus"),
                SettingKind.Choice, Options: ["app", "all"],
                Presets: Named(["app", "all"], value => value == "app"
                    ? T("Only the call app", "Nur die Call-App")
                    : T("Every sound on this computer", "Jeder Ton des Rechners")),
                Details: T("With only the call app kritzel records just what Teams, Zoom or the browser with the call plays. Every sound on this computer also picks up music, videos and notification sounds. If the call app's own sound stays silent kritzel takes the call from the speakers instead.",
                    "Mit nur der Call-App nimmt kritzel ausschließlich auf, was Teams, Zoom oder der Browser mit dem Call abspielt. Jeder Ton des Rechners nimmt auch Musik, Videos und Hinweistöne mit. Bleibt der Ton der Call-App stumm, nimmt kritzel den Call von den Lautsprechern auf.")),
            new("meeting_prompts.outlook_calendar",
                T("Meeting name from Outlook", "Meeting-Name aus Outlook"),
                T("Meetings take the name of your Outlook appointment, read on this computer only",
                  "Meetings tragen den Namen deines Outlook-Termins, gelesen nur auf diesem Rechner"),
                SettingKind.Toggle),
            // Automatic recording is microphone watching: the general switch
            // turns both on, so this second switch only ever explained itself.
            new("auto_record.mic_activity",
                T("Microphone watch", "Mikrofon-Überwachung"),
                T("kritzel notices a call as soon as an app from the list opens the microphone",
                  "kritzel erkennt einen Call, sobald eine App aus der Liste das Mikrofon öffnet"),
                SettingKind.Toggle, Place: SettingPlace.FileOnly),
            new("auto_record.start_delay_seconds",
                T("Start delay", "Startverzögerung"),
                T("Brief microphone tests stay out of your recordings", "Kurze Mikrofontests bleiben so außen vor"),
                SettingKind.Number, Unit: T("seconds", "Sekunden"), Presets: Seconds(0, 3, 5, 10), Place: SettingPlace.FileOnly),
            new("auto_record.stop_delay_seconds",
                T("Stop delay", "Stoppverzögerung"),
                T("A short pause in the call keeps the meeting in one recording", "Eine kurze Pause im Call hält das Meeting in einer Aufnahme zusammen"),
                SettingKind.Number, Unit: T("seconds", "Sekunden"), Presets: Seconds(4, 7, 10, 15, 30), Place: SettingPlace.FileOnly),
            // Only the call apps listed start a recording, so a list of apps that
            // never do had nothing left to exclude.
            new("auto_record.ignore_apps",
                T("Excluded apps", "Ausgeschlossene Apps"),
                T("These programs never start a recording, even when they use the microphone",
                  "Diese Programme starten nie eine Aufnahme, auch wenn sie das Mikrofon nutzen"),
                SettingKind.List, Example: "Spotify.exe", Place: SettingPlace.FileOnly),
        ], "recording"),

        new(T("Transcription", "Transkription"),
        [
            new("transcription.enabled",
                T("Transcription", "Transkription"),
                T("Every recording becomes a text to search and share", "Aus jeder Aufnahme wird ein Text zum Durchsuchen und Teilen"),
                SettingKind.Toggle, AskedInSetup: true),
            new("transcription.engine",
                T("Engine", "Engine"),
                T("A local engine keeps everything on this computer and Automatic uses the cloud with a key and network",
                  "Eine lokale Engine bleibt ganz auf diesem Rechner und Automatisch nutzt mit Schlüssel und Netz die Cloud"),
                SettingKind.Choice, Options: ["auto", .. TranscriptionSettings.LocalEngines, .. TranscriptionSettings.CloudEngines],
                AskedInSetup: true,
                Presets: Named(["auto", .. TranscriptionSettings.LocalEngines, .. TranscriptionSettings.CloudEngines], EngineName)),
            new("transcription.cloud",
                T("Cloud transcription", "Cloud-Transkription"),
                T("A provider receives the audio and tells several speakers apart for it",
                  "Ein Anbieter erhält den Ton und unterscheidet dafür mehrere Sprecher"),
                SettingKind.Choice, Options: TranscriptionSettings.CloudEngines, AskedInSetup: true,
                Presets: Named(TranscriptionSettings.CloudEngines, EngineName)),
            new("transcription.local_engine",
                T("Local engine", "Lokale Engine"),
                T("Automatic transcribes with this model on this computer whenever the cloud is out of reach",
                  "Automatisch transkribiert mit diesem Modell auf dem Rechner, sobald die Cloud fehlt"),
                SettingKind.Choice, Options: TranscriptionSettings.LocalEngines, AskedInSetup: true,
                Presets: Named(TranscriptionSettings.LocalEngines, EngineName)),
            new("transcription.language",
                T("Meeting language", "Meeting-Sprache"),
                T("Automatic tells the language by its sound and a fixed one helps in short or noisy meetings",
                  "Automatisch erkennt die Sprache am Ton und eine feste Sprache hilft bei kurzen oder lauten Meetings"),
                SettingKind.Text, DescribedAs: T("detected, any language", "wird erkannt, jede Sprache"), EmptyMeans: "", AskedInSetup: true,
                Presets: [new("", T("Automatic detection", "Automatische Erkennung")),
                    .. MeetingLanguages.Menu.Select(code => new SettingOption(code, MeetingLanguages.Names[code]))]),
            new("live_transcription.enabled",
                T("Live transcript", "Live-Transkript"),
                T("You read along during the meeting through a second model of about 750 MB",
                  "Du liest schon im Meeting mit, über ein zweites Modell von etwa 750 MB"),
                SettingKind.Toggle, AskedInSetup: true),
            new("transcription.performance_mode",
                T("Performance mode", "Leistungsmodus"),
                T("Spares the laptop in the background and the transcript takes a little longer for it",
                  "Schont den Laptop im Hintergrund, das Transkript braucht dafür etwas länger"),
                SettingKind.Toggle,
                Details: T(
                    "Local transcription then runs in Windows efficiency mode, mostly on the processor's energy-saving cores. "
                    + "The fan stays quieter and other apps keep responding smoothly. "
                    + "The model and the quality of the text stay the same, the transcript is just ready a little later.",
                    "Die lokale Transkription läuft dann im Effizienzmodus von Windows, vor allem auf den stromsparenden Kernen des Prozessors. "
                    + "So bleibt der Lüfter leiser und andere Programme reagieren weiter flüssig. "
                    + "Modell und Textqualität bleiben gleich, das Transkript ist nur etwas später fertig.")),
            new("transcript_echo_filter",
                T("Echo filter", "Echo-Filter"),
                T("Voices from your speakers appear only once in the transcript",
                  "Stimmen aus den Lautsprechern erscheinen nur einmal im Transkript"),
                SettingKind.Toggle, Place: SettingPlace.FileOnly),
            new("transcription.assemblyai.speech_model",
                T("AssemblyAI speech model", "AssemblyAI-Sprachmodell"),
                T("Only needed for a specific AssemblyAI model and otherwise left empty",
                  "Nur nötig für ein bestimmtes AssemblyAI-Modell, sonst leer lassen"),
                SettingKind.Text, Example: "universal", Place: SettingPlace.FileOnly),
            new("transcription.openai.model",
                T("OpenAI transcription model", "OpenAI-Transkriptionsmodell"),
                T("Left empty the transcript gets timings and speakers from OpenAI’s standard model",
                  "Leer bekommt das Transkript Zeiten und Sprecher vom Standardmodell von OpenAI"),
                SettingKind.Text, Place: SettingPlace.FileOnly),
        ], "transcription"),

        new(T("Display", "Anzeige"),
        [
            new("dock.always_visible",
                T("Bar at the screen edge", "Leiste am Bildschirmrand"),
                T("A thin strip stays on the edge and opens to start a recording or open kritzel",
                  "Ein schmaler Streifen bleibt am Rand und öffnet sich für eine neue Aufnahme oder kritzel"),
                SettingKind.Toggle, AskedInSetup: true),
            new("dock.sounds",
                T("Sounds", "Signaltöne"),
                T("A short tone tells you about start, stop and a finished transcript",
                  "Ein kurzer Ton meldet Start, Stopp und fertiges Transkript"),
                SettingKind.Toggle, AskedInSetup: true),
            new("dock.sound_start",
                T("Recording start", "Start der Aufnahme"),
                T("A rising tone as soon as kritzel records", "Ein steigender Ton, sobald kritzel aufnimmt"),
                SettingKind.Toggle, AskedInSetup: true),
            new("dock.sound_stop",
                T("Recording stop", "Stopp der Aufnahme"),
                T("A falling tone when the recording ends", "Ein fallender Ton, wenn die Aufnahme endet"),
                SettingKind.Toggle, AskedInSetup: true),
            new("dock.sound_done",
                T("Transcript ready", "Transkript fertig"),
                T("A short tone once the transcript can be read", "Ein kurzer Ton, sobald das Transkript lesbar ist"),
                SettingKind.Toggle, AskedInSetup: true),
            new("tray_icon",
                T("Icon next to the clock", "Symbol neben der Uhr"),
                T("kritzel is always one click away next to the clock", "kritzel ist neben der Uhr immer einen Klick entfernt"),
                SettingKind.Toggle, AskedInSetup: true),
        ], "display"),

        new(T("Program", "Programm"),
        [
            new("interface_language",
                T("Window language", "Sprache der Oberfläche"),
                T("The windows appear in this language and Automatic follows Windows",
                  "Die Fenster erscheinen in dieser Sprache und Automatisch folgt Windows"),
                SettingKind.Choice, Options: Localized.ConfiguredValues, NeedsRestart: true,
                Presets: Named(Localized.ConfiguredValues, value => value switch
                {
                    "en" => "English",
                    "de" => "Deutsch",
                    _ => T("Automatic", "Automatisch"),
                })),
            new("taskbar_icon",
                T("Taskbar button", "Schaltfläche in der Taskleiste"),
                T("kritzel shows up in the taskbar and in Alt+Tab", "kritzel erscheint in der Taskleiste und bei Alt+Tab"),
                SettingKind.Toggle),
            new("dock.hide_from_screen_share",
                T("Hidden from screen sharing", "Ausblenden bei Bildschirmfreigabe"),
                T("The bar stays visible only to you while you share or record your screen",
                  "Die Leiste bleibt bei Freigaben und Bildschirmaufnahmen nur für dich sichtbar"),
                SettingKind.Toggle),
            new("updates.enabled",
                T("Automatic updates", "Automatische Updates"),
                T("New versions arrive from GitHub by themselves and install when kritzel ends",
                  "Neue Versionen kommen von selbst über GitHub und werden beim Beenden von kritzel installiert"),
                SettingKind.Toggle),
            // Set by dragging the bar, which is how anybody places it; a number
            // from 0 to 1 was the same thing said in a way nobody thinks of it.
            new("dock.vertical_position",
                T("Height on the screen edge", "Höhe am Bildschirmrand"),
                T("The bar stays where it covers nothing you need, from 0 at the top to 1 at the bottom, and dragging it sets this too",
                  "Die Leiste bleibt dort, wo sie nichts Wichtiges verdeckt, von 0 oben bis 1 unten, und Ziehen stellt das ebenfalls ein"),
                SettingKind.Fraction, DescribedAs: T("the middle", "die Mitte"), Place: SettingPlace.FileOnly),
            // Set by dragging the bar off its edge onto another; the position
            // above is then the place along whichever edge this names.
            new("dock.edge",
                T("Screen edge of the bar", "Bildschirmrand der Leiste"),
                T("The edge the bar is docked to, right, left or bottom, and dragging it off one edge onto another sets this too",
                  "Der Rand, an dem die Leiste sitzt, rechts, links oder unten, und Wegziehen an einen anderen Rand stellt das ebenfalls ein"),
                SettingKind.Choice, Options: Kritzel.Core.Dock.DockGeometry.Names,
                Presets: Named(Kritzel.Core.Dock.DockGeometry.Names, edge => edge switch
                {
                    "left" => T("Left", "Links"),
                    "bottom" => T("Bottom", "Unten"),
                    _ => T("Right", "Rechts"),
                }),
                Place: SettingPlace.FileOnly),
            // Its one use, filing meetings for the team, is the Storage tab now;
            // a program with arguments to type is no setting for the people
            // kritzel is for. It still runs when the file names one.
            new("on_stop",
                T("Command after each recording", "Befehl nach jeder Aufnahme"),
                T("Runs your own program after transcript and summary with one argument per line and {session} for the folder",
                  "Startet dein eigenes Programm nach Transkript und Zusammenfassung mit einem Argument pro Zeile und {session} für den Ordner"),
                SettingKind.Command, DescribedAs: T("nothing", "nichts"), Place: SettingPlace.FileOnly),
        ], "program"),

        new(T("Summary", "Zusammenfassung"),
        [
            new("summary.enabled",
                T("Summary", "Zusammenfassung"),
                T("After each meeting a short note with decisions and tasks is ready",
                  "Nach jedem Meeting liegt ein kurzes Protokoll mit Entscheidungen und Aufgaben bereit"),
                SettingKind.Toggle, AskedInSetup: true),
            // The service is chosen on the cards above these rows, which also
            // sign in and take keys; a dropdown of the same services beside them
            // was the same choice twice.
            new("summary.backend",
                T("Service for notes", "Dienst für Notizen"),
                T("Automatic takes the first service that works, starting with your Claude subscription",
                  "Automatisch nimmt den ersten Dienst, der funktioniert, zuerst dein Claude-Abo"),
                SettingKind.Choice, Options: SummarySettings.Backends, AskedInSetup: true,
                Presets: Named(SummarySettings.Backends, backend => backend == "none" ? T("No summary", "Keine Zusammenfassung") : BackendName(backend))),
            // The model rows show only for the service that writes the notes, so
            // their help says what the model does rather than when it counts.
            new("summary.model",
                T("Claude model", "Claude-Modell"),
                T("Sonnet writes good notes quickly, Opus more thoroughly and Haiku the cheapest",
                  "Sonnet schreibt gute Notizen zügig, Opus gründlicher und Haiku am günstigsten"),
                SettingKind.Text, EmptyMeans: SummarySettings.DefaultAnthropicModel, Presets: ClaudeModelOptions, Place: SettingPlace.Notes),
            new("summary.effort",
                T("Thinking depth", "Denktiefe"),
                T("More thinking depth makes Claude’s notes more thorough and takes longer",
                  "Höhere Denktiefe macht die Notizen von Claude gründlicher und dauert länger"),
                SettingKind.Choice, Options: SummarySettings.Efforts, Presets: EffortOptions, Place: SettingPlace.Notes,
                Details: T("Thinking depth sets how long Claude works through the transcript before it writes the notes. Medium suits most meetings. High or more pays off for long meetings with many decisions and takes more time and more of your usage.",
                    "Die Denktiefe bestimmt, wie lange Claude das Transkript durcharbeitet, bevor es die Notizen schreibt. Mittel passt für die meisten Meetings. Hoch oder mehr lohnt sich bei langen Meetings mit vielen Entscheidungen und braucht mehr Zeit und mehr von deinem Kontingent.")),
            new("summary.openai_model",
                T("OpenAI model", "OpenAI-Modell"),
                T("This model writes your notes and the standard one suits most meetings",
                  "Dieses Modell schreibt deine Notizen und das Standardmodell passt für die meisten Meetings"),
                SettingKind.Text, Place: SettingPlace.Notes),
            new("summary.openai_base_url",
                T("Address of your own server", "Adresse des eigenen Servers"),
                T("Your notes come from the OpenAI-compatible server at this address",
                  "Deine Notizen kommen vom OpenAI-kompatiblen Server unter dieser Adresse"),
                SettingKind.Text, Place: SettingPlace.Notes),
            new("summary.openai_compatible",
                T("OpenAI-compatible service", "OpenAI-kompatibler Dienst"),
                T("Your notes come from your own server with its own key", "Die Notizen kommen von deinem eigenen Server mit eigenem Schlüssel"),
                SettingKind.Toggle, AskedInSetup: true),
            new("summary.ollama_model",
                T("Ollama model", "Ollama-Modell"),
                T("This model on your computer writes your notes without a network",
                  "Dieses Modell auf deinem Rechner schreibt deine Notizen ohne Netz"),
                SettingKind.Text, Place: SettingPlace.Notes),
            new("summary.ollama_base_url",
                T("Ollama address", "Ollama-Adresse"),
                T("Only needed when Ollama runs on another server and otherwise left empty",
                  "Nur nötig, wenn Ollama auf einem anderen Server läuft, sonst leer lassen"),
                SettingKind.Text, Place: SettingPlace.Notes),
            new("summary.language",
                T("Language of the notes", "Sprache der Notizen"),
                T("Same as the meeting or always one fixed language",
                  "Wie im Meeting oder immer in einer festen Sprache"),
                SettingKind.Text, DescribedAs: T("the language of the meeting", "die Sprache des Meetings"), EmptyMeans: "", Place: SettingPlace.Notes,
                Presets: [new("", T("Same as the meeting", "Wie im Meeting")),
                    new("German", "Deutsch"), new("English", "English"), new("French", "Français"), new("Spanish", "Español")]),
            new("summary.template",
                T("Instructions for the notes", "Vorgaben für die Notizen"),
                T("Left empty the prompt in grey runs and your own text replaces it",
                  "Leer gilt die grau gezeigte Vorgabe und eigener Text ersetzt sie"),
                // The grey of the empty field is the prompt that runs in its place,
                // so what kritzel asks the AI is visible before anyone rewrites it.
                SettingKind.MultilineText, Place: SettingPlace.Notes, DescribedAs: SummaryTemplate.Default),
        ], "summary"),

        new(T("Background knowledge", "Hintergrundwissen"),
        [
            new("summary.context_files",
                T("Context files", "Kontextdateien"),
                T("Names, projects and terms from these files appear correctly spelled in your notes",
                  "Namen, Projekte und Begriffe aus diesen Dateien stehen richtig geschrieben in deinen Notizen"),
                SettingKind.List, Place: SettingPlace.Notes,
                Details: T("kritzel keeps a copy of each file and gives it to the AI with every summary as background. Text, Markdown, CSV, JSON and Word files work. What was said in the meeting still decides the content of the notes.",
                    "kritzel bewahrt eine Kopie jeder Datei auf und gibt sie der KI bei jeder Zusammenfassung als Hintergrund mit. Text, Markdown, CSV, JSON und Word-Dateien funktionieren. Was im Meeting gesagt wurde, bestimmt weiterhin den Inhalt der Notizen.")),
            new("summary.context_folders",
                T("Context folders", "Kontextordner"),
                T("The files in these folders serve as current background for every summary",
                  "Die Dateien in diesen Ordnern dienen jeder Zusammenfassung als aktueller Hintergrund"),
                SettingKind.List, Place: SettingPlace.Notes,
                Details: T("kritzel reads the text files lying directly in each folder anew for every summary. Subfolders stay out and the newest files come first when there is too much.",
                    "kritzel liest die Textdateien direkt in jedem Ordner bei jeder Zusammenfassung neu. Unterordner bleiben außen vor und bei zu viel Text kommen die neuesten Dateien zuerst.")),
        ], "context"),

        new(T("Names", "Namen"),
        [
            new("speaker_names.enabled",
                T("Speaker names", "Sprechernamen"),
                T("Speakers get real names once the conversation clearly reveals them",
                  "Sprecher bekommen echte Namen, sobald das Gespräch sie klar verrät"),
                SettingKind.Toggle, Place: SettingPlace.Notes),
            new("meeting_prompts.outlook_attendees",
                T("Participant names from Outlook", "Teilnehmernamen aus Outlook"),
                T("The names of the people invited appear correctly spelled in transcript and notes",
                  "Die Namen der Eingeladenen stehen richtig geschrieben in Transkript und Notizen"),
                SettingKind.Toggle, Place: SettingPlace.Notes),
            new("user_name",
                T("Your name", "Dein Name"),
                T("Your own lines carry this name and empty takes the name of your Windows account",
                  "Deine eigenen Beiträge tragen diesen Namen, leer gilt der Name deines Windows-Kontos"),
                SettingKind.Text, Example: "Maria Muster", Place: SettingPlace.Notes),
            // Names follow the service that writes the notes, which is what
            // almost everybody wants; a second service to choose for one small
            // pass was a decision nobody could make well.
            new("speaker_names.backend",
                T("Service for names", "Dienst für Namen"),
                T("Same as the summary sends the transcript nowhere new and No model names only you",
                  "Wie die Zusammenfassung schickt das Transkript nirgends neu hin und Kein Modell benennt nur dich"),
                SettingKind.Choice, Options: SpeakerNameSettings.Backends, Presets: Named(SpeakerNameSettings.Backends, BackendName),
                Place: SettingPlace.FileOnly),
            new("speaker_names.model",
                T("Claude model for names", "Claude-Modell für Namen"),
                T("A smaller model finds names faster and cheaper", "Ein kleineres Modell findet Namen schneller und günstiger"),
                SettingKind.Text, DescribedAs: T("the summary's model", "das Modell der Zusammenfassung"), EmptyMeans: "",
                Presets: [new("", T("Same as the summary", "Wie die Zusammenfassung")), .. ClaudeModelOptions],
                Place: SettingPlace.FileOnly),
            new("speaker_names.teams_captions",
                T("Names from Teams captions", "Namen aus Teams-Untertiteln"),
                T("With live captions on in Teams the transcript names everyone on the call",
                  "Mit Live-Untertiteln in Teams nennt das Transkript alle im Call beim Namen"),
                SettingKind.Toggle, Place: SettingPlace.Notes),
        ], "names"),

        // Set on the Storage tab, which can browse for a folder and list the
        // OneNote sections; as typed text they would be names to get exactly right.
        new(T("Storage", "Ablage"),
        [
            new("recordings_dir",
                T("Recordings folder", "Aufnahmeordner"),
                T("All recordings and transcripts are kept here", "Hier liegen alle Aufnahmen und Transkripte"),
                SettingKind.Text, AskedInSetup: true),
            new("keep_audio",
                T("Audio file retention", "Aufbewahrung der Tondatei"),
                T("The recording stays saved next to the transcript for listening again",
                  "Die Aufnahme bleibt neben dem Transkript zum Nachhören gespeichert"),
                SettingKind.Toggle, AskedInSetup: true),
            new("export.folder",
                T("Transcript folder", "Ablageordner für Transkripte"),
                T("A copy of each transcript lands in a folder of your choice, such as a Teams folder",
                  "Eine Kopie jedes Transkripts landet in einem Ordner deiner Wahl, etwa einem Teams-Ordner"),
                SettingKind.Text, DescribedAs: T("off", "aus"), AskedInSetup: true),
            new("export.summary_folder",
                T("Summary folder", "Ablageordner für Zusammenfassungen"),
                T("A copy of each summary lands here, or in the transcript folder when none is chosen",
                  "Eine Kopie jeder Zusammenfassung landet hier, ohne eigene Wahl im Ablageordner für Transkripte"),
                SettingKind.Text, DescribedAs: T("the transcript folder", "der Ablageordner für Transkripte"), AskedInSetup: true),
            new("export.onenote",
                T("OneNote page per meeting", "OneNote-Seite pro Meeting"),
                T("Each meeting gets its own page in your OneNote notebook", "Jedes Meeting bekommt eine eigene Seite in deinem OneNote-Notizbuch"),
                SettingKind.Toggle, AskedInSetup: true),
            new("export.onenote_section",
                T("OneNote section", "OneNote-Abschnitt"),
                T("Meeting pages appear in this OneNote section", "In diesem OneNote-Abschnitt erscheinen die Meeting-Seiten"),
                SettingKind.Text, DescribedAs: T("none chosen", "keiner gewählt"), AskedInSetup: true),
        ], "storage"),

        new(T("Statistics", "Statistik"),
        [
            // Shown in no window: kritzel sends no statistics whatever it says.
            // It stays described so an older config file that has it is read
            // without a complaint about an unknown value.
            new("analytics",
                T("Usage statistics", "Nutzungsstatistik"),
                T("kritzel sends no statistics either way", "kritzel sendet so oder so keine Statistik"),
                SettingKind.Toggle, Place: SettingPlace.FileOnly),
        ], "statistics"),
    ];

    /// <summary>
    /// What the list under "Advanced" draws: the settings no hand-built form
    /// asks and that belong to neither the notes page nor the file alone. An
    /// emptied section goes with its heading.
    /// </summary>
    public static IReadOnlyList<SettingSection> AdvancedSections => Placed(SettingPlace.Advanced);

    /// <summary>What the notes page draws below its service cards, in the same way.</summary>
    public static IReadOnlyList<SettingSection> NotesSections => Placed(SettingPlace.Notes);

    /// <summary>The settings only config.json sets, still read and obeyed.</summary>
    public static IEnumerable<SettingEntry> FileOnlyEntries => Entries.Where(entry => entry.Place == SettingPlace.FileOnly);

    private static IReadOnlyList<SettingSection> Placed(SettingPlace place) =>
        Sections.Select(section => section with { Entries = section.Entries.Where(entry => !entry.AskedInSetup && entry.Place == place).ToArray() })
            .Where(section => section.Entries.Count > 0)
            .ToArray();

    public static IEnumerable<SettingEntry> Entries => Sections.SelectMany(section => section.Entries);

    public static SettingEntry? Find(string path) => Entries.FirstOrDefault(entry => entry.Path == path);

    /// <summary>
    /// The switch a setting only matters under, or null: the delays of automatic
    /// recording do nothing while it is off, and a window that let them be edited
    /// then said they would. The settings windows grey these out with the switch.
    /// </summary>
    public static string? Governor(string path) => path switch
    {
        "auto_record.enabled" or "transcription.enabled" or "summary.enabled" or "speaker_names.enabled" => null,
        "meeting_prompts.start_if_unanswered" => "meeting_prompts.ask_before_recording",
        // A question before a call is a question about automatic recording.
        "meeting_prompts.ask_before_recording" => "auto_record.enabled",
        // The ceiling holds for every recording, the ones started by hand too,
        // so it stays editable with automatic recording off.
        "auto_record.max_duration_minutes" => null,
        "export.onenote_section" => "export.onenote",
        "speaker_names.backend" or "speaker_names.model" or "speaker_names.teams_captions" => "speaker_names.enabled",
        _ when path.StartsWith("auto_record.", StringComparison.Ordinal) => "auto_record.enabled",
        _ when path.StartsWith("transcription.", StringComparison.Ordinal)
               || path is "live_transcription.enabled" or "transcript_echo_filter" => "transcription.enabled",
        _ when path.StartsWith("summary.", StringComparison.Ordinal) => "summary.enabled",
        _ => null,
    };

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
        var presets = entry.Presets ?? [];
        var fallback = DefaultFor(entry.Path, homeDirectory)?.ToString() ?? entry.EmptyMeans ?? "";
        JsonNode? Store(string value)
        {
            if (value == fallback || value == entry.EmptyMeans) return null;
            return entry.Kind == SettingKind.Number && int.TryParse(value, out var number)
                ? JsonValue.Create(number)
                : JsonValue.Create(value);
        }
        var items = presets.Select(preset => new SettingMenuItem(Store(preset.Value), preset.Value,
            preset.Value == fallback ? preset.Label + T(" (default)", " (Standard)") : preset.Label)).ToList();
        var value = current?.ToString() is { Length: > 0 } text ? text : fallback;
        var selected = items.FindIndex(item => item.Value == value);
        if (selected < 0)
        {
            var shown = entry.Unit is { } unit ? $"{value} {unit}" : value;
            items.Add(new SettingMenuItem(Store(value), value, T($"Own value: {shown}", $"Eigener Wert: {shown}")));
            selected = items.Count - 1;
        }
        return (items, selected);
    }

    private static IReadOnlyList<SettingOption> Named(IEnumerable<string> values, Func<string, string> name) =>
        values.Select(value => new SettingOption(value, name(value))).ToArray();

    private static IReadOnlyList<SettingOption> Seconds(params int[] values) =>
        Named(values.Select(value => value.ToString()), value => value == "0" ? T("none", "keine") : T($"{value} seconds", $"{value} Sekunden"));

    private static IReadOnlyList<SettingOption> Minutes(params int[] values) =>
        Named(values.Select(value => value.ToString()), value => T($"{value} minutes", $"{value} Minuten"));

    private static IReadOnlyList<SettingOption> Hours(params int[] hours) =>
        Named(hours.Select(hour => (hour * 60).ToString()), value =>
        {
            var hour = int.Parse(value) / 60;
            return hour == 1 ? T("1 hour", "1 Stunde") : T($"{hour} hours", $"{hour} Stunden");
        });

    /// <summary>The Claude models by the names Anthropic gives them, with what each is for.</summary>
    public static IReadOnlyList<SettingOption> ClaudeModelOptions => Named(SummarySettings.ClaudeModels, id => id switch
    {
        "claude-opus-5-5" => "Claude Opus 5.5",
        "claude-sonnet-5-5" => T("Claude Sonnet 5.5, faster and cheaper", "Claude Sonnet 5.5, schneller und günstiger"),
        "claude-haiku-5-5" => T("Claude Haiku 5.5, fastest and cheapest", "Claude Haiku 5.5, am schnellsten und günstigsten"),
        "claude-fable-5-2" => T("Claude Fable 5.2, most capable and most expensive", "Claude Fable 5.2, am stärksten und teuersten"),
        _ => id,
    });

    public static IReadOnlyList<SettingOption> EffortOptions => Named(SummarySettings.Efforts, effort => effort switch
    {
        "low" => T("Low", "Niedrig"),
        "medium" => T("Medium", "Mittel"),
        "high" => T("High", "Hoch"),
        "xhigh" => T("Very high", "Sehr hoch"),
        _ => T("Maximum", "Maximum"),
    });

    /// <summary>Where a pass may send a meeting, in words; the stored names stay those of the macOS config.</summary>
    private static string BackendName(string backend) => backend switch
    {
        "auto" => T("Automatic", "Automatisch"),
        "summary" => T("Same as the summary", "Wie die Zusammenfassung"),
        "claude-cli" => T("Claude Code (subscription)", "Claude Code (Abo)"),
        "anthropic-api" => T("Anthropic API key", "Anthropic API-Schlüssel"),
        "codex-cli" => T("Codex (subscription)", "Codex (Abo)"),
        "openai-api" => T("OpenAI API key", "OpenAI API-Schlüssel"),
        "ollama" => T("Ollama (on this computer)", "Ollama (lokal)"),
        "none" => T("No model", "Kein Modell"),
        _ => backend,
    };

    private static string EngineName(string engine) => engine switch
    {
        "auto" => T("Automatic, cloud with a key", "Automatisch, Cloud mit Schlüssel"),
        "assemblyai" => "AssemblyAI (Cloud)",
        "openai" => "OpenAI (Cloud)",
        "elevenlabs" => "ElevenLabs (Cloud)",
        "parakeet" => T("Parakeet (on this computer)", "Parakeet (lokal)"),
        "whisper" => T("Whisper (on this computer)", "Whisper (lokal)"),
        "gigaam" => T("GigaAM, Russian (on this computer)", "GigaAM, Russisch (lokal)"),
        _ => engine,
    };

    /// <summary>The default in words, for the grey of an empty field.</summary>
    public static string DescribeDefault(SettingEntry entry, string homeDirectory)
    {
        if (entry.Example is { } example) return T($"e.g. {example}", $"z. B. {example}");
        if (entry.DescribedAs is { } words) return words;
        var value = DefaultFor(entry.Path, homeDirectory);
        return entry.Kind switch
        {
            SettingKind.Toggle => value?.GetValue<bool>() == true ? T("on", "an") : T("off", "aus"),
            SettingKind.Number => $"{value} {entry.Unit}",
            SettingKind.List => value is JsonArray array && array.Count > 0
                ? T("known call apps and browsers", "bekannte Call-Apps und Browser")
                : T("empty", "leer"),
            _ => value?.ToString() ?? "",
        };
    }
}
