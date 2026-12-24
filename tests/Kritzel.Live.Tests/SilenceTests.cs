using System.Diagnostics;
using System.IO;
using Kritzel.App;
using Kritzel.Core.Processing;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class SilenceTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("kritzel-silence-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    /// <summary>A sound in which no sample is zero, with other values on each channel.</summary>
    private string Wave(double seconds, int channels, int rate = 16_000, string name = "sound.wav")
    {
        var path = Path.Combine(directory, name);
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, channels));
        var samples = new short[(int)(seconds * rate) * channels];
        for (var index = 0; index < samples.Length; index++) samples[index] = (short)(1000 + index % channels * 500 + index / channels % 7);
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }

    private static short[] Samples(string path)
    {
        using var reader = new WaveFileReader(path);
        var bytes = new byte[reader.Length];
        reader.ReadExactly(bytes);
        var samples = new short[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
        return samples;
    }

    [Fact]
    public void Each_channel_is_silent_by_its_own_list_and_untouched_elsewhere()
    {
        var path = Wave(3, channels: 2);
        var before = Samples(path);
        AudioPreprocessor.Silence(path, new PrivateTalkSilences([new(500, 1000), new(2500, 9000)], [new(750, 1250)]));
        var after = Samples(path);

        Assert.Equal(before.Length, after.Length);
        for (var frame = 0; frame < after.Length / 2; frame++)
        {
            var left = frame is >= 8000 and <= 16_000 or >= 40_000;
            var right = frame is >= 12_000 and <= 20_000;
            Assert.Equal(left ? 0 : before[frame * 2], after[frame * 2]);
            Assert.Equal(right ? 0 : before[frame * 2 + 1], after[frame * 2 + 1]);
        }
    }

    [Fact]
    public void Times_count_from_where_the_file_begins()
    {
        var path = Wave(2, channels: 1);
        // Begins 400 ms into the transcript, so a cut from 0 to 900 is the first half second of it.
        AudioPreprocessor.Silence(path, new PrivateTalkSilences([new(0, 900)], []), startMs: 400);
        var after = Samples(path);
        Assert.All(after[..8000], sample => Assert.Equal(0, sample));
        Assert.All(after[8001..], sample => Assert.NotEqual(0, sample));
    }

    [Fact]
    public void The_file_the_two_tracks_are_aligned_in_is_silent_where_the_transcript_was_cut()
    {
        // The call began 1 s after the microphone, which itself began 500 ms into the recording.
        var microphone = Wave(4, 1, name: "mic.wav");
        var call = Wave(3, 1, name: "system.wav");
        var both = Path.Combine(directory, ".archive.wav");
        AudioPreprocessor.CreateAlignedStereo16k(microphone, call, 500, 1500, both);
        AudioPreprocessor.Silence(both, new PrivateTalkSilences([], [new(2000, 3000)]), startMs: 500);
        var after = Samples(both);
        bool Silent(int channel, int fromMs, int toMs) =>
            Enumerable.Range(fromMs * 16, (toMs - fromMs) * 16).All(frame => after[frame * 2 + channel] == 0);
        Assert.True(Silent(1, 1500, 2500));
        Assert.False(Silent(1, 1400, 1499));
        Assert.False(Silent(1, 2501, 2600));
        Assert.All(Enumerable.Range(100, 60_000), frame => Assert.NotEqual(0, after[frame * 2]));
    }

    [Fact]
    public void An_hour_takes_no_longer_than_two_seconds()
    {
        var path = Path.Combine(directory, "hour.wav");
        using (var writer = new WaveFileWriter(path, new WaveFormat(16_000, 16, 2)))
        {
            var minute = new byte[16_000 * 4 * 60];
            Array.Fill(minute, (byte)5);
            for (var index = 0; index < 60; index++) writer.Write(minute, 0, minute.Length);
        }
        var half = Enumerable.Range(0, 30).Select(index => new Silence(index * 120_000, index * 120_000 + 60_000)).ToArray();
        var watch = Stopwatch.StartNew();
        AudioPreprocessor.Silence(path, new PrivateTalkSilences(half, half));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void A_kept_recording_is_silent_after_it_was_written_again()
    {
        var wave = Path.Combine(directory, "tone.wav");
        Tone(wave, 6);
        var kept = Path.Combine(directory, "audio.m4a");
        AudioPreprocessor.EncodeAac(wave, kept);
        var length = AudioPreprocessor.DurationSeconds(kept);

        // Twice, as after a crash.
        for (var round = 0; round < 2; round++)
            AudioPreprocessor.SilenceCompressed(kept, kept, new PrivateTalkSilences([new(2000, 4000)], [new(3000, 5000)]));

        Assert.Equal(["audio.m4a", "tone.wav"], Directory.GetFiles(directory).Select(Path.GetFileName).Order());
        Assert.InRange(AudioPreprocessor.DurationSeconds(kept), length - 1, length + 1);
        // AAC smears an edge over a few hundredths of a second; within the cut there is nothing.
        Assert.InRange(Loudest(kept, 0, 2060, 3940), 0, 0.01);
        Assert.InRange(Loudest(kept, 1, 3060, 4940), 0, 0.01);
        Assert.InRange(Loudest(kept, 0, 1000, 1900), 0.2, 1);
        Assert.InRange(Loudest(kept, 0, 4100, 5000), 0.2, 1);
        Assert.InRange(Loudest(kept, 1, 2000, 2900), 0.2, 1);
    }

    [Fact]
    public void An_imported_file_becomes_a_silenced_one_and_its_original_goes()
    {
        var source = Path.Combine(directory, "source.wav");
        Tone(source, 3);
        var destination = Path.Combine(directory, "source.m4a");
        AudioPreprocessor.SilenceCompressed(source, destination, new PrivateTalkSilences([new(1000, 2000)], [new(1000, 2000)]));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory)));
        Assert.InRange(Loudest(destination, 0, 1060, 1940), 0, 0.01);
        Assert.InRange(Loudest(destination, 0, 100, 900), 0.2, 1);
    }

    [Fact]
    public void Of_a_meeting_only_the_kept_sound_is_written_again()
    {
        Tone(Path.Combine(directory, "tone.wav"), 3);
        AudioPreprocessor.EncodeAac(Path.Combine(directory, "tone.wav"), Path.Combine(directory, "audio.m4a"));
        File.Move(Path.Combine(directory, "tone.wav"), Path.Combine(directory, "Source.WAV"));
        File.WriteAllText(Path.Combine(directory, "meta.json"), "{}");
        var before = File.ReadAllBytes(Path.Combine(directory, "audio.m4a"));

        PrivateTalkService.SilenceKept(directory, new PrivateTalkSilences([], []));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(directory, "audio.m4a")));
        Assert.Equal(["audio.m4a", "meta.json", "Source.WAV"], Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));

        PrivateTalkService.SilenceKept(directory, new PrivateTalkSilences([new(1000, 2000)], [new(1000, 2000)]));
        Assert.Equal(["audio.m4a", "meta.json", "source.m4a"], Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
        foreach (var name in new[] { "audio.m4a", "source.m4a" })
        {
            Assert.InRange(Loudest(Path.Combine(directory, name), 1, 1060, 1940), 0, 0.01);
            Assert.InRange(Loudest(Path.Combine(directory, name), 1, 100, 900), 0.2, 1);
        }
    }

    [Fact]
    public void A_file_that_cannot_be_read_stays_as_it_is()
    {
        var kept = Path.Combine(directory, "audio.m4a");
        File.WriteAllText(kept, "not sound");
        Assert.ThrowsAny<Exception>(() => AudioPreprocessor.SilenceCompressed(kept, kept, new PrivateTalkSilences([new(0, 1)], [])));
        Assert.Equal("not sound", File.ReadAllText(Assert.Single(Directory.GetFiles(directory))));
    }

    private static void Tone(string path, int seconds)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(16_000, 16, 2));
        for (var frame = 0; frame < seconds * 16_000; frame++)
        {
            var sample = (float)(0.5 * Math.Sin(frame * 2 * Math.PI * 440 / 16_000));
            writer.WriteSample(sample);
            writer.WriteSample(sample);
        }
    }

    private static float Loudest(string path, int channel, int fromMs, int toMs)
    {
        using var reader = new AudioFileReader(path);
        var samples = new List<float>();
        var buffer = new float[48_000];
        int read;
        while ((read = ((ISampleProvider)reader).Read(buffer.AsSpan())) > 0) samples.AddRange(buffer[..read]);
        var rate = reader.WaveFormat.SampleRate;
        return Enumerable.Range(fromMs * (rate / 1000), (toMs - fromMs) * (rate / 1000)).Max(frame => Math.Abs(samples[frame * 2 + channel]));
    }
}
