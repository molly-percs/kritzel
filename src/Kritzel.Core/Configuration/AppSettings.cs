using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kritzel.Core.Configuration;

/// <summary>
/// Everything in <c>config.json</c>. Most of it is set in no window: the
/// defaults suit nearly everybody, and the README lists the keys.
/// </summary>
public sealed class AppSettings
{
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [JsonPropertyName("recordings_dir")]
    public string RecordingsDirectory { get; set; } = string.Empty;

    [JsonPropertyName("keep_audio")]
    public bool KeepAudio { get; set; }

    [JsonPropertyName("interface_language")]
    public string InterfaceLanguage { get; set; } = "en";

    /// <summary><c>system</c>, <c>light</c> or <c>dark</c>.</summary>
    [JsonPropertyName("appearance")]
    public string Appearance { get; set; } = "system";

    [JsonPropertyName("user_name")]
    public string? UserName { get; set; }

    /// <summary><c>app</c>: only the call app's process tree. <c>all</c>: everything Windows plays.</summary>
    [JsonPropertyName("system_audio")]
    public string SystemAudio { get; set; } = "app";

    [JsonPropertyName("auto_record")]
    public AutoRecordSettings AutoRecord { get; set; } = new();

    [JsonPropertyName("meeting_prompts")]
    public MeetingPromptSettings MeetingPrompts { get; set; } = new();

    [JsonPropertyName("transcription")]
    public TranscriptionSettings Transcription { get; set; } = new();

    [JsonPropertyName("live_transcription")]
    public LiveTranscriptionSettings LiveTranscription { get; set; } = new();

    [JsonPropertyName("summary")]
    public SummarySettings Summary { get; set; } = new();

    [JsonPropertyName("speaker_names")]
    public SpeakerNameSettings SpeakerNames { get; set; } = new();

    [JsonPropertyName("private_talk")]
    public PrivateTalkSettings PrivateTalk { get; set; } = new();

    [JsonPropertyName("guest")]
    public GuestSettings Guest { get; set; } = new();

    [JsonPropertyName("start_at_login")]
    public bool StartAtLogin { get; set; } = true;

    [JsonPropertyName("tray_icon")]
    public bool TrayIcon { get; set; } = true;

    [JsonPropertyName("taskbar_icon")]
    public bool TaskbarIcon { get; set; } = true;

    [JsonPropertyName("on_stop")]
    public CommandHook? OnStop { get; set; }

    [JsonPropertyName("export")]
    public ExportSettings Export { get; set; } = new();

    [JsonPropertyName("dock")]
    public DockSettings Dock { get; set; } = new();

    [JsonPropertyName("updates")]
    public UpdateSettings Updates { get; set; } = new();

    /// <summary>Everything the file held that no property above reads — kept so a save never drops it.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>
    /// In the home folder rather than in Documents: on most Windows 11 machines
    /// OneDrive backs Documents up, and recordings of meetings should not start
    /// travelling to a cloud nobody chose for them.
    /// </summary>
    public static string DefaultRecordingsDirectory(string homeDirectory) =>
        Path.Combine(homeDirectory, "kritzel");

    public static AppSettings CreateDefault(string homeDirectory) => new()
    {
        RecordingsDirectory = DefaultRecordingsDirectory(homeDirectory),
    };

