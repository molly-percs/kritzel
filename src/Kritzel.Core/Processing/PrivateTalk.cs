using System.Text.Json;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Processing;

/// <summary>Lines a model wants cut, both ends included, and how sure it is.</summary>
public readonly record struct PrivateTalkRange(int From, int To, bool Sure);

/// <summary>What a model answers when it is asked for private talk: line numbers, never words of the meeting.</summary>
public static class PrivateTalkAnswer
{
    /// <summary>
    /// The ranges of an answer, or null when it cannot be relied on. One wrong
    /// number is enough for that: a model that miscounts once may have miscounted
    /// everywhere, and what it names is deleted. An answer without the right codes
    /// comes from a model that was not given the whole text, which some servers
    /// shorten without a word, and would pass for a meeting with nothing private in it.
    /// </summary>
    public static IReadOnlyList<PrivateTalkRange>? Parse(string text, PrivateTalkChunk chunk)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var json = JsonDocument.Parse(text[start..(end + 1)]);
            var root = json.RootElement;
            if (!root.TryGetProperty("seen", out var seen) || seen.ValueKind != JsonValueKind.Array
                || !seen.EnumerateArray().Select(Text).SequenceEqual([chunk.Opening, chunk.Closing])) return null;
            if (!root.TryGetProperty("remove", out var remove) || remove.ValueKind != JsonValueKind.Array) return null;
            var ranges = new List<PrivateTalkRange>();
            foreach (var item in remove.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || Number(item, "from") is not { } from || Number(item, "to") is not { } to
                    || from < chunk.First || to > chunk.Last || from > to) return null;
                if (!item.TryGetProperty("confidence", out var confidence) || Text(confidence)?.ToLowerInvariant() is not ("high" or "medium" or "low")) return null;
                ranges.Add(new PrivateTalkRange(from, to, Text(confidence)!.Equals("high", StringComparison.OrdinalIgnoreCase)));
            }
            return ranges;
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}

/// <summary>Neighbouring lines that are cut together, and the time from the first of them to the last.</summary>
/// <param name="From">The number of the first line, counted from 1.</param>
/// <param name="To">The number of the last line, which is cut too.</param>
public sealed record PrivatePassage(int From, int To, long FromMs, long ToMs)
{
    public bool Contains(int line) => line >= From && line <= To;
}

/// <summary>The passages to cut from one transcript, and which share of its words they are.</summary>
public sealed record PrivateTalkPlan(IReadOnlyList<PrivatePassage> Passages, double Share)
{
    /// <summary>
    /// A meeting that is private for more than this is more likely a private
    /// call, or an answer gone wrong, so somebody has to say what they want.
    /// </summary>
    public const double AskAbove = 0.4;

    /// <summary>A remembered moment belongs to what was said in the minute before it.</summary>
    public const long RememberedMs = 60_000;

