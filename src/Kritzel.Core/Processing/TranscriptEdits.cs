using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kritzel.Core.Processing;

/// <summary>A place in the words as recognised that somebody wrote over, and what stands there now.</summary>
public sealed record WordEdit(
    [property: JsonPropertyName("at")] int At,
    [property: JsonPropertyName("length")] int Length,
    [property: JsonPropertyName("text")] string Text);

/// <summary>What one change in a transcript put in the place of what.</summary>
public sealed record WordChange(string Heard, string Meant);

public enum Lesson
{
    /// <summary>A rewording, a grammatical ending, a full stop: right here and nowhere else.</summary>
    None,
    /// <summary>A name or term the recogniser got wrong, but heard as a word that exists: worth asking.</summary>
    Offer,
    /// <summary>What was heard is no word at all, so it is wrong wherever it stands.</summary>
    Learn,
}

/// <summary>
/// Changes somebody makes in the transcript itself. They are kept beside the
/// words as recognised, place by place, so a transcript written anew, with other
/// names or other corrections, still has them.
/// </summary>
public static partial class TranscriptEdits
{
    /// <summary>
    /// The line with these words. What the corrections do by themselves is not
    /// written down, so that it follows them; what they would do and somebody
    /// undid here is.
    /// </summary>
    /// <param name="seen">The corrections the line was shown with when it was changed.</param>
    /// <param name="next">Those in force from now on, when something was learned from this very change: it goes for the rest of the line as well.</param>
    public static TranscriptSegment Edit(TranscriptSegment segment, string words, Corrections seen, Corrections? next = null)
    {
        next ??= seen;
        var (raw, target) = (segment.Text.Trim(), words.Trim());
        var edits = Compare(raw, target);
        edits.AddRange(seen.Places(raw)
            .Where(place => !edits.Any(edit => Touches(edit, place.At, place.Length)))
            .Select(place => new WordEdit(place.At, place.Length, raw.Substring(place.At, place.Length))).ToArray());
        edits.Sort((one, other) => one.At.CompareTo(other.At));
        for (var index = edits.Count - 1; index >= 0; index--)
        {
            var without = edits.Where((_, other) => other != index).ToArray();
            if (seen.Apply(raw, without) == target || next.Apply(raw, without) == next.Apply(raw, edits)) edits.RemoveAt(index);
        }
        return segment with { Edits = edits.Count == 0 ? null : edits };
    }

    /// <summary>What is new in the words of a line and may be worth learning, each a word or a term as heard and as meant.</summary>
    public static IReadOnlyList<WordChange> Changes(TranscriptSegment segment, string before, string words)
    {
        var raw = segment.Text.Trim();
        // From what was heard and not from what was on show: a rule has to find what the recogniser writes.
        var known = Changes(raw, before.Trim()).ToHashSet();
        return [.. Changes(raw, words.Trim()).Where(change => !known.Contains(change)).Distinct()];
    }

    private static IEnumerable<WordChange> Changes(string raw, string words)
    {
        foreach (var edit in Compare(raw, words))
        {
            var (heard, meant) = (raw.Substring(edit.At, edit.Length), edit.Text);
            var (left, right) = (Words().Matches(heard), Words().Matches(meant));
            // Two misheard words side by side are two lessons, two that became one are one.
            if (left.Count == right.Count && left.Count > 1 && left.Zip(right).All(pair => pair.First.Value == pair.Second.Value || Similarity(pair.First.Value, pair.Second.Value) >= Alike))
            {
                foreach (var (one, other) in left.Zip(right))
                    if (one.Value != other.Value) yield return new WordChange(one.Value, other.Value);
            }
            else if (Corrections.Chosen(heard) is { Length: > 0 } from && Corrections.Chosen(meant) is { Length: > 0 } to && from != to)
                yield return new WordChange(from, to);
        }
    }

    private const double Alike = 0.5;

    /// <summary>
    /// Whether a change is one to make everywhere. The recogniser writes what it
    /// heard, so the two sound alike. What is no word of the language is wrong
    /// wherever it stands. Where words that exist were heard for a name or a
    /// term, one alone may be meant elsewhere, several in a row hardly are.
    /// Everything else is a matter of the sentence.
    /// </summary>
    /// <param name="isWord">Whether a dictionary has the word; null when there is no dictionary to ask.</param>
    /// <param name="names">Words known to be right: who was there, and what was learned before. One of them is not taken for a mishearing everywhere.</param>
    public static Lesson Judge(WordChange change, Func<string, bool?> isWord, IReadOnlySet<string>? names = null)
    {
        var heard = Words().Matches(change.Heard).Select(match => match.Value).ToArray();
        var meant = Words().Matches(change.Meant).Select(match => match.Value).ToArray();
        if (heard.Length is 0 or > 4 || meant.Length is 0 or > 4) return Lesson.None;
        if (!change.Heard.Any(char.IsLetter) || !change.Meant.Any(char.IsLetter)) return Lesson.None;
        if (string.Concat(heard).Length < 3 || Similarity(change.Heard, change.Meant) < Alike || Inflected(change.Heard, change.Meant)) return Lesson.None;
        var known = heard.Select(word => names?.Contains(word) == true ? true : isWord(word)).ToArray();
        if (known.Contains(false)) return Lesson.Learn;
        if (!meant.Any(IsName)) return Lesson.None;
        return heard.Length > 1 && !known.Contains(null) ? Lesson.Learn : Lesson.Offer;

        // A dictionary has many names, but none of them in lower case. Without one a capital has to do.
        bool IsName(string word) => isWord(word) switch
        {
            false => true,
            true => char.IsUpper(word[0]) && isWord(word.ToLowerInvariant()) == false,
            null => word.Any(char.IsUpper),
        };
    }

