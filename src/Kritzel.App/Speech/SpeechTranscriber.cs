using System.IO;
using System.Text.Json;
using Kritzel.Core;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>What there is to transcribe of one recording, and where its state is kept in between.</summary>
/// <param name="Microphone">The files with the person at the computer; none when there is no such track.</param>
/// <param name="Call">The files with everybody else, one for each device while the call runs, heard as one.</param>
/// <param name="Notes">The file the words found so far are kept in, so the work can stop and go on at any point.</param>
/// <param name="Finished">Whether the recording is over; while it runs, only what is complete is taken.</param>
/// <param name="Budget">After this many seconds of work the transcriber stops and says whether there is more.</param>
internal sealed record SpeechJob(IReadOnlyList<string> Microphone, IReadOnlyList<string> Call, string Notes, bool Finished, double Budget);

/// <param name="Done">Seconds of sound behind the transcriber, over both tracks.</param>
/// <param name="Total">Seconds of sound there are, over both tracks.</param>
internal sealed record SpeechOutcome(bool More, double Done, double Total, IReadOnlyList<TimedWord> Microphone, IReadOnlyList<TimedWord> Call);

/// <summary>
/// Works through the two tracks of a recording piece by piece: finds the speech,
/// takes the speakers' echo out of the microphone, and has the rest recognised.
/// </summary>
/// <remarks>
/// The same steps run during the call and after it. What is done is written
/// down with a few fingerprints of the sound it came from, so the pass after
/// the call goes on where the one during it stopped, and starts over by itself
/// when the track it finds is another one.
/// </remarks>
internal sealed class SpeechTranscriber(ISpeechRecognizer recognizer, IVoiceDetector detector)
{
    private const int Rate = WaveTrack.SampleRate;
    /// <summary>A pause this long ends a stretch of speech.</summary>
    private const int Pause = Rate;
    /// <summary>What is heard of the quiet before and after a stretch, where words begin and end softly.</summary>
    private const int Margin = Rate * 3 / 10;
    /// <summary>How much sound before a piece the echo is learned from.</summary>
    private const int EchoMemory = 30 * Rate;
    private const int ProbeEvery = 30 * Rate;
    private const int ProbeSlice = Rate / 40;
    private const int ProbeSlices = 8;

    public const string MicrophoneSide = "mic";
    public const string CallSide = "call";

    /// <summary>The echo the last look at the microphone found, for the log and the tests.</summary>
    public EchoFinding Echo { get; private set; }

    public SpeechOutcome Run(SpeechJob job, Action<double, double>? progress = null, Action<string, IReadOnlyList<TimedWord>>? found = null)
    {
        var microphone = job.Microphone.Count == 0 ? null : new Side(MicrophoneSide, job.Microphone);
        var call = job.Call.Count == 0 ? null : new Side(CallSide, job.Call);
        var sides = new[] { microphone, call }.OfType<Side>().ToArray();
        Restore(job.Notes, sides);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        double Done() => sides.Sum(side => (double)Math.Min(side.Cursor, side.Length)) / Rate;
        var total = sides.Sum(side => (double)side.Length) / Rate;
        progress?.Invoke(Done(), total);
        var worked = false;
        var more = false;
        while (true)
        {
            // The side that is further behind comes next, so both arrive together.
            var next = sides.Where(side => Ready(side, call, job.Finished)).MinBy(side => side.Cursor);
            if (next is null) break;
            if (worked && watch.Elapsed.TotalSeconds >= job.Budget) { more = true; break; }
            var words = Step(next, next == microphone ? call : null, job.Finished);
            worked = true;
            Save(job.Notes, sides);
            if (words.Count > 0) found?.Invoke(next.Name, words);
            progress?.Invoke(Done(), total);
        }
        return new SpeechOutcome(more, Done(), total, microphone?.Words ?? [], call?.Words ?? []);
    }

    private int Window => recognizer.LongestPiece;

    /// <summary>Whether a side has a whole window to work on, or the rest of a finished recording.</summary>
    private bool Ready(Side side, Side? call, bool finished)
    {
        if (finished) return side.Cursor < side.Length;
        // The microphone waits for the call side, whose echo it carries.
        var there = call is null ? side.Length : Math.Min(side.Length, call.Length);
        return side.Cursor + Window <= there;
    }

