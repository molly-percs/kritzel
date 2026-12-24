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
    public static PrivateTalkSilences Silences(TranscriptDocument transcript, IReadOnlyList<PrivatePassage> passages) =>
        Silences(Apply(transcript, passages).Segments, passages.Select(passage => new Silence(passage.FromMs, passage.ToMs)));

    /// <summary>The same from a transcript that is cut already, for finishing what a crash interrupted.</summary>
    public static PrivateTalkSilences Silences(IReadOnlyList<TranscriptSegment> kept, IEnumerable<Silence> passages)
    {
        var all = passages.OrderBy(passage => passage.StartMs).ToArray();
        return new PrivateTalkSilences(
            Without(all, kept.Where(line => !SpeakerLabels.IsThem(line.Speaker))),
            Without(all, kept.Where(line => !SpeakerLabels.IsMe(line.Speaker))));
    }

    /// <summary>
    /// The same silences, longer by <paramref name="ms"/> at both ends, for sound
    /// of which nobody knows any more at what time of the transcript it begins.
    /// </summary>
    public static PrivateTalkSilences Widen(PrivateTalkSilences silences, long ms)
    {
        return ms <= 0 ? silences : new PrivateTalkSilences(Wider(silences.Microphone), Wider(silences.Call));

        // Two that now overlap are silenced twice, which changes nothing.
        IReadOnlyList<Silence> Wider(IReadOnlyList<Silence> list) =>
            list.Select(silence => new Silence(Math.Max(0, silence.StartMs - ms), silence.EndMs + ms)).ToArray();
    }

    private static IReadOnlyList<Silence> Without(IReadOnlyList<Silence> passages, IEnumerable<TranscriptSegment> kept)
    {
        var silent = new List<Silence>();
        foreach (var passage in passages)
        {
            // Two passages can overlap in time when a long line runs beside a short one.
            if (silent.Count > 0 && passage.StartMs <= silent[^1].EndMs) silent[^1] = silent[^1] with { EndMs = Math.Max(silent[^1].EndMs, passage.EndMs) };
            else silent.Add(passage);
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