    /// <summary>
    /// What kritzel runs on when the config file exists and has never been
    /// readable in this process: nothing starts by itself and nothing leaves the
    /// machine, because the file may well say so and nobody can tell.
    /// </summary>
    public static AppSettings CreateConservative(string homeDirectory)
    {
        var settings = CreateDefault(homeDirectory);
        settings.AutoRecord.Enabled = false;
        settings.Transcription.Engine = TranscriptionSettings.OnThisComputer;
        settings.Summary.Backend = "none";
        settings.SpeakerNames.Backend = "none";
        // Told apart on this computer, voices are no reason for caution; a service that reads along is, and so is a guest in the call.
        settings.PrivateTalk.Enabled = false;
        settings.PrivateTalk.Backend = "none";
        settings.Guest.Enabled = false;
        settings.LiveTranscription.Enabled = false;
        settings.OnStop = null;
        return settings;
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
}

public sealed class AutoRecordSettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("start_delay_seconds")]
    public int StartDelaySeconds { get; set; } = 3;

    /// <summary>
    /// Four seconds: long enough that a device switch in mid-call does not end
    /// the recording, short enough that the transcript starts soon after the
    /// call; the 7 s it was made people wait, so it is cut to 60 %.
    /// </summary>
    [JsonPropertyName("stop_delay_seconds")]
    public int StopDelaySeconds { get; set; } = 4;

    [JsonPropertyName("min_duration_seconds")]
    public int MinimumDurationSeconds { get; set; } = 45;

    [JsonPropertyName("silence_stop_minutes")]
    public int SilenceStopMinutes { get; set; } = 10;

    [JsonPropertyName("max_duration_minutes")]
    public int MaximumDurationMinutes { get; set; } = 300;

    [JsonPropertyName("apps")]
    public List<string> CallProcesses { get; set; } = [.. DefaultCallProcesses];

    public static readonly IReadOnlyList<string> DefaultCallProcesses =
    [
        "Zoom.exe",
        "ms-teams.exe",
        "Teams.exe",
        "Telegram.exe",
        "WhatsApp.exe",
        "Discord.exe",
        "WebexHost.exe",
        "CiscoCollabHost.exe",
        "slack.exe",
        "chrome.exe",
        "msedge.exe",
        "firefox.exe",
        "brave.exe",
        "opera.exe",
        "vivaldi.exe",
        "arc.exe",
        "Yandex.exe",
    ];
}

/// <summary>
/// The questions before and after a meeting, in the bar at the screen edge, and the calendar
/// they take a meeting's name from.
/// </summary>
public sealed class MeetingPromptSettings
{
    /// <summary>A call that would start a recording asks first, once a call.</summary>
    [JsonPropertyName("ask_before_recording")]
    public bool AskBeforeRecording { get; set; } = true;

    /// <summary>
    /// What the question before a call means when nobody answers it: the notes
    /// start, or they do not. A Yes or a No always wins over it.
    /// </summary>
    [JsonPropertyName("start_if_unanswered")]
    public bool StartIfUnanswered { get; set; } = true;

    /// <summary>A finished recording asks whether to keep it, and under which name.</summary>
    [JsonPropertyName("ask_after_meeting")]
    public bool AskAfterMeeting { get; set; } = true;

    /// <summary>
    /// Read the appointment a recording falls into from classic Outlook, for its
    /// name. Nothing but the subject and times is read, and nothing leaves the computer.
    /// </summary>
    [JsonPropertyName("outlook_calendar")]
    public bool OutlookCalendar { get; set; } = true;

    /// <summary>
    /// Read the people invited to that appointment from classic Outlook, so their
    /// names are spelled right in the transcript, the summary and the speaker
    /// names. The list stays in the session's folder; only names go to a model.
    /// </summary>
    [JsonPropertyName("outlook_attendees")]
    public bool OutlookAttendees { get; set; } = true;
}

public sealed class TranscriptionSettings
{
    public static readonly IReadOnlyList<string> CloudEngines = ["assemblyai", "openai", "elevenlabs", OwnServer];
    /// <summary>A server of the user's own that speaks OpenAI's transcription interface, as the usual Whisper servers do.</summary>
    public const string OwnServer = "own-server";
    /// <summary>The engine that keeps every recording on this computer.</summary>
    public const string OnThisComputer = "parakeet";
    public static readonly IReadOnlyList<string> LocalEngines = [OnThisComputer];

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// <c>auto</c>: the cloud engine when there is a key and the network answers,
    /// this computer otherwise. A cloud engine's name means that service and
    /// nothing else, <c>parakeet</c> that nothing leaves the machine.
    /// kritzel starts on Parakeet, on this computer: a meeting recorder that
    /// uploads before anybody chose a service would be the wrong surprise.
    /// </summary>
    [JsonPropertyName("engine")]
    public string Engine { get; set; } = OnThisComputer;

    [JsonPropertyName("cloud")]
    public string Cloud { get; set; } = "assemblyai";

    [JsonPropertyName("language")]
    public string? Language { get; set; }

