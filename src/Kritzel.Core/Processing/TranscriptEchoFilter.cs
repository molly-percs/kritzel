namespace Kritzel.Core.Processing;

/// <summary>
/// The second net for a call heard through speakers. What the microphone picked
/// up of the other side is taken out of the sound before it is transcribed, see
/// <see cref="Audio.EchoSuppressor"/>; a line that slipped through, or came from
/// a cloud service that got the sound as it was, is found here by its words.
/// </summary>
public static class TranscriptEchoFilter
{
    /// <summary>How far apart the two sides may stand for one line to be the echo of the other.</summary>
    private const long ToleranceMs = 1_000;

    /// <summary>The share of a line's words the other side has to have said for the line to be an echo.</summary>
    private const double Share = 0.6;

    public static IReadOnlyList<TranscriptSegment> Filter(IReadOnlyList<TranscriptSegment> segments)
    {
        var call = segments.Where(IsCall).Select(segment => (Segment: segment, Words: Words(segment.Text))).ToList();
        if (call.Count == 0) return segments;
        return segments.Where(segment => !IsMine(segment) || !IsEcho(segment, call)).ToList();
    }

    private static bool IsMine(TranscriptSegment segment) => segment.Speaker?.Equals(SpeakerLabels.Me, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsCall(TranscriptSegment segment) => segment.Speaker?.StartsWith(SpeakerLabels.Them, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsEcho(TranscriptSegment mine, List<(TranscriptSegment Segment, string[] Words)> call)
    {
        var words = Words(mine.Text);
        if (words.Length == 0) return false;
        // Two people do say "Ja, genau" at the same moment; a line this short is
        // an echo only when it is whole, longer than a yes, and said at once.
        var brief = words.Length < 4;
        if (brief && words.Sum(word => word.Length) < 6) return false;
        var tolerance = brief ? 0 : ToleranceMs;
        var other = call.Where(item => item.Segment.StartMs <= mine.EndMs + tolerance && item.Segment.EndMs + tolerance >= mine.StartMs)
            .SelectMany(item => item.Words).ToArray();
        if (other.Length == 0) return false;
        var shared = Shared(words, other, brief ? words.Length : 2);
        return brief ? shared == words.Length : shared >= words.Length * Share;
    }

    /// <summary>
    /// How many words of one text stand in the other in the same order, counting
    /// only runs of at least <paramref name="run"/> words: single words such as
    /// "und" are in every sentence and say nothing.
    /// </summary>
    private static int Shared(ReadOnlySpan<string> mine, ReadOnlySpan<string> other, int run)
    {
        if (mine.Length < run || other.Length < run) return 0;
        var (length, inMine, inOther) = (0, 0, 0);
        var before = new int[other.Length + 1];
        var now = new int[other.Length + 1];
        for (var i = 1; i <= mine.Length; i++)
        {
            for (var j = 1; j <= other.Length; j++)
            {
                now[j] = mine[i - 1] == other[j - 1] ? before[j - 1] + 1 : 0;
                if (now[j] > length) (length, inMine, inOther) = (now[j], i, j);
            }
            (before, now) = (now, before);
        }
        if (length < run) return 0;
        return length
            + Shared(mine[..(inMine - length)], other[..(inOther - length)], run)
            + Shared(mine[inMine..], other[inOther..], run);
    }

    private static string[] Words(string text) => text
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(word => new string(word.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()))
        .Where(word => word.Length > 0).ToArray();
}
