using System.IO;
using Kritzel.App;
using Kritzel.App.Speech;
using Kritzel.Core.Processing;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Listening to a recording in steps, with a stand-in for the voice model: it
/// takes loud for one voice and quiet for another, so every turn can be traced
/// to the sound it was put into.
/// </summary>
public sealed class VoiceTrackerTests : IDisposable
{
    private const int Rate = 16_000;
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kritzel-voices-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(root, true);

    private string Notes => Path.Combine(root, "notes.json");

    [Fact]
    public void Every_turn_of_both_sides_is_found_at_its_time()
    {
        var mine = Turns(200, first: 3, every: 40, length: 6);
        var theirs = Turns(200, first: 12, every: 20, length: 8);
        using var tracker = new VoiceTracker(new Levels());
        var outcome = tracker.Run(new([Track("mic", 200, mine)], [Track("call", 200, theirs)], Notes, true, 1e9));

        Assert.False(outcome.More);
        Assert.Equal(400, outcome.Done, 1);
        Assert.Equal(mine, outcome.Microphone);
        Assert.Equal(theirs, outcome.Call);
    }

    [Fact]
    public void During_the_call_one_step_is_taken_at_a_time_and_nothing_is_written_down()
    {
        var voices = new Levels();
        using var tracker = new VoiceTracker(voices);
        var theirs = Turns(100, first: 2, every: 20, length: 8);
        var job = new SpeechJob([Track("mic", 100, [])], [Track("call", 100, theirs)], Notes, Finished: false, Budget: 0);
        var steps = 0;
        VoicesOutcome outcome;
        do
        {
            outcome = tracker.Run(job);
            Assert.Equal(++steps * (long)VoiceTracker.Step, voices.Heard);
            Assert.Empty(outcome.Call);
        }
        while (outcome.More);

        // Three whole steps of 27.2 seconds fit into 100, on each side.
        Assert.Equal(6, steps);
        Assert.False(File.Exists(Notes));

        outcome = tracker.Run(job with { Finished = true, Budget = 1e9 });
        Assert.Equal(theirs, outcome.Call);
        Assert.Equal(200L * Rate, voices.Heard);
        Assert.True(File.Exists(Notes));
    }

    [Fact]
    public void The_microphone_waits_for_the_call_whose_echo_it_carries()
    {
        var voices = new Levels();
        using var tracker = new VoiceTracker(voices);
        var outcome = tracker.Run(new([Track("mic", 100, [])], [Track("call", 30, [])], Notes, Finished: false, Budget: 1e9));
        Assert.False(outcome.More);
        Assert.Equal(2L * VoiceTracker.Step, voices.Heard);
    }

    [Fact]
    public void What_was_listened_to_during_the_call_is_not_repeated_after_it_even_under_another_name()
    {
        var voices = new Levels();
        using var tracker = new VoiceTracker(voices);
        var theirs = Turns(150, first: 2, every: 20, length: 8);
        tracker.Run(new([], [Track("running", 120, theirs)], Notes, Finished: false, Budget: 1e9));
        Assert.Equal(4L * VoiceTracker.Step, voices.Heard);

        // The answer to "Keep the recording?" named the meeting, and with it the folder.
        var named = Path.Combine(root, "named.json");
        var outcome = tracker.Run(new([], [Track("settled", 150, theirs, pcm: true)], named, Finished: true, Budget: 1e9));
        Assert.Equal(theirs, outcome.Call);
        Assert.Equal(150L * Rate, voices.Heard);
        Assert.True(File.Exists(named));
    }

    [Fact]
    public void Another_track_than_the_one_heard_during_the_call_is_started_over()
    {
        using var tracker = new VoiceTracker(new Levels());
        tracker.Run(new([], [Track("first", 120, Turns(120, first: 1, every: 15, length: 6))], Notes, Finished: false, Budget: 1e9));
        var second = Turns(120, first: 9, every: 22, length: 7);
        Assert.Equal(second, tracker.Run(new([], [Track("second", 120, second)], Notes, true, 1e9)).Call);
    }

    [Fact]
    public void A_new_worker_begins_with_the_start_of_the_recording()
    {
        var theirs = Turns(120, first: 2, every: 20, length: 8);
        var track = Track("call", 120, theirs);
        using (var first = new VoiceTracker(new Levels())) first.Run(new([], [track], Notes, Finished: false, Budget: 1e9));
        var voices = new Levels();
        using var second = new VoiceTracker(voices);
        Assert.Equal(theirs, second.Run(new([], [track], Notes, true, 1e9)).Call);
        Assert.Equal(120L * Rate, voices.Heard);
    }