    /// <summary>
    /// Gives every voice its own label when the transcript is made on this
    /// computer. On from the start, because nothing leaves the computer for it;
    /// it does its work once its model is there. Cloud services tell voices
    /// apart on their own terms.
    /// </summary>
    [JsonPropertyName("tell_voices_apart")]
    public bool TellVoicesApart { get; set; } = true;

    /// <summary>The dictionary's misspellings with the words that take their place in new transcripts; see <see cref="Processing.WordBook"/>.</summary>
    [JsonPropertyName("corrections")]
    public Dictionary<string, string> Corrections { get; set => field = value ?? []; } = [];

    /// <summary>The dictionary's words without a misspelling: what sounds like one of them and is no word becomes it.</summary>
    [JsonPropertyName("words")]
    public List<string> Words { get; set => field = value ?? []; } = [];

    /// <summary>Learns misheard names and terms from what somebody changes in a transcript; see <see cref="Processing.TranscriptEdits"/>.</summary>
    [JsonPropertyName("learn_corrections")]
    public bool LearnCorrections { get; set; } = true;

    [JsonPropertyName("openai")]
    public OpenAiTranscriptionSettings OpenAi { get; set; } = new();

    [JsonPropertyName("assemblyai")]
    public AssemblyAiTranscriptionSettings AssemblyAi { get; set; } = new();

    [JsonPropertyName("own_server")]
    public OwnServerTranscriptionSettings Server { get; set; } = new();
}

public sealed class OwnServerTranscriptionSettings
{
    /// <summary>Up to and with <c>/v1</c>; https, or http on this computer, which a tunnel to the server ends on.</summary>
    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = "";

    /// <summary>Empty: the first speech model the server lists.</summary>
    [JsonPropertyName("model")]
    public string Model { get; set; } = "";
}

public sealed class OpenAiTranscriptionSettings
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = "gpt-4o-transcribe-diarize";
}

public sealed class AssemblyAiTranscriptionSettings
{
    [JsonPropertyName("speech_model")]
    public string? SpeechModel { get; set; }
}

