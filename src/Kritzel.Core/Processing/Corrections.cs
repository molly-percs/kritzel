using System.Text;
using System.Text.RegularExpressions;

namespace Kritzel.Core.Processing;

/// <summary>
/// The words to put right in one transcript: what the recogniser hears, and
/// what was meant. They come from the dictionary when the transcript is made,
/// and from corrections in it later. No model is asked.
/// </summary>
/// <remarks>
/// Only whole words are replaced, in the case they were corrected in, so
/// "Essen" to "Hessen" leaves the verb alone. A lower-case word is also found
/// at the start of a sentence, and a term of several words in any case. All corrections are made in one pass, the longer
/// first, so none of them works on what another one wrote.
/// transcript.json keeps the words as recognised, which is what lets a
/// correction be taken back.
/// </remarks>
public sealed partial class Corrections
{
    /// <summary>A name or a term, not a sentence: what is longer comes from selecting too much.</summary>
    public const int Longest = 80;

    public static readonly Corrections None = new(new Dictionary<string, string>());

    private readonly Dictionary<string, string> learned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> terms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Regex? pattern;

    public Corrections(IReadOnlyDictionary<string, string> corrections)
    {
        foreach (var (key, value) in corrections)
            if (Tidy(key) is { Length: > 0 } heard && Tidy(value) is { Length: > 0 } meant && heard != meant) learned[heard] = meant;
        foreach (var (heard, meant) in learned.Where(pair => char.IsLower(pair.Key[0])).ToArray())
            learned.TryAdd(Capital(heard), Capital(meant));
        if (learned.Count == 0) return;
        foreach (var (heard, meant) in learned.Where(pair => pair.Key.Contains(' '))) terms.TryAdd(heard, meant);
        var words = learned.Keys.OrderByDescending(heard => heard.Length).ThenBy(heard => heard, StringComparer.Ordinal)
            .Select(heard => terms.ContainsKey(heard) ? $"(?i:{string.Join(@"\s+", heard.Split(' ').Select(Regex.Escape))})" : Regex.Escape(heard));
        // "Don" is no part of "Don't".
        pattern = new Regex($@"(?<![\p{{L}}\p{{M}}\p{{N}}_])(?:{string.Join('|', words)})(?![\p{{L}}\p{{M}}\p{{N}}_]|['’]t\b)", RegexOptions.CultureInvariant);
    }

    /// <param name="edits">Places somebody wrote over by hand, which stay as they are.</param>
    public string Apply(string text, IReadOnlyList<WordEdit>? edits = null)
    {
        // A place beyond the text belongs to another one.
        if (edits is not null && edits.Any(edit => edit.At < 0 || edit.Length < 0 || edit.At + edit.Length > text.Length)) edits = null;
        var places = Places(text);
        if (edits is { Count: > 0 }) places = [.. places.Where(place => !edits.Any(edit => TranscriptEdits.Touches(edit, place.At, place.Length))), .. edits];
        if (places.Count == 0) return text;
        var result = new StringBuilder();
        var from = 0;
        foreach (var place in places.OrderBy(place => place.At).ThenBy(place => place.Length))
        {
            if (place.At < from) continue;
            result.Append(text, from, place.At - from).Append(place.Text);
            from = place.At + place.Length;
        }
        return result.Append(text, from, text.Length - from).ToString();
    }

    /// <summary>How many places in the text would change.</summary>
    public int Count(string text) => Places(text).Count;

    /// <summary>Where the text would change, and to what.</summary>
    internal IReadOnlyList<WordEdit> Places(string text)
    {
        if (pattern is null) return [];
        var places = new List<WordEdit>();
        foreach (Match match in pattern.Matches(text))
        {
            var heard = Tidy(match.Value);
            var meant = learned.TryGetValue(heard, out var exact) ? exact : terms[heard];
            if (heard == meant) continue;
            // "Bergmann" to "Johanna Bergmann" must not make two Johannas of one.
            var inside = meant.IndexOf(heard, StringComparison.Ordinal);
            if (inside >= 0 && match.Index >= inside
                && string.CompareOrdinal(text, match.Index - inside, meant, 0, meant.Length) == 0) continue;
            places.Add(new WordEdit(match.Index, match.Length, meant));
        }
        return places;
    }

    /// <summary>
    /// The corrections with one more. A word that is itself the result of an
    /// earlier one changes that one too, since the transcript shows its result
    /// and not what was heard; corrected back to what was heard, it is forgotten.
    /// </summary>
    public static Dictionary<string, string> Learn(IReadOnlyDictionary<string, string> corrections, string heard, string meant)
    {
        (heard, meant) = (Tidy(heard), Tidy(meant));
        var result = new Dictionary<string, string>(corrections);
        if (heard.Length == 0 || meant.Length == 0 || heard == meant) return result;
        var step = new Corrections(new Dictionary<string, string> { [heard] = meant });
        foreach (var (key, value) in corrections) result[key] = step.Apply(value);
        var takenBack = corrections.TryGetValue(meant, out var before) && before == heard;
        if (!takenBack) result[heard] = meant;
        foreach (var same in result.Where(pair => pair.Key == pair.Value).Select(pair => pair.Key).ToArray()) result.Remove(same);
        return result;
    }

    /// <summary>The corrections without what was learned from these changes, and with what stood there before.</summary>
    public static Dictionary<string, string> Unlearn(IReadOnlyDictionary<string, string> corrections, IEnumerable<WordChange> changes, IReadOnlyDictionary<string, string> before)
    {
        var result = new Dictionary<string, string>(corrections);
        foreach (var change in changes)
            if (before.TryGetValue(change.Heard, out var earlier)) result[change.Heard] = earlier;
            else result.Remove(change.Heard);
        return result;
    }

    /// <summary>The word in a selection, without the space a double click takes along and the marks of the sentence; empty when it is no word or term.</summary>
    public static string Chosen(string selection)
    {
        var text = selection.Trim().Trim('.', ',', ';', ':', '!', '?', '"', '„', '“', '”', '»', '«', '(', ')', ' ');
        return text.Contains('\n') || text.Length > Longest || !text.Any(char.IsLetterOrDigit) ? "" : Tidy(text);
    }

    public static string Tidy(string text) => Spaces().Replace(text, " ").Trim();

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