    /// <summary>
    /// What people say to show that they are listening. A line of nothing else
    /// between two cut ones goes with them. Any other line the model left out of
    /// its ranges it left out on purpose, however short: "Budget steht." A cut is
    /// final after midnight, so "no" and "nein", which can be a decision, are not here.
    /// </summary>
    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase)
    {
        "ja", "jaja", "jo", "jep", "genau", "okay", "ok", "klar", "eben", "stimmt", "echt", "krass", "na", "naja", "so", "ach", "tja", "puh",
        "oh", "ah", "aha", "äh", "ähm", "hm", "hmm", "mhm", "mm", "ha", "haha", "hahaha", "hihi", "wow",
        "yeah", "yes", "yep", "yup", "right", "sure", "exactly", "really", "well", "uh", "um", "uhm", "huh",
    };

    /// <summary>Whether nothing may be cut before the user has been asked.</summary>
    public bool Ask => Share > AskAbove;

    /// <param name="marksMs">The moments the user marked during the meeting. They thought them worth keeping, whatever a model says.</param>
    /// <param name="answers">For every chunk what was found in it. A line in two chunks is cut only if both say so.</param>
    public static PrivateTalkPlan Build(
        IReadOnlyList<TranscriptSegment> segments, IReadOnlyList<long> marksMs,
        IReadOnlyList<(PrivateTalkChunk Chunk, IReadOnlyList<PrivateTalkRange> Ranges)> answers)
    {
        var cut = new bool[segments.Count];
        for (var index = 0; index < cut.Length; index++)
        {
            var line = index + 1;
            var asked = answers.Where(answer => line >= answer.Chunk.First && line <= answer.Chunk.Last).ToArray();
            cut[index] = asked.Length > 0 && asked.All(answer => answer.Ranges.Any(range => range.Sure && line >= range.From && line <= range.To))
                && !Remembered(segments[index], marksMs);
        }
        for (var index = 1; index + 1 < cut.Length; index++)
            if (!cut[index] && cut[index - 1] && cut[index + 1] && OnlyFiller(segments[index]) && !Remembered(segments[index], marksMs))
                cut[index++] = true;
        return Of(segments, cut);
    }

    private static PrivateTalkPlan Of(IReadOnlyList<TranscriptSegment> segments, bool[] cut)
    {
        var passages = new List<PrivatePassage>();
        for (var from = 0; from < cut.Length; from++)
        {
            if (!cut[from]) continue;
            var to = from;
            while (to + 1 < cut.Length && cut[to + 1]) to++;
            var lines = segments.Skip(from).Take(to - from + 1).ToArray();
            passages.Add(new PrivatePassage(from + 1, to + 1, lines.Min(line => line.StartMs), lines.Max(line => line.EndMs)));
            from = to;
        }
        var words = segments.Sum(Words);
        return new PrivateTalkPlan(passages, words == 0 ? 0 : (double)segments.Where((_, index) => cut[index]).Sum(Words) / words);
    }

    private static bool Remembered(TranscriptSegment segment, IReadOnlyList<long> marksMs) =>
        marksMs.Any(mark => segment.StartMs <= mark && segment.EndMs >= mark - RememberedMs);

    private static bool OnlyFiller(TranscriptSegment segment)
    {
        var words = new string(segment.Text.Select(character => char.IsLetterOrDigit(character) ? character : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(Filler.Contains);
    }

    private static int Words(TranscriptSegment segment) => segment.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

/// <summary>Has a language model look through a transcript for private talk.</summary>
public static class PrivateTalkFinder
{
    /// <param name="ask">Puts a system prompt and a prompt to a model and returns its answer.</param>
    /// <exception cref="ProcessingFailure">
    /// An answer was unusable. That is a failed attempt and never the same as
    /// "nothing found", or private talk would stay in a transcript that says it was checked.
    /// </exception>
    public static async Task<PrivateTalkPlan> FindAsync(
        IReadOnlyList<TranscriptSegment> segments, string title, string? meetingType, IReadOnlyDictionary<string, string>? names,
        IReadOnlyList<long> marksMs, int maximumCharacters, Func<string, string, CancellationToken, Task<string>> ask, CancellationToken cancellationToken)
    {
        var answers = new List<(PrivateTalkChunk, IReadOnlyList<PrivateTalkRange>)>();
        foreach (var chunk in PrivateTalkPrompt.Chunks(segments, title, meetingType, names, maximumCharacters))
        {
            var answer = await ask(PrivateTalkPrompt.System, chunk.Prompt, cancellationToken).ConfigureAwait(false);
            answers.Add((chunk, PrivateTalkAnswer.Parse(answer, chunk) ?? throw Unusable()));
        }
        return PrivateTalkPlan.Build(segments, marksMs, answers);
    }

    private static ProcessingFailure Unusable() => new(FailureKind.Recording, T(
        "The language model's answer about private talk could not be used",
        "Die Antwort des Sprachmodells zu Privatem war nicht verwendbar"));
}
