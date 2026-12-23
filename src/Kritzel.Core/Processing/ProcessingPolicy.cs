using Kritzel.Core.Configuration;

namespace Kritzel.Core.Processing;

/// <summary>Which engines one session's transcription may use, in order.</summary>
/// <param name="Cloud">The cloud service to try first, or null.</param>
/// <param name="Local">The local model to use, alone or when the cloud cannot be reached.</param>
/// <param name="Missing">When nothing is usable, what is missing — a key or a model — in the person's words.</param>
public sealed record EnginePlan(string? Cloud, string? Local, string? Missing)
{
    public bool Usable => Cloud is not null || Local is not null;
}

public static class EngineResolver
{
    /// <summary>
    /// The plan for one session. <paramref name="engine"/> is the session's own
    /// choice when somebody asked to re-transcribe it with a particular engine,
    /// and the setting otherwise: a queue draining in the background never
    /// substitutes its own engine for the one a session asked for. A named cloud
    /// engine never falls back to this computer and the local one never uploads,
    /// only <c>auto</c> has both.
    /// </summary>
    public static EnginePlan Plan(
        string engine,
        string cloudProvider,
        Func<string, bool> hasKey,
        Func<string, bool> localReady)
    {
        if (TranscriptionSettings.CloudEngines.Contains(engine))
            return hasKey(engine) ? new(engine, null, null) : new(null, null, MissingKey(engine));
        if (TranscriptionSettings.LocalEngines.Contains(engine))
            return localReady(engine) ? new(null, engine, null) : new(null, null, MissingModel);

        var cloud = hasKey(cloudProvider) ? cloudProvider : null;
        var local = localReady(TranscriptionSettings.OnThisComputer) ? TranscriptionSettings.OnThisComputer : null;
        return cloud is null && local is null
            ? new(null, null, Localization.Localized.T(
                "Settings needs a speech model or a cloud key",
                "In den Einstellungen fehlt noch das Sprachmodell oder ein Cloud-Schlüssel"))
            : new(cloud, local, null);
    }

    public static string DisplayName(string engine) => engine switch
    {
        "assemblyai" => "AssemblyAI",
        "openai" => "OpenAI",
        "elevenlabs" => "ElevenLabs",
        "parakeet" => "Parakeet v3",
        _ => engine,
    };

    private static string MissingKey(string engine) => Localization.Localized.T(
        $"{DisplayName(engine)} needs a key from Settings",
        $"{DisplayName(engine)} braucht einen Schlüssel aus den Einstellungen");

    private static string MissingModel => Localization.Localized.T(
        "The speech model still has to be downloaded in Settings",
        "Das Sprachmodell muss noch in den Einstellungen geladen werden");
}

public static class SpeakerNameValidator
{
    public static bool Accept(string confidence, string quote, string transcript)
    {
        if (!confidence.Equals("high", StringComparison.OrdinalIgnoreCase)) return false;
        if (quote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 2) return false;
        return transcript.Contains(quote, StringComparison.OrdinalIgnoreCase);
    }
}

public static class SummaryChunker
{
    public static IReadOnlyList<string> Split(string text, int maximumCharacters = 60_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCharacters, 1);
        if (text.Length <= maximumCharacters) return [text];
        var chunks = new List<string>();
        var position = 0;
        while (position < text.Length)
        {
            var length = Math.Min(maximumCharacters, text.Length - position);
            if (position + length < text.Length)
            {
                var newline = text.LastIndexOf('\n', position + length - 1, length);
                if (newline >= position) length = newline - position + 1;
            }
            chunks.Add(text.Substring(position, length));
            position += length;
        }
        return chunks;
    }
}