    /// <summary>"Bergmann" and "Bergmanns" are both right, each in its sentence.</summary>
    internal static bool Inflected(string one, string other)
    {
        // "Haus" and "Häuser" too.
        (one, other) = (Plain(one), Plain(other));
        var (shorter, longer) = one.Length <= other.Length ? (one, other) : (other, one);
        return longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase)
            && longer[shorter.Length..].TrimStart('\'', '’') is "" or "e" or "en" or "er" or "es" or "em" or "n" or "s" or "ns" or "ed" or "ing"
            && longer.Length > shorter.Length;
    }

    /// <summary>How alike two words sound, from 0 to 1.</summary>
    internal static double Similarity(string one, string other)
    {
        var (a, b) = (Sound(one), Sound(other));
        if (a.Length == 0 || b.Length == 0) return 0;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (row[j], corner) = (Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)), row[j]);
        }
        return 1 - (double)row[b.Length] / Math.Max(a.Length, b.Length);
    }

    internal static bool BeginAlike(string one, string other) => Sound(one) is [var first, ..] && Sound(other) is [var second, ..] && first == second;

    internal static IEnumerable<string> Split(string text) => Words().Matches(text).Select(match => match.Value);

    /// <summary>The letters alone, with those that sound the same written the same.</summary>
    private static string Sound(string text)
    {
        return string.Concat(Plain(text.ToLowerInvariant()).Where(char.IsLetterOrDigit)).Replace("ph", "f").Replace("th", "t").Replace("ck", "k").Replace('c', 'k').Replace('q', 'k').Replace('z', 's').Replace('y', 'i').Replace('v', 'f').Replace('w', 'f');
    }

    /// <summary>Without the dots and accents on the letters.</summary>
    private static string Plain(string text) =>
        string.Concat(text.Replace("ß", "ss").Normalize(NormalizationForm.FormD).Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));

    /// <summary>Where the words differ, as places in the first text and what the second has there.</summary>
    internal static List<WordEdit> Compare(string raw, string words)
    {
        var (left, right) = (Tokens().Matches(raw), Tokens().Matches(words));
        var result = new List<WordEdit>();
        var (from, to) = (0, 0);
        foreach (var (one, other) in Common(left, right))
        {
            Add(left[one].Index, right[other].Index);
            (from, to) = (left[one].Index + left[one].Length, right[other].Index + right[other].Length);
        }
        Add(raw.Length, words.Length);
        return result;

        void Add(int until, int untilOther)
        {
            var (start, length, text) = (from, until - from, words[to..untilOther]);
            if (raw.AsSpan(start, length).SequenceEqual(text)) return;
            // The space around a word is not part of what changed.
            while (length > 0 && text.Length > 0 && char.IsWhiteSpace(text[0]) && raw[start] == text[0]) (start, length, text) = (start + 1, length - 1, text[1..]);
            while (length > 0 && text.Length > 0 && char.IsWhiteSpace(text[^1]) && raw[start + length - 1] == text[^1]) (length, text) = (length - 1, text[..^1]);
            result.Add(new WordEdit(start, length, text));
        }
    }

    /// <summary>The longest run of tokens both have, in order.</summary>
    private static List<(int One, int Other)> Common(MatchCollection left, MatchCollection right)
    {
        var first = 0;
        while (first < left.Count && first < right.Count && left[first].Value == right[first].Value) first++;
        var last = 0;
        while (last < left.Count - first && last < right.Count - first && left[left.Count - 1 - last].Value == right[right.Count - 1 - last].Value) last++;
        var result = Enumerable.Range(0, first).Select(index => (index, index)).ToList();
        var (rows, columns) = (left.Count - first - last, right.Count - first - last);
        // A whole monologue replaced by another is one change, not worth a table of millions.
        if ((long)rows * columns is > 0 and < 4_000_000)
        {
            var longest = new int[rows + 1, columns + 1];
            for (var i = rows - 1; i >= 0; i--)
                for (var j = columns - 1; j >= 0; j--)
                    longest[i, j] = left[first + i].Value == right[first + j].Value ? longest[i + 1, j + 1] + 1 : Math.Max(longest[i + 1, j], longest[i, j + 1]);
            for (var (i, j) = (0, 0); i < rows && j < columns;)
            {
                if (left[first + i].Value == right[first + j].Value) result.Add((first + i++, first + j++));
                else if (longest[i + 1, j] >= longest[i, j + 1]) i++;
                else j++;
            }
        }
        for (var index = last; index > 0; index--) result.Add((left.Count - index, right.Count - index));
        return result;
    }

    internal static bool Touches(WordEdit edit, int at, int length) =>
        edit.Length == 0 ? edit.At > at && edit.At < at + length : edit.At < at + length && at < edit.At + edit.Length;

    /// <summary>The transcript with the rules, and what was changed by hand in the same lines, of another reading of it.</summary>
    /// <remarks>For whoever read it, thought for a while and writes it back: what somebody typed meanwhile must not be lost.</remarks>
    public static TranscriptDocument Keep(TranscriptDocument transcript, TranscriptDocument current)
    {
        transcript = transcript with { Rules = current.Rules };
        var edited = current.Segments.Where(segment => segment.Edits is not null)
            .GroupBy(segment => (segment.StartMs, segment.Text)).ToDictionary(group => group.Key, group => group.First().Edits);
        if (edited.Count == 0) return transcript;
        return transcript with
        {
            Segments = [.. transcript.Segments.Select(segment => edited.TryGetValue((segment.StartMs, segment.Text), out var edits) ? segment with { Edits = edits } : segment)],
        };
    }

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}_]+|[^\s\p{L}\p{M}\p{N}_]")]
    private static partial Regex Tokens();

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}_]+")]
    private static partial Regex Words();
}
