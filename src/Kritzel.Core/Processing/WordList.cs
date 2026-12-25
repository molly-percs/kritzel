using System.Buffers.Binary;
using System.Text;

namespace Kritzel.Core.Processing;

/// <summary>Why a file gives no list of words.</summary>
public enum WordListProblem
{
    TooLarge,
    WrongType,
    /// <summary>An .xls from before 2007.</summary>
    OldExcel,
    Protected,
    Damaged,
    Empty,
}

public sealed class WordListException(WordListProblem problem, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public WordListProblem Problem => problem;
}

/// <summary>What a list would do to the dictionary.</summary>
/// <param name="New">The entries it does not have, each once and at most <see cref="WordList.MostEntries"/>.</param>
/// <param name="Known">How many are there already, which stay as they are.</param>
/// <param name="Skipped">How many are no entry, contradict one before them, or are too many.</param>
/// <param name="TooMany">Whether some were left out for their number alone.</param>
public sealed record WordListPlan(IReadOnlyList<WordChange> New, int Known, int Skipped, bool TooMany);

/// <summary>
/// Many entries for the dictionary at once: typed or pasted text, or a file from
/// Excel. A file becomes entries, those become text again in <see cref="Write"/>,
/// and what is saved is read from that text, so nothing is stored that was not seen.
/// </summary>
/// <remarks>
/// A pair is "misheard = word". An arrow (→, -> or =>) does the same, and where there is
/// one, an equals sign is a letter like any other. Quotes hold together what has a separator in it, as
/// in a CSV file: "a, b", with a quote inside written twice. A quote that does not
/// close where a value ends is an ordinary character.
/// </remarks>
public static class WordList
{
    public const int MostBytes = 3 * 1024 * 1024;
    public const int MostEntries = 1000;
    /// <summary>More than so many characters hold more entries than are taken.</summary>
    public const int LongestText = 200_000;

    private const string Separators = ",;\t\r\n";
    private const string LineEnds = "\r\n";

