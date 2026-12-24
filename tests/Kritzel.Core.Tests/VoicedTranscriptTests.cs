using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class VoicedTranscriptTests
{
    private const long Step = 450;

    /// <summary>Words of 400 ms with 50 ms between them.</summary>
    private static TimedWord[] Say(long start, string text) =>
        text.Split(' ').Select((word, index) => new TimedWord(start + index * Step, start + index * Step + 400, word)).ToArray();

    /// <summary>A sentence of so many words that say nothing twice, so that no line looks like the echo of another.</summary>
    private static TimedWord[] Talk(long start, int words, string about) =>
        Say(start, string.Join(' ', Enumerable.Range(0, words).Select(index => $"{about}{start / 100}x{index}")) + ".");

    private static VoiceTurn Turn(TimedWord[] words, int voice) => new(words[0].StartMs, words[^1].EndMs, voice);

    private static SideWords Me(IEnumerable<TimedWord> words, IReadOnlyList<VoiceTurn>? turns = null, int offset = 0) => new("me", words.ToArray(), turns, offset);

    private static SideWords Them(IEnumerable<TimedWord> words, IReadOnlyList<VoiceTurn>? turns = null, int offset = 0) => new("them", words.ToArray(), turns, offset);

    private static IReadOnlyList<TranscriptSegment> Build(SideWords microphone, SideWords call) => VoicedTranscript.Build(microphone, call, VoiceRules.Default);

    private static (string?, string)[] Lines(SideWords microphone, SideWords call) =>
        Build(microphone, call).Select(segment => (segment.Speaker, segment.Text)).ToArray();

    // MARK: without voices

    /// <summary>The way from words to lines as 1.2.0 went it, copied from there.</summary>
    private static IReadOnlyList<TranscriptSegment> As_1_2_0(SideWords microphone, SideWords call)
    {
        static IEnumerable<TranscriptSegment> Segments(SideWords side)
        {
            var segments = new List<TranscriptSegment>();
            var current = new List<TimedWord>();
            void Flush()
            {
                if (current.Count == 0) return;
                segments.Add(new TranscriptSegment(current[0].StartMs, current[^1].EndMs, string.Join(' ', current.Select(word => word.Text))));
                current.Clear();
            }
            foreach (var word in side.Words)
            {
                if (current.Count > 0 && word.StartMs - current[^1].EndMs > 1000) Flush();
                current.Add(word);
                if (word.Text[^1] is '.' or '?' or '!' || current.Count >= 60) Flush();
            }
            Flush();
            return segments.Select(segment => segment with
            {
                StartMs = segment.StartMs + side.OffsetMs, EndMs = segment.EndMs + side.OffsetMs, Speaker = SpeakerLabels.Raw(side.Side, ""),
            });
        }
        return TranscriptEchoFilter.Filter(SpeakerLabels.Assign(Segments(microphone).Concat(Segments(call)).OrderBy(segment => segment.StartMs).ToArray()));
    }

    [Fact]
    public void Without_voices_the_lines_are_those_of_1_2_0()
    {
        var call = Say(0, "Wir müssen die Testversion am Freitag ausliefern. Vielen Dank.");
        var microphone = Say(300, "wir müssen die Testversion Freitag ausliefern").Concat(Say(4_000, "Einverstanden, machen wir.")).ToArray();
        Same(Me(microphone), Them(call));
        Same(Me(microphone, offset: 120), Them(call, offset: 40));
        Same(Me([]), Them(call));
        Same(Me(microphone), Them([]));
        Same(Me([]), new SideWords("", call, null, 0));
        Same(Me([]), Them([]));

        // And of whole conversations with pauses, long sentences and echo in them.
        for (var seed = 0; seed < 50; seed++)
        {
            var random = new Random(seed);
            TimedWord[] Speech()
            {
                var at = 0L;
                return Enumerable.Range(0, 400).Select(_ =>
                {
                    at += random.Next(20) == 0 ? random.Next(900, 1_200) : random.Next(0, 200);
                    var word = new TimedWord(at, at + random.Next(80, 600), $"wort{random.Next(40)}" + (random.Next(15) == 0 ? ".?!"[random.Next(3)] : ""));
                    at = word.EndMs;
                    return word;
                }).ToArray();
            }
            var theirs = Speech();
            var mine = Speech().Where(word => word.StartMs > 60_000).Concat(theirs.Where(word => word.StartMs < 60_000)).OrderBy(word => word.StartMs).ToArray();
            Same(Me(mine, offset: random.Next(500)), Them(theirs, offset: random.Next(500)));
        }

        static void Same(SideWords microphone, SideWords call)
        {
            var before = As_1_2_0(microphone, call);
            Assert.Equal(before, Build(microphone, call));
            // Somebody listened and heard no voice: that is no reason for another transcript either.
            Assert.Equal(before, Build(microphone with { Turns = [] }, call with { Turns = [] }));
        }
    }

    // MARK: words to voices

    [Fact]
    public void Two_voices_taking_turns_get_letters_in_order_of_appearance()
    {
        TimedWord[][] said = [Talk(0, 16, "a"), Talk(8_000, 16, "b"), Talk(16_000, 16, "c")];
        // The model numbers voices as it likes; the letters follow the conversation. A turn after the last word is nobody's.
        var lines = Build(Me([]), Them(said.SelectMany(words => words), [Turn(said[0], 5), Turn(said[1], 2), Turn(said[2], 5), new(90_000, 99_000, 7)], offset: 250));

        Assert.Equal(["them A", "them B", "them A"], lines.Select(line => line.Speaker));
        Assert.Equal([250L, 8_250L, 16_250L], lines.Select(line => line.StartMs));
    }

    [Fact]
    public void A_line_is_cut_where_the_voice_changes_without_a_full_stop()
    {
        var words = Say(0, string.Join(' ', Enumerable.Repeat("eins", 15).Concat(Enumerable.Repeat("zwei", 15))));

        Assert.Equal([("them A", string.Join(' ', Enumerable.Repeat("eins", 15))), ("them B", string.Join(' ', Enumerable.Repeat("zwei", 15)))],
            Lines(Me([]), Them(words, [new(0, 15 * Step, 0), new(15 * Step, 30 * Step, 1)])));
    }

    /// <summary>Two people with enough to say to count, and in the middle a sentence the test is about.</summary>
    private static (string?, string)[] Middle(TimedWord[] sentence, params VoiceTurn[] turns)
    {
        var (first, last) = (Talk(0, 20, "a"), Talk(60_000, 20, "b"));
        var lines = Lines(Me([]), Them([.. first, .. sentence, .. last], [Turn(first, 0), .. turns, Turn(last, 1)]));
        Assert.Equal(("them A", "them B"), (lines[0].Item1, lines[^1].Item1));
        return lines[1..^1];
    }

    [Fact]
    public void One_word_of_another_voice_inside_a_sentence_is_a_slip()
    {
        var sentence = Say(20_000, "Wir liefern am Freitag die erste Fassung aus.");
        Assert.Equal([("them A", "Wir liefern am Freitag die erste Fassung aus.")],
            Middle(sentence, new(20_000, 21_350, 0), new(21_350, 21_760, 1), new(21_800, 24_000, 0)));
        // At its beginning and at its end too.
        Assert.Single(Middle(sentence, new(20_000, 20_410, 1), new(20_440, 24_000, 0)));
        Assert.Single(Middle(sentence, new(20_000, 23_140, 0), new(23_145, 24_000, 1)));
    }

    [Fact]
    public void Three_words_or_long_enough_ones_inside_a_sentence_are_somebody_else()
    {
        var sentence = Say(20_000, "Wir liefern am Freitag die erste Fassung aus.");
        Assert.Equal([("them A", "Wir liefern am"), ("them B", "Freitag die erste"), ("them A", "Fassung aus.")],
            Middle(sentence, new(20_000, 21_340, 0), new(21_345, 22_690, 1), new(22_695, 24_000, 0)));

        TimedWord[] slow = [.. Say(20_000, "Und das ist eine"), new(21_800, 22_650, "Datenschutzgrundverordnungsfrage"), .. Say(22_700, "für die Rechtsabteilung bei euch.")];
        Assert.Equal(["them A", "them B", "them A"], Middle(slow, new(20_000, 21_780, 0), new(21_790, 22_660, 1), new(22_690, 25_000, 0)).Select(line => line.Item1));
    }

    [Fact]
    public void A_short_sentence_in_between_keeps_its_voice()
    {
        TimedWord[] words = [.. Say(20_000, "Wir liefern am Freitag."), .. Say(21_800, "Ja, genau."), .. Say(22_700, "Dann ist alles fertig.")];

        Assert.Equal([("them A", "Wir liefern am Freitag."), ("them B", "Ja, genau."), ("them A", "Dann ist alles fertig.")],
            Middle(words, new(20_000, 21_760, 0), new(21_790, 22_660, 1), new(22_690, 25_000, 0)));
    }

    [Fact]
    public void Where_two_talk_at_once_a_word_goes_to_the_one_who_covers_most_of_it()
    {
        var sentence = Say(20_000, "Wir liefern am Freitag die erste Fassung aus.");
        // The second voice begins while the first still speaks: the fourth word is covered by both alike, the fifth more by the second.
        Assert.Equal([("them A", "Wir liefern am Freitag"), ("them B", "die erste Fassung aus.")],
            Middle(sentence, new(20_000, 21_900, 0), new(21_340, 24_000, 1)));
    }

    [Fact]
    public void A_word_outside_every_turn_goes_with_its_neighbour()
    {
        // Close to a turn, it is part of it; the turn before it is the nearer one.
        Assert.Equal(["them A"], Middle(Say(20_000, "Hallo."), new VoiceTurn(19_000, 19_800, 0), new VoiceTurn(20_650, 21_000, 1)).Select(line => line.Item1));
        // Far from any, it goes on with the word before it, however near the next one is.
        TimedWord[] after = [.. Say(20_000, "Na gut so."), new(22_000, 22_300, "Okay."), .. Say(23_000, "Was ist damit?")];
        Assert.Equal(["them B", "them B", "them A"], Middle(after, new(20_000, 21_300, 1), new(22_600, 24_500, 0)).Select(line => line.Item1));
        // Unless that one was over a second ago.
        TimedWord[] pause = [.. Say(20_000, "Na gut so."), new(22_400, 22_600, "Okay."), .. Say(23_000, "Was ist damit?")];
        Assert.Equal(["them B", "them A", "them A"], Middle(pause, new(20_000, 21_300, 1), new(23_000, 24_500, 0)).Select(line => line.Item1));
    }

    [Fact]
    public void A_voice_of_three_seconds_is_part_of_the_one_nearest_to_it()
    {
        TimedWord[][] said = [Talk(0, 20, "a"), Talk(9_100, 7, "g"), Talk(14_000, 20, "b")];
        Assert.Equal(["them A", "them A", "them B"],
            Lines(Me([]), Them(said.SelectMany(words => words), said.Select(Turn).ToArray())).Select(line => line.Item1));
        said[1] = Talk(10_500, 7, "g");
        Assert.Equal(["them A", "them B", "them B"],
            Lines(Me([]), Them(said.SelectMany(words => words), said.Select(Turn).ToArray())).Select(line => line.Item1));

        // With nobody else there to join it, the call has one voice and needs no letter.
        Assert.Equal(["them", "them"], Lines(Me([]), Them([.. said[0], .. said[1]], [Turn(said[0], 0), Turn(said[1], 1)])).Select(line => line.Item1));
        // Too short for anybody to count.
        TimedWord[] brief = [.. Say(0, "Hallo zusammen."), .. Say(1_000, "Guten Morgen.")];
        Assert.Equal(["them", "them"], Lines(Me([]), Them(brief, [new(0, 900, 0), new(950, 2_000, 1)])).Select(line => line.Item1));
    }

    [Fact]
    public void A_file_without_sides_gets_plain_letters()
    {
        TimedWord[][] said = [Talk(0, 16, "a"), Talk(8_000, 16, "b")];
        Assert.Equal(["A", "B"],
            Lines(Me([]), new SideWords("", said.SelectMany(words => words).ToArray(), said.Select(Turn).ToArray(), 0)).Select(line => line.Item1));
        Assert.Empty(Build(Me([], [new(0, 9_000, 0)]), Them([], [new(0, 9_000, 0), new(9_000, 20_000, 1)])));
    }

    // MARK: the microphone

    [Fact]
    public void The_call_heard_through_loudspeakers_is_no_second_person_in_the_room()
    {
        TimedWord[][] theirs = [Talk(0, 40, "call"), Talk(30_000, 40, "call")];
        TimedWord[][] mine = [Talk(20_000, 16, "me"), Talk(50_000, 16, "me")];
        // The microphone hears both, the call a moment later than it was sent.
        var echo = theirs.Select(words => words.Select(word => word with { StartMs = word.StartMs + 200, EndMs = word.EndMs + 200 }).ToArray()).ToArray();
        TimedWord[] room = [.. echo[0], .. mine[0], .. echo[1], .. mine[1]];

        var lines = Build(Me(room, [Turn(echo[0], 1), Turn(mine[0], 0), Turn(echo[1], 1), Turn(mine[1], 0)]), Them(theirs.SelectMany(words => words)));

        Assert.Equal(["them", "me", "them", "me"], lines.Select(line => line.Speaker));
        Assert.Equal([0L, 20_000L, 30_000L, 50_000L], lines.Select(line => line.StartMs));
    }

    [Theory]
    // 22 words take 9.85 s, 23 words 10.3 s.
    [InlineData(100, 22, false)]
    [InlineData(100, 23, true)]
    // Against this much speech, 23 words are too small a share, and 45 are enough.
    [InlineData(500, 23, false)]
    [InlineData(500, 60, true)]
    public void A_second_person_at_the_microphone_needs_ten_seconds_and_a_twentieth_of_the_words(int first, int second, bool split)
    {
        var one = Enumerable.Range(0, first / 10).Select(index => Talk(index * 5_000, 10, "a")).ToArray();
        var other = Talk(first * 500 + 2_000, second, "b");

        var lines = Build(Me([.. one.SelectMany(words => words), .. other], [.. one.Select(words => Turn(words, 0)), Turn(other, 1)]), Them([]));

        Assert.Equal(split ? ["me A", "me B"] : ["me"], lines.Select(line => line.Speaker).Distinct());
    }

    [Fact]
    public void One_person_at_the_microphone_gets_whole_sentences_and_no_echo_back()
    {
        var (before, theirs) = (Talk(0, 100, "a"), Say(60_000, "Das Angebot geht heute noch raus und morgen sprechen wir mit dem Einkauf darüber."));
        var sentence = Say(50_000, "Ich schicke dir gleich noch die Zahlen vom letzten Jahr.");
        var unfinished = Say(55_050, "Moment ich muss das hier kurz suchen es ist irgendwo dabei");
        var echo = theirs.Select(word => word with { StartMs = word.StartMs + 100, EndMs = word.EndMs + 100 }).ToArray();
        TimedWord[] words = [.. before, .. sentence, .. unfinished, .. echo];
        // For five words of the sentence the model heard somebody else, whom it also hears in the sound of the call.
        var turns = new[] { Turn(before, 0), new(50_000, 51_330, 0), new(51_340, 53_560, 1), new(53_590, 55_000, 0), Turn(unfinished, 0), Turn(echo, 1) };

        var lines = Lines(Me(words, turns), Them(theirs));

        // Taken for one line, the last words and the echo after them would share too little with the call to be found.
        Assert.Equal([("me", "Ich schicke dir gleich noch die Zahlen vom letzten Jahr."), ("me", "Moment ich muss das hier kurz suchen es ist irgendwo dabei"),
            ("them", "Das Angebot geht heute noch raus und morgen sprechen wir mit dem Einkauf darüber.")], lines[^3..]);
        Assert.All(lines[..^1], line => Assert.Equal("me", line.Item1));
    }

    [Fact]
    public void Five_hours_of_two_voices_take_no_time_to_speak_of()
    {
        var said = Enumerable.Range(0, 4_500).Select(index => Talk(index * 4_000, 8, "w")).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var lines = Build(Me([]), Them(said.SelectMany(words => words), said.Select((words, index) => Turn(words, index % 8)).ToArray()));

        Assert.Equal(4_500, lines.Count);
        Assert.Equal(8, lines.Select(line => line.Speaker).Distinct().Count());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
    }
}
