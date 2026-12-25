using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Recording;

/// <summary>What the others are told: the guest's name, a name for people to give themselves, and a sentence for the chat.</summary>
/// <remarks>The words go to people who cannot check them, so the sentence says only what the settings bear out.</remarks>
public static class GuestNotice
{
    /// <summary>What the guest is called: the name in the settings, or one that says for whom it takes notes.</summary>
    public static string GuestName(string? configured, string? person) =>
        !string.IsNullOrWhiteSpace(configured) ? configured.Trim()
        : string.IsNullOrWhiteSpace(person) ? T("kritzel-Bot - notes", "kritzel-Bot - Notizen")
        : T($"kritzel-Bot - notes for {person.Trim()}", $"kritzel-Bot - Notizen für {person.Trim()}");

    /// <summary>The name with only what Teams accepts in one: letters, digits, spaces and <c>- ' . _ @</c>. It refuses brackets, for one.</summary>
    public static string ForTeams(string name)
    {
        var kept = new string([.. name.Select(letter => char.IsLetterOrDigit(letter) || "-'._@".Contains(letter) ? letter : ' ')]);
        kept = string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return kept.Length > 0 ? kept : "kritzel";
    }

    /// <summary>For somebody who has no guest: their own name in the call, with the notice behind it.</summary>
    public static string OwnName(string? person) =>
        string.IsNullOrWhiteSpace(person) ? T("(kritzel is taking notes)", "(kritzel schreibt mit)")
        : T($"{person.Trim()} (kritzel is taking notes)", $"{person.Trim()} (kritzel schreibt mit)");

    /// <summary>
    /// The sentence for the chat. "The text stays on my computer" and "an AI
    /// service helps" are each said only when they are so. Copies in another
    /// folder or in OneNote, and a command of the user's own, may take the text
    /// elsewhere without any AI service, so then it says neither.
    /// </summary>
    public static string ChatSentence(AppSettings settings) =>
        UsesService(settings)
            ? T("I'm taking notes with kritzel using an AI service. Is that okay for everyone?",
                "Ich lasse kritzel mit einem KI-Dienst mitschreiben. Ist das für alle okay?")
        : MayBeCopied(settings)
            ? T("I'm taking notes with kritzel. Is that okay for everyone?",
                "Ich lasse kritzel mitschreiben. Ist das für alle okay?")
        : T("I'm taking notes locally with kritzel on my PC. Is that okay for everyone?",
            "Ich lasse kritzel lokal auf meinem PC mitschreiben. Ist das für alle okay?");

    /// <summary>Whether sound or words may reach a service away from this computer. <c>auto</c> may, so it counts.</summary>
    private static bool UsesService(AppSettings settings) =>
        settings.Transcription.Enabled && !TranscriptionSettings.LocalEngines.Contains(settings.Transcription.Engine)
        || Enum.GetValues<EgressPurpose>().Any(purpose => MeetingEgress.Route(purpose, settings) is { } route && !StaysHere(route, settings));

    private static bool StaysHere(EgressRoute route, AppSettings settings) =>
        route.Preference == "ollama"
        // Ollama's own cloud models are asked through the same local address and are named "…-cloud" or "…:cloud".
        && !settings.Summary.OllamaModel.EndsWith("cloud", StringComparison.OrdinalIgnoreCase)
        && Uri.TryCreate(settings.Summary.OllamaBaseUrl, UriKind.Absolute, out var server)
        && KeyRouting.IsLocal(server);

    private static bool MayBeCopied(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.Export.Folder)
        || settings.Export.SummaryTarget is not null
        || settings.Export.OneNote
        || settings.OnStop is not null
        || InOneDrive(settings.RecordingsDirectory);

    /// <summary>A recordings folder inside OneDrive travels to it, though no setting of kritzel's says so.</summary>
    private static bool InOneDrive(string directory) =>
        directory.StartsWith(@"\\", StringComparison.Ordinal)
        || new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" }
            .Select(Environment.GetEnvironmentVariable)
            .Any(root => !string.IsNullOrWhiteSpace(root)
                && (directory + Path.DirectorySeparatorChar).StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
}
