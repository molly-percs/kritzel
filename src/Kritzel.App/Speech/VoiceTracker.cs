using System.IO;
using System.Text.Json;
using Kritzel.Core;
using Kritzel.Core.Audio;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <param name="Done">Seconds of sound that were listened to, over both tracks.</param>
/// <param name="Total">Seconds of sound there are, over both tracks.</param>
/// <param name="Microphone">Who spoke when; empty while there is more to do, and for a side that is not there.</param>
internal sealed record VoicesOutcome(bool More, double Done, double Total, IReadOnlyList<VoiceTurn> Microphone, IReadOnlyList<VoiceTurn> Call);

/// <summary>
/// Listens to both tracks of a recording, step by step, and says who speaks
/// when. The microphone is heard without the echo of the call, or the people
/// in the loudspeakers would be people in the room.
/// </summary>
/// <remarks>
/// It takes the same jobs as <see cref="SpeechTranscriber"/>, during the call
/// and after it. In between, what it knows of the voices stays in memory and
/// nowhere else: a print of somebody's voice is nothing to leave on a disk.
/// Only the finished turns are written down, which are times and numbers.
/// </remarks>
internal sealed class VoiceTracker(IVoiceSeparator separator) : IDisposable
{
    private const int Rate = WaveTrack.SampleRate;
    /// <summary>One step of the model, so that each job of the running call is one of them.</summary>
    internal const int Step = Rate * 272 / 10;

    /// <summary>The meeting that just ended and the call that has begun since: they take turns and must not make each other start over.</summary>
    private const int Recordings = 2;

    private readonly List<Recording> open = [];

    public VoicesOutcome Run(SpeechJob job, Action<double, double>? progress = null)
    {
        var microphone = job.Microphone.Count == 0 ? null : new SideSound(SpeechTranscriber.MicrophoneSide, job.Microphone);
        var call = job.Call.Count == 0 ? null : new SideSound(SpeechTranscriber.CallSide, job.Call);
        var sounds = new[] { microphone, call }.OfType<SideSound>().ToArray();
        var total = sounds.Sum(sound => (double)sound.Length) / Rate;
        if (job.Finished && Finished(job.Notes, sounds) is { } known)
            return new VoicesOutcome(false, total, total, Turns(known, microphone), Turns(known, call));

        var recording = Open(job.Notes, sounds);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        double Done() => recording.Sides.Sum(side => (double)side.Heard) / Rate;
        var worked = false;
        while (true)
        {
            progress?.Invoke(Done(), total);
            // The microphone waits for the call side, whose echo it carries.
            var there = sounds.Length == 0 ? 0 : sounds.Min(sound => sound.Length);
            var next = sounds.Zip(recording.Sides).Where(pair => job.Finished ? pair.Second.Heard < pair.First.Length : pair.Second.Heard + Step <= there)
                .OrderBy(pair => pair.Second.Heard).Cast<(SideSound Sound, Side Side)?>().FirstOrDefault();
            if (next is not { } turn) break;
            if (worked && watch.Elapsed.TotalSeconds >= job.Budget) return new VoicesOutcome(true, Done(), total, [], []);
            var (start, length) = (turn.Side.Heard, (int)Math.Min(Step, turn.Sound.Length - turn.Side.Heard));
            turn.Side.Hear(turn.Sound == microphone && call is not null ? microphone.WithoutEcho(call, start, length).Sound : turn.Sound.Read(start, length));
            turn.Sound.Probe(turn.Side.Probes, turn.Side.Heard);
            worked = true;
        }
        if (!job.Finished) return new VoicesOutcome(false, Done(), total, [], []);

        var notes = recording.Sides.Select(side => side.End()).ToArray();
        Close(recording);
        AtomicFiles.Write(job.Notes, JsonSerializer.SerializeToUtf8Bytes(notes));
        return new VoicesOutcome(false, total, total, Turns(notes, microphone), Turns(notes, call));
    }

    private static IReadOnlyList<VoiceTurn> Turns(SideTurns[] notes, SideSound? sound) =>
        sound is null ? [] : notes.Single(side => side.Name == sound.Name).Turns;

    /// <summary>What was written down when these very tracks were listened to before.</summary>
    private static SideTurns[]? Finished(string path, SideSound[] sounds)
    {
        SideTurns[]? saved;
        try { saved = File.Exists(path) ? JsonSerializer.Deserialize<SideTurns[]>(File.ReadAllBytes(path)) : null; }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { return null; }
        return saved is not null && saved.Length == sounds.Length
            && sounds.All(sound => saved.FirstOrDefault(side => side.Name == sound.Name) is { } side && side.Length == sound.Length && sound.Matches(side.Length, side.Probes))
            ? saved : null;
    }

    /// <summary>
    /// Goes on with a recording if its tracks still are what was heard of them,
    /// and otherwise starts it. The name after the call moves the folder, so a
    /// recording is also known by its sound alone, once there is enough of it.
    /// </summary>
    private Recording Open(string notes, SideSound[] sounds)
    {
        bool Same(Recording known) => known.Sides.Length == sounds.Length
            && sounds.Zip(known.Sides).All(pair => pair.First.Name == pair.Second.Name && pair.First.Matches(pair.Second.Heard, pair.Second.Probes));
        var found = open.Find(known => known.Notes == notes);
        if (found is not null && !Same(found))
        {
            Close(found);
            found = null;
        }
        found ??= open.Find(known => known.Sides.All(side => side.Probes.Count > 0) && Same(known));
        if (found is not null)
        {
            open.Remove(found);
            open.Add(found);
            return found;
        }
        while (open.Count >= Recordings) Close(open[0]);
        var recording = new Recording(notes, sounds.Select(sound => new Side(sound.Name, separator.Listen())).ToArray());
        open.Add(recording);
        return recording;
    }

    private void Close(Recording recording)
    {
        open.Remove(recording);
        recording.Dispose();
    }

    public void Dispose()
    {
        foreach (var recording in open) recording.Dispose();
        open.Clear();
    }

    private sealed record Recording(string Notes, Side[] Sides) : IDisposable
    {
        public void Dispose()
        {
            foreach (var side in Sides) side.Dispose();
        }
    }

    private sealed class Side(string name, IVoiceListener listener) : IDisposable
    {
        private readonly VoiceFrames frames = new();

        public string Name => name;
        public long Heard { get; private set; }
        public List<float[]> Probes { get; } = [];

        public void Hear(float[] samples)
        {
            listener.Hear(samples, frames);
            Heard += samples.Length;
        }

        public SideTurns End()
        {
            if (Heard > 0) listener.End(frames);
            return new SideTurns(name, Heard, Probes, frames.Turns());
        }

        public void Dispose() => listener.Dispose();
    }

    internal sealed record SideTurns(string Name, long Length, IReadOnlyList<float[]> Probes, IReadOnlyList<VoiceTurn> Turns);
}
