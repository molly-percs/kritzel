using System.IO;
using Kritzel.Core.Audio;

namespace Kritzel.App.Speech;

/// <summary>
/// The sound of one side of a recording, for whoever works through it in
/// steps: several files heard as one, the echo taken out, and fingerprints
/// that tell later whether it is still the same sound.
/// </summary>
internal class SideSound
{
    private const int Rate = WaveTrack.SampleRate;
    /// <summary>How much sound before a piece the echo is learned from.</summary>
    private const int EchoMemory = 30 * Rate;
    private const int ProbeEvery = 30 * Rate;
    private const int ProbeSlice = Rate / 40;
    private const int ProbeSlices = 8;

    private readonly WaveTrack[] tracks;

    public SideSound(string name, IReadOnlyList<string> files)
    {
        Name = name;
        tracks = files.Select(file => WaveTrack.Open(file) ?? throw new InvalidDataException($"{file} is no recording kritzel can read.")).ToArray();
        // Several only while the call runs; each is behind by what it has not written yet.
        Length = tracks.Min(track => track.Length());
    }

    public string Name { get; }
    public long Length { get; }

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

    /// <summary>This side without what the microphone picked up of the call, and the echo that was found; none is looked for while the call is silent.</summary>
    public (float[] Sound, EchoFinding? Echo) WithoutEcho(SideSound call, long start, int length)
    {
        var memory = (int)Math.Min(EchoMemory, start);
        var played = call.Read(start - memory, memory + length);
        if (played.All(sample => Math.Abs(sample) < 1e-4f)) return (Read(start, length), null);
        return new EchoSuppressor().Clean(Read(start - memory, memory + length), played, memory);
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

    /// <summary>Adds the fingerprints that are missing up to <paramref name="until"/>.</summary>
    public void Probe(List<float[]> probes, long until)
    {
        while ((probes.Count + 1L) * ProbeEvery <= until) probes.Add(Probe(probes.Count));
    }

    /// <summary>Whether this is the sound the fingerprints were taken from, as far as that got.</summary>
    public bool Matches(long until, IReadOnlyList<float[]> probes) =>
        until <= Length && probes.Select((probe, index) => Probe(index).Zip(probe)
            .All(pair => Math.Abs(pair.First - pair.Second) < 2 || Math.Max(pair.First, pair.Second) < -65)).All(same => same);
}
