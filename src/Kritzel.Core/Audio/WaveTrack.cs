using System.Runtime.InteropServices;

namespace Kritzel.Core.Audio;

/// <summary>
/// A WAV file read as one channel at 16 kHz, anywhere in it and also while it is
/// still being written. It is opened for each look and let go again, so the
/// recorder can move or delete it in between.
/// </summary>
public sealed class WaveTrack
{
    public const int SampleRate = 16_000;
    /// <summary>How many samples of the result the filter looks to either side.</summary>
    private const int Reach = 16;

    private readonly string path;
    private readonly int rate, channels, bytesPerSample;
    private readonly long dataStart;
    private readonly int reach, period;
    private readonly float[][] filters;

    private WaveTrack(string path, int rate, int channels, int bytesPerSample, long dataStart)
    {
        (this.path, this.rate, this.channels, this.bytesPerSample, this.dataStart) = (path, rate, channels, bytesPerSample, dataStart);
        if (rate == SampleRate)
        {
            filters = [];
            return;
        }
        // One filter for each place a sample of the result can fall between two
        // of the file's: a sinc that ends below both rates' limits, faded by a Kaiser window.
        var common = (int)System.Numerics.BigInteger.GreatestCommonDivisor(rate, SampleRate);
        period = SampleRate / common;
        reach = (int)Math.Ceiling(Reach * Math.Max(1.0, (double)rate / SampleRate));
        var cutoff = 0.94 * Math.Min(1.0, (double)SampleRate / rate);
        filters = new float[period][];
        for (var phase = 0; phase < period; phase++)
        {
            var filter = new float[2 * reach];
            double sum = 0;
            for (var index = 0; index < filter.Length; index++)
            {
                var distance = index - reach + 1 - (double)phase / period;
                var place = distance / reach;
                var value = Math.Abs(place) >= 1 ? 0
                    : (distance == 0 ? 1 : Math.Sin(Math.PI * distance * cutoff) / (Math.PI * distance * cutoff)) * Bessel(8 * Math.Sqrt(1 - place * place));
                filter[index] = (float)value;
                sum += value;
            }
            for (var index = 0; index < filter.Length; index++) filter[index] /= (float)sum;
            filters[phase] = filter;
        }
    }

    private static double Bessel(double x)
    {
        double sum = 1, term = 1;
        for (var index = 1; index < 30; index++)
        {
            term *= x * x / (4.0 * index * index);
            sum += term;
        }
        return sum;
    }

    /// <summary>The track, or null for a file that is no WAV kritzel can read directly.</summary>
    public static WaveTrack? Open(string path)
    {
        using var stream = OpenFile(path);
        Span<byte> head = stackalloc byte[8];
        Span<byte> format = stackalloc byte[40];
        if (stream.Length < 44) return null;
        stream.ReadExactly(head);
        if (!head[..4].SequenceEqual("RIFF"u8)) return null;
        stream.Position = 12;
        int rate = 0, channels = 0, bits = 0, tag = 0;
        while (stream.Position + 8 <= stream.Length)
        {
            stream.ReadExactly(head);
            var size = MemoryMarshal.Read<uint>(head[4..]);
            var start = stream.Position;
            if (head[..4].SequenceEqual("fmt "u8))
            {
                var length = (int)Math.Min(size, 40);
                if (length < 16) return null;
                stream.ReadExactly(format[..length]);
                tag = MemoryMarshal.Read<ushort>(format);
                channels = MemoryMarshal.Read<ushort>(format[2..]);
                rate = MemoryMarshal.Read<int>(format[4..]);
                bits = MemoryMarshal.Read<ushort>(format[14..]);
                // The extensible form names the real one in the first bytes of its identifier.
                if (tag == 0xFFFE && length == 40) tag = MemoryMarshal.Read<ushort>(format[24..]);
            }
            else if (head[..4].SequenceEqual("data"u8))
            {
                return (tag, bits) is (1, 16) or (3, 32) && channels > 0 && rate is >= 8000 and <= 192_000
                    ? new WaveTrack(path, rate, channels, bits / 8, start)
                    : null;
            }
            stream.Position = start + size + size % 2;
        }
        return null;
    }

    private static FileStream OpenFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    /// <summary>How many samples at 16 kHz the file holds now; for one still being written, as of its last flush.</summary>
    public long Length()
    {
        using var stream = OpenFile(path);
        return FramesIn(stream) * SampleRate / rate;
    }

    private long FramesIn(FileStream stream)
    {
        Span<byte> size = stackalloc byte[4];
        stream.Position = dataStart - 4;
        stream.ReadExactly(size);
        // The recorder writes the length each time it flushes, so nothing behind it is half written.
        return Math.Min(MemoryMarshal.Read<uint>(size), stream.Length - dataStart) / (channels * bytesPerSample);
    }

    /// <summary>The samples from <paramref name="start"/> on; silence before the beginning and after the end.</summary>
    public float[] Read(long start, int count)
    {
        var result = new float[count];
        if (rate == SampleRate)
        {
            ReadFrames(start, result);
            return result;
        }
        var first = Math.DivRem(start * rate, SampleRate, out var rest) - (rest < 0 ? 1 : 0) - reach + 1;
        var last = (start + count) * rate / SampleRate + reach + 1;
        var source = new float[last - first + 1];
        ReadFrames(first, source);
        var step = rate / (SampleRate / period);
        for (var index = 0; index < count; index++)
        {
            var place = (start + index) * step;
            var whole = Math.DivRem(place, period, out var phase);
            if (phase < 0) { phase += period; whole--; }
            var from = (int)(whole - reach + 1 - first);
            result[index] = Dot(filters[phase], source.AsSpan(from, 2 * reach));
        }
        return result;
    }

    private static float Dot(float[] filter, ReadOnlySpan<float> samples)
    {
        var sum = System.Numerics.Vector<float>.Zero;
        var index = 0;
        for (; index <= filter.Length - System.Numerics.Vector<float>.Count; index += System.Numerics.Vector<float>.Count)
            sum += new System.Numerics.Vector<float>(filter, index) * new System.Numerics.Vector<float>(samples[index..]);
        var total = System.Numerics.Vector.Sum(sum);
        for (; index < filter.Length; index++) total += filter[index] * samples[index];
        return total;
    }

    /// <summary>The file's own samples as one channel: the middle of a stereo pair, the first microphone of an array.</summary>
    private void ReadFrames(long start, Span<float> into)
    {
        using var stream = OpenFile(path);
        var frame = channels * bytesPerSample;
        var from = Math.Max(0, start);
        var through = Math.Min(FramesIn(stream), start + into.Length);
        if (through <= from) return;
        var bytes = new byte[(through - from) * frame];
        stream.Position = dataStart + from * frame;
        stream.ReadExactly(bytes);
        var target = into.Slice((int)(from - start), (int)(through - from));
        if (bytesPerSample == 4)
        {
            var samples = MemoryMarshal.Cast<byte, float>(bytes);
            if (channels == 1) samples.CopyTo(target);
            else for (var index = 0; index < target.Length; index++)
                target[index] = channels == 2 ? 0.5f * (samples[2 * index] + samples[2 * index + 1]) : samples[index * channels];
        }
        else
        {
            const float scale = 1f / 32768;
            var samples = MemoryMarshal.Cast<byte, short>(bytes);
            for (var index = 0; index < target.Length; index++)
                target[index] = channels == 2 ? 0.5f * scale * (samples[2 * index] + samples[2 * index + 1]) : scale * samples[index * channels];
        }
    }
}
