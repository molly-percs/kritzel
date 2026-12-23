using System.IO;
using Kritzel.App;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class TrackWriterTests
{
    /// <summary>
    /// The track on disk holds one channel, and what transcription and the kept
    /// audio are made from — the 16 kHz mono file — is byte for byte what it
    /// was when every channel the device delivered was written.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    [InlineData(6, false)]
    public void A_folded_track_converts_to_the_same_bytes_as_the_whole_one(int channels, bool extensible)
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-track-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            WaveFormat format = extensible
                ? new WaveFormatExtensible(48_000, 32, channels)
                : WaveFormat.CreateIeeeFloatWaveFormat(48_000, channels);
            var whole = Path.Combine(root, "whole.wav");
            var folded = Path.Combine(root, "folded.wav");
            var origin = TrackWriter.Now100ns();
            var random = new Random(channels * 31 + (extensible ? 1 : 0));
            var samples = new float[480 * channels];
            var bytes = new byte[samples.Length * sizeof(float)];
            using (var reference = new WaveFileWriter(whole, format))
            using (var track = new TrackWriter(folded, format, origin))
            {
                for (var packet = 0; packet < 300; packet++)
                {
                    // Uncorrelated channels of every size, so a rounding that
                    // differed anywhere would show.
                    for (var index = 0; index < samples.Length; index++)
                        samples[index] = (float)((random.NextDouble() * 2 - 1) * Math.Pow(10, -random.Next(0, 6)));
                    Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                    reference.Write(bytes, 0, bytes.Length);
                    track.Write(bytes, silent: false, origin + packet * 100_000L + 1, timestampError: false);
                }
            }

            using (var reader = new WaveFileReader(folded))
            {
                Assert.Equal(1, reader.WaveFormat.Channels);
                Assert.Equal(48_000, reader.WaveFormat.SampleRate);
                Assert.Equal(300 * 480, reader.SampleCount);
            }
            var fromWhole = Path.Combine(root, "whole-16k.wav");
            var fromFolded = Path.Combine(root, "folded-16k.wav");
            AudioPreprocessor.ConvertToMono16k(whole, fromWhole);
            AudioPreprocessor.ConvertToMono16k(folded, fromFolded);
            Assert.Equal(File.ReadAllBytes(fromWhole), File.ReadAllBytes(fromFolded));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_track_that_is_not_float_is_written_as_it_comes()
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-track-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "pcm.wav");
            var format = new WaveFormat(48_000, 16, 2);
            var origin = TrackWriter.Now100ns();
            var bytes = new byte[480 * format.BlockAlign];
            new Random(7).NextBytes(bytes);
            using (var track = new TrackWriter(path, format, origin))
                track.Write(bytes, silent: false, origin + 1, timestampError: false);
            using var reader = new WaveFileReader(path);
            Assert.Equal(2, reader.WaveFormat.Channels);
            var read = new byte[bytes.Length];
            Assert.Equal(bytes.Length, reader.Read(read, 0, read.Length));
            Assert.Equal(bytes, read);
        }
        finally { Directory.Delete(root, true); }
    }
    /// <summary>
    /// While nothing plays, a device delivers nothing. The file still has to
    /// grow with the call, or transcribing during it would wait for a sound.
    /// </summary>
    [Fact]
    public async Task A_silent_track_keeps_up_with_the_clock()
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-track-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "silent.wav");
            // The recording began ten seconds ago and nothing has come since.
            using (var track = new TrackWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2), TrackWriter.Now100ns() - TimeSpan.FromSeconds(10).Ticks))
            {
                track.CatchUp();
                var open = Kritzel.Core.Audio.WaveTrack.Open(path)!;
                Assert.InRange(open.Length() / 16_000.0, 7.5, 8.6);
                // A sound that arrives now lands where it belongs, behind the silence.
                track.Write(new byte[480 * 8], silent: false, TrackWriter.Now100ns(), timestampError: false);
                await Task.Delay(200);
            }
            using var reader = new WaveFileReader(path);
            Assert.InRange(reader.TotalTime.TotalSeconds, 9.9, 10.8);
        }
        finally { Directory.Delete(root, true); }
    }
}
