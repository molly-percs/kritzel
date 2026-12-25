using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Kritzel.Core.Processing;

/// <summary>The first sheet of an .xlsx file as rows of text, which is all a list of words needs of Excel.</summary>
internal static class Workbook
{
    /// <summary>The most characters read of one part: a small file can unpack to gigabytes.</summary>
    private const long MostCharacters = 20_000_000;
    private const int MostCells = 100_000;

    /// <summary>The filled cells, each row in the order of its columns.</summary>
    /// <exception cref="WordListException">It is no workbook, or a damaged one.</exception>
    public static IReadOnlyList<List<string>> FirstSheet(byte[] contents)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(contents), ZipArchiveMode.Read);
            var book = Related(zip, "", "/officeDocument").Select(part => part.Path).FirstOrDefault() ?? "xl/workbook.xml";
            var sheets = Related(zip, book, "/worksheet").ToDictionary(part => part.Id, part => part.Path);
            var first = SheetIds(zip, book).FirstOrDefault(sheets.ContainsKey);
            var shared = Related(zip, book, "/sharedStrings").Select(part => part.Path).FirstOrDefault();
            return Rows(zip, first is null ? "xl/worksheets/sheet1.xml" : sheets[first], shared is null ? [] : SharedStrings(zip, shared));
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException or IOException or NotSupportedException or ArgumentException or FormatException)
        {
            throw new WordListException(WordListProblem.Damaged, exception);
        }
    }

    private static XmlReader Open(ZipArchive zip, string path)
    {
        var part = zip.GetEntry(path) ?? throw new InvalidDataException($"No {path}");
        return XmlReader.Create(part.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MostCharacters,
            IgnoreComments = true, IgnoreProcessingInstructions = true, CloseInput = true,
        });
    }

    /// <summary>The parts of a kind that one part refers to. The path of the package itself is empty.</summary>
    private static List<(string Id, string Path)> Related(ZipArchive zip, string path, string kind)
    {
        var folder = path[..(path.LastIndexOf('/') + 1)];
        var found = new List<(string, string)>();
        var list = $"{folder}_rels/{path[folder.Length..]}.rels";
        if (zip.GetEntry(list) is null) return found;
        using var xml = Open(zip, list);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "Relationship" || xml.GetAttribute("Type")?.EndsWith(kind, StringComparison.Ordinal) != true) continue;
            if (xml.GetAttribute("Id") is { } id && xml.GetAttribute("Target") is { } target) found.Add((id, Resolve(folder, target)));
        }
        return found;
    }

    private static string Resolve(string folder, string target)
    {
        if (target.StartsWith('/')) return target[1..];
        while (target.StartsWith("../", StringComparison.Ordinal))
            (folder, target) = (folder[..(folder.TrimEnd('/').LastIndexOf('/') + 1)], target[3..]);
        return folder + target;
    }

    private static List<string> SheetIds(ZipArchive zip, string book)
    {
        var ids = new List<string>();
        using var xml = Open(zip, book);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "sheet") continue;
            while (xml.MoveToNextAttribute())
                if (xml.LocalName == "id") ids.Add(xml.Value);
        }
        return ids;
    }

    private static List<string> SharedStrings(ZipArchive zip, string path)
    {
        var strings = new List<string>();
        using var xml = Open(zip, path);
        while (xml.Read())
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "si") strings.Add(Words(xml));
        return strings;
    }

    /// <summary>The text of the element the reader is on, in however many pieces of formatting, without the reading aids of Japanese.</summary>
    private static string Words(XmlReader xml)
    {
        var words = new StringBuilder();
        using var inside = xml.ReadSubtree();
        inside.Read();
        while (!inside.EOF)
        {
            if (inside.NodeType == XmlNodeType.Element && inside.LocalName == "rPh") inside.Skip();
            else if (inside.NodeType == XmlNodeType.Element && inside.LocalName == "t") words.Append(inside.ReadElementContentAsString());
            else inside.Read();
        }
        return words.ToString();
    }

    private static List<List<string>> Rows(ZipArchive zip, string path, List<string> shared)
    {
        var rows = new List<List<string>>();
        var row = new SortedDictionary<int, string>();
        var (column, cells) = (0, 0);
        void Finish()
        {
            if (row.Count > 0) rows.Add([.. row.Values]);
            row.Clear();
            column = 0;
        }
        using var xml = Open(zip, path);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element) continue;
            if (xml.LocalName == "row") Finish();
            if (xml.LocalName != "c") continue;
            // An empty cell is left out of the file, so a cell says itself where it is.
            column = Column(xml.GetAttribute("r")) ?? column + 1;
            if (Corrections.Tidy(Cell(xml, shared)) is not { Length: > 0 } text) continue;
            row[column] = text;
            if (++cells >= MostCells) break;
        }
        Finish();
        return rows;
    }

    private static string Cell(XmlReader xml, List<string> shared)
    {
        var type = xml.GetAttribute("t");
        if (type == "inlineStr") return Words(xml);
        var value = "";
        using (var inside = xml.ReadSubtree())
            while (inside.Read())
                if (inside.NodeType == XmlNodeType.Element && inside.LocalName == "v") { value = inside.ReadElementContentAsString(); break; }
        return type switch
        {
            "s" => int.TryParse(value, out var index) && index >= 0 && index < shared.Count ? shared[index] : throw new InvalidDataException("No such string"),
            // "#REF!" and TRUE are no words.
            "e" or "b" => "",
            _ => value,
        };
    }

    /// <summary>1 for "A7", 28 for "AB7".</summary>
    private static int? Column(string? reference)
    {
        var column = 0;
        foreach (var letter in (reference ?? "").TakeWhile(char.IsAsciiLetterUpper).Take(3)) column = column * 26 + letter - 'A' + 1;
        return column == 0 ? null : column;
    }
}