public sealed class LiveTranscriptionSettings
{
    /// <summary>
    /// Transcribe while the call runs, so the transcript is nearly done when it
    /// ends. It yields to everything else on the computer.
    /// </summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class SummarySettings
{
    /// <summary>
    /// The services in the order menus show them: Ollama, which can keep the
    /// transcript on this computer, before the services that read it elsewhere.
    /// The order has no say in which service Automatic tries first.
    /// </summary>
    public static readonly IReadOnlyList<string> Backends =
        ["auto", "ollama", "claude-cli", "anthropic-api", "codex-cli", "openai-api", "gemini-cli", "gemini-api", "none"];

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// <c>none</c> until somebody picks a service. <c>auto</c> takes the first one
    /// set up on the computer, and a Claude Code installed for other work is not a
    /// yes to sending it meetings: <c>auto</c> is a choice like any other.
    /// </summary>
    [JsonPropertyName("backend")]
    public string Backend { get; set; } = "none";

    /// <summary>Whether meetings get a summary at all: switched on, and with a service to write it.</summary>
    [JsonIgnore]
    public bool IsOn => Enabled && Backend != "none";

    [JsonPropertyName("language")]
    public string? Language { get; set; }

    [JsonPropertyName("template")]
    public string? Template { get; set; }

    /// <summary>Whether a client meeting, an interview and a weekly each get a structure of their own.</summary>
    [JsonPropertyName("meeting_types")]
    public bool MeetingTypes { get; set; }

    /// <summary>The Anthropic model, for the API and for the claude CLI once set.</summary>
    [JsonPropertyName("model")]
    public string? Model { get; set; }

    /// <summary>The model of OpenAI's API. Not in the file: <see cref="DefaultOpenAiModel"/>. Empty: nobody has picked one yet.</summary>
    [JsonPropertyName("openai_model")]
    public string? OpenAiModel { get; set; }

    public const string DefaultOpenAiModel = "gpt-5";

    [JsonIgnore]
    public string ApiModel => OpenAiModel ?? DefaultOpenAiModel;

    /// <summary>How hard the model behind OpenAI's API thinks. Not in the file: the request says nothing about it.</summary>
    [JsonPropertyName("openai_effort")]
    public string? OpenAiEffort { get; set; }

    /// <summary>
    /// The model of the ChatGPT subscription, <c>default</c> for the one codex
    /// picks itself. Not in the file: <c>openai_model</c>, which the two shared.
    /// </summary>
    [JsonPropertyName("codex_model")]
    public string? CodexModel { get; set; }

    /// <summary>The API's default says nothing about codex: a ChatGPT sign-in may refuse it.</summary>
    [JsonIgnore]
    public string CodexChoice => CodexModel
        ?? (string.IsNullOrWhiteSpace(OpenAiModel) || OpenAiModel == DefaultOpenAiModel ? Processing.ModelChoices.CodexDefault : OpenAiModel);

    [JsonPropertyName("codex_effort")]
    public string? CodexEffort { get; set; }

    /// <summary>The Gemini model of the subscription, without the effort Antigravity puts behind its name.</summary>
    [JsonPropertyName("gemini_model")]
    public string? GeminiModel { get; set; }

    [JsonPropertyName("gemini_effort")]
    public string? GeminiEffort { get; set; }

    [JsonPropertyName("gemini_api_model")]
    public string? GeminiApiModel { get; set; }

    [JsonPropertyName("gemini_api_effort")]
    public string? GeminiApiEffort { get; set; }

    /// <summary>The model of a server of the user's own. Not in the file: <c>openai_model</c>, which the two shared.</summary>
    [JsonPropertyName("server_model")]
    public string? ServerModel { get; set; }

    [JsonIgnore]
    public string OwnServerModel => ServerModel ?? ApiModel;

    /// <summary><c>ollama</c> when the user's own server was last an Ollama, which has an address and a model of its own.</summary>
    [JsonPropertyName("server")]
    public string? Server { get; set; }

    /// <summary>For each provider <c>subscription</c> or <c>api-key</c>, as last used.</summary>
    [JsonPropertyName("access")]
    public Dictionary<string, string> Access { get; set => field = value ?? []; } = [];

    /// <summary>The models pinned to the top, as <c>provider/model</c>.</summary>
    [JsonPropertyName("favourites")]
    public List<string> Favourites { get; set => field = value ?? []; } = [];

    public SummarySettings Clone() =>
        JsonSerializer.Deserialize<SummarySettings>(JsonSerializer.Serialize(this, AppSettings.JsonOptions), AppSettings.JsonOptions)!;

    [JsonPropertyName("openai_base_url")]
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1";

    [JsonPropertyName("openai_compatible")]
    public bool? OpenAiCompatible { get; set; }

    [JsonIgnore]
    public bool UsesCompatibleOpenAi => OpenAiCompatible ??
        !(Uri.TryCreate(OpenAiBaseUrl, UriKind.Absolute, out var uri) &&
          uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase));

