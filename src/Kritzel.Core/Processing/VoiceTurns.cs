namespace Kritzel.Core.Processing;

/// <summary>A stretch in which one voice is heard, timed from the start of its track. Turns of different voices may overlap.</summary>
public readonly record struct VoiceTurn(long StartMs, long EndMs, int Voice);

/// <summary>
/// The numbers that decide when a voice counts, in one place because they are
/// judgements: chosen on test recordings, and to be changed together.
/// </summary>
public sealed record VoiceRules
{
    public static VoiceRules Default { get; } = new();

    /// <summary>A word outside every turn still belongs to one that is this close; the turns begin and end a little off the words.</summary>
    public long NearMs { get; init; } = 250;

    /// <summary>Within a sentence, another voice counts from this many words on, or from <see cref="RunMs"/>. Less is a slip of the model.</summary>
    public int RunWords { get; init; } = 3;
    public long RunMs { get; init; } = 800;

    /// <summary>A voice with less to say than this in the whole recording is taken for a piece of another one.</summary>
    public long VoiceMs { get; init; } = 5_000;

    /// <summary>
    /// What the second person at the microphone has to say, in time and as a
    /// share of that side, before the side is split. Nearly everybody sits there
    /// alone, and "me B" for a cough or for the loudspeakers would be a riddle.
    /// </summary>
    public long RoomMs { get; init; } = 10_000;
    public double RoomShare { get; init; } = 0.05;

    /// <summary>
    /// When the captions name a whole voice and not only the lines they are sure
    /// of: this many lines, this long together, and this share of them one person's.
    /// </summary>
    public int CaptionLines { get; init; } = 2;
    public long CaptionMs { get; init; } = 10_000;
    public double CaptionShare { get; init; } = 0.8;
}

/// <summary>Puts the words of one side to the voices heard on it.</summary>
public static class VoiceTurns
{
    /// <summary>
    /// The voice of every word, or null when nothing is known about any of them.
    /// </summary>
    public static IReadOnlyList<int>? PerWord(IReadOnlyList<TimedWord> words, IReadOnlyList<VoiceTurn>? turns, VoiceRules rules)
    {
        if (turns is null || Heard(words, turns, rules) is not { } voices) return null;
        for (var from = 0; from < words.Count;)
        {
            var to = from;
            while (to + 1 < words.Count && !TimedWords.Parts(words[to], words[to + 1])) to++;
            Smooth(words, voices, from, to, rules);
            from = to + 1;
        }
        Fold(words, voices, rules);
        return voices;
    }

    /// <summary>Each word to the voice whose turns cover most of it, or else to its neighbour's.</summary>
    private static int[]? Heard(IReadOnlyList<TimedWord> words, IReadOnlyList<VoiceTurn> turns, VoiceRules rules)
    {
        var tracks = turns.Where(turn => turn.EndMs > turn.StartMs).GroupBy(turn => turn.Voice).OrderBy(group => group.Key)
            .Select(group => (Voice: group.Key, Turns: Joined(group))).ToArray();
        var found = new int?[words.Count];
        for (var index = 0; index < words.Count; index++)
        {
            var before = index > 0 ? found[index - 1] : null;
            var best = -rules.NearMs - 1;
            foreach (var (voice, own) in tracks)
            {
                var close = Closeness(own, words[index].StartMs, Math.Max(words[index].EndMs, words[index].StartMs + 1));
                // Two at once and equally close: whoever was speaking goes on.
                if (close > best || close == best && voice == before && close >= -rules.NearMs) (best, found[index]) = (close, voice);
            }
        }
        for (var index = 1; index < words.Count; index++)
            if (words[index].StartMs - words[index - 1].EndMs <= TimedWords.PauseMs) found[index] ??= found[index - 1];
        for (var index = words.Count - 2; index >= 0; index--) found[index] ??= found[index + 1];
        for (var index = 1; index < words.Count; index++) found[index] ??= found[index - 1];
        return found.Length == 0 || found[0] is null ? null : found.Select(voice => voice!.Value).ToArray();
    }

