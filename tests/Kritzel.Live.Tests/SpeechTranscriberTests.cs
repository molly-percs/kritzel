using System.IO;
using Kritzel.App.Speech;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// The way through a recording, with a stand-in for the speech model: it hears
/// a tone as a word that names its pitch, so every word found can be traced to
/// the moment it was put into the sound.
/// </summary>
public sealed class SpeechTranscriberTests : IDisposable
{
    private const int Rate = 16_000;
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kritzel-speech-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(root, true);

    private string Notes => Path.Combine(root, "notes.json");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_word_of_both_sides_is_found_once_and_at_its_time(bool paysForSilence)
    {
        var mine = Words(seconds: 200, first: 2, every: 7);
        var theirs = Words(seconds: 200, first: 5, every: 3);
        var outcome = Transcriber(paysForSilence).Run(new([Track("mic", 200, mine)], [Track("call", 200, theirs)], Notes, true, 1e9));

        Assert.False(outcome.More);
        Assert.Equal(400, outcome.Done, 1);
        AssertHeard(mine, outcome.Microphone);
        AssertHeard(theirs, outcome.Call);
    }

    [Fact]
    public void Somebody_who_never_pauses_is_parted_between_words()
    {
        // Half a second of sound and a tenth of a pause, for two minutes without end.
        var words = Enumerable.Range(0, 190).Select(index => (At: 1 + index * 0.6, Length: 0.5)).ToArray();
        var outcome = Transcriber().Run(new([], [Track("call", 120, words)], Notes, true, 1e9));
        AssertHeard(words, outcome.Call);
    }

    [Fact]
    public void What_was_done_during_the_call_is_not_done_again_after_it()
    {
        var words = Words(seconds: 300, first: 1, every: 4);
        var recognizer = new ToneRecognizer(false);
        var running = Track("running", 220, words.Where(word => word.At < 219).ToArray());
        SpeechOutcome during;
        var steps = 0;
        do during = new SpeechTranscriber(recognizer, new ToneDetector()).Run(new([], [running], Notes, false, 0));
        while (during.More && ++steps < 100);
        Assert.InRange(during.Done, 180, 220);
        var before = recognizer.Heard;

        // After the call the recorder has settled the track into another file, as 16 bit.
        var settled = Track("settled", 300, words, pcm: true);
        var after = new SpeechTranscriber(recognizer, new ToneDetector()).Run(new([], [settled], Notes, true, 1e9));

        AssertHeard(words, after.Call);
        Assert.True(recognizer.Heard - before < 125 * Rate, $"{(recognizer.Heard - before) / Rate} seconds were heard for the 80 to 120 that were left");
    }

    [Fact]
    public void Another_track_than_the_one_heard_during_the_call_is_started_over()
    {
        var first = Words(seconds: 200, first: 1, every: 4);
        Transcriber().Run(new([], [Track("first", 200, first)], Notes, true, 1e9));
        var second = Words(seconds: 200, first: 3, every: 5);
        var outcome = Transcriber().Run(new([], [Track("second", 200, second)], Notes, true, 1e9));
        AssertHeard(second, outcome.Call);
    }

    [Fact]
    public void Broken_notes_cost_nothing_but_the_time()
    {
        File.WriteAllText(Notes, "{ half a line");
        var words = Words(seconds: 40, first: 1, every: 4);
        AssertHeard(words, Transcriber().Run(new([], [Track("call", 40, words)], Notes, true, 1e9)).Call);
    }

    [Fact]
    public void Silence_never_reaches_the_model()
    {
        var recognizer = new ToneRecognizer(true);
        var words = new[] { (At: 100.0, Length: 0.5) };
        var outcome = new SpeechTranscriber(recognizer, new ToneDetector()).Run(new([Track("mic", 600, [])], [Track("call", 600, words)], Notes, true, 1e9));
        AssertHeard(words, outcome.Call);
        Assert.Empty(outcome.Microphone);
        Assert.InRange(recognizer.Heard, Rate / 2, 3 * Rate);
    }

    [Fact]
    public void Several_devices_are_heard_as_one_call()
    {
        var one = new[] { (At: 3.0, Length: 0.5), (At: 9.0, Length: 0.5) };
        var other = new[] { (At: 6.0, Length: 0.5) };
        var outcome = Transcriber().Run(new([], [Track("one", 20, one), Track("other", 20, other)], Notes, true, 1e9));
        AssertHeard([one[0], other[0], one[1]], outcome.Call);
    }