    // Keep the saved custom URL while the official provider is selected. An
    // unconfigured compatible provider must not fall through to OpenAI.
    [JsonIgnore]
    public string EffectiveOpenAiBaseUrl => OpenAiCompatible switch
    {
        false => "https://api.openai.com/v1",
        true when Uri.TryCreate(OpenAiBaseUrl, UriKind.Absolute, out var uri) &&
                  uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase) => "",
        _ => OpenAiBaseUrl,
    };

    [JsonPropertyName("ollama_model")]
    public string OllamaModel { get; set; } = DefaultOllamaModel;

    public const string DefaultOllamaModel = "qwen3:8b";

    [JsonPropertyName("ollama_base_url")]
    public string OllamaBaseUrl { get; set; } = "http://127.0.0.1:11434";

    /// <summary>
    /// Sonnet 5.6 at medium effort: good notes quickly and at half of Opus's price.
    /// Bare model IDs only, never dated snapshots, so a setting keeps working
    /// when Anthropic refreshes the model behind the name.
    /// </summary>
    public const string DefaultAnthropicModel = "claude-sonnet-5-6";

    /// <summary>The Claude models known without asking Anthropic, best default first.</summary>
    public static readonly IReadOnlyList<string> ClaudeModels =
        ["claude-sonnet-5-6", "claude-opus-5-6", "claude-haiku-5-5", "claude-fable-5-2", "claude-sonnet-5-5", "claude-opus-5-5"];

    public static readonly IReadOnlyList<string> Efforts = ["low", "medium", "high", "xhigh", "max"];

    [JsonIgnore]
    public string AnthropicModel => string.IsNullOrWhiteSpace(Model) ? DefaultAnthropicModel : Model;

    /// <summary>
    /// How hard Claude thinks over a note, sent with every request: the API's own
    /// default differs between models, and notes should not change character
    /// when somebody switches model.
    /// </summary>
    [JsonPropertyName("effort")]
    public string Effort { get; set; } = "medium";

    [JsonIgnore]
    public string EffectiveEffort => Effort == Processing.ModelChoices.NoEffort ? "" : Efforts.Contains(Effort) ? Effort : "medium";

    /// <summary>
    /// Copies of files a person added in the settings, kept in the data folder
    /// so they survive the original being moved or deleted.
    /// </summary>
    [JsonPropertyName("context_files")]
    public List<string> ContextFiles { get; set; } = [];

    /// <summary>Folders whose files are read afresh for every summary, so the background stays as current as the folder.</summary>
    [JsonPropertyName("context_folders")]
    public List<string> ContextFolders { get; set; } = [];
}

public sealed class SpeakerNameSettings
{
    /// <summary>The services in menu order, the one on this computer before those elsewhere, as for summaries.</summary>
    public static readonly IReadOnlyList<string> Backends =
        ["summary", "auto", "ollama", "claude-cli", "anthropic-api", "codex-cli", "openai-api", "gemini-cli", "gemini-api", "none"];

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// <c>summary</c> sends the transcript wherever summaries go, and nowhere when
    /// they are off. Anything else is a choice for naming alone; <c>none</c> asks no model.
    /// </summary>
    [JsonPropertyName("backend")]
    public string Backend { get; set; } = "summary";

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    /// <summary>
    /// Reads Teams live captions during a Teams recording for who spoke when.
    /// The captions stay on this computer and only decide names, never text.
    /// Off since 1.4, where the kritzel-Bot hears who speaks. The key was
    /// "teams_captions" and on before, so a stored "true" was nobody's choice.
    /// </summary>
    [JsonPropertyName("live_captions")]
    public bool TeamsCaptions { get; set; }
}

/// <summary>
/// Takes small talk, private matters and gossip out of a transcript. Off until
/// somebody asks for it: a model has to read the whole meeting to find them,
/// and what it takes out is gone for good after midnight.
/// </summary>
public sealed class PrivateTalkSettings
{
    /// <summary>The same choice as for the names of the speakers.</summary>
    public static IReadOnlyList<string> Backends => SpeakerNameSettings.Backends;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>
    /// <c>summary</c> sends the transcript wherever summaries go, and nowhere when
    /// they are off. A service of its own lets Ollama look for the private parts
    /// while a cloud service, which then never sees them, writes the summary.
    /// </summary>
    [JsonPropertyName("backend")]
    public string Backend { get; set; } = "summary";
}

/// <summary>The kritzel-Bot: a visible guest in the call, whose name tells the others that notes are being taken.</summary>
public sealed class GuestSettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>What the guest is called. Empty: the name kritzel makes from the user's own.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

/// <summary>
/// Where a finished transcript is filed besides its session folder. Both run
/// once a meeting, after the transcript is written, and a failure in either is
/// said and leaves the session as it is.
/// </summary>
public sealed class ExportSettings
{
    /// <summary>
    /// A folder the transcript is copied to as "date time name.md". Empty: no copy.
    /// </summary>
    [JsonPropertyName("folder")]
    public string? Folder { get; set; }

    /// <summary>Whether the folders are used. Off, they stay in the file for the day somebody wants copies again.</summary>
    [JsonPropertyName("to_folder")]
    public bool ToFolder { get; set; } = true;

    /// <summary>A page per meeting in OneNote, through the OneNote desktop app on this computer.</summary>
    [JsonPropertyName("onenote")]
    public bool OneNote { get; set; }

