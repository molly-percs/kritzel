using Kritzel.Core.Localization;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class MeetingMarksTests
{
    private static readonly TranscriptSegment[] Talk =
    [
        new(0, 4_000, "Good morning.", "them A"), new(60_000, 70_000, "The budget is 40,000.", "them A"),
        new(100_000, 110_000, "Fine with me.", "me"), new(300_000, 310_000, "Then we are done.", "them B"),
    ];

    private static string FileIn(TemporaryDirectory folder) => Path.Combine(folder.Path, MeetingMarks.FileName);

    // MARK: the file

    [Fact]
    public void Marks_are_kept_with_their_last_keyword_until_they_are_taken_back()
    {
        using var folder = new TemporaryDirectory();
        var late = MeetingMarks.Add(folder.Path, 754_000);
        var early = MeetingMarks.Add(folder.Path, 12_000);
        var gone = MeetingMarks.Add(folder.Path, 20_000);
        MeetingMarks.SetKeyword(folder.Path, late.Id, "Budgt");
        MeetingMarks.SetKeyword(folder.Path, late.Id, " Budget\nfür März ");
        MeetingMarks.Remove(folder.Path, gone.Id);
        Assert.Equal([early, late with { Keyword = "Budget für März" }], MeetingMarks.Read(folder.Path));
        Assert.Equal(6, File.ReadAllLines(FileIn(folder)).Length);

        MeetingMarks.SetKeyword(folder.Path, late.Id, "");
        Assert.Equal([early, late], MeetingMarks.Read(folder.Path));
    }

    [Fact]
    public void The_lines_are_those_of_the_plan() => Assert.Equal([new MeetingMark("7f3a", 754_000, "Budget")], MeetingMarks.Fold("""
        {"id":"7f3a","at_ms":754000}
        {"id":"7f3a","keyword":"Budget"}
        {"id":"0001","at_ms":5}
        {"id":"0001","removed":true}
        """));

    [Fact]
    public void A_broken_line_costs_nothing_but_itself() => Assert.Equal([new MeetingMark("a", 1), new MeetingMark("b", 2)], MeetingMarks.Fold("""
        {"id":"a","at_ms":1}
        {"id":"a","keyw
        {"id":"x","keyword":"for a mark nobody set"}
        {"at_ms":7}
        null
        {"id":"b","at_ms":2}
        """));

    [Fact]
    public void After_a_crash_in_the_middle_of_a_line_the_next_mark_is_not_lost()
    {
        using var folder = new TemporaryDirectory();
        File.WriteAllText(FileIn(folder), "{\"id\":\"a\",\"at_ms\":1}\n{\"id\":\"b\",\"at");
        var mark = MeetingMarks.Add(folder.Path, 9_000);
        Assert.Equal([new MeetingMark("a", 1), mark], MeetingMarks.Read(folder.Path));
    }

    [Fact]
    public void A_mark_that_cannot_be_saved_says_so_and_one_that_cannot_be_read_does_not()
    {
        using var folder = new TemporaryDirectory();
        Assert.Empty(MeetingMarks.Read(folder.Path));
        MeetingMarks.Add(folder.Path, 1);
        using var held = new FileStream(FileIn(folder), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => MeetingMarks.Add(folder.Path, 2));
        Assert.Empty(MeetingMarks.Read(folder.Path));
    }

    // MARK: the transcript

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4_000, 1)]
    [InlineData(65_000, 1)]
    [InlineData(80_000, 2)]
    [InlineData(310_000, 4)]
    [InlineData(900_000, 4)]
    public void A_mark_stands_before_the_first_line_that_ends_after_it(long at, int index) =>
        Assert.Equal([index], MeetingMarks.Placed(Talk, [new("a", at)]).Select(group => group.Key));

    [Fact]
    public void Marks_at_one_place_come_in_the_order_of_their_times()
    {
        var placed = MeetingMarks.Placed(Talk, [new("b", 90_000), new("a", 80_000)]);
        Assert.Equal(["a", "b"], placed[2].Select(mark => mark.Id));
        Assert.Empty(placed[0]);
        Assert.Equal("a", Assert.Single(MeetingMarks.Placed([], [new("a", 5)])[0]).Id);
    }

    [Fact]
    public void A_line_reads_like_the_transcript_around_it()
    {
        Assert.Equal("★ [12:34] Remembered: Budget", MeetingMarks.Line(new("a", 754_900, "Budget")));
        Assert.Equal("★ [1:02:03] Remembered", MeetingMarks.Line(new("a", 3_723_000)));
        using (Localized.Use(InterfaceLanguage.German)) Assert.Equal("★ [0:05] Gemerkt: Budget", MeetingMarks.Line(new("a", 5_000, "Budget")));
    }

    // MARK: the summary

    private static readonly MeetingMark[] Marks = [new("a", 105_000, "Budget"), new("b", 305_000)];

    [Fact]
    public void Both_prompts_have_the_rule_and_without_marks_neither_changes()
    {
        Assert.Contains("★ 12:34", MarkedSummary.WithInstruction("template", Marks));
        Assert.EndsWith("★ 1:45 (Budget), ★ 5:05.", MarkedSummary.WithMergeInstruction("template", Marks));
        Assert.Equal("template", MarkedSummary.WithInstruction("template", []));
        Assert.Equal("template", MarkedSummary.WithMergeInstruction("template", []));
    }

    [Theory]
    [InlineData("- Budget approved ★ 1:45\n- Done ★ 5:05", "")]
    [InlineData("- Budget approved ★ [01:45], ★5:05", "")]
    [InlineData("- Budget approved ★ 1:45 und 5:05", "")]
    [InlineData("- Budget approved ★ 1:45", "b")]
    [InlineData("- Budget approved at 1:45 and 5:05", "a b")]
    [InlineData("- Budget approved ★ 1:45:00, ★ 15:05", "a b")]
    [InlineData("", "a b")]
    public void A_mark_is_covered_by_its_star_and_its_time(string note, string missing) =>
        Assert.Equal(missing, string.Join(' ', MarkedSummary.Missing(note, Marks).Select(mark => mark.Id)));

    [Fact]
    public void Two_marks_in_one_second_share_a_star_and_an_hour_is_counted() =>
        Assert.Empty(MarkedSummary.Missing("★ 1:45 ★ 1:02:03", [new("a", 105_100), new("b", 105_900), new("c", 3_723_000)]));

    private static async Task<(string Note, int Asked)> Complete(string note, Func<string, string> answer)
    {
        var asked = 0;
        var result = await MarkedSummary.CompleteAsync(note, Marks, Talk, new Dictionary<string, string> { ["them A"] = "Anna" }, (_, prompt, _) =>
        {
            asked++;
            return Task.FromResult(answer(prompt));
        }, CancellationToken.None);
        return (result, asked);
    }

    [Fact]
    public async Task Nobody_is_asked_again_about_a_note_with_all_marks()
    {
        const string note = "- Budget ★ 1:45\n- Done ★ 5:05";
        Assert.Equal((note, 0), await Complete(note, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task The_model_is_asked_once_more_with_the_missing_ones_only()
    {
        const string note = "- Budget ★ 1:45";
        var (result, asked) = await Complete(note, prompt =>
        {
            Assert.Contains("★ 5:05\nthem B: Then we are done.", prompt);
            Assert.DoesNotContain("The budget is 40,000.", prompt);
            return note + "\n- Done ★ 5:05";
        });
        Assert.Equal((note + "\n- Done ★ 5:05", 1), (result, asked));
    }

    [Theory]
    [InlineData("- A note about something else entirely")]
    [InlineData("")]
    public async Task What_a_model_ignores_twice_kritzel_adds_itself(string second)
    {
        const string note = "- A note about something else";
        var (result, asked) = await Complete(note, _ => second);
        Assert.Equal(1, asked);
        Assert.Equal("""
            - A note about something else

            **Remembered**
            - ★ 1:45 (Budget)
              - Anna: The budget is 40,000.
              - me: Fine with me.
            - ★ 5:05
              - them B: Then we are done.

            """.ReplaceLineEndings("\n"), result);
        Assert.Empty(MarkedSummary.Missing(result, Marks));
    }

    [Fact]
    public async Task An_answer_that_loses_the_note_or_a_mark_is_not_taken()
    {
        var note = "- Budget ★ 1:45\n" + string.Join('\n', Enumerable.Repeat("- Something that was decided", 5));
        Assert.StartsWith(note, (await Complete(note, _ => "- Done ★ 5:05, ★ 1:45")).Note);
        Assert.StartsWith(note, (await Complete(note, _ => note.Replace("★ 1:45", "★ 5:05"))).Note);
    }

    [Fact]
    public void A_mark_is_saved_and_read_while_another_program_reads_the_file()
    {
        var directory = Directory.CreateTempSubdirectory("kritzel-marked-").FullName;
        try
        {
            MeetingMarks.Add(directory, 1000);
            using (File.Open(Path.Combine(directory, MeetingMarks.FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                MeetingMarks.Add(directory, 2000);
            using (File.Open(Path.Combine(directory, MeetingMarks.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                Assert.Equal(2, MeetingMarks.Read(directory).Count);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task The_written_transcript_has_the_marks_and_is_the_same_as_ever_without_them()
    {
        var directory = Directory.CreateTempSubdirectory("kritzel-marked-").FullName;
        try
        {
            var transcript = new TranscriptDocument("local", "parakeet", DateTimeOffset.UnixEpoch, [new(0, 4000, "First", "me"), new(5000, 9000, "Second", "them")]);
            var plain = $"# T{Environment.NewLine}{Environment.NewLine}engine: local (parakeet){Environment.NewLine}{Environment.NewLine}"
                + $"**[0:00] me:** First{Environment.NewLine}{Environment.NewLine}**[0:05] them:** Second{Environment.NewLine}{Environment.NewLine}";
            await TranscriptWriter.WriteAsync(directory, "T", transcript);
            Assert.Equal(plain, await File.ReadAllTextAsync(Path.Combine(directory, "transcript.md")));
            var json = await File.ReadAllTextAsync(Path.Combine(directory, "transcript.json"));

            var first = MeetingMarks.Add(directory, 6000);
            MeetingMarks.SetKeyword(directory, first.Id, "Budget");
            MeetingMarks.Add(directory, 99_000);
            await TranscriptWriter.WriteAsync(directory, "T", transcript);
            Assert.Equal(plain.Replace("**[0:05]", $"★ [0:06] {MeetingMarksLine("Budget")}{Environment.NewLine}{Environment.NewLine}**[0:05]")
                + $"★ [1:39] {MeetingMarksLine(null)}{Environment.NewLine}{Environment.NewLine}", await File.ReadAllTextAsync(Path.Combine(directory, "transcript.md")));
            // Its data knows nothing of them, and an archived version takes them along.
            Assert.Equal(json, await File.ReadAllTextAsync(Path.Combine(directory, "transcript.json")));
            await TranscriptVersions.ArchiveCurrentAsync(directory);
            Assert.Equal(2, MeetingMarks.Read(Directory.GetDirectories(Path.Combine(directory, "transcripts")).Single()).Count);
        }
        finally { Directory.Delete(directory, true); }

        static string MeetingMarksLine(string? word) => MeetingMarks.Line(new MeetingMark("x", 0, word))["★ [0:00] ".Length..];
    }

    [Fact]
    public async Task A_note_is_not_lost_because_the_second_request_fails() =>
        Assert.StartsWith("- Budget ★ 1:45\n\n**Remembered**\n- ★ 5:05", (await Complete("- Budget ★ 1:45", _ => throw new ProcessingFailure(FailureKind.Transient, "busy"))).Note);
}
