using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class MeetingTypeTextsTests
{
    private const string Rules = "Jeder dieser Teile ist ein eigener Absatz.";
    private static readonly string[] BuiltIn = [MeetingTypes.Standard, MeetingTypes.Client, MeetingTypes.Interview, MeetingTypes.Weekly];

    private static MeetingType Type(string folder, string id) => MeetingTypes.Load(folder, null).Single(type => type.Id == id);

    [Fact]
    public void A_built_in_text_is_shown_without_what_all_of_them_share_and_comes_back_whole()
    {
        foreach (var id in BuiltIn)
        {
            var template = MeetingTypes.BuiltIn(id);
            var shown = MeetingTypeTexts.Shown(template.ReplaceLineEndings("\r\n") + "\r\n");
            Assert.DoesNotContain(Rules, shown);
            Assert.DoesNotContain("Meetingtitel", shown);
            Assert.DoesNotContain("Markdown", shown);
            Assert.StartsWith("Schreibe aus dem Transkript", shown);
            Assert.Equal(template.ReplaceLineEndings("\n"), MeetingTypeTexts.Whole(shown));
            Assert.Equal(template.ReplaceLineEndings("\n"), MeetingTypeTexts.Whole(shown.ReplaceLineEndings("\r\n")));
        }
    }

    [Theory]
    [InlineData("Kurze Minutes mit Beschlüssen und Aufgaben")]
    [InlineData("Short minutes with decisions and tasks\n\n**Decisions**\n- Decision\n**Tasks**\n- Task")]
    [InlineData("**Decisions**\n- From the transcript")]
    public void A_few_words_become_a_whole_instruction_and_are_shown_as_they_were_written(string text)
    {
        var whole = MeetingTypeTexts.Whole(text);
        Assert.Contains(Rules, whole);
        Assert.Contains("**Meetingtitel | TT.MM.JJJJ**\n", whole);
        // What is to be done with the transcript is added only where nothing says it.
        Assert.Equal(!text.Contains("transcript"), whole.StartsWith("Schreibe aus dem Transkript", StringComparison.Ordinal));
        Assert.All(text.Split('\n'), line => Assert.Contains(line, whole));
        Assert.Equal(text, MeetingTypeTexts.Shown(whole));
        Assert.Equal(whole, MeetingTypeTexts.Whole(MeetingTypeTexts.Shown(whole)));
        // The title stands above the first heading.
        if (text.Contains("**Decisions**")) Assert.True(whole.IndexOf("**Meetingtitel", StringComparison.Ordinal) < whole.IndexOf("**Decisions**", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_written_by_hand_is_used_and_shown_as_it_is()
    {
        using var folder = new TemporaryDirectory();
        const string byHand = "Only the decisions.\r\n\r\nNo title.";
        File.WriteAllText(Path.Combine(folder.Path, "Board.md"), byHand);
        Assert.Equal(byHand, Type(folder.Path, "Board").Template);
        Assert.Equal(byHand.ReplaceLineEndings("\n"), MeetingTypeTexts.Shown(byHand));
        // The rules changed by one word are somebody's own.
        var changed = SummaryTemplate.Default.Replace("Keine Einleitung", "Eine Einleitung");
        Assert.Equal(changed.ReplaceLineEndings("\n"), MeetingTypeTexts.Shown(changed));
    }

    [Fact]
    public void A_built_in_type_has_a_file_only_while_it_says_something_else()
    {
        using var root = new TemporaryDirectory();
        var folder = Path.Combine(root.Path, "templates");
        var shown = MeetingTypeTexts.Shown(MeetingTypes.BuiltIn("weekly"));
        MeetingTypeTexts.Save(folder, "weekly", "weekly", shown);
        Assert.False(Directory.Exists(folder));
        Assert.False(MeetingTypeTexts.IsChanged(Type(folder, "weekly")));

        MeetingTypeTexts.Save(folder, "weekly", "weekly", shown + "\r\nKurz.");
        Assert.True(MeetingTypeTexts.IsChanged(Type(folder, "weekly")));
        Assert.EndsWith("Kurz.", MeetingTypeTexts.Shown(Type(folder, "weekly").Template));
        Assert.Contains("\r\n", File.ReadAllText(Path.Combine(folder, "weekly.md")));

        // Written back by hand, and by a kritzel that put all of them there, it is the built-in one.
        MeetingTypeTexts.Save(folder, "weekly", "weekly", shown);
        Assert.Empty(Directory.GetFiles(folder));
        File.WriteAllText(Path.Combine(folder, "client.md"), MeetingTypes.BuiltIn("client").ReplaceLineEndings("\r\n") + "\r\n");
        Assert.False(MeetingTypeTexts.IsChanged(Type(folder, "client")));

        MeetingTypeTexts.Save(folder, "client", "client", "Anders");
        MeetingTypeTexts.Remove(folder, "client");
        Assert.Equal(MeetingTypes.BuiltIn("client"), Type(folder, "client").Template);
        MeetingTypeTexts.Remove(folder, "client");
    }

    [Fact]
    public void Ones_own_type_is_added_renamed_and_removed()
    {
        using var folder = new TemporaryDirectory();
        string[] Names() => [.. MeetingTypes.Load(folder.Path, null).Skip(4).Select(type => type.Name)];
        MeetingTypeTexts.Save(folder.Path, null, " Workshop ", "Ergebnisse zuerst");
        Assert.Equal(["Workshop"], Names());
        MeetingTypeTexts.Save(folder.Path, "Workshop", "workshop", "Ergebnisse zuletzt");
        Assert.Equal(["workshop"], Names());
        MeetingTypeTexts.Save(folder.Path, "workshop", "Retro v1.2", "Ergebnisse zuletzt");
        Assert.Equal(["Retro v1.2"], Names());
        Assert.Equal("Ergebnisse zuletzt", MeetingTypeTexts.Shown(Type(folder.Path, "Retro v1.2").Template));
        Assert.False(MeetingTypeTexts.IsChanged(Type(folder.Path, "Retro v1.2")));
        MeetingTypeTexts.Remove(folder.Path, "Retro v1.2");
        Assert.Empty(Names());
    }

    [Theory]
    [InlineData("Workshop", null)]
    [InlineData("Q&A (intern) 2.0", null)]
    [InlineData("  ", TypeNameProblem.Empty)]
    [InlineData("a/b", TypeNameProblem.Characters)]
    [InlineData(@"..\config", TypeNameProblem.Characters)]
    [InlineData("Was nun?", TypeNameProblem.Characters)]
    [InlineData("Zeile\tzwei", TypeNameProblem.Characters)]
    [InlineData("Ende.", TypeNameProblem.Characters)]
    [InlineData(".versteckt", TypeNameProblem.Characters)]
    [InlineData("~kopie", TypeNameProblem.Characters)]
    [InlineData("con", TypeNameProblem.Reserved)]
    [InlineData("Com1.team", TypeNameProblem.Reserved)]
    [InlineData("WEEKLY", TypeNameProblem.Taken)]
    [InlineData("Kundentermin", TypeNameProblem.Taken)]
    [InlineData("client", TypeNameProblem.Taken)]
    [InlineData("standard", TypeNameProblem.Taken)]
    [InlineData("board", TypeNameProblem.Taken)]
    [InlineData("Leer", TypeNameProblem.Taken)]
    public void A_name_has_to_be_one_for_a_file(string name, TypeNameProblem? expected)
    {
        using var folder = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(folder.Path, "Board.md"), "x");
        File.WriteAllText(Path.Combine(folder.Path, "Leer.md"), "");
        Assert.Equal(expected, MeetingTypeTexts.Check(name, folder.Path, null));
        Assert.Null(MeetingTypeTexts.Check("Board", folder.Path, "Board"));
        Assert.Null(MeetingTypeTexts.Check("BOARD", folder.Path, "Board"));
    }
}