    /// <summary>Takes one window from where the side stands and moves on as far as it is understood.</summary>
    private List<TimedWord> Step(Side side, Side? call, bool finished)
    {
        var start = side.Cursor;
        var length = (int)Math.Min(Window, side.Length - start);
        var last = finished && start + length >= side.Length;
        var samples = call is null ? side.Read(start, length) : WithoutEcho(side, call, start, length);
        var stretches = Stretches(detector.Speech(samples), length);
        if (stretches.Count == 0)
        {
            // A word may just have begun at the end; the next window starts a little before it.
            side.Cursor = last ? side.Length : start + length - Margin;
            return [];
        }
        // A stretch that reaches the end of the window goes on after it.
        var open = !last && stretches[^1].End > length - Pause;
        var whole = open ? stretches.Count - 1 : stretches.Count;
        var result = new List<TimedWord>();
        if (whole == 0)
        {
            var from = Math.Max(0, stretches[0].Start - Margin);
            if (from > Rate)
            {
                // Read again from where it begins, it is heard in one go.
                side.Cursor = start + from;
                return [];
            }
            var cut = Cut(samples, detector.Speech(samples));
            Recognize(side, samples, start, from, cut, result);
            side.Cursor = start + cut;
        }
        else
        {
            foreach (var (from, to) in Pieces(stretches.Take(whole).ToList(), length)) Recognize(side, samples, start, from, to, result);
            side.Cursor = open ? start + Math.Max(stretches[whole - 1].End, stretches[whole].Start - Margin)
                : last ? side.Length : start + Math.Max(stretches[^1].End, length - Margin);
        }
        side.Words.AddRange(result);
        return result;
    }

    private void Recognize(Side side, float[] samples, long start, int from, int to, List<TimedWord> result)
    {
        var offset = (start + from) * 1000 / Rate;
        result.AddRange(recognizer.Recognize(samples.AsSpan(from, to - from)).Select(word => word with
        {
            StartMs = word.StartMs + offset,
            EndMs = word.EndMs + offset,
        }));
    }

    /// <summary>Speech with only short pauses in it, joined.</summary>
    private static List<(int Start, int End)> Stretches(IReadOnlyList<(int Start, int End)> speech, int length)
    {
        var result = new List<(int Start, int End)>();
        foreach (var (start, end) in speech)
        {
            if (result.Count > 0 && start - result[^1].End < Pause) result[^1] = (result[^1].Start, Math.Min(end, length));
            else result.Add((start, Math.Min(end, length)));
        }
        return result;
    }

    /// <summary>
    /// What is recognised in one go. Neighbours help each other to be understood,
    /// so stretches go together; where a pause costs as much as speech, a long one still parts them.
    /// </summary>
    private List<(int From, int To)> Pieces(List<(int Start, int End)> stretches, int length)
    {
        var result = new List<(int From, int To)>();
        foreach (var (start, end) in stretches)
        {
            var (from, to) = (Math.Max(0, start - Margin), Math.Min(length, end + Margin));
            if (result.Count > 0 && (!recognizer.PaysForSilence || from - result[^1].To < 2 * Pause)) result[^1] = (result[^1].From, to);
            else result.Add((from, to));
        }
        return result;
    }

    /// <summary>
    /// Where to part somebody who talks without a pause: in the longest gap
    /// between words in the second half of the window, or at its quietest moment.
    /// </summary>
    private static int Cut(float[] samples, IReadOnlyList<(int Start, int End)> speech)
    {
        var half = samples.Length / 2;
        var best = (Length: 0, Middle: 0);
        for (var index = 1; index < speech.Count; index++)
        {
            var gap = speech[index].Start - speech[index - 1].End;
            if (speech[index - 1].End >= half && gap > best.Length) best = (gap, speech[index - 1].End + gap / 2);
        }
        if (best.Length > 0) return best.Middle;
        const int look = Rate / 10;
        var quietest = (Energy: double.MaxValue, Middle: samples.Length);
        for (var at = half; at + look <= samples.Length; at += look / 4)
        {
            double energy = 0;
            foreach (var sample in samples.AsSpan(at, look)) energy += sample * sample;
            if (energy < quietest.Energy) quietest = (energy, at + look / 2);
        }
        return quietest.Middle;
    }