    /// <summary>The section the pages go to, by its names: "Notebook › Section group › Section".</summary>
    [JsonPropertyName("onenote_section")]
    public string? OneNoteSection { get; set; }

    /// <summary>
    /// A folder the summary is copied to once it is written, apart from the
    /// transcripts, because the people who read summaries are often not the ones
    /// who want every word. Empty: the transcript folder, so a summary is filed
    /// wherever transcripts are.
    /// </summary>
    [JsonPropertyName("summary_folder")]
    public string? SummaryFolder { get; set; }

    /// <summary>Where a transcript is filed after all, or nowhere.</summary>
    [JsonIgnore]
    public string? TranscriptTarget => ToFolder && !string.IsNullOrWhiteSpace(Folder) ? Folder : null;

    /// <summary>Where a summary is filed after all: its own folder, else the transcript folder, else nowhere.</summary>
    [JsonIgnore]
    public string? SummaryTarget => ToFolder && !string.IsNullOrWhiteSpace(SummaryFolder) ? SummaryFolder : TranscriptTarget;
}

/// <summary>The bar at the right edge of the screen that says what kritzel is doing. Windows only.</summary>
public sealed class DockSettings
{
    /// <summary>
    /// Keeps the bar out of screen sharing and screenshots, so the people on a
    /// call see the shared screen and not that it is being recorded or what the
    /// meeting is called.
    /// </summary>
    [JsonPropertyName("hide_from_screen_share")]
    public bool HideFromScreenShare { get; set; } = true;

    /// <summary>A short tone when a recording starts and stops and when a transcript is done. Off by default: most people hear enough.</summary>
    [JsonPropertyName("sounds")]
    public bool Sounds { get; set; }

    /// <summary>
    /// The tone when a recording starts. Each tone has its own switch because
    /// people who want to hear that a transcript is done often find the start
    /// tone in the middle of a call too much. All three are on by default and
    /// count only while <see cref="Sounds"/> is on, so turning sounds on gives
    /// every tone at once.
    /// </summary>
    [JsonPropertyName("sound_start")]
    public bool SoundStart { get; set; } = true;

    /// <summary>The tone when a recording stops, counted only while <see cref="Sounds"/> is on.</summary>
    [JsonPropertyName("sound_stop")]
    public bool SoundStop { get; set; } = true;

    /// <summary>The tone when a transcript is done, counted only while <see cref="Sounds"/> is on.</summary>
    [JsonPropertyName("sound_done")]
    public bool SoundDone { get; set; } = true;

    /// <summary>
    /// Where the bar's middle stands along its edge (<see cref="Edge"/>), as a
    /// share of the edge's length from 0 to 1 — from the top on the right and
    /// left edges, from the left on the bottom edge: a share and not pixels, so
    /// the place survives a change of screen or scaling. Set by dragging the bar.
    /// </summary>
    [JsonPropertyName("vertical_position")]
    public double VerticalPosition { get; set; } = 0.5;

    /// <summary>
    /// Keeps a thin, quiet strip on the edge while kritzel has nothing to say, so
    /// a recording can be started and kritzel opened from there without the tray.
    /// On by default, so the way in is always where the bar shows up anyway.
    /// </summary>
    [JsonPropertyName("always_visible")]
    public bool AlwaysVisible { get; set; } = true;

    /// <summary>A button on the bar that marks a moment while recording.</summary>
    [JsonPropertyName("remember_button")]
    public bool RememberButton { get; set; }

    /// <summary>
    /// The screen edge the bar is docked to: "right", "left" or "bottom". Set by
    /// pulling the bar off its edge and dropping it on another; the bar opens
    /// inward from whichever edge it is on.
    /// </summary>
    [JsonPropertyName("edge")]
    public string Edge { get; set; } = "right";
}

public sealed class CommandHook
{
    [JsonPropertyName("executable")]
    public string Executable { get; set; } = string.Empty;

    [JsonPropertyName("arguments")]
    public List<string> Arguments { get; set; } = [];
}

/// <summary>Whether new versions are looked for on the project's GitHub releases.</summary>
public sealed class UpdateSettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}
