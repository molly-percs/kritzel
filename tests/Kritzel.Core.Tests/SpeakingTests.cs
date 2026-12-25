using Kritzel.Core.Captions;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

/// <summary>From what the bot hears in the call to names in the transcript.</summary>
public sealed class SpeakingTests
{
    private const string Bot = "kritzel-Bot - Notizen für Deniz Aydin";
    private readonly List<SpeakingEntry> written = [];

    private SpeakingRecorder Recorder() => new(written.Add, Bot);

    /// <summary>Looks four times a second, as the bot does.</summary>
    private static void Listen(SpeakingRecorder recorder, long from, long to, long[] active, IReadOnlyList<SourceName>? names = null, string[][]? tiles = null, bool paused = false)
    {
        for (var at = from + 250; at <= to; at += 250)
        {
            recorder.Look(new SpeakingLook(active, active.FirstOrDefault(), 1, 0, names, tiles), at, paused);
            names = null;
        }
    }

    private static TranscriptDocument Transcript(params TranscriptSegment[] segments) => new("local", "parakeet", DateTimeOffset.UnixEpoch, segments);
    private static TranscriptSegment Them(long start, long end, string label = "them") => new(start, end, "Worte", label);
    private static TranscriptSegment Me(long start, long end) => new(start, end, "Worte", "me");
    private static SpeakingTurn Turn(long from, long to, string name) => new(from, to, name, name);
    private static SpeakingTurn Unnamed(long from, long to, long source) => new(from, to, $"#{source}", null);

    private static string[] Said(CaptionNaming naming) =>
        [.. naming.Transcript.Segments.Select(segment => segment.Speaker is { } label ? naming.Names.GetValueOrDefault(label, label) : "")];

    private static CaptionNaming Apply(TranscriptDocument transcript, params SpeakingTurn[] turns) =>
        CaptionSpeakerNames.Apply(transcript, turns, [], new Dictionary<string, string>(), "Deniz Aydin");

    [Fact]
    public void Looks_become_turns_with_the_names_of_the_list()
    {
        var recorder = Recorder();
        Listen(recorder, 0, 2000, [], [new(201, "Anna Beispiel"), new(305, "Ben Muster")]);
        Listen(recorder, 2000, 5000, [201]);
        // A breath ends no turn, and two can speak at once.
        Listen(recorder, 5000, 5500, []);
        Listen(recorder, 5500, 7000, [201, 305]);
        Listen(recorder, 7000, 8000, [305]);
        recorder.End();

        Assert.Equal([new(2000, 7000, "Anna Beispiel", "Anna Beispiel"), new(5500, 8000, "Ben Muster", "Ben Muster")], SpeakingLog.Turns(written));
        Assert.False(recorder.WantsTiles);
    }

    [Fact]
    public void A_look_that_comes_late_says_nothing_about_the_time_before()
    {
        var recorder = Recorder();
        Listen(recorder, 0, 250, []);
        recorder.Look(new SpeakingLook([201], 0, 1, 0), 60_000, false);
        recorder.End();
        Assert.Equal(59_500, Assert.Single(written).From);
    }

    [Fact]
    public void A_pause_stays_out()
    {
        var recorder = Recorder();
        Listen(recorder, 0, 2000, [201], [new(201, "Anna Beispiel")]);
        Listen(recorder, 2000, 9000, [201], paused: true);
        Listen(recorder, 9000, 10_000, [201]);
        recorder.End();
        Assert.Equal([(0L, 2000L), (9000L, 10_000L)], SpeakingLog.Turns(written).Select(turn => (turn.From, turn.To)));
    }

    [Fact]
    public void Without_the_list_a_number_learns_its_name_from_the_lit_frame()
    {
        var recorder = Recorder();
        string[][] anna = [["calling-participant-stream", "Anna Beispiel, unmuted"]];
        Assert.True(recorder.WantsTiles);
        // Two at once prove nothing about either.
        Listen(recorder, 0, 3000, [201, 305], tiles: anna);
        Assert.DoesNotContain(written, entry => entry.Name is not null);
        Listen(recorder, 3000, 5000, [201], tiles: anna);
        recorder.End();
        Assert.Contains(new SpeakingEntry(null, null, 201, "Anna Beispiel"), written);
        // The turn from before the name was known has it as well.
        Assert.Equal(Turn(0, 5000, "Anna Beispiel"), Assert.Single(SpeakingLog.Turns(written), turn => turn.Name is not null));
        Assert.Null(SpeakingLog.Turns(written).Single(turn => turn.Speaker == "#305").Name);
    }

