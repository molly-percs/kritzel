using System.IO;
using Kritzel.Core.Captions;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

namespace Kritzel.App;

/// <summary>
/// The step after transcription that gives the call side its names: from the
/// bot, which heard in the call who spoke, else from the captions Teams showed.
/// It runs before the transcript is first written, so the first transcript.md
/// already carries the names, and it records in speakers.json where they came
/// from, which is what keeps the language model from being asked about these
/// speakers again.
/// </summary>
public static class TeamsCaptionNaming
{
    /// <summary>On its own switch: these names come from Teams itself and need no language model, so they work with name guessing off too.</summary>
    public static bool Enabled(AppSettings settings) => settings.SpeakerNames.TeamsCaptions;

    /// <summary>The transcript with its names, or as it came when neither the bot nor the captions left anything clear.</summary>
    public static CaptionNaming Apply(string directory, TranscriptDocument transcript, IReadOnlyDictionary<string, string> existingNames, AppSettings settings)
    {
        var unchanged = new CaptionNaming(transcript, new Dictionary<string, string>());
        try
        {
            // Whoever brought the bot in wants its names, so there is no switch for them.
            var heard = CaptionSpeakerNames.Apply(transcript, SpeakingLog.Read(directory), AttendeeNames.Read(directory), existingNames,
                SpeakerNamingService.OwnName(settings));
            if (heard.Changed) return heard;
            if (!Enabled(settings)) return unchanged;
            var timeline = SpeakerTimeline.Build(CaptionLog.Read(directory));
            if (timeline.Lines.Count == 0) return unchanged;
            return CaptionSpeakerNames.Apply(transcript, timeline, AttendeeNames.Read(directory), existingNames,
                SpeakerNamingService.OwnName(settings));
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            // Names are a refinement: a log that cannot be read leaves the
            // transcript as the engine wrote it rather than stopping it.
            return unchanged;
        }
    }

    /// <summary>Adds the caption names to speakers.json beside whatever it already holds.</summary>
    public static async Task SaveAsync(string directory, CaptionNaming naming, CancellationToken cancellationToken)
    {
        if (!naming.Changed) return;
        var file = await SpeakerFile.ReadAsync(directory, cancellationToken).ConfigureAwait(false);
        var names = new Dictionary<string, string>(file.Names, StringComparer.Ordinal);
        var sources = new Dictionary<string, string>(file.Sources, StringComparer.Ordinal);
        foreach (var (label, name) in naming.Names)
        {
            if (names.ContainsKey(label)) continue;
            names[label] = name;
            sources[label] = naming.Source;
        }
        await SpeakerFile.WriteAsync(directory, names, sources, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The names to render with: those already known, and the caption names for labels nobody named yet.</summary>
    public static IReadOnlyDictionary<string, string> Merge(IReadOnlyDictionary<string, string> names, CaptionNaming naming)
    {
        if (!naming.Changed) return names;
        var merged = new Dictionary<string, string>(names, StringComparer.Ordinal);
        foreach (var (label, name) in naming.Names) merged.TryAdd(label, name);
        return merged;
    }
}
