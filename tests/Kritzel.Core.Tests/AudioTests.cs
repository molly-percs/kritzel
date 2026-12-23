using Kritzel.Core.Audio;

namespace Kritzel.Core.Tests;

public sealed class EchoSuppressorTests
{
    private const int Rate = EchoSuppressor.SampleRate;

    [Fact]
    public void The_speakers_echo_goes_and_the_own_voice_stays()
    {
        // The other side speaks for ten seconds, then the person at the microphone.
        var far = Speech(20, seed: 1, from: 0, to: 10);
        var near = Speech(20, seed: 2, from: 12, to: 18);
        var microphone = Mix(near, Echo(far, delayMs: 120, gain: 0.3f));

        var (cleaned, finding) = new EchoSuppressor().Clean(microphone, far);

        Assert.True(finding.Found);
        Assert.InRange(finding.DelayMs, 60, 200);
        Assert.True(Decibel(cleaned, 1, 9) < Decibel(microphone, 1, 9) - 10, $"echo only {Decibel(microphone, 1, 9) - Decibel(cleaned, 1, 9):0.0} dB quieter");
        Assert.InRange(Decibel(cleaned, 12, 18) - Decibel(near, 12, 18), -1.5, 1.5);
    }

    [Fact]
    public void With_a_headset_the_microphone_stays_exactly_as_it_is()
    {
        var microphone = Speech(20, seed: 3, from: 0, to: 20);
        var (cleaned, finding) = new EchoSuppressor().Clean(microphone, Speech(20, seed: 4, from: 0, to: 20));
        Assert.False(finding.Found);
        Assert.Equal(microphone, cleaned);
    }

    [Fact]
    public void Only_the_part_asked_for_comes_back()
    {
        var far = Speech(10, seed: 5, from: 0, to: 10);
        var (cleaned, _) = new EchoSuppressor().Clean(Echo(far, 80, 0.4f), far, from: 4 * Rate);
        Assert.Equal(6 * Rate, cleaned.Length);
    }

    [Fact]
    public void Silence_and_nothing_at_all_are_no_problem()
    {
        Assert.Empty(new EchoSuppressor().Clean([], []).Microphone);
        Assert.All(new EchoSuppressor().Clean(new float[Rate], new float[Rate]).Microphone, sample => Assert.Equal(0, sample));
    }

    /// <summary>Noise in syllables of changing loudness and colour, which is what the suppressor looks at in speech.</summary>
    private static float[] Speech(int seconds, int seed, double from, double to)
    {
        var random = new Random(seed);
        var sound = new float[seconds * Rate];
        for (var start = (int)(from * Rate); start < to * Rate;)
        {
            var length = random.Next(Rate / 10, Rate / 3);
            var loud = random.NextDouble() < 0.25 ? 0 : 0.05f + 0.25f * (float)random.NextDouble();
            var smooth = 0.2f + 0.75f * (float)random.NextDouble();
            float last = 0;
            for (var index = start; index < Math.Min(start + length, (int)(to * Rate)); index++)
            {
                last = smooth * last + (1 - smooth) * (2 * (float)random.NextDouble() - 1);
                sound[index] = loud * last * MathF.Sin(MathF.PI * (index - start) / length);
            }
            start += length;
        }
        return sound;
    }

    private static float[] Echo(float[] sound, int delayMs, float gain)
    {
        var echo = new float[sound.Length];
        var delay = delayMs * Rate / 1000;
        for (var index = delay + 400; index < echo.Length; index++) echo[index] = gain * (sound[index - delay] + 0.4f * sound[index - delay - 400]);
        return echo;
    }

    private static float[] Mix(float[] one, float[] other) => one.Zip(other, (a, b) => a + b).ToArray();

    private static double Decibel(float[] sound, int from, int to) =>
        10 * Math.Log10(sound[(from * Rate)..(to * Rate)].Average(sample => (double)sample * sample) + 1e-12);
}

public sealed class WaveTrackTests
{
    [Theory]
    [InlineData(48_000, 2, 32)]
    [InlineData(48_000, 1, 16)]
    [InlineData(44_100, 2, 16)]
    [InlineData(16_000, 1, 16)]
    public void Every_format_a_device_records_in_reads_as_16_kHz_mono(int rate, int channels, int bits)
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "track.wav");
        Write(path, rate, channels, bits, seconds: 2, hertz: 440);

        var track = WaveTrack.Open(path)!;

        Assert.InRange(track.Length(), 2 * WaveTrack.SampleRate - 20, 2 * WaveTrack.SampleRate + 20);
        var samples = track.Read(4_000, 16_000);
        Assert.Equal(16_000, samples.Length);
        var crossings = samples.Zip(samples.Skip(1), (a, b) => a < 0 && b >= 0 ? 1 : 0).Sum();
        Assert.InRange(crossings, 439, 441);
        Assert.InRange(samples.Max(), 0.45f, 0.55f);
    }

    [Fact]
    public void A_file_still_being_written_reads_as_far_as_its_last_flush()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "track.wav");
        Write(path, 48_000, 2, 32, seconds: 1, hertz: 200);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        var track = WaveTrack.Open(path)!;
        Assert.InRange(track.Length(), 15_980, 16_020);

        // Another second arrives; it counts once the header says so.
        writer.Seek(0, SeekOrigin.End);
        writer.Write(new byte[48_000 * 8]);
        writer.Flush();
        Assert.InRange(track.Length(), 15_980, 16_020);
        writer.Position = 40;
        writer.Write(BitConverter.GetBytes(2 * 48_000 * 8));
        writer.Flush();
        Assert.InRange(track.Length(), 31_980, 32_020);
        var end = track.Read(31_000, 2_000);
        Assert.Equal(2_000, end.Length);
        Assert.All(end, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Something_that_is_no_recording_is_no_track()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "track.wav");
        File.WriteAllText(path, "no sound in here");
        Assert.Null(WaveTrack.Open(path));
    }

    private static void Write(string path, int rate, int channels, int bits, int seconds, double hertz)
    {
        using var writer = new BinaryWriter(File.Create(path));
        var bytes = seconds * rate * channels * bits / 8;
        writer.Write("RIFF"u8);
        writer.Write(bytes + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)(bits == 32 ? 3 : 1));
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write((short)bits);
        writer.Write("data"u8);
        writer.Write(bytes);
        for (var frame = 0; frame < seconds * rate; frame++)
        {
            var value = 0.5f * (float)Math.Sin(2 * Math.PI * hertz * frame / rate);
            for (var channel = 0; channel < channels; channel++)
                if (bits == 32) writer.Write(value);
                else writer.Write((short)(value * short.MaxValue));
        }
    }
}
