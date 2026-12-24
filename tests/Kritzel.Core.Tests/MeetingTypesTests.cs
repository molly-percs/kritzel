using System.Diagnostics;
using System.Text.Json;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class MeetingTypesTests
{
    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    // MARK: templates

    [Theory]
    [InlineData(MeetingTypes.Client, "**Zusagen des Kunden**")]
    [InlineData(MeetingTypes.Interview, "**Zitate**")]
    [InlineData(MeetingTypes.Weekly, "**Hindernisse**")]
    public void A_built_in_template_has_the_title_lines_and_the_rules_of_the_standard_one(string id, string own)
    {
        var template = MeetingTypes.BuiltIn(id);
        var standard = Lines(SummaryTemplate.Default);
        Assert.Equal(standard[2..4], Lines(template)[2..4]);
        Assert.StartsWith("**Meetingtitel | TT.MM.JJJJ**", standard[2]);
        Assert.Equal(standard[^1], Lines(template)[^1]);
        Assert.StartsWith("Jeder dieser Teile ist ein eigener Absatz.", standard[^1]);
        Assert.Contains(own, Lines(template));
        Assert.Single(Lines(template), line => line.StartsWith("**Meetingtitel"));
        Assert.DoesNotContain("Wesentliche Themen", template);
    }

    [Fact]
    public void The_standard_type_is_the_template_kritzel_always_used()
    {
        using var folder = new TemporaryDirectory();
        Assert.Equal(SummaryTemplate.Default, MeetingTypes.Load(folder.Path, " ")[0].Template);
        Assert.Equal("my own", MeetingTypes.Load(folder.Path, "my own")[0].Template);
        Assert.Equal(SummaryTemplate.Default, MeetingTypes.BuiltIn(MeetingTypes.Standard));
    }

    // MARK: the folder

    [Fact]
    public void Without_a_folder_there_are_the_built_in_types()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Equal(["standard", "client", "interview", "weekly"], MeetingTypes.Load(missing, null).Select(type => type.Id));
        using (Localized.Use(InterfaceLanguage.German))
            Assert.Equal(["Standard", "Kundentermin", "Interview", "Weekly"], MeetingTypes.Load(missing, null).Select(type => type.Name));
    }

    [Fact]
    public void A_file_wins_over_the_built_in_template_and_any_other_file_is_a_type_of_its_own()
    {
        using var folder = new TemporaryDirectory();
        void Put(string name, string text) => File.WriteAllText(Path.Combine(folder.Path, name), text);
        Put("Client.md", "\uFEFFmine\r\n");
        Put("weekly.md", "  \n");
        Put("Vorstand.md", "for the board");
        Put("Beirat.md", "for the council");
        Put("empty.md", "");
        Put("standard.md", "not a way to change the standard type");
        Put("notes.txt", "no template");
        var types = MeetingTypes.Load(folder.Path, null);
        Assert.Equal(["standard", "client", "interview", "weekly", "Beirat", "Vorstand"], types.Select(type => type.Id));
        Assert.Equal("mine", types[1].Template);
        Assert.Equal(MeetingTypes.BuiltIn("weekly"), types[3].Template);
        Assert.Equal(SummaryTemplate.Default, types[0].Template);
        Assert.Equal("for the board", MeetingTypes.Find(types, "vorstand").Template);
        Assert.Equal("standard", MeetingTypes.Find(types, "gone").Id);
        Assert.Equal("standard", MeetingTypes.Find(types, null).Id);
    }

    [Fact]
    public void A_file_that_cannot_be_read_leaves_the_built_in_template()
    {
        using var folder = new TemporaryDirectory();
        MeetingTypes.PrepareFolder(folder.Path);
        File.WriteAllText(Path.Combine(folder.Path, "client.md"), "mine");
        using var held = new FileStream(Path.Combine(folder.Path, "client.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(MeetingTypes.BuiltIn("client"), MeetingTypes.Load(folder.Path, null)[1].Template);
    }

    [Fact]
    public void Preparing_the_folder_writes_what_is_missing_and_touches_nothing_else()
    {
        using var folder = new TemporaryDirectory();
        var templates = Path.Combine(folder.Path, "templates");
        MeetingTypes.PrepareFolder(templates);
        Assert.Equal(["client.md", "interview.md", "weekly.md"], Directory.GetFiles(templates).Select(Path.GetFileName).Order());
        Assert.Equal(MeetingTypes.BuiltIn("weekly"), MeetingTypes.Load(templates, null)[3].Template.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(templates, "client.md"), "mine");
        File.Delete(Path.Combine(templates, "weekly.md"));
        MeetingTypes.PrepareFolder(templates);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(templates, "client.md")));
        Assert.True(File.Exists(Path.Combine(templates, "weekly.md")));
    }

    // MARK: the suggestion

    private static readonly IReadOnlyList<MeetingType> Types = MeetingTypes.Load("", null);

    private static string Guess(string? title) => MeetingTypes.Suggest(title, Types, _ => null).Id;

    [Theory]
    [InlineData("Interview Marketing", "interview")]
    [InlineData("Thesis-Interview 4", "interview")]
    [InlineData("Experteninterview", "interview")]
    [InlineData("Bewerbungsgespräch Backend", "interview")]
    [InlineData("VORSTELLUNGSGESPRÄCH", "interview")]
    [InlineData("Candidate call", "interview")]
    [InlineData("Weekly Sales", "weekly")]
    [InlineData("Jour fixe Einkauf", "weekly")]
    [InlineData("JF Controlling", "weekly")]
    [InlineData("Team stand-up", "weekly")]
    [InlineData("Status Projekt Nord", "weekly")]
    [InlineData("Kundentermin Nord", "client")]
    [InlineData("Kick-off Phase 2", "client")]
    [InlineData("Angebotspräsentation", "client")]
    [InlineData("Lenkungskreis", "client")]
    [InlineData("Interview mit Kunde", "interview")]
    [InlineData("Weekly Kunde Nord", "weekly")]
    [InlineData("Statuspflege im CRM", "standard")]
    [InlineData("Synchronsprecher", "standard")]
    [InlineData("Budget 2027", "standard")]
    [InlineData("", "standard")]
    [InlineData(null, "standard")]
    public void The_title_says_what_kind_of_meeting_it_probably_is(string? title, string type) => Assert.Equal(type, Guess(title));

    [Fact]
    public void The_last_meeting_of_the_same_name_counts_for_more_than_a_word()
    {
        Assert.Equal("client", MeetingTypes.Suggest("Weekly Nord", Types, _ => "client").Id);
        Assert.Equal("weekly", MeetingTypes.Suggest("Weekly Nord", Types, _ => "a type whose file is gone").Id);
    }

    // MARK: history

    private static string Session(string root, int number, string title, MeetingTypeChoice? choice)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, new DateTime(2026, 1, 1, 9, 0, 0).AddDays(number).ToString("yyyy.MM.dd-HHmm") + " " + number)).FullName;
        File.WriteAllText(Path.Combine(directory, "meta.json"), JsonSerializer.Serialize(new { title }));
        choice?.Write(directory);
        return directory;
    }

    [Theory]
    [InlineData("Weekly Sales", "weekly SALES (47)", true)]
    [InlineData("Weekly Sales 12.11.2026", "Weekly Sales 19.11.2026", true)]
    [InlineData("Jour fixe 12. November", "Jour fixe, 3. Dezember", true)]
    [InlineData("Review März 2027", "Review Apr 2027", true)]
    [InlineData("Weekly Sales", "Weekly Service", false)]
    [InlineData("May I present", "I present", false)]
    public void Titles_are_the_same_without_case_dates_and_numbers(string one, string other, bool same) =>
        Assert.Equal(same, MeetingTypeHistory.Key(one) == MeetingTypeHistory.Key(other));

    [Fact]
    public void The_newest_meeting_of_that_name_with_a_type_is_the_one_that_counts()
    {
        using var root = new TemporaryDirectory();
        Session(root.Path, 1, "Runde 1", new("client", true));
        Session(root.Path, 2, "Runde 2", new("weekly", false));
        Session(root.Path, 3, "Runde 3", null);
        Session(root.Path, 4, "Something else", new("interview", true));
        var asked = Session(root.Path, 5, "Runde 5", new("interview", false));
        Assert.Equal("weekly", MeetingTypeHistory.Last(root.Path, "Runde 5", asked + Path.DirectorySeparatorChar));
        Assert.Null(MeetingTypeHistory.Last(root.Path, "Another round", asked));
        Assert.Null(MeetingTypeHistory.Last(root.Path, "12.11.2026", asked));
        Assert.Null(MeetingTypeHistory.Last(Path.Combine(root.Path, "gone"), "Runde 5"));
    }

    [Fact]
    public void History_ends_after_so_many_folders_and_after_so_long()
    {
        using var root = new TemporaryDirectory();
        for (var number = 0; number < 500; number++)
            Session(root.Path, number, number is 100 ? "Too old" : number is 301 ? "Just in reach" : "Other", new("client", true));
        Assert.Equal("client", MeetingTypeHistory.Last(root.Path, "Just in reach", maximumTime: TimeSpan.FromMinutes(1)));
        Assert.Null(MeetingTypeHistory.Last(root.Path, "Too old", maximumTime: TimeSpan.FromMinutes(1)));
        Assert.Null(MeetingTypeHistory.Last(root.Path, "Just in reach", maximumTime: TimeSpan.Zero));
        var watch = Stopwatch.StartNew();
        MeetingTypeHistory.Last(root.Path, "Never held");
        // The limit is 300 ms and one folder; the rest is for a busy computer.
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1_000);
    }

    // MARK: the choice

    [Fact]
    public void A_choice_is_kept_as_the_plan_has_it()
    {
        using var folder = new TemporaryDirectory();
        Assert.Null(MeetingTypeChoice.Read(folder.Path));
        new MeetingTypeChoice("weekly", true).Write(folder.Path);
        Assert.Equal("""{"type":"weekly","by":"user"}""", File.ReadAllText(Path.Combine(folder.Path, "summary.type")));
        Assert.Equal(new MeetingTypeChoice("weekly", true), MeetingTypeChoice.Read(folder.Path));
        foreach (var broken in new[] { "", "{", "[]", """{"by":"user"}""", """{"type":5}""" })
        {
            File.WriteAllText(Path.Combine(folder.Path, "summary.type"), broken);
            Assert.Null(MeetingTypeChoice.Read(folder.Path));
        }
    }

    [Fact]
    public void A_guess_follows_the_title_until_there_is_a_summary()
    {
        using var root = new TemporaryDirectory();
        var session = Session(root.Path, 1, "Budget", null);
        Assert.Equal("standard", MeetingTypeChoice.Settle(session, "Budget", Types).Id);
        Assert.Equal("weekly", MeetingTypeChoice.Settle(session, "Weekly Budget", Types).Id);
        Assert.Equal(new MeetingTypeChoice("weekly", false), MeetingTypeChoice.Read(session));
        File.WriteAllText(Path.Combine(session, "summary.md"), "a note");
        Assert.Equal("weekly", MeetingTypeChoice.Settle(session, "Interview Budget", Types).Id);
    }

    [Fact]
    public void What_a_person_chose_is_never_changed()
    {
        using var root = new TemporaryDirectory();
        var session = Session(root.Path, 1, "Weekly", new("client", true));
        Assert.Equal("client", MeetingTypeChoice.Settle(session, "Weekly", Types).Id);
        new MeetingTypeChoice("Vorstand", true).Write(session);
        Assert.Equal("standard", MeetingTypeChoice.Settle(session, "Weekly", Types).Id);
        Assert.Equal(new MeetingTypeChoice("Vorstand", true), MeetingTypeChoice.Read(session));
    }

    [Fact]
    public void A_meeting_summarised_before_there_were_types_stays_as_it_is()
    {
        using var root = new TemporaryDirectory();
        var session = Session(root.Path, 1, "Weekly", null);
        File.WriteAllText(Path.Combine(session, "summary.md"), "a note");
        Assert.Equal("standard", MeetingTypeChoice.Settle(session, "Weekly", Types).Id);
        Assert.Null(MeetingTypeChoice.Read(session));
    }
}