    [Fact]
    public void Finished_turns_are_read_and_not_worked_out_again()
    {
        var theirs = Turns(100, first: 2, every: 20, length: 8);
        var job = new SpeechJob([], [Track("call", 100, theirs)], Notes, true, 1e9);
        using (var first = new VoiceTracker(new Levels())) first.Run(job);
        var voices = new Levels();
        using var second = new VoiceTracker(voices);
        Assert.Equal(theirs, second.Run(job).Call);
        Assert.Equal(0, voices.Heard);

        // Nor are those of another sound taken for this one's.
        var other = Turns(100, first: 7, every: 17, length: 5);
        Assert.Equal(other, second.Run(job with { Call = [Track("other", 100, other)] }).Call);
    }

    [Fact]
    public void The_last_meeting_and_the_running_call_take_turns_without_starting_over()
    {
        var voices = new Levels();
        using var tracker = new VoiceTracker(voices);
        var last = new SpeechJob([], [Track("last", 120, Turns(120, first: 1, every: 15, length: 6))], Path.Combine(root, "last.json"), true, 0);
        var running = new SpeechJob([], [Track("running", 120, Turns(120, first: 9, every: 22, length: 7))], Path.Combine(root, "running.json"), false, 0);
        bool more;
        var rounds = 0;
        do more = tracker.Run(last).More | tracker.Run(running).More;
        while (more && ++rounds < 20);
        Assert.Equal(120L * Rate + 4 * VoiceTracker.Step, voices.Heard);
        // All that is still open is the running call.
        Assert.Equal(1, voices.Open);
    }

    [Fact]
    public void Voices_that_speak_at_once_and_a_gap_between_two_blocks_are_told_apart()
    {
        var frames = new VoiceFrames();
        frames.Add(0, [0b0000_0001, 0b1000_0001, 0b1000_0000]);
        frames.Add(3, [0b1000_0000]);
        frames.Add(10, [0b1000_0000]);
        Assert.Equal([new(0, 20, 0), new(10, 40, 7), new(100, 110, 7)], frames.Turns());
    }

    /// <summary>Two voices in turn: the first loud, the second quiet.</summary>
    private static VoiceTurn[] Turns(int seconds, int first, int every, int length) => Enumerable.Range(0, 100)
        .Select(index => new VoiceTurn((first + index * every) * 1000L, (first + index * every + length) * 1000L, index % 2)).Where(turn => turn.EndMs < seconds * 1000).ToArray();

    private string Track(string name, int seconds, VoiceTurn[] turns, bool pcm = false)
    {
        var path = Path.Combine(root, name + ".wav");
        var samples = new float[seconds * Rate];
        foreach (var turn in turns)
            for (var index = turn.StartMs * 16; index < Math.Min(samples.Length, turn.EndMs * 16); index++)
                samples[index] = (turn.Voice == 0 ? 0.4f : 0.1f) * (index % 2 == 0 ? 1 : -1);
        using var writer = new WaveFileWriter(path, pcm ? new WaveFormat(Rate, 16, 1) : WaveFormat.CreateIeeeFloatWaveFormat(Rate, 1));
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }

    private sealed class Levels : IVoiceSeparator
    {
        public long Heard { get; private set; }
        public int Open { get; private set; }

        public IVoiceListener Listen()
        {
            Open++;
            return new Listener(this);
        }

        public void Dispose() { }

        /// <summary>Like the model, it holds back the last second it heard until it knows what follows, or that nothing does.</summary>
        private sealed class Listener(Levels levels) : IVoiceListener
        {
            private readonly List<float> waiting = [];
            private long frame;

            public void Hear(float[] samples, VoiceFrames frames)
            {
                levels.Heard += samples.Length;
                waiting.AddRange(samples);
                Answer(frames, waiting.Count - Rate);
            }

            public void End(VoiceFrames frames) => Answer(frames, waiting.Count);

            private void Answer(VoiceFrames frames, int until)
            {
                var count = Math.Max(0, until / 160);
                var activity = Enumerable.Range(0, count).Select(index => Math.Abs(waiting[index * 160 + 80]) switch { > 0.25f => (byte)1, > 0.05f => (byte)2, _ => (byte)0 }).ToArray();
                frames.Add(frame, activity);
                frame += count;
                waiting.RemoveRange(0, count * 160);
            }

            public void Dispose() => levels.Open--;
        }
    }
}

