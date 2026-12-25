namespace Kritzel.Core.Captions;

/// <summary>
/// Puts the people the bot heard onto the call side of a transcript, by time
/// alone. A segment gets a name when one person clearly had it to themselves;
/// where two talked at once it keeps its label, and the voice as a whole decides
/// (<see cref="CaptionSpeakerNames"/>): a wrong name in the minutes does more
/// harm than none.
/// </summary>
public static class SpeakingAlignment
{
    /// <summary>How far the bot's sound may be off this computer's. Both come from the same call, over two connections.</summary>
    private const long MaxShiftMs = 1500;
    private const long ShiftStepMs = 250;
    /// <summary>Less than this is a cough, or the edge of the turn before.</summary>
    private const long LeastMs = 300;
    private const double LeastShare = 0.4;
    private const long OwnMs = 5000;

    public static AlignmentResult Align(IReadOnlyList<AlignmentSegment> segments, IReadOnlyList<SpeakingTurn> turns, Func<string?, bool> isCallSide, string? ownName = null)
    {
        var shift = EstimateShift(segments, turns, isCallSide);
        var moved = turns.Select(turn => turn with { From = turn.From - shift, To = turn.To - shift }).ToArray();
        var own = OwnSpeakers(segments, moved, isCallSide, ownName);
        var others = moved.Where(turn => !own.Contains(turn.Speaker)).ToArray();
        var named = others.Where(turn => turn.Name is not null).ToLookup(turn => turn.Speaker, turn => turn.Name!);
        var aligned = segments.Select((segment, index) =>
        {
            var speaker = isCallSide(segment.Speaker) ? Decide(segment, others) : null;
            return new AlignedSegment(segment.StartMs, segment.EndMs, segment.Text, segment.Speaker,
                speaker is null ? null : named[speaker].FirstOrDefault(), index);
        }).ToArray();
        return new AlignmentResult(aligned, shift, own);
    }

    /// <summary>The speaker who had this segment, or null. Somebody whose name is unknown can have it too, and then nobody else does.</summary>
    private static string? Decide(AlignmentSegment segment, IReadOnlyList<SpeakingTurn> turns)
    {
        var end = Math.Max(segment.EndMs, segment.StartMs + 500);
        var alone = Alone(turns, segment.StartMs, end);
        if (alone.Count == 0) return null;
        var ranked = alone.OrderByDescending(entry => entry.Value).ToArray();
        var second = ranked.Length > 1 ? ranked[1].Value : 0;
        return ranked[0].Value >= Math.Max(LeastMs, (end - segment.StartMs) * LeastShare) && ranked[0].Value >= 2 * second ? ranked[0].Key : null;
    }

    /// <summary>For each speaker, how long nobody else was heard between the two moments.</summary>
    private static Dictionary<string, long> Alone(IReadOnlyList<SpeakingTurn> turns, long start, long end)
    {
        var here = turns.Where(turn => turn.From < end && turn.To > start).ToArray();
        var edges = here.SelectMany(turn => new[] { Math.Max(turn.From, start), Math.Min(turn.To, end) }).Distinct().Order().ToArray();
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var index = 1; index < edges.Length; index++)
        {
            var (from, to) = (edges[index - 1], edges[index]);
            var speakers = here.Where(turn => turn.From < to && turn.To > from).Select(turn => turn.Speaker).Distinct(StringComparer.Ordinal).ToArray();
            if (speakers.Length == 1) result[speakers[0]] = result.GetValueOrDefault(speakers[0]) + to - from;
        }
        return result;
    }

    /// <summary>The shift at which the bot heard somebody during most of what was said. A tie goes to the smallest.</summary>
    private static long EstimateShift(IReadOnlyList<AlignmentSegment> segments, IReadOnlyList<SpeakingTurn> turns, Func<string?, bool> isCallSide)
    {
        var spoken = segments.Where(segment => isCallSide(segment.Speaker)).ToArray();
        var heard = Union(turns);
        if (spoken.Length == 0 || heard.Count == 0) return 0;
        long best = 0, most = -1;
        for (var step = 0L; step <= MaxShiftMs; step += ShiftStepMs)
            foreach (var shift in step == 0 ? new[] { 0L } : [step, -step])
            {
                var shared = 0L;
                var next = 0;
                foreach (var segment in spoken.OrderBy(segment => segment.StartMs))
                {
                    while (next < heard.Count && heard[next].To - shift <= segment.StartMs) next++;
                    for (var index = next; index < heard.Count && heard[index].From - shift < segment.EndMs; index++)
                        shared += Math.Max(0, Math.Min(segment.EndMs, heard[index].To - shift) - Math.Max(segment.StartMs, heard[index].From - shift));
                }
                // The edges of every turn are a quarter of a second rough, so a little more is no reason to move.
                if (shared > most * 1.01 + 1) (best, most) = (shift, shared);
            }
        return best;
    }

    private static List<(long From, long To)> Union(IReadOnlyList<SpeakingTurn> turns)
    {
        var union = new List<(long From, long To)>();
        foreach (var turn in turns.OrderBy(turn => turn.From))
        {
            if (union.Count > 0 && turn.From <= union[^1].To) union[^1] = (union[^1].From, Math.Max(union[^1].To, turn.To));
            else union.Add((turn.From, turn.To));
        }
        return union;
    }

    /// <summary>
    /// The bot hears the person recording too. Their words are on the
    /// microphone's side already. They are known by name, else by having been
    /// heard while the microphone's side spoke and hardly otherwise.
    /// </summary>
    private static HashSet<string> OwnSpeakers(IReadOnlyList<AlignmentSegment> segments, IReadOnlyList<SpeakingTurn> turns, Func<string?, bool> isCallSide, string? ownName)
    {
        var own = turns.Where(turn => ownName is not null && turn.Name is not null && AttendeeNames.SamePerson(turn.Name, ownName))
            .Select(turn => turn.Speaker).ToHashSet(StringComparer.Ordinal);
        if (own.Count > 0) return own;
        var mine = new Dictionary<string, long>(StringComparer.Ordinal);
        var theirs = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var segment in segments.Where(segment => segment.Speaker is not null))
        {
            var side = isCallSide(segment.Speaker) ? theirs : mine;
            foreach (var (speaker, time) in Alone(turns, segment.StartMs, segment.EndMs)) side[speaker] = side.GetValueOrDefault(speaker) + time;
        }
        foreach (var (speaker, time) in mine)
            if (time >= OwnMs && time >= 3 * theirs.GetValueOrDefault(speaker)) own.Add(speaker);
        return own;
    }
}