    // Who writes a list by hand writes a heading over it. Only a whole row of these is one.
    private static readonly HashSet<string> WrongHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "misspelling", "misspellings", "misspelled", "misheard", "misheard as", "heard", "wrong", "incorrect", "error",
        "falsch", "falsch erkannt", "falsch erkannt als", "falsche schreibweise", "falsches wort", "fehler", "gehört",
    };
    private static readonly HashSet<string> OtherHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "word", "words", "term", "terms", "word or term", "phrase", "name", "names", "correct", "corrected", "correction", "corrections",
        "right", "spelling", "correct spelling", "replacement", "replace with", "meant", "dictionary", "vocabulary",
        "wort", "wörter", "begriff", "begriffe", "wort oder begriff", "namen", "richtig", "richtige schreibweise", "richtiges wort", "schreibweise",
        "korrektur", "korrekturen", "korrekt", "ersetzung", "ersetzen durch", "gemeint", "wörterbuch",
    };

    // MARK: text

    /// <summary>The entries in typed or pasted text, those that are none among them.</summary>
    public static IReadOnlyList<WordChange> Read(string text)
    {
        var rows = new List<List<string>>();
        foreach (var line in Split(text, LineEnds, Separators))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            // Two cells side by side, as Excel puts them on the clipboard. Its commas belong to the words.
            var cells = Split(line, "\t", Separators);
            rows.Add(cells.Count == 2 && cells.All(cell => Tidy(cell).Length > 0) ? [.. cells.Select(Bare)] : []);
            if (rows[^1].Count == 0) rows[^1].Add(line);
        }
        var swapped = rows.Count > 1 && rows[0].Count == 2 && IsHeading(rows[0]) && TakeHeading(rows);
        var entries = new List<WordChange>();
        foreach (var row in rows)
            if (row.Count == 2) entries.Add(Pair(row, swapped));
            else entries.AddRange(Split(row[0], Separators, Separators).Where(piece => Tidy(piece).Length > 0).Select(Entry));
        return entries;
    }

    /// <summary>The entries as text that reads as the same entries, one on each line.</summary>
    public static string Write(IEnumerable<WordChange> entries) =>
        string.Join(Environment.NewLine, entries.Select(entry => entry.Heard.Length == 0 ? Quoted(entry.Meant) : $"{Quoted(entry.Heard)} = {Quoted(entry.Meant)}"));

    /// <summary>One value, or a pair. One with a sign between and nothing on a side, or with two of them, has no word.</summary>
    private static WordChange Entry(string piece)
    {
        var sides = Sides(piece);
        return sides.Count switch
        {
            1 => new WordChange("", Bare(sides[0])),
            2 when Bare(sides[0]) is { Length: > 0 } heard && Bare(sides[1]) is { Length: > 0 } meant => Pair([heard, meant], swapped: false),
            _ => new WordChange("", ""),
        };
    }

    private static WordChange Pair(IReadOnlyList<string> sides, bool swapped)
    {
        var (heard, meant) = swapped ? (sides[1], sides[0]) : (sides[0], sides[1]);
        return new WordChange(heard == meant ? "" : heard, meant);
    }

    private static string Tidy(string text) => Corrections.Tidy(text);

    /// <summary>A value without the quotes around it.</summary>
    private static string Bare(string piece)
    {
        piece = piece.Trim();
        return piece.Length > 0 && piece[0] == '"' && QuoteEnd(piece, 0, "") == piece.Length ? Tidy(piece[1..^1].Replace("\"\"", "\"")) : Tidy(piece);
    }

    private static string Quoted(string value) =>
        value.StartsWith('"') || value.AsSpan().ContainsAny(Separators) || Sides(value).Count > 1
            ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    /// <summary>Cuts text at the given characters, but not in quotes.</summary>
    /// <param name="starts">The characters a quoted value may follow, besides the cuts and the sign in a pair.</param>
    private static List<string> Split(string text, string cuts, string starts)
    {
        var pieces = new List<string>();
        var (from, atStart) = (0, true);
        for (var at = 0; at < text.Length; at++)
        {
            var letter = text[at];
            if (letter == '"' && atStart && QuoteEnd(text, at, starts) is var end and > 0)
            {
                at = end - 1;
                atStart = false;
            }
            else if (cuts.Contains(letter))
            {
                pieces.Add(text[from..at]);
                (from, atStart) = (at + 1, true);
            }
            else if (starts.Contains(letter)) atStart = true;
            else if (SignAt(text, at) is var sign and > 0)
            {
                at += sign - 1;
                atStart = true;
            }
            else if (!char.IsWhiteSpace(letter)) atStart = false;
        }
        pieces.Add(text[from..]);
        return pieces;
    }

    /// <summary>Cuts a pair at its sign, or at both if there are two, which makes it none.</summary>
    private static List<string> Sides(string text)
    {
        var signs = new List<(int At, int Length)>();
        var atStart = true;
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at] == '"' && atStart && QuoteEnd(text, at, "") is var end and > 0)
            {
                at = end - 1;
                atStart = false;
            }
            else if (SignAt(text, at) is var length and > 0)
            {
                signs.Add((at, length));
                at += length - 1;
                atStart = true;
            }
            else if (!char.IsWhiteSpace(text[at])) atStart = false;
        }
        if (signs.Any(sign => ArrowAt(text, sign.At) > 0)) signs.RemoveAll(sign => ArrowAt(text, sign.At) == 0);
        var sides = new List<string>();
        var from = 0;
        foreach (var (at, length) in signs)
        {
            sides.Add(text[from..at]);
            from = at + length;
        }
        sides.Add(text[from..]);
        return sides;
    }

    private static int ArrowAt(string text, int at) =>
        text[at] == '→' ? 1 : text[at] is '-' or '=' && at + 1 < text.Length && text[at + 1] == '>' ? 2 : 0;

    /// <summary>How long the sign between the sides of a pair is that begins here, or 0.</summary>
    private static int SignAt(string text, int at) => ArrowAt(text, at) is var arrow and > 0 ? arrow : text[at] == '=' ? 1 : 0;

    /// <summary>Where the quoted value beginning here is over, or 0 when it is none.</summary>
    private static int QuoteEnd(string text, int from, string separators)
    {
        for (var at = from + 1; at < text.Length; at++)
        {
            if (text[at] != '"') continue;
            if (at + 1 < text.Length && text[at + 1] == '"') { at++; continue; }
            var next = at + 1;
            while (next < text.Length && char.IsWhiteSpace(text[next]) && !separators.Contains(text[next])) next++;
            return next == text.Length || separators.Contains(text[next]) || SignAt(text, next) > 0 ? at + 1 : 0;
        }
        return 0;
    }

    // MARK: files

    /// <summary>The entries of a .csv, .txt or .xlsx file, each once.</summary>
    /// <exception cref="WordListException">There is nothing to be had from the file.</exception>
    public static IReadOnlyList<WordChange> ReadFile(string name, byte[] contents)
    {
        if (contents.Length > MostBytes) throw new WordListException(WordListProblem.TooLarge);
        var type = Path.GetExtension(name).ToLowerInvariant();
        if (type == ".xls") throw new WordListException(WordListProblem.OldExcel);
        if (type is not (".csv" or ".txt" or ".xlsx")) throw new WordListException(WordListProblem.WrongType);
        // By what is in it: a workbook may be called .csv, and one with a password is no longer a zip.
        IReadOnlyList<WordChange> entries;
        if (contents.AsSpan().StartsWith("PK\u0003\u0004"u8)) entries = Table(Workbook.FirstSheet(contents));
        else if (contents.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
            throw new WordListException(contents.AsSpan().IndexOf(Encoding.Unicode.GetBytes("EncryptedPackage")) >= 0 ? WordListProblem.Protected : WordListProblem.OldExcel);
        else if (type == ".xlsx") throw new WordListException(WordListProblem.Damaged);
        else
        {
            var text = Decode(contents);
            if (text.Contains('\0')) throw new WordListException(WordListProblem.Damaged);
            entries = type == ".txt" ? Read(text) : Table(Csv(text));
        }
        entries = [.. entries.Where(entry => entry.Meant.Length > 0).Distinct()];
        return entries.Count > 0 ? entries : throw new WordListException(WordListProblem.Empty);
    }

    /// <summary>
    /// UTF-8 or UTF-16 by the mark at the beginning, UTF-8 without one if it is that,
    /// and otherwise what German Excel calls "CSV".
    /// </summary>
    internal static string Decode(byte[] contents)
    {
        ReadOnlySpan<byte> bytes = contents;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(bytes) == 0xFEFF) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(bytes) == 0xFEFF) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes); }
    }

    private static List<List<string>> Csv(string text)
    {
        char? named = null;
        var end = text.IndexOfAny(['\r', '\n']);
        var first = end < 0 ? text : text[..end];
        // A line for Excel alone, which says what separates the others.
        if (first.Trim().Trim('"') is { Length: 5 } line && line.StartsWith("sep=", StringComparison.OrdinalIgnoreCase))
        {
            named = line[4];
            text = text[first.Length..];
        }
        else if (first.TrimEnd(' ').Equals("sep=\t", StringComparison.OrdinalIgnoreCase))
        {
            named = '\t';
            text = text[first.Length..];
        }
        var cut = (named ?? Separator(text)).ToString();
        return [.. Split(text, LineEnds, cut + LineEnds).Select(row => Split(row, cut, cut).Select(Bare).ToList())];
    }

    /// <summary>What cuts every row into the same number of cells; failing that, what there is most of.</summary>
    private static char Separator(string text)
    {
        var (best, most) = (';', 0);
        foreach (var candidate in new[] { '\t', ';', ',' })
        {
            var cut = candidate.ToString();
            var widths = Split(text, LineEnds, cut + LineEnds).Where(row => !string.IsNullOrWhiteSpace(row)).Select(row => Split(row, cut, cut).Count).ToArray();
            if (widths.Length > 1 && widths[0] > 1 && widths.All(width => width == widths[0])) return candidate;
            if (widths.Sum() - widths.Length is var cuts && cuts > most) (best, most) = (candidate, cuts);
        }
        return best;
    }

    /// <summary>
    /// The entries of a table. Two columns are misheard and word, in the order other
    /// apps export them, or the other way round if the heading says so. Anything
    /// wider, or a single row, is words alone.
    /// </summary>
    private static List<WordChange> Table(IEnumerable<List<string>> table)
    {
        var rows = table.Select(row => row.Where(cell => cell.Length > 0).ToList()).Where(row => row.Count > 0).ToList();
        var pairs = rows.Count > 1 && rows.All(row => row.Count <= 2) && rows.Any(row => row.Count == 2);
        var swapped = rows.Count > 1 && IsHeading(rows[0]) && TakeHeading(rows);
        // Where pairs have two cells, a cell alone is a word, whatever is in it.
        return [.. rows.SelectMany(row => pairs ? [row.Count == 2 ? Pair(row, swapped) : new WordChange("", row[0])] : row.Select(Entry))];
    }

    private static bool IsHeading(List<string> row) => row.All(cell => WrongHeadings.Contains(cell.TrimEnd(':')) || OtherHeadings.Contains(cell.TrimEnd(':')));

    /// <summary>Takes the heading off, and says whether it has the misspelling second.</summary>
    private static bool TakeHeading(List<List<string>> rows)
    {
        var heading = rows[0];
        rows.RemoveAt(0);
        return heading.Count == 2 && WrongHeadings.Contains(heading[1].TrimEnd(':')) && !WrongHeadings.Contains(heading[0].TrimEnd(':'));
    }

    // MARK: the dictionary

    /// <summary>What of a list is new to the dictionary.</summary>
    public static WordListPlan Plan(IEnumerable<WordChange> entries, IReadOnlyDictionary<string, string> corrections, IReadOnlyCollection<string> words)
    {
        var there = words.ToHashSet(StringComparer.Ordinal);
        var seen = new Dictionary<string, WordChange>(StringComparer.Ordinal);
        var added = new List<WordChange>();
        var (known, skipped, tooMany) = (0, 0, false);
        foreach (var entry in entries)
        {
            var key = entry.Heard.Length > 0 ? entry.Heard : entry.Meant;
            if (!IsWord(entry.Meant) || entry.Heard.Length > 0 && !IsWord(entry.Heard)) skipped++;
            else if (seen.TryGetValue(key, out var before)) skipped += before == entry ? 0 : 1;
            else
            {
                seen[key] = entry;
                if (corrections.ContainsKey(key) || there.Contains(key)) known++;
                else if (added.Count < MostEntries) added.Add(entry);
                else (skipped, tooMany) = (skipped + 1, true);
            }
        }
        return new WordListPlan(added, known, skipped, tooMany);
    }

    private static bool IsWord(string text) => text.Length <= Corrections.Longest && text.Any(char.IsLetterOrDigit);
}