/// <summary>What the voices do to a transcript, and that whatever goes wrong with them leaves its words alone.</summary>
public sealed class VoicesInTheTranscriptTests : IDisposable
{
    private static readonly TimedWord[] Said = Enumerable.Range(0, 60).Select(index => new TimedWord(index * 500, index * 500 + 400, index % 10 == 9 ? "Ende." : "wort")).ToArray();
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kritzel-voiced-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task Two_voices_on_the_call_get_a_letter_each_after_the_words_are_done()
    {
        var order = new List<string>();
        var voices = new Voices(job =>
        {
            order.Add("voices");
            Assert.EndsWith(CallVoices.NotesFile, job.Notes);
            Assert.True(job.Finished);
            // It took two turns, as when another meeting is waiting.
            return order.Count(step => step == "voices") == 1 ? new(true, 1, 2, [], [])
                : new(false, 2, 2, [], [new(0, 15_000, 4), new(15_000, 30_000, 2)]);
        });
        var transcript = await Transcribe(voices, () => order.Add("words"), _ => order.Add("status"));

        Assert.Equal(["words", "status", "voices", "voices"], order);
        Assert.Equal(["them A", "them B"], transcript.Segments.Select(segment => segment.Speaker).Distinct());
        Assert.True(transcript.VoicesTold);
        Assert.False(File.Exists(Path.Combine(root, "transcribe.log")));
    }

    [Fact]
    public async Task A_breakdown_costs_the_voices_and_not_a_word_and_is_not_tried_twice()
    {
        var plain = await Transcribe(null);
        var tries = 0;
        var transcript = await Transcribe(new Voices(_ => { tries++; throw new IOException("The voices worker ended (-1073741819)."); }));

        Assert.Equal(1, tries);
        Assert.Equal(plain.Segments, transcript.Segments);
        Assert.False(transcript.VoicesTold);
        Assert.Contains("voices: The voices worker ended (-1073741819).", Assert.Single(File.ReadAllLines(Path.Combine(root, "transcribe.log"))));
        Assert.NotNull(RecordingsWindow.AboutVoices(transcript));
    }

    [Fact]
    public async Task Switched_off_or_without_its_model_nothing_is_different_and_nothing_is_said()
    {
        var plain = await Transcribe(null);
        var transcript = await Transcribe(new Voices(_ => throw new InvalidOperationException()) { Ready = false });
        Assert.Equal(plain.Segments, transcript.Segments);
        Assert.Null(transcript.VoicesTold);
        Assert.Null(RecordingsWindow.AboutVoices(transcript));
        Assert.DoesNotContain("voices", System.Text.Json.JsonSerializer.Serialize(transcript));
    }

    [Fact]
    public async Task Given_up_for_this_run_the_transcript_says_so()
    {
        var transcript = await Transcribe(new Voices(_ => throw new InvalidOperationException()) { Ready = false, GivenUp = true });
        Assert.False(transcript.VoicesTold);
        Assert.Contains("voices:", Assert.Single(File.ReadAllLines(Path.Combine(root, "transcribe.log"))));
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public void Eight_voices_on_one_side_may_be_more_people(int count, bool said)
    {
        var lines = Enumerable.Range(0, count).Select(index => new TranscriptSegment(index, index + 1, "Ja.", $"them {(char)('A' + index)}")).Append(new(9, 10, "Gut.", "me"));
        var transcript = new TranscriptDocument("parakeet", "parakeet", DateTimeOffset.UnixEpoch, lines.ToArray());
        Assert.Null(RecordingsWindow.AboutVoices(transcript));
        Assert.Equal(said, RecordingsWindow.AboutVoices(transcript with { VoicesTold = true }) is not null);
    }

    private Task<TranscriptDocument> Transcribe(IVoiceService? voices, Action? recognised = null, Action<double>? status = null)
    {
        var path = Path.Combine(root, "system.wav");
        using (var writer = new WaveFileWriter(path, new WaveFormat(16_000, 16, 1))) writer.WriteSamples(new float[16_000], 0, 16_000);
        return new LocalTranscriptionEngine(new Words(recognised), voices) { TellingVoicesApart = status }
            .TranscribeAsync(new SessionAudio(root, "Test", null, path, null, 0, 0), CancellationToken.None);
    }

    private sealed class Words(Action? recognised) : ISpeechService
    {
        public Task<SpeechOutcome> RunAsync(SpeechJob job, Action<double, double>? progress, Action<string, IReadOnlyList<TimedWord>>? found, CancellationToken cancellationToken)
        {
            recognised?.Invoke();
            return Task.FromResult(new SpeechOutcome(false, 30, 30, [], Said));
        }
    }

    private sealed class Voices(Func<SpeechJob, VoicesOutcome> run) : IVoiceService
    {
        public bool Ready { get; init; } = true;
        public bool GivenUp { get; init; }
        public Task<VoicesOutcome> RunAsync(SpeechJob job, CancellationToken cancellationToken) => Task.FromResult(run(job));
    }
}