    /// <summary>The turns of one voice in order, those that touch or overlap made one.</summary>
    private static List<VoiceTurn> Joined(IEnumerable<VoiceTurn> turns)
    {
        var result = new List<VoiceTurn>();
        foreach (var turn in turns.OrderBy(turn => turn.StartMs))
        {
            if (result.Count > 0 && turn.StartMs <= result[^1].EndMs) result[^1] = result[^1] with { EndMs = Math.Max(result[^1].EndMs, turn.EndMs) };
            else result.Add(turn);
        }
        return result;
    }

    /// <summary>How many milliseconds of a word one voice covers; if none, how far away it is, as a negative number.</summary>
    private static long Closeness(List<VoiceTurn> turns, long start, long end)
    {
        var (low, high) = (0, turns.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (turns[middle].EndMs > start) high = middle;
            else low = middle + 1;
        }
        long covered = 0;
        for (var index = low; index < turns.Count && turns[index].StartMs < end; index++)
            covered += Math.Min(end, turns[index].EndMs) - Math.Max(start, turns[index].StartMs);
        if (covered > 0) return covered;
        return -Math.Min(low < turns.Count ? turns[low].StartMs - end : long.MaxValue, low > 0 ? start - turns[low - 1].EndMs : long.MaxValue);
    }

    private readonly record struct Run(int From, int To, int Voice);

    /// <summary>
    /// Within one sentence, a voice heard only for a word or two joins the voice
    /// around it, the shortest first. A sentence that is short as a whole keeps
    /// its voice: "Ja, genau." is what people do say in between.
    /// </summary>
    private static void Smooth(IReadOnlyList<TimedWord> words, int[] voices, int from, int to, VoiceRules rules)
    {
        var runs = new List<Run>();
        for (var index = from; index <= to; index++)
        {
            if (runs.Count > 0 && runs[^1].Voice == voices[index]) runs[^1] = runs[^1] with { To = index };
            else runs.Add(new Run(index, index, voices[index]));
        }
        long Length(Run run) => words[run.To].EndMs - words[run.From].StartMs;
        while (runs.Count > 1)
        {
            var at = -1;
            for (var index = 0; index < runs.Count; index++)
                if (runs[index].To - runs[index].From + 1 < rules.RunWords && Length(runs[index]) < rules.RunMs
                    && (at < 0 || Length(runs[index]) < Length(runs[at]))) at = index;
            if (at < 0) break;
            var voice = at == 0 ? runs[1].Voice
                : at + 1 == runs.Count || Length(runs[at - 1]) >= Length(runs[at + 1]) ? runs[at - 1].Voice : runs[at + 1].Voice;
            runs[at] = runs[at] with { Voice = voice };
            if (at + 1 < runs.Count && runs[at + 1].Voice == voice)
            {
                runs[at] = runs[at] with { To = runs[at + 1].To };
                runs.RemoveAt(at + 1);
            }
            if (at > 0 && runs[at - 1].Voice == voice)
            {
                runs[at - 1] = runs[at - 1] with { To = runs[at].To };
                runs.RemoveAt(at);
            }
        }
        foreach (var run in runs) Array.Fill(voices, run.Voice, run.From, run.To - run.From + 1);
    }

    /// <summary>
    /// Gives what a voice of a few seconds said to whoever spoke nearest to it.
    /// In a recording too short for anybody to count, all of it is the one who said most.
    /// </summary>
    private static void Fold(IReadOnlyList<TimedWord> words, int[] voices, VoiceRules rules)
    {
        var times = voices.Select((voice, index) => (Voice: voice, Time: words[index].EndMs - words[index].StartMs))
            .GroupBy(item => item.Voice, item => item.Time).Select(group => (Voice: group.Key, Time: group.Sum())).ToArray();
        var counts = times.Where(voice => voice.Time >= rules.VoiceMs).Select(voice => voice.Voice).ToHashSet();
        if (counts.Count == 0) counts.Add(times.MaxBy(voice => voice.Time).Voice);
        if (counts.Count == times.Length) return;
        for (var from = 0; from < voices.Length; from++)
        {
            if (counts.Contains(voices[from])) continue;
            var next = from + 1;
            while (next < voices.Length && !counts.Contains(voices[next])) next++;
            var before = from > 0 ? words[from].StartMs - words[from - 1].EndMs : long.MaxValue;
            var after = next < voices.Length ? words[next].StartMs - words[next - 1].EndMs : long.MaxValue;
            Array.Fill(voices, voices[before <= after && from > 0 ? from - 1 : next], from, next - from);
            from = next;
        }
    }
}
