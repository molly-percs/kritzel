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
    /// <summary>
    /// Readable segments: a new one after the end of a sentence, before a pause
    /// of more than a second, and after sixty words, so that somebody who never
    /// stops still gets lines.
    /// </summary>
    public static IReadOnlyList<TranscriptSegment> Segments(IReadOnlyList<TimedWord> words, string? speaker = null)
    {
        var segments = new List<TranscriptSegment>();
        var current = new List<TimedWord>();
        void Flush()
        {
            if (current.Count == 0) return;
            segments.Add(new TranscriptSegment(current[0].StartMs, current[^1].EndMs, string.Join(' ', current.Select(word => word.Text)), speaker));
            current.Clear();
        }
        foreach (var word in words)
        {
            if (current.Count > 0 && word.StartMs - current[^1].EndMs > 1000) Flush();
            current.Add(word);
            if (word.Text[^1] is '.' or '?' or '!' || current.Count >= 60) Flush();
        }
        Flush();
        return segments;
    }
}
