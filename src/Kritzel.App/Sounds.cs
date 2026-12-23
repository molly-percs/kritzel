using System.IO;
using System.Media;
using Kritzel.Core.Configuration;

namespace Kritzel.App;

/// <summary>
/// Three short tones: a recording started, a recording stopped, a transcript is
/// done. They are made here, from a few sine waves, rather than shipped as files —
/// nothing to license and nothing to lose in the installer — and they are quiet,
/// because they sound in the middle of somebody's call.
/// </summary>
/// <remarks>
/// Each is built and loaded once, the first time it is wanted, so playing it is
/// immediate: it is fired in the same dispatcher turn that changes the bar, and
/// sound and picture arrive together. <see cref="SoundPlayer.Play"/> plays on a
/// thread of its own and returns at once.
/// </remarks>
internal static class Sounds
{
    public enum Tone
    {
        Start,
        Stop,
        Done,
    }

    private const int SampleRate = 44_100;
    /// <summary>About −20 dBFS at the loudest: a tick, not an alarm.</summary>
    private const double Loudness = 0.1;

    private static readonly Dictionary<Tone, SoundPlayer> Players = [];

    /// <summary>
    /// Whether the settings ask for this tone: sounds as a whole must be on and
    /// the tone's own switch too, so switching sounds off silences every tone
    /// without losing which ones were picked.
    /// </summary>
    public static bool Wanted(DockSettings dock, Tone tone) => dock.Sounds && tone switch
    {
        Tone.Start => dock.SoundStart,
        Tone.Stop => dock.SoundStop,
        _ => dock.SoundDone,
    };

    /// <summary>Plays the tone when <see cref="Wanted"/> says the settings ask for it.</summary>
    public static void PlayIfWanted(DockSettings dock, Tone tone)
    {
        if (Wanted(dock, tone)) Play(tone);
    }

    public static void Play(Tone tone)
    {
        try
        {
            if (!Players.TryGetValue(tone, out var player))
            {
                player = new SoundPlayer(new MemoryStream(Wave(tone)));
                player.Load();
                Players[tone] = player;
            }
            player.Play();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or TimeoutException)
        {
            // No sound device, or one that refused: the bar has said it already.
        }
    }

    /// <summary>The tone as a complete 16-bit mono WAV file.</summary>
    public static byte[] Wave(Tone tone)
    {
        // Two notes a fourth or a fifth apart: rising for a start, falling for a
        // stop, and a soft major third that rings out for done.
        var notes = tone switch
        {
            Tone.Start => new[] { (Hertz: 659.3, At: 0.0, Length: 0.11), (Hertz: 987.8, At: 0.085, Length: 0.16) },
            Tone.Stop => new[] { (Hertz: 987.8, At: 0.0, Length: 0.11), (Hertz: 659.3, At: 0.085, Length: 0.18) },
            _ => new[] { (Hertz: 1046.5, At: 0.0, Length: 0.35), (Hertz: 1318.5, At: 0.07, Length: 0.4) },
        };
        var seconds = notes.Max(note => note.At + note.Length) + 0.02;
        var count = (int)(seconds * SampleRate);
        var samples = new double[count];
        foreach (var (hertz, at, length) in notes)
        {
            var start = (int)(at * SampleRate);
            var end = Math.Min(count, start + (int)(length * SampleRate));
            for (var index = start; index < end; index++)
            {
                var t = (index - start) / (double)SampleRate;
                // A 5 ms rise against clicks, then an exponential fade that is
                // all but silent by the end of the note; a quiet octave above
                // gives it a little body.
                var envelope = Math.Min(1, t / 0.005) * Math.Exp(-5 * t / length);
                var wave = Math.Sin(2 * Math.PI * hertz * t) + 0.18 * Math.Sin(4 * Math.PI * hertz * t);
                samples[index] += envelope * wave;
            }
        }

        using var stream = new MemoryStream(44 + count * 2);
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + count * 2);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(SampleRate);
            writer.Write(SampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(count * 2);
            foreach (var sample in samples)
                writer.Write((short)Math.Round(Math.Clamp(sample * Loudness / 1.18, -1, 1) * short.MaxValue));
        }
        return stream.ToArray();
    }
}