    [Fact]
    public void Without_numbers_in_the_sound_the_frames_alone_are_followed()
    {
        var recorder = Recorder();
        Listen(recorder, 0, 2000, [], tiles: [["Anna Beispiel"]]);
        Listen(recorder, 2000, 4000, [], tiles: [["voice-level-stream-outline", "video_12", "00:42"]]);
        Listen(recorder, 4000, 6000, [], tiles: [[Bot + " (Unverified)"]]);
        // The one the bot belongs to, whose name is part of the bot's.
        Listen(recorder, 6000, 8000, [], tiles: [["Deniz Aydin, muted"]]);
        recorder.End();
        Assert.Equal([Turn(0, 2000, "Anna Beispiel"), Turn(6000, 8000, "Deniz Aydin")], SpeakingLog.Turns(written));
    }

    [Fact]
    public void The_log_reads_back_without_its_torn_last_line_and_forgets_what_is_taken_out()
    {
        var directory = Directory.CreateTempSubdirectory("kritzel-speaking").FullName;
        try
        {
            SpeakingLog.Append(directory, new(null, null, 201, "Jürgen „JJ“ Weiß"));
            SpeakingLog.Append(directory, new(0, 1000, 201, null));
            SpeakingLog.Append(directory, new(5000, 9000, 201, null));
            File.AppendAllText(Path.Combine(directory, SpeakingLog.FileName), "{\"from\":12");
            Assert.Equal(2, SpeakingLog.Read(directory).Count);
            SpeakingLog.Remove(directory, [(0, 2000), (6000, 7000)]);
            Assert.Equal([(5000L, 6000L, "Jürgen „JJ“ Weiß"), (7000L, 9000L, "Jürgen „JJ“ Weiß")], SpeakingLog.Read(directory).Select(turn => (turn.From, turn.To, turn.Name!)));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Segments_get_the_name_of_whoever_had_them_alone()
    {
        var naming = Apply(Transcript(Them(0, 4000), Me(4000, 6000), Them(6000, 9000), Them(9000, 12_000)),
            Turn(100, 4200, "Anna Beispiel"), Turn(4100, 6000, "Deniz Aydin"), Turn(6100, 9000, "Ben Muster"),
            // Both at once for all of the last segment.
            Turn(9000, 12_000, "Anna Beispiel"), Turn(9000, 12_000, "Ben Muster"));
        Assert.Equal(["Anna Beispiel", "me", "Ben Muster", "them"], Said(naming));
        Assert.Equal(CaptionSpeakerNames.BotSource, naming.Source);
    }

    [Fact]
    public void Somebody_without_a_name_gives_nobody_elses()
    {
        var naming = Apply(Transcript(Them(0, 4000), Them(5000, 9000)), Unnamed(0, 4000, 9), Turn(3500, 4000, "Anna Beispiel"), Turn(5000, 9000, "Anna Beispiel"));
        Assert.Equal(["them", "Anna Beispiel"], Said(naming));
    }

    [Fact]
    public void The_person_recording_is_known_without_a_name_and_the_clocks_may_differ()
    {
        var segments = new List<TranscriptSegment>();
        var turns = new List<SpeakingTurn>();
        for (var at = 0L; at < 60_000; at += 10_000)
        {
            segments.Add(Me(at, at + 4000));
            turns.Add(Turn(at + 1000, at + 5000, "DA (Laptop)"));
            segments.Add(Them(at + 5000, at + 9000));
            turns.Add(Turn(at + 6000, at + 10_000, "Anna Beispiel"));
        }
        // Everything reached the bot a second later.
        var naming = CaptionSpeakerNames.Apply(Transcript([.. segments]), turns, [], new Dictionary<string, string>(), null);
        Assert.Equal(["Anna Beispiel"], naming.Names.Values);
        Assert.All(Said(naming), said => Assert.Contains(said, new[] { "me", "Anna Beispiel" }));
    }

    [Fact]
    public void One_voice_gets_its_name_everywhere_and_a_name_typed_by_hand_stays()
    {
        // Four rounds of Anna and Ben, and a last word nobody saw.
        var rounds = Enumerable.Range(0, 4).Select(round => round * 20_000L).ToArray();
        var transcript = Transcript([.. rounds.SelectMany(at => new[] { Them(at, at + 9000, "them A"), Them(at + 10_000, at + 19_000, "them B") }), Them(80_000, 84_000, "them A")]) with { VoicesTold = true };
        SpeakingTurn[] turns = [.. rounds.SelectMany(at => new[] { Turn(at, at + 9000, "Anna Beispiel"), Turn(at + 10_000, at + 19_000, "Ben Muster") })];
        var said = Said(Apply(transcript, turns));
        Assert.Equal(["Anna Beispiel", "Ben Muster"], said[..2]);
        Assert.Equal("Anna Beispiel", said[^1]);
        var typed = CaptionSpeakerNames.Apply(transcript, turns, [], new Dictionary<string, string> { ["them B"] = "Benni" }, null);
        Assert.Equal("Anna Beispiel", Assert.Single(typed.Names).Value);
        Assert.Equal("them B", typed.Transcript.Segments[1].Speaker);
    }
}
