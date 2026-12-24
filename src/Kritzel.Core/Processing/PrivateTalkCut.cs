namespace Kritzel.Core.Processing;

/// <summary>A stretch of a track that is to be silent.</summary>
public readonly record struct Silence(long StartMs, long EndMs);

/// <summary>What is to be silent on each channel of the kept sound, in order and without overlaps.</summary>
public sealed record PrivateTalkSilences(IReadOnlyList<Silence> Microphone, IReadOnlyList<Silence> Call);

/// <summary>Takes passages out of a transcript, and says where its sound has to be silent for them.</summary>
public static class PrivateTalkCut
{
    /// <summary>The transcript without the passages. They have to come from this very transcript, since they count its lines.</summary>
    public static TranscriptDocument Apply(TranscriptDocument transcript, IReadOnlyList<PrivatePassage> passages) =>
        transcript with { Segments = transcript.Segments.Where((_, index) => !passages.Any(passage => passage.Contains(index + 1))).ToArray() };

    /// <summary>What one passage takes away, for putting it back.</summary>
    public static IReadOnlyList<TranscriptSegment> Removed(TranscriptDocument transcript, PrivatePassage passage) =>
        transcript.Segments.Skip(passage.From - 1).Take(passage.To - passage.From + 1).ToArray();

    /// <remarks>
    /// Both channels are silent for the whole of a passage, whoever spoke: a
    /// laugh or a "hm" never became a line, and the microphone hears the
    /// loudspeakers. Only what stays in the transcript stays audible on its own
    /// channel. A line that belongs to neither side, as in an import, stays on both,
    /// so for one track without sides either list will do.
    /// </remarks>
    public static PrivateTalkSilences Silences(TranscriptDocument transcript, IReadOnlyList<PrivatePassage> passages)
    {
        var kept = Apply(transcript, passages).Segments;
        return new PrivateTalkSilences(
            Without(passages, kept.Where(line => !SpeakerLabels.IsThem(line.Speaker))),
            Without(passages, kept.Where(line => !SpeakerLabels.IsMe(line.Speaker))));
    }

    private static IReadOnlyList<Silence> Without(IReadOnlyList<PrivatePassage> passages, IEnumerable<TranscriptSegment> kept)
    {
        var silent = new List<Silence>();
        foreach (var passage in passages.OrderBy(passage => passage.FromMs))
        {
            // Two passages can overlap in time when a long line runs beside a short one.
            if (silent.Count > 0 && passage.FromMs <= silent[^1].EndMs) silent[^1] = silent[^1] with { EndMs = Math.Max(silent[^1].EndMs, passage.ToMs) };
            else silent.Add(new Silence(passage.FromMs, passage.ToMs));
        }
        foreach (var line in kept)
            silent = silent.SelectMany(stretch => new[]
            {
                stretch with { EndMs = Math.Min(stretch.EndMs, line.StartMs) },
                stretch with { StartMs = Math.Max(stretch.StartMs, line.EndMs) },
            }).Where(stretch => stretch.EndMs > stretch.StartMs).ToList();
        return silent;
    }
}