    [Fact]
    public void Pieces_heard_at_the_same_time_are_written_down_in_their_order()
    {
        var mine = Words(seconds: 200, first: 2, every: 7);
        var theirs = Words(seconds: 200, first: 5, every: 3);
        // The first piece takes longest, so every later one overtakes it.
        var recognizer = new ToneRecognizer(true, lanes: 3) { Before = turn => Thread.Sleep(Math.Max(0, 60 - 20 * turn)) };
        var reported = new List<double>();
        var outcome = new SpeechTranscriber(recognizer, new ToneDetector())
            .Run(new([Track("mic", 200, mine)], [Track("call", 200, theirs)], Notes, true, 1e9), (done, _) => reported.Add(done));

        AssertHeard(mine, outcome.Microphone);
        AssertHeard(theirs, outcome.Call);
        Assert.InRange(recognizer.MostAtOnce, 2, 3);
        Assert.Equal(reported.Order(), reported);
        Assert.Equal(400, reported[^1], 1);
    }

    [Fact]
    public void What_was_heard_before_a_failure_is_kept_and_nothing_goes_on_after_it()
    {
        var words = Words(seconds: 300, first: 1, every: 4);
        var track = Track("call", 300, words);
        var failing = new ToneRecognizer(false, lanes: 2) { Before = turn => { if (turn == 5) throw new InvalidOperationException("out of order"); } };
        Assert.Throws<InvalidOperationException>(() => new SpeechTranscriber(failing, new ToneDetector()).Run(new([], [track], Notes, true, 1e9)));
        var heard = failing.Heard;
        Assert.Equal(0, failing.AtOnce);

        var recognizer = new ToneRecognizer(false);
        AssertHeard(words, new SpeechTranscriber(recognizer, new ToneDetector()).Run(new([], [track], Notes, true, 1e9)).Call);
        Assert.InRange(recognizer.Heard, 150 * Rate, 230 * Rate);
        Assert.Equal(heard, failing.Heard);
    }

    private static SpeechTranscriber Transcriber(bool paysForSilence = false) => new(new ToneRecognizer(paysForSilence), new ToneDetector());

    private static (double At, double Length)[] Words(int seconds, double first, double every) =>
        Enumerable.Range(0, 1000).Select(index => (At: first + index * every, Length: 0.5)).Where(word => word.At + 1 < seconds).ToArray();

    private static void AssertHeard((double At, double Length)[] said, IReadOnlyList<TimedWord> heard)
    {
        Assert.Equal(said.Length, heard.Count);
        foreach (var (word, found) in said.Zip(heard)) Assert.InRange(found.StartMs / 1000.0, word.At - 0.06, word.At + 0.06);
    }

    private string Track(string name, int seconds, (double At, double Length)[] words, bool pcm = false)
    {
        var path = Path.Combine(root, name + ".wav");
        var samples = new float[seconds * Rate];
        foreach (var (at, length) in words)
            for (var index = 0; index < length * Rate; index++)
                samples[(int)(at * Rate) + index] = 0.3f * MathF.Sin(2 * MathF.PI * 500 * index / Rate);
        using var writer = new WaveFileWriter(path, pcm ? new WaveFormat(Rate, 16, 1) : WaveFormat.CreateIeeeFloatWaveFormat(Rate, 1));
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }

    private static IEnumerable<(int Start, int End)> Loud(float[] samples)
    {
        const int step = 160;
        var start = -1;
        for (var at = 0; at <= samples.Length; at += step)
        {
            var loud = at + step <= samples.Length && samples.AsSpan(at, step).IndexOfAnyExceptInRange(-0.05f, 0.05f) >= 0;
            if (loud && start < 0) start = at;
            if (loud || start < 0) continue;
            yield return (start, at);
            start = -1;
        }
    }

    private sealed class ToneDetector : IVoiceDetector
    {
        public IReadOnlyList<(int Start, int End)> Speech(float[] samples) => Loud(samples).ToArray();
        public void Dispose() { }
    }

    private sealed class ToneRecognizer(bool paysForSilence, int lanes = 1) : ISpeechRecognizer
    {
        private long heard;
        private int turns, atOnce, mostAtOnce;

        /// <summary>What happens before a piece is heard; told how many came before it.</summary>
        public Action<int> Before { get; init; } = _ => { };
        public long Heard => heard;
        public int AtOnce => atOnce;
        public int MostAtOnce => mostAtOnce;
        public string Name => "tones";
        public int LongestPiece => 20 * Rate;
        public bool PaysForSilence => paysForSilence;
        public int Lanes => lanes;