    private float[] WithoutEcho(Side microphone, Side call, long start, int length)
    {
        var memory = (int)Math.Min(EchoMemory, start);
        var played = call.Read(start - memory, memory + length);
        if (played.All(sample => Math.Abs(sample) < 1e-4f)) return microphone.Read(start, length);
        var (cleaned, echo) = new EchoSuppressor().Clean(microphone.Read(start - memory, memory + length), played, memory);
        Echo = echo;
        return cleaned;
    }

    private sealed class Side
    {
        private readonly WaveTrack[] tracks;

        public Side(string name, IReadOnlyList<string> files)
        {
            Name = name;
            tracks = files.Select(file => WaveTrack.Open(file) ?? throw new InvalidDataException($"{file} is no recording kritzel can read.")).ToArray();
            // Several only while the call runs; each is behind by what it has not written yet.
            Length = tracks.Min(track => track.Length());
        }

        public string Name { get; }
        public long Length { get; }
        public long Cursor { get; set; }
        public List<TimedWord> Words { get; private set; } = [];
        private List<float[]> probes = [];

        public float[] Read(long start, int count)
        {
            var sound = tracks[0].Read(start, count);
            foreach (var other in tracks.Skip(1))
            {
                var more = other.Read(start, count);
                for (var index = 0; index < count; index++) sound[index] += more[index];
            }
            return sound;
        }

        /// <summary>
        /// How loud half a minute of the track is, in decibels, at a few moments
        /// spread over it. The same sound gives the same levels whatever file it
        /// is in, also after the recorder has mixed or converted it.
        /// </summary>
        private float[] Probe(int index) => Enumerable.Range(1, ProbeSlices).Select(slice =>
        {
            double energy = 0;
            foreach (var sample in Read(index * (long)ProbeEvery + slice * ProbeEvery / ProbeSlices - ProbeSlice, ProbeSlice)) energy += sample * sample;
            return MathF.Round((float)Math.Max(-80, 10 * Math.Log10(energy / ProbeSlice + 1e-12)), 1);
        }).ToArray();

        public bool Matches(SideNotes notes) =>
            notes.Cursor <= Length && notes.Probes.Select((probe, index) => Probe(index).Zip(probe)
                .All(pair => Math.Abs(pair.First - pair.Second) < 2 || Math.Max(pair.First, pair.Second) < -65)).All(same => same);

        public void Take(SideNotes notes)
        {
            Cursor = notes.Cursor;
            Words = [.. notes.Words];
            probes = [.. notes.Probes];
        }

        public SideNotes Notes()
        {
            while ((probes.Count + 1L) * ProbeEvery <= Cursor) probes.Add(Probe(probes.Count));
            return new SideNotes(Name, Cursor, probes, Words);
        }
    }

    internal sealed record SideNotes(string Name, long Cursor, IReadOnlyList<float[]> Probes, IReadOnlyList<TimedWord> Words);

    /// <summary>Goes on from what is written down, if it was made from the very tracks that are here now.</summary>
    private static void Restore(string path, Side[] sides)
    {
        SideNotes[]? saved;
        try { saved = File.Exists(path) ? JsonSerializer.Deserialize<SideNotes[]>(File.ReadAllBytes(path)) : null; }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { return; }
        if (saved is null || saved.Length != sides.Length) return;
        var pairs = sides.Select(side => (Side: side, Notes: saved.FirstOrDefault(notes => notes.Name == side.Name))).ToArray();
        // Both or neither: what the microphone lost as echo depends on the call side.
        if (!pairs.All(pair => pair.Notes is not null && pair.Side.Matches(pair.Notes))) return;
        foreach (var (side, notes) in pairs) side.Take(notes!);
    }

    private static void Save(string path, Side[] sides) =>
        AtomicFiles.Write(path, JsonSerializer.SerializeToUtf8Bytes(sides.Select(side => side.Notes()).ToArray()));
}
