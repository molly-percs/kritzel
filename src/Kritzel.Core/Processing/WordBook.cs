namespace Kritzel.Core.Processing;

/// <summary>
/// The dictionary: words with a misspelling, which is always replaced, and
/// words alone, which take the place of what sounds like them and is no word.
/// It is looked into once, when a transcript is made. The transcript keeps what
/// it took from there, so a later change to the dictionary never reaches back.
/// </summary>
public static class WordBook
{
    private const double Alike = 0.8;
    private const int Shortest = 4;

    /// <summary>The rules this transcript needs from the dictionary; null when none.</summary>
    /// <param name="corrections">Misspellings with the words that take their place.</param>
    /// <param name="words">Words alone.</param>
    /// <param name="names">Names known to be right in this meeting, which nothing takes the place of.</param>
    /// <param name="isWord">Whether a spelling dictionary has the word; null when there is none to ask, and then nothing is guessed.</param>
    public static IReadOnlyDictionary<string, string>? Rules(IReadOnlyList<TranscriptSegment> segments, IReadOnlyDictionary<string, string> corrections,
        IReadOnlyCollection<string> words, IEnumerable<string> names, Func<string, bool?> isWord)
    {
        var rules = corrections.Where(pair => new Corrections(new Dictionary<string, string> { [pair.Key] = pair.Value }) is var rule && segments.Any(segment => rule.Count(segment.Text) > 0))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var right = words.Concat(corrections.Values).Where(word => word.Length >= Shortest && word.All(char.IsLetter)).Distinct().ToArray();
        if (right.Length > 0)
        {
            var known = right.Concat(corrections.Keys).Concat(names.SelectMany(TranscriptEdits.Split)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var heard in segments.SelectMany(segment => TranscriptEdits.Split(segment.Text)).Distinct())
            {
                if (heard.Length < Shortest || !heard.All(char.IsLetter) || known.Contains(heard)) continue;
                var (word, alike) = right.Select(word => (word, alike: TranscriptEdits.Similarity(heard, word))).MaxBy(pair => pair.alike);
                if (alike < Alike || TranscriptEdits.Inflected(heard, word) || !TranscriptEdits.BeginAlike(heard, word) || isWord(heard) != false) continue;
                rules.TryAdd(heard, word);
            }
        }
        return rules.Count == 0 ? null : rules;
    }
}
