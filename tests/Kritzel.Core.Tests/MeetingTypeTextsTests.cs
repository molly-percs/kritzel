using Kritzel.Core.Localization;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class MeetingTypeTextsTests
{
    private static string Rules => Localized.T("Each of these parts is its own paragraph.", "Jeder dieser Teile ist ein eigener Absatz.");
    private static string Title => Localized.T("**Meeting title | DD.MM.YYYY**", "**Meetingtitel | TT.MM.JJJJ**");
    public static TheoryData<InterfaceLanguage> Languages => new(Enum.GetValues<InterfaceLanguage>());
    private static readonly string[] BuiltIn = [MeetingTypes.Standard, MeetingTypes.Client, MeetingTypes.Interview, MeetingTypes.Weekly];

    private static MeetingType Type(string folder, string id) => MeetingTypes.Load(folder, null).Single(type => type.Id == id);

    [Theory, MemberData(nameof(Languages))]
    public void A_built_in_text_is_shown_without_what_all_of_them_share_and_comes_back_whole(InterfaceLanguage language)
    {
        foreach (var id in BuiltIn)
        {
            using var _ = Localized.Use(language);
            var template = MeetingTypes.BuiltIn(id);
            var shown = MeetingTypeTexts.Shown(template.ReplaceLineEndings("\r\n") + "\r\n");
            Assert.DoesNotContain(Rules, shown);
            Assert.DoesNotContain(Title, shown);
            Assert.DoesNotContain("Markdown", shown);
            Assert.StartsWith(Localized.T("Write concise", "Schreibe aus dem Transkript"), shown);
            Assert.Equal(template.ReplaceLineEndings("\n"), MeetingTypeTexts.Whole(shown));
            // The windows may be in the other language by the time it is saved.
            using var other = Localized.Use(language == InterfaceLanguage.German ? InterfaceLanguage.English : InterfaceLanguage.German);
            Assert.Equal(shown, MeetingTypeTexts.Shown(template));
            Assert.Equal(template.ReplaceLineEndings("\n"), MeetingTypeTexts.Whole(shown.ReplaceLineEndings("\r\n")));
        }
    }

    [Theory]
    [InlineData("Kurze Minutes mit Beschlüssen und Aufgaben")]
    [InlineData("Short minutes with decisions and tasks\n\n**Decisions**\n- Decision\n**Tasks**\n- Task")]
    [InlineData("**Decisions**\n- From the transcript")]
    public void A_few_words_become_a_whole_instruction_and_are_shown_as_they_were_written(string text)
    {
        foreach (var language in Enum.GetValues<InterfaceLanguage>())
        {
            using var _ = Localized.Use(language);
            var whole = MeetingTypeTexts.Whole(text);
            Assert.Contains(Rules, whole);
            Assert.Contains(Title + "\n", whole);
            // What is to be done with the transcript is added only where nothing says it.
            Assert.Equal(!text.Contains("transcript"), whole.StartsWith(Localized.T("Write concise meeting notes", "Schreibe aus dem Transkript"), StringComparison.Ordinal));
            Assert.All(text.Split('\n'), line => Assert.Contains(line, whole));
            // The title stands above the first heading.
            if (text.Contains("**Decisions**")) Assert.True(whole.IndexOf(Title, StringComparison.Ordinal) < whole.IndexOf("**Decisions**", StringComparison.Ordinal));
            foreach (var later in Enum.GetValues<InterfaceLanguage>())
            {
                using var then = Localized.Use(later);
                Assert.Equal(text, MeetingTypeTexts.Shown(whole));
                Assert.Equal(whole, MeetingTypeTexts.Whole(whole));
                Assert.Equal(whole, MeetingTypeTexts.Whole(text, whole));
            }
        }
    }

    [Fact]
    public void A_text_changed_after_the_windows_got_another_language_keeps_its_own()
    {
        using var folder = new TemporaryDirectory();
        const string german = "Jeder dieser Teile ist ein eigener Absatz.", english = "Each of these parts";
        string first;
        using (Localized.Use(InterfaceLanguage.German)) first = MeetingTypeTexts.Whole("Nur Beschlüsse");
        using var _ = Localized.Use(InterfaceLanguage.English);
        MeetingTypeTexts.Save(folder.Path, null, "Runde", MeetingTypeTexts.Whole("Nur Beschlüsse und Fristen", first));
        var changed = Type(folder.Path, "Runde").Template;
        Assert.True(changed.Contains(german) && !changed.Contains(english));
        Assert.Equal("Nur Beschlüsse und Fristen", MeetingTypeTexts.Shown(changed));

        // A changed text of kritzel's own, and the way back from it, which is in the new language.
        var client = MeetingTypes.BuiltIn("client", InterfaceLanguage.German);
        var shown = MeetingTypeTexts.Shown(client) + "\nKurz.";
        MeetingTypeTexts.Save(folder.Path, "client", "client", shown);
        changed = Type(folder.Path, "client").Template;
        Assert.True(changed.Contains(german) && !changed.Contains(english));
        Assert.Equal(shown, MeetingTypeTexts.Shown(changed));
        MeetingTypeTexts.Save(folder.Path, "client", "client", MeetingTypeTexts.Whole(MeetingTypeTexts.Shown(MeetingTypes.BuiltIn("client")), changed));
        Assert.False(File.Exists(Path.Combine(folder.Path, "client.md")));
        Assert.StartsWith("Write concise client meeting notes", Type(folder.Path, "client").Template);
    }

    [Fact]
    public void Only_ones_own_words_make_a_type_another_one()
    {
        MeetingType Client(string template) => new("client", "Client", template);
        var english = Client(MeetingTypes.BuiltIn("client", InterfaceLanguage.English));
        var german = Client(MeetingTypes.BuiltIn("client", InterfaceLanguage.German));
        Assert.True(MeetingTypeTexts.Same(english, german));
        Assert.False(MeetingTypeTexts.Same(english, Client("mine")));
        Assert.False(MeetingTypeTexts.Same(english with { Id = "Board" }, german with { Id = "Board" }));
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
        var changed = SummaryTemplate.German.Replace("Keine Einleitung", "Eine Einleitung");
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