        public IReadOnlyList<TimedWord> Recognize(ReadOnlySpan<float> samples)
        {
            Assert.InRange(samples.Length, 1, LongestPiece);
            var now = Interlocked.Increment(ref atOnce);
            lock (this) mostAtOnce = Math.Max(mostAtOnce, now);
            try
            {
                Before(Interlocked.Increment(ref turns) - 1);
                Interlocked.Add(ref heard, samples.Length);
                // A sliver left of a word is what a real model makes nothing of.
                return Loud(samples.ToArray()).Where(word => word.End - word.Start > Rate / 10)
                    .Select(word => new TimedWord(word.Start * 1000L / Rate, word.End * 1000L / Rate, "wort")).ToArray();
            }
            finally { Interlocked.Decrement(ref atOnce); }
        }

        public void Dispose() { }
    }
}

public sealed class CallTranscriberTests
{
    [Fact]
    public async Task A_running_call_is_followed_until_it_ends()
    {
        var call = new Call();
        var speech = new Speech(job => job.Finished ? throw new InvalidOperationException() : true);
        await using var transcriber = new CallTranscriber(call, speech, () => true, TimeSpan.FromMilliseconds(5));
        var lines = new List<LiveLine>();
        transcriber.LineReady += (_, line) => { lock (lines) lines.Add(line); };

        call.Start("first");
        await speech.Reached(3);
        call.End();
        var count = await speech.Quiet();

        Assert.InRange(count, 3, 1000);
        Assert.All(speech.Jobs, job => Assert.Equal(Path.Combine("first", CallTranscriber.NotesFile), job.Notes));
        lock (lines) Assert.Contains(new LiveLine(TimeSpan.FromSeconds(1), "me", "Hallo zusammen."), lines);

        call.Start("second");
        await speech.Reached(count + 1);
        Assert.StartsWith("second", speech.Jobs[^1].Notes);
    }

    [Fact]
    public async Task Turned_off_it_leaves_the_call_to_the_pass_after_it()
    {
        var call = new Call();
        var speech = new Speech(_ => true);
        await using var transcriber = new CallTranscriber(call, speech, () => false, TimeSpan.FromMilliseconds(5));
        call.Start("first");
        await Task.Delay(100);
        Assert.Empty(speech.Jobs);
    }

    [Fact]
    public async Task What_keeps_failing_is_given_up_and_the_next_call_gets_its_chance()
    {
        var call = new Call();
        var speech = new Speech(_ => throw new IOException("no luck"));
        await using var transcriber = new CallTranscriber(call, speech, () => true, TimeSpan.FromMilliseconds(5));
        call.Start("first");
        await speech.Reached(3);
        Assert.Equal(3, await speech.Quiet());
        call.Start("second");
        await speech.Reached(4);
    }

    private sealed class Call : ICallTracks
    {
        private volatile string? directory;
        public event EventHandler? CaptureStarted;
        public (string Directory, IReadOnlyList<string> Microphone, IReadOnlyList<string> Call)? CallTracks() =>
            directory is { } current ? (current, ["mic.wav"], ["call.wav"]) : null;
        public void Start(string name) { directory = name; CaptureStarted?.Invoke(this, EventArgs.Empty); }
        public void End() => directory = null;
    }

    private sealed class Speech(Func<SpeechJob, bool> more) : ISpeechService
    {
        private readonly List<SpeechJob> jobs = [];
        public IReadOnlyList<SpeechJob> Jobs { get { lock (jobs) return [.. jobs]; } }

        public async Task<SpeechOutcome> RunAsync(SpeechJob job, Action<double, double>? progress, Action<string, IReadOnlyList<TimedWord>>? found, CancellationToken cancellationToken)
        {
            lock (jobs) jobs.Add(job);
            await Task.Delay(2, cancellationToken);
            var again = more(job);
            found?.Invoke(SpeechTranscriber.MicrophoneSide, [new(1_000, 1_400, "Hallo"), new(1_450, 1_900, "zusammen.")]);
            return new SpeechOutcome(again, 1, 1, [], []);
        }

        public async Task Reached(int count)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (Jobs.Count < count) await Task.Delay(5, timeout.Token);
        }

        public async Task<int> Quiet()
        {
            int before;
            do { before = Jobs.Count; await Task.Delay(120); } while (Jobs.Count != before);
            return before;
        }
    }
}
