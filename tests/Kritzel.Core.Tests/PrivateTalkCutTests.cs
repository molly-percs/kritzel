using System.Diagnostics;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class PrivateTalkCutTests
{
    private static TranscriptDocument Transcript(params TranscriptSegment[] segments) => new("parakeet", "v3", DateTimeOffset.UnixEpoch, segments);

    private static TranscriptSegment Line(long start, long end, string speaker, string text = "word") => new(start, end, text, speaker);

    private static readonly TranscriptDocument Meeting = Transcript(
        Line(0, 1_000, "them", "one"), Line(2_000, 3_000, "me", "two"), Line(4_000, 6_000, "them", "three"),
        Line(7_000, 9_000, "me", "four"), Line(10_000, 11_000, "them", "five"));

    [Fact]
    public void The_passages_are_gone_and_everything_else_is_as_it_was()
    {
        var cut = PrivateTalkCut.Apply(Meeting, [new(2, 3, 2_000, 6_000), new(5, 5, 10_000, 11_000)]);
        Assert.Equal([Meeting.Segments[0], Meeting.Segments[3]], cut.Segments);
        Assert.Equal(Meeting with { Segments = cut.Segments }, cut);
        Assert.Equal(Meeting.Segments, PrivateTalkCut.Apply(Meeting, []).Segments);
    }

    [Fact]
    public void What_was_cut_can_be_had_for_putting_it_back() =>
        Assert.Equal([Meeting.Segments[1], Meeting.Segments[2]], PrivateTalkCut.Removed(Meeting, new(2, 3, 2_000, 6_000)));

    [Fact]
    public void Both_channels_are_silent_from_the_first_line_to_the_last()
    {
        var silences = PrivateTalkCut.Silences(Meeting, [new(2, 3, 2_000, 6_000)]);
        Assert.Equal([new Silence(2_000, 6_000)], silences.Microphone);
        Assert.Equal([new Silence(2_000, 6_000)], silences.Call);
    }

    [Fact]
    public void A_line_that_stays_is_heard_on_its_own_channel_only()
    {
        var transcript = Transcript(Line(0, 10_000, "them A"), Line(4_000, 5_000, "me"), Line(9_000, 12_000, "me B"), Line(9_500, 20_000, "them B"));
        var silences = PrivateTalkCut.Silences(transcript, [new(1, 1, 0, 10_000), new(4, 4, 9_500, 20_000)]);
        Assert.Equal([new Silence(0, 4_000), new Silence(5_000, 9_000), new Silence(12_000, 20_000)], silences.Microphone);
        Assert.Equal([new Silence(0, 20_000)], silences.Call);
    }

    [Fact]
    public void Without_sides_what_stays_is_heard_whichever_list_is_used()
    {
        var transcript = Transcript(Line(0, 10_000, "A"), Line(4_000, 5_000, "B"));
        var silences = PrivateTalkCut.Silences(transcript, [new(1, 1, 0, 10_000)]);
        Assert.Equal([new Silence(0, 4_000), new Silence(5_000, 10_000)], silences.Microphone);
        Assert.Equal(silences.Microphone, silences.Call);
    }

    [Fact]
    public void Where_the_sound_begins_is_unknown_the_silence_is_longer_at_both_ends()
    {
        var silences = PrivateTalkCut.Silences(Meeting, [new(1, 1, 0, 1_000), new(4, 4, 7_000, 9_000)]);
        var wide = PrivateTalkCut.Widen(silences, 400);
        Assert.Equal([new Silence(0, 1_400), new Silence(6_600, 9_400)], wide.Microphone);
        Assert.Equal(wide.Microphone, wide.Call);
        Assert.Same(silences, PrivateTalkCut.Widen(silences, 0));
    }

    [Fact]
    public void Nothing_cut_is_nothing_silent()
    {
        var silences = PrivateTalkCut.Silences(Meeting, []);
        Assert.Empty(silences.Microphone);
        Assert.Empty(silences.Call);
    }

    [Fact]
    public void Five_hours_of_talk_are_cut_in_no_time()
    {
        var transcript = Transcript(Enumerable.Range(0, 6_000).Select(index => Line(index * 3_000L, index * 3_000L + 2_900, index % 2 == 0 ? "me" : "them")).ToArray());
        var chunk = new PrivateTalkChunk(1, 6_000, "", "", "");
        var ranges = Enumerable.Range(0, 60).Select(index => new PrivateTalkRange(index * 100 + 1, index * 100 + 20, true)).ToArray();
        var watch = Stopwatch.StartNew();
        var plan = PrivateTalkPlan.Build(transcript.Segments, [], [(chunk, ranges)]);
        PrivateTalkCut.Apply(transcript, plan.Passages);
        PrivateTalkCut.Silences(transcript, plan.Passages);
        Assert.Equal(60, plan.Passages.Count);
        // The budget is 200 ms for an hour; more here, because the tests run side by side.
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1_000);
    }
}
