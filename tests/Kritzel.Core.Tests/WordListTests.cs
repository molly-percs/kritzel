using System.IO.Compression;
using System.Security;
using System.Text;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class WordListTests
{
    private static string Said(IEnumerable<WordChange> entries) =>
        string.Join('|', entries.Select(entry => entry.Heard.Length == 0 ? entry.Meant : $"{entry.Heard}>{entry.Meant}"));

    private static string FromFile(string name, string text, Encoding? encoding = null) =>
        Said(WordList.ReadFile(name, [.. (encoding ?? new UTF8Encoding(false)).GetPreamble(), .. (encoding ?? new UTF8Encoding(false)).GetBytes(text)]));

    private static WordListProblem Problem(string name, byte[] contents) =>
        Assert.Throws<WordListException>(() => WordList.ReadFile(name, contents)).Problem;

    // MARK: text

    [Theory]
    [InlineData("Tarabela, Voltaeris; Lindqvist\r\nOberau\n\n ,; Nordlicht  AG ", "Tarabela|Voltaeris|Lindqvist|Oberau|Nordlicht AG")]
    [InlineData("Krützel → kritzel, Tarabella->Tarabela; Volt eris => Voltaeris", "Krützel>kritzel|Tarabella>Tarabela|Volt eris>Voltaeris")]
    [InlineData("Krützel = kritzel, Tarabella=Tarabela; Volt eris= Voltaeris\nCloud Code=>Claude Code", "Krützel>kritzel|Tarabella>Tarabela|Volt eris>Voltaeris|Cloud Code>Claude Code")]
    // An equals sign beside an arrow, in quotes or in a cell is part of the word.
    [InlineData("E=mc2 → Formel, a => b=c", "E=mc2>Formel|a>b=c")]
    [InlineData("\"E=mc2\", \"a = b\" = \"c, d\", x =\"y;z\"", "E=mc2|a = b>c, d|x>y;z")]
    [InlineData("E=mc2\tE = mc²", "E=mc2>E = mc²")]
    // Two cells copied from Excel; more of them are words.
    [InlineData("Krützel\tkritzel\r\nTarabela, Nord\tTarabela Nord\r\n", "Krützel>kritzel|Tarabela, Nord>Tarabela Nord")]
    [InlineData("eins\tzwei\tdrei", "eins|zwei|drei")]
    [InlineData("eins\t\nzwei", "eins|zwei")]
    [InlineData("Falsch\tRichtig\nKrützel\tkritzel", "Krützel>kritzel")]
    [InlineData("\"Müller, Söhne\", \"der \"\"Alte\"\"\"; \"a;b\" → \"c → d\"", "Müller, Söhne|der \"Alte\"|a;b>c → d")]
    [InlineData("\"zwei\nZeilen\", eins", "zwei Zeilen|eins")]
    // Quotes that hold nothing together are letters like any other.
    [InlineData("19\" Rack, \"Alt\" und neu, \"offen", "19\" Rack|\"Alt\" und neu|\"offen")]
    [InlineData("gleich → gleich", "gleich")]
    [InlineData("", "")]
    public void Text_is_read_as_entries(string text, string expected) => Assert.Equal(expected, Said(WordList.Read(text)));

    [Theory]
    [InlineData("Krützel →")]
    [InlineData("→ kritzel")]
    [InlineData("a → b → c")]
    [InlineData("Krützel =")]
    [InlineData("= kritzel")]
    [InlineData("a = b = c")]
    [InlineData("a == b")]
    public void A_pair_that_is_not_whole_is_no_entry_and_counts_as_skipped(string text)
    {
        var plan = WordList.Plan(WordList.Read(text + ", Tarabela"), new Dictionary<string, string>(), []);
        Assert.Equal("Tarabela", Said(plan.New));
        Assert.Equal(1, plan.Skipped);
    }

    [Fact]
    public void What_is_written_reads_as_the_same_entries()
    {
        WordChange[] entries = [new("", "Tarabela"), new("Krützel", "kritzel"), new("a, b", "c; \"d\""), new("", "\"x\""), new("p -> q", "r => s"), new("", "19\" Rack"),
            new("", "E=mc2"), new("a=b", "c = d = e"), new("=", "x"), new("→ =", "=>"), new("\"a\"=b", "\"=\"")];
        var text = WordList.Write(entries);
        Assert.Equal(entries, WordList.Read(text));
        Assert.Equal(entries.Length, text.Split('\n').Length);
        Assert.Contains("Krützel = kritzel", text);
        Assert.Contains("\"E=mc2\"", text);
        Assert.DoesNotContain("Krützel →", text);
    }

    /// <summary>Whatever signs and quotes the words are made of, what a file puts into the field is what is saved.</summary>
    [Fact]
    public void Any_words_survive_being_written_and_read()
    {
        string[] parts = ["a", "b", "=", "->", "=>", "→", "\"", ",", ";", "-", ">", " "];
        var random = new Random(7);
        string Word()
        {
            while (true)
                if (Corrections.Tidy(string.Concat(Enumerable.Range(0, random.Next(1, 7)).Select(_ => parts[random.Next(parts.Length)]))) is var word && word.Any(char.IsLetter)) return word;
        }
        for (var round = 0; round < 5000; round++)
        {
            WordChange[] entries = [.. Enumerable.Range(0, 3).Select(_ => new WordChange(random.Next(3) == 0 ? "" : Word(), Word())).Where(entry => entry.Heard != entry.Meant)];
            Assert.Equal(entries, WordList.Read(WordList.Write(entries)));
        }
    }

    // MARK: csv and txt

    [Theory]
    [InlineData("Krützel;kritzel\r\nTarabella;Tarabela\r\n", "Krützel>kritzel|Tarabella>Tarabela")]
    [InlineData("Krützel,kritzel\nTarabella,Tarabela", "Krützel>kritzel|Tarabella>Tarabela")]
    [InlineData("Krützel\tkritzel\nTarabella\tTarabela", "Krützel>kritzel|Tarabella>Tarabela")]
    // A word alone among the pairs, with and without the separator behind it.
    [InlineData("Krützel;kritzel\nVoltaeris;\nOberau", "Krützel>kritzel|Voltaeris|Oberau")]
    [InlineData("sep=,\r\nKrützel,kritzel\r\n\"a;b\",\"c, d\"", "Krützel>kritzel|a;b>c, d")]
    [InlineData("sep=;\nTarabela;Voltaeris", "Tarabela|Voltaeris")]
    // An equals sign in one of two columns belongs to the word, and in a single one it makes a pair.
    [InlineData("E=mc2;a = b\nKrützel;kritzel\nx=y;", "E=mc2>a = b|Krützel>kritzel|x=y")]
    [InlineData("Krützel = kritzel\nTarabela", "Krützel>kritzel|Tarabela")]
    // One row, or three columns: words.
    [InlineData("Tarabela;Voltaeris", "Tarabela|Voltaeris")]
    [InlineData("a1;b1;c1\nd1;e1", "a1|b1|c1|d1|e1")]
    [InlineData("Tarabela\nVoltaeris\n", "Tarabela|Voltaeris")]
    [InlineData("\"zwei\r\nZeilen\";kritzel\r\nKrützel;kritzel", "zwei Zeilen>kritzel|Krützel>kritzel")]
    // Headings, in the order they give.
    [InlineData("Falsch erkannt;Richtig\nKrützel;kritzel", "Krützel>kritzel")]
    [InlineData("Word,Misspelling\nkritzel,Krützel", "Krützel>kritzel")]
    [InlineData("Begriff\nTarabela", "Tarabela")]
    [InlineData("Wort;Tarabela\nKrützel;kritzel", "Wort>Tarabela|Krützel>kritzel")]
    public void A_csv_file_is_read_as_pairs_or_words(string text, string expected) => Assert.Equal(expected, FromFile("list.csv", text));

    [Fact]
    public void Umlauts_survive_whatever_the_file_is_written_in()
    {
        const string text = "Krützel;Größe\r\nEuro;5 € „Žluťo“\r\n";
        const string expected = "Krützel>Größe|Euro>5 € „Žluťo“";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
            Assert.Equal(expected, FromFile("list.csv", text, encoding));
        // As "CSV" from a German Excel, which has no ť.
        Assert.Equal("Krützel>Größe|Euro>5 € „Ž“", Said(WordList.ReadFile("list.csv",
            [.. "Kr"u8, 0xFC, .. "tzel;Gr"u8, 0xF6, 0xDF, .. "e\r\nEuro;5 "u8, 0x80, 0x20, 0x84, 0x8E, 0x93, .. "\r\n"u8])));
    }

    [Fact]
    public void A_txt_file_is_read_like_pasted_text() =>
        Assert.Equal("Krützel>kritzel|Tarabela|Voltaeris", FromFile("LIST.TXT", "Krützel → kritzel\nTarabela, Voltaeris, Tarabela"));

    // MARK: xlsx

    private const string Main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";

    private static byte[] Zip(params (string Name, string Text)[] parts)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        return bytes.ToArray();
    }

    /// <summary>A workbook as Excel writes one, whose first sheet is not the first file.</summary>
    private static byte[] Workbook(string rows, string shared = "") => Zip(
        ("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"),
        ("xl/workbook.xml", $"<workbook {Main} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Liste\" sheetId=\"7\" r:id=\"rId2\"/><sheet name=\"Rest\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
        ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"/xl/worksheets/sheet2.xml\"/>" +
            "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/></Relationships>"),
        ("xl/worksheets/sheet1.xml", $"<worksheet {Main}><sheetData><row><c t=\"inlineStr\"><is><t>falsches Blatt</t></is></c></row></sheetData></worksheet>"),
        ("xl/worksheets/sheet2.xml", $"<worksheet {Main}><sheetData>{rows}</sheetData></worksheet>"),
        ("xl/sharedStrings.xml", $"<sst {Main}>{shared}</sst>"));

    private static string Inline(string text) => $"<c t=\"inlineStr\"><is><t>{SecurityElement.Escape(text)}</t></is></c>";

    [Fact]
    public void An_xlsx_file_gives_the_filled_cells_of_its_first_sheet()
    {
        var contents = Workbook("""
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
            <row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2" t="s"><v>3</v></c></row>
            <row r="4"><c r="A4"/><c r="C4" t="str"><f>A1</f><v>4711</v></c><c r="B4" t="inlineStr"><is><r><t>Tara</t></r><r><t>bella</t></r></is></c></row>
            <row r="5"><c r="A5"><v>2027</v></c><c r="B5" t="e"><v>#REF!</v></c></row>
            """, """
            <si><t>falsch</t></si><si><t>richtig</t></si><si><r><rPr><b/></rPr><t xml:space="preserve">Volt </t></r><r><t>eris</t></r></si>
            <si><t>Voltäris &amp; Co</t><rPh sb="0" eb="1"><t>phonetic</t></rPh></si>
            """);
        Assert.Equal("Volt eris>Voltäris & Co|Tarabella>4711|2027", Said(WordList.ReadFile("list.xlsx", contents)));
        // Whatever it is called.
        Assert.Equal(3, WordList.ReadFile("list.csv", contents).Count);
    }

    [Fact]
    public void Cells_that_do_not_say_where_they_are_are_read_in_their_order() =>
        Assert.Equal("a1|b1|c1|a, b", Said(WordList.ReadFile("list.xlsx", Workbook($"<row>{Inline("a1")}{Inline("b1")}{Inline("c1")}</row><row>{Inline("a, b")}</row>"))));

    [Fact]
    public void A_file_that_gives_nothing_says_why()
    {
        byte[] ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        Assert.Equal(WordListProblem.TooLarge, Problem("list.csv", new byte[WordList.MostBytes + 1]));
        Assert.Equal(WordListProblem.WrongType, Problem("list.docx", [1]));
        Assert.Equal(WordListProblem.OldExcel, Problem("list.xls", ole));
        Assert.Equal(WordListProblem.OldExcel, Problem("list.xlsx", ole));
        Assert.Equal(WordListProblem.Protected, Problem("list.xlsx", [.. ole, 0, .. Encoding.Unicode.GetBytes("EncryptedPackage")]));
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", "no zip"u8.ToArray()));
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", Workbook("<row><c t=\"s\"><v>5</v></c></row>")));
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", Workbook("<row>")));
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", Zip(("word/document.xml", "<a/>"))));
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", [.. Workbook(Inline("x")).Take(300)]));
        Assert.Equal(WordListProblem.Damaged, Problem("list.csv", [1, 0, 2, 0]));
        Assert.Equal(WordListProblem.Empty, Problem("list.csv", " ;\n"u8.ToArray()));
        Assert.Equal(WordListProblem.Empty, Problem("list.xlsx", Workbook("")));
    }

    [Fact]
    public void A_hostile_workbook_is_refused()
    {
        var entity = Zip(("xl/worksheets/sheet1.xml", $"<!DOCTYPE x [<!ENTITY a \"b\">]><worksheet {Main}><sheetData><row><c t=\"inlineStr\"><is><t>&a;</t></is></c></row></sheetData></worksheet>"));
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", entity));
        // A few kilobytes that unpack to more than is read.
        var bomb = Zip(("xl/worksheets/sheet1.xml", $"<worksheet {Main}><sheetData><row>{Inline(new string('a', 25_000_000))}</row></sheetData></worksheet>"));
        Assert.True(bomb.Length < 100_000);
        Assert.Equal(WordListProblem.Damaged, Problem("list.xlsx", bomb));
    }

    // MARK: the dictionary

    [Fact]
    public void Nothing_there_is_overwritten_and_a_repeat_counts_once()
    {
        var there = new Dictionary<string, string> { ["Krützel"] = "kritzel" };
        var plan = WordList.Plan(WordList.Read($"Krützel → Kreide, Tarabela, Voltaeris, Voltaeris, Volt eris → Voltaeris, Volt eris → Volt, ..., {new string('x', 81)}, Tarabela"), there, ["Tarabela"]);
        Assert.Equal("Voltaeris|Volt eris>Voltaeris", Said(plan.New));
        Assert.Equal((2, 3, false), (plan.Known, plan.Skipped, plan.TooMany));
    }

    [Fact]
    public void No_more_than_a_thousand_are_taken_at_once()
    {
        var plan = WordList.Plan(WordList.Read(string.Join(',', Enumerable.Range(0, 1200).Select(number => $"Wort{number}"))), new Dictionary<string, string>(), ["Wort7"]);
        Assert.Equal((1000, 1, 199, true), (plan.New.Count, plan.Known, plan.Skipped, plan.TooMany));
    }
}
