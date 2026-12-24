namespace Kritzel.Core.Processing;

public sealed record TimedWord(long StartMs, long EndMs, string Text);

/// <summary>A piece of a word as the model writes it; one that begins a word begins with a space or with "▁".</summary>
public readonly record struct TimedToken(string Text, long StartMs, long EndMs)
{
    /// <summary>The word pieces joined to words. Marks such as "&lt;unk&gt;" are the model talking to itself and are left out.</summary>
    public static IReadOnlyList<TimedWord> Words(IEnumerable<TimedToken> tokens)
    {
        var words = new List<TimedWord>();
        foreach (var token in tokens)
        {
            if (token.Text.Length > 2 && token.Text[0] == '<' && token.Text[^1] == '>') continue;
            var begins = token.Text.StartsWith('▁') || token.Text.StartsWith(' ');
            var text = begins ? token.Text[1..] : token.Text;
            if (begins || words.Count == 0) words.Add(new TimedWord(token.StartMs, token.EndMs, text));
            else words[^1] = words[^1] with { Text = words[^1].Text + text, EndMs = token.EndMs };
        }
        words.RemoveAll(word => string.IsNullOrWhiteSpace(word.Text));
        return words;
    }
}

public static class TimedWords
{
    /// <summary>A longer silence than this between two words ends a line.</summary>
    internal const long PauseMs = 1000;

    /// <summary>
    /// Readable segments: a new one after the end of a sentence, before a pause
    /// of more than a second, and after sixty words, so that somebody who never
    /// stops still gets lines.
    /// </summary>
    public static IReadOnlyList<TranscriptSegment> Segments(IReadOnlyList<TimedWord> words, string? speaker = null) =>
        Lines(words).Select(line => Segment(words, line.From, line.To, speaker)).ToArray();

    /// <summary>The same with a speaker for every word, and a new segment wherever the speaker changes too.</summary>
    public static IReadOnlyList<TranscriptSegment> Segments(IReadOnlyList<TimedWord> words, IReadOnlyList<string?> speakers) =>
        Lines(words, (one, other) => speakers[one] != speakers[other]).Select(line => Segment(words, line.From, line.To, speakers[line.From])).ToArray();

    /// <summary>Whether a sentence ends between two words, or a silence lies there.</summary>
    internal static bool Parts(TimedWord word, TimedWord next) =>
        word.Text[^1] is '.' or '?' or '!' || next.StartMs - word.EndMs > PauseMs;

    /// <summary>Where the lines are: from the first word up to, not including, the last.</summary>
    /// <param name="changes">Whether two neighbouring words, by their places, belong to different people.</param>
    internal static IEnumerable<(int From, int To)> Lines(IReadOnlyList<TimedWord> words, Func<int, int, bool>? changes = null)
    {
        var from = 0;
        for (var index = 1; index <= words.Count; index++)
        {
            if (index < words.Count && index - from < 60 && !Parts(words[index - 1], words[index]) && changes?.Invoke(index - 1, index) != true) continue;
            yield return (from, index);
            from = index;
        }
    }

    internal static TranscriptSegment Segment(IReadOnlyList<TimedWord> words, int from, int to, string? speaker) =>
        new(words[from].StartMs, words[to - 1].EndMs, string.Join(' ', words.Skip(from).Take(to - from).Select(word => word.Text)), speaker);
}
