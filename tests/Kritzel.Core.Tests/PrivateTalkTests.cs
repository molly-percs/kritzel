using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class PrivateTalkTests
{
    private const long Step = 5_000;

    /// <summary>Lines of four seconds, one every five, by turns from the call and the microphone.</summary>
    private static TranscriptSegment[] Lines(params string[] texts) =>
        texts.Select((text, index) => new TranscriptSegment(index * Step, index * Step + 4_000, text, index % 2 == 0 ? "them" : "me")).ToArray();

    private static TranscriptSegment[] Many(int count) => Lines(Enumerable.Range(1, count).Select(number => $"this is what line {number} says").ToArray());

    private static PrivateTalkChunk Chunk(int first, int last) => new(first, last, "KXRT", "PLMQ", "");

    private static (PrivateTalkChunk, IReadOnlyList<PrivateTalkRange>) Answer(int first, int last, params PrivateTalkRange[] ranges) => (Chunk(first, last), ranges);

    private static PrivateTalkRange Sure(int from, int to) => new(from, to, true);

    private static (int, int)[] Cut(IReadOnlyList<TranscriptSegment> segments, IReadOnlyList<long> marks, params (PrivateTalkChunk, IReadOnlyList<PrivateTalkRange>)[] answers) =>
        PrivateTalkPlan.Build(segments, marks, answers).Passages.Select(passage => (passage.From, passage.To)).ToArray();

    // MARK: the answer

    private static IReadOnlyList<PrivateTalkRange>? Parse(string remove, string seen = """["KXRT","PLMQ"]""") =>
        PrivateTalkAnswer.Parse($$"""{"seen":{{seen}},"remove":{{remove}}}""", Chunk(11, 30));

    [Fact]
    public void An_answer_is_read_with_its_confidence()
    {
        Assert.Equal([Sure(11, 14), new PrivateTalkRange(20, 20, false), new PrivateTalkRange(28, 30, false)], Parse("""
            [{"from":11,"to":14,"kind":"small_talk","confidence":"high"},
             {"from":20,"to":20,"kind":"gossip","confidence":"medium"},
             {"from":28,"to":30,"kind":"private","confidence":"low"}]
            """)!);
        Assert.Empty(Parse("[]")!);
    }

    [Fact]
    public void Text_around_the_answer_and_fields_nobody_asked_for_do_no_harm()
    {
        const string json = """{"note":"done","seen":["KXRT","PLMQ"],"remove":[{"from":12,"to":13,"confidence":"High","why":"weather"}]}""";
        Assert.Equal([Sure(12, 13)], PrivateTalkAnswer.Parse($"Here is what I found:\n```json\n{json}\n```\nAnything else?", Chunk(11, 30))!);
    }

    [Theory]
    [InlineData("""[{"from":10,"to":12,"confidence":"high"}]""")]
    [InlineData("""[{"from":29,"to":31,"confidence":"high"}]""")]
    [InlineData("""[{"from":14,"to":13,"confidence":"high"}]""")]
    [InlineData("""[{"from":12,"to":13,"confidence":"high"},{"from":0,"to":0,"confidence":"low"}]""")]
    [InlineData("""[{"from":12.5,"to":13,"confidence":"high"}]""")]
    [InlineData("""[{"from":"12","to":"13","confidence":"high"}]""")]
    [InlineData("""[{"from":12,"confidence":"high"}]""")]
    [InlineData("""[{"from":12,"to":13}]""")]
    [InlineData("""[{"from":12,"to":13,"confidence":"certain"}]""")]
    [InlineData("""[[12,13]]""")]
    [InlineData("null")]
    public void One_wrong_number_or_a_missing_one_spoils_the_whole_answer(string remove) => Assert.Null(Parse(remove));

    [Theory]
    [InlineData("""["KXRT","WRNG"]""")]
    [InlineData("""["PLMQ","KXRT"]""")]
    [InlineData("""["KXRT"]""")]
    [InlineData("""["KXRT","PLMQ","PLMQ"]""")]
    [InlineData("""["KXRT",null]""")]
    [InlineData("\"KXRT PLMQ\"")]
    public void Without_both_codes_the_model_did_not_see_the_whole_text(string seen) => Assert.Null(Parse("[]", seen));

    [Theory]
    [InlineData("")]
    [InlineData("Nothing private in here.")]
    [InlineData("""{"seen":["KXRT","PLMQ"]}""")]
    [InlineData("""{"remove":[]}""")]
    [InlineData("""{"seen":["KXRT","PLMQ"],"remove":[{"from":12,"to":13,"confidence":"high"}""")]
    [InlineData("}{")]
    public void What_is_no_complete_answer_is_never_taken_for_nothing_found(string text) => Assert.Null(PrivateTalkAnswer.Parse(text, Chunk(11, 30)));

    // MARK: what is cut

    [Fact]
    public void Only_what_the_model_is_sure_of_is_cut()
    {
        var plan = PrivateTalkPlan.Build(Many(20), [], [Answer(1, 20, Sure(2, 4), new PrivateTalkRange(8, 10, false), Sure(15, 15))]);
        Assert.Equal([new PrivatePassage(2, 4, Step, 3 * Step + 4_000), new PrivatePassage(15, 15, 14 * Step, 14 * Step + 4_000)], plan.Passages);
        Assert.Equal(0.2, plan.Share, 6);
        Assert.False(plan.Ask);
    }

    [Fact]
    public void Ranges_that_touch_or_overlap_are_one_passage() =>
        Assert.Equal([(2, 9)], Cut(Many(20), [], Answer(1, 20, Sure(5, 9), Sure(2, 4), Sure(3, 6))));

    [Fact]
    public void A_line_in_two_chunks_is_cut_only_if_both_say_so() =>
        Assert.Equal([(8, 9), (13, 16), (21, 22)], Cut(Many(30), [], Answer(1, 20, Sure(8, 9), Sure(13, 20)), Answer(11, 30, Sure(11, 16), Sure(21, 22))));

    [Fact]
    public void A_remembered_moment_and_the_minute_before_it_stay()
    {
        // Line 21 runs from 100 to 104 seconds, line 9 from 40 to 44.
        Assert.Equal([(1, 8), (22, 30)], Cut(Many(30), [102_000], Answer(1, 30, Sure(1, 30))));
        // Marked in the pause after line 21, which is then the one that was meant.
        Assert.Equal([(1, 9), (22, 30)], Cut(Many(30), [104_500], Answer(1, 30, Sure(1, 30))));
        Assert.Equal([(4, 30)], Cut(Many(30), [12_000], Answer(1, 30, Sure(1, 30))));
    }

    private static TranscriptSegment[] Between(string text) => Lines("one two three four", text, "one two three four", "and this is about the work");

    [Theory]
    [InlineData("Haha.")]
    [InlineData("Ja, genau.")]
    [InlineData("Mm-hmm.")]
    [InlineData("Oh. Okay, right, yeah...")]
    public void A_line_of_nothing_but_filler_between_cut_ones_goes_with_them(string text) =>
        Assert.Equal([(1, 3)], Cut(Between(text), [], Answer(1, 4, Sure(1, 1), Sure(3, 3))));

    [Theory]
    [InlineData("Budget steht.")]
    [InlineData("Ja, Freitag.")]
    [InlineData("Okay, 14.")]
    [InlineData("Nein.")]
    [InlineData("Agreed, yes.")]
    [InlineData("...")]
    public void A_short_line_the_model_left_out_stays_however_short_it_is(string text) =>
        Assert.Equal([(1, 1), (3, 3)], Cut(Between(text), [], Answer(1, 4, Sure(1, 1), Sure(3, 3))));

    [Fact]
    public void Filler_stays_beside_what_stays_and_where_somebody_marked_it()
    {
        Assert.Equal([(1, 1)], Cut(Between("Haha."), [], Answer(1, 4, Sure(1, 1))));
        TranscriptSegment[] lines = [new(0, 4_000, "one two three four", "me"), new(62_000, 63_000, "Ja, genau.", "them"), new(70_000, 74_000, "one two three four", "me")];
        Assert.Equal([(1, 1), (3, 3)], Cut(lines, [66_000], Answer(1, 3, Sure(1, 1), Sure(3, 3))));
    }

    [Fact]
    public void Above_forty_per_cent_of_the_words_somebody_is_asked_first()
    {
        Assert.False(PrivateTalkPlan.Build(Many(10), [], [Answer(1, 10, Sure(1, 4))]).Ask);
        var plan = PrivateTalkPlan.Build(Many(10), [], [Answer(1, 10, Sure(1, 5))]);
        Assert.True(plan.Ask);
        Assert.Equal(0.5, plan.Share, 6);
        Assert.Equal((1, 5), (plan.Passages[0].From, plan.Passages[0].To));
    }

    [Fact]
    public void Words_count_for_the_share_and_not_lines()
    {
        var lines = Lines("yes", "no", "one two three four five six seven eight");
        Assert.Equal(0.2, PrivateTalkPlan.Build(lines, [], [Answer(1, 3, Sure(1, 2))]).Share, 6);
    }

    // MARK: asking

    [Fact]
    public async Task Every_chunk_is_asked_about_and_the_answers_become_one_plan()
    {
        var asked = 0;
        var plan = await PrivateTalkFinder.FindAsync(Many(100), "Weekly", null, null, [], 2_000, (system, prompt, _) =>
        {
            asked++;
            Assert.Equal(PrivateTalkPrompt.System, system);
            var lines = prompt.Split('\n');
            var numbers = lines[3..^1].Select(line => int.Parse(line.Split(' ')[0])).ToArray();
            var found = numbers.Where(number => number is >= 40 and <= 60).ToArray();
            var remove = found.Length == 0 ? "" : $$"""{"from":{{found[0]}},"to":{{found[^1]}},"kind":"gossip","confidence":"high"}""";
            return Task.FromResult($$"""{"seen":["{{lines[2]}}","{{lines[^1]}}"],"remove":[{{remove}}]}""");
        }, CancellationToken.None);
        Assert.True(asked > 2);
        Assert.Equal([(40, 60)], plan.Passages.Select(passage => (passage.From, passage.To)));
    }

    [Fact]
    public async Task An_answer_that_cannot_be_used_is_a_failed_attempt()
    {
        var failure = await Assert.ThrowsAsync<ProcessingFailure>(() => PrivateTalkFinder.FindAsync(Many(5), "Weekly", null, null, [], 60_000,
            (_, _, _) => Task.FromResult("""{"seen":["AAAA","BBBB"],"remove":[]}"""), CancellationToken.None));
        Assert.Equal(FailureKind.Recording, failure.Kind);
    }

    [Fact]
    public async Task Nobody_is_asked_about_an_empty_transcript()
    {
        var plan = await PrivateTalkFinder.FindAsync([], "Weekly", null, null, [], 60_000, (_, _, _) => throw new InvalidOperationException(), CancellationToken.None);
        Assert.Empty(plan.Passages);
        Assert.False(plan.Ask);
    }
}
