using System.IO;
using Kritzel.Core;
using Kritzel.Core.Processing;
using NAudio.Wave;

namespace Kritzel.App;

public static partial class AudioPreprocessor
{
    /// <summary>
    /// Makes stretches of a 16-bit WAV silent where it lies: the left channel by
    /// the microphone's list and the right one by the call's. A file with one
    /// channel, or with more than two, belongs to no side, and there both lists are the same.
    /// </summary>
    /// <param name="startMs">
    /// The time of the transcript at which the file begins: the smaller of the two
    /// start offsets for a file from <see cref="CreateAlignedStereo16k"/>, which drops what is empty on both sides.
    /// </param>
    /// <remarks>
    /// Meant for a file nobody plays yet. It writes only what becomes silent, so
    /// an hour with a few private minutes takes a moment, and a crash in between
    /// leaves a file that is made anew anyway.
    /// </remarks>
    public static void Silence(string path, PrivateTalkSilences silences, long startMs = 0)
    {
        WaveFormat format;
        long length;
        using (var reader = new WaveFileReader(path))
        {
            format = reader.WaveFormat;
            if (format.BitsPerSample != 16) throw new InvalidDataException($"{Path.GetFileName(path)} is not a 16-bit WAV.");
            length = reader.Length;
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var data = DataPosition(stream);
        var frame = format.BlockAlign;
        var frames = length / frame;
        long Frame(long ms) => Math.Clamp((ms - startMs) * format.SampleRate / 1000, 0, frames);

        var buffer = new byte[frame * 16_384];
        foreach (var channel in Enumerable.Range(0, format.Channels))
            foreach (var silence in format.Channels == 2 && channel == 1 ? silences.Call : silences.Microphone)
                // One frame more at the end, where the time falls between two.
                for (long at = Frame(silence.StartMs), end = Math.Min(frames, Frame(silence.EndMs) + 1); at < end;)
                {
                    var count = (int)Math.Min(buffer.Length / frame, end - at);
                    stream.Position = data + at * frame;
                    stream.ReadExactly(buffer, 0, count * frame);
                    for (var index = 0; index < count; index++) buffer.AsSpan(index * frame + channel * 2, 2).Clear();
                    stream.Position = data + at * frame;
                    stream.Write(buffer, 0, count * frame);
                    at += count;
                }
    }

    /// <summary>
    /// The same for sound that is already compressed, or came as a file of any
    /// kind: written again as an M4A, which takes its place only when it is whole.
    /// A video leaves its picture behind, and a source under another name goes.
    /// </summary>
    /// <param name="destination">Where the new file goes; the source itself for a kept audio.m4a.</param>
    public static void SilenceCompressed(string source, string destination, PrivateTalkSilences silences, long startMs = 0)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        var wave = Path.Combine(folder, ".silenced.wav");
        var partial = Path.Combine(folder, ".silenced.m4a");
        try
        {
            using (var reader = new AudioFileReader(source)) WaveFileWriter.CreateWaveFile16(wave, reader);
            Silence(wave, silences, startMs);
            EncodeAac(wave, partial);
            AtomicFiles.Replace(partial, destination);
            if (!Path.GetFullPath(source).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) File.Delete(source);
        }
        finally
        {
            File.Delete(wave);
            File.Delete(partial);
        }
    }

    /// <summary>Where the samples begin, which NAudio's reader knows and does not say.</summary>
    private static long DataPosition(FileStream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        stream.Position = 12;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadUInt32();
            if (id == "data") return stream.Position;
            stream.Position += size + size % 2;
        }
        throw new InvalidDataException("A WAV without samples.");
    }
}
