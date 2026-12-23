using System.Diagnostics;
using System.IO;
using Kritzel.App;
using Kritzel.Core.Recording;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class CallTrackSettlerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "kritzel-calltrack-" + Guid.NewGuid().ToString("N"));

    public CallTrackSettlerTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>A mono float track written the way the capture writes it: silence, then a tone from a second on.</summary>
    private string Track(string name, double amplitude, int seconds = 3, double toneFrom = 1)
    {
        var path = Path.Combine(root, name + ".wav");
        var format = WaveFormat.CreateIeeeFloatWaveFormat(16_000, 1);
        using var writer = new WaveFileWriter(path, format);
        for (var index = 0; index < seconds * 16_000; index++)
            writer.WriteSample(index >= toneFrom * 16_000 ? (float)(amplitude * Math.Sin(index * 0.3)) : 0f);
        return path;
    }

    [Fact]
    public void A_silent_app_track_is_replaced_by_the_speakers_and_the_reason_is_written_down()
    {
        var system = Track("system", 0);
        var speakers = Track("endpoint-1", 0.2);
        var levels = CallTrackSettler.Measure(speakers);

        var decision = CallTrackSettler.Settle(root, system, CallTrackSettler.Measure(system),
            [(new EndpointTrack("endpoint-1", "Speakers", true, levels), speakers, ["call app"])], wholeSystem: false,
            new Dictionary<string, object?> { ["mode"] = "app" });

        Assert.True(decision.UseEndpoints);
        Assert.False(File.Exists(speakers));
        Assert.True(CallTrackSettler.Measure(system).ActiveSeconds >= 1.9);
        var written = File.ReadAllText(Path.Combine(root, CallTrackSettler.DecisionFile));
        Assert.Contains("\"chosen\": \"endpoints\"", written);
        Assert.Contains("Speakers", written);
    }

    [Fact]
    public void A_working_app_track_stays_and_the_loopbacks_are_cleared_away()
    {
        var system = Track("system", 0.2);
        var speakers = Track("endpoint-1", 0.2);

        var decision = CallTrackSettler.Settle(root, system, CallTrackSettler.Measure(system),
            [(new EndpointTrack("endpoint-1", "Speakers", true, CallTrackSettler.Measure(speakers)), speakers, ["call app"])], wholeSystem: false,
            new Dictionary<string, object?>());

        Assert.False(decision.UseEndpoints);
        Assert.False(File.Exists(speakers));
        Assert.True(CallTrackSettler.Measure(system).ActiveSeconds >= 1.9);
    }

    [Fact]
    public void Two_devices_are_mixed_into_one_call_track_as_long_as_the_longer()
    {
        var system = Track("system", 0);
        var first = Track("endpoint-1", 0.2, seconds: 3);
        var second = Track("endpoint-2", 0.2, seconds: 5, toneFrom: 3);

        CallTrackSettler.Settle(root, system, CallTrackSettler.Measure(system),
        [
            (new EndpointTrack("endpoint-1", "Speakers", true, CallTrackSettler.Measure(first)), first, ["call app"]),
            (new EndpointTrack("endpoint-2", "Headset", true, CallTrackSettler.Measure(second)), second, ["call app"]),
        ], wholeSystem: false, new Dictionary<string, object?>());

        var mixed = CallTrackSettler.Measure(system);
        Assert.Equal(5, mixed.Seconds, 1);
        Assert.InRange(mixed.ActiveSeconds, 3.9, 4.1);
    }

    [Fact]
    public void Loopbacks_left_behind_by_a_crash_are_settled_at_the_next_launch()
    {
        var system = Track("system", 0);
        var speakers = Track("endpoint-1", 0.2);

        CallTrackSettler.RecoverAfterCrash(root);

        Assert.False(File.Exists(speakers));
        Assert.True(CallTrackSettler.Measure(system).ActiveSeconds >= 1.9);
        Assert.True(File.Exists(Path.Combine(root, CallTrackSettler.DecisionFile)));
    }

    [Fact]
    public void The_track_writer_measures_what_it_writes_and_pads_a_late_track_to_the_recordings_start()
    {
        var path = Path.Combine(root, "late.wav");
        var format = WaveFormat.CreateIeeeFloatWaveFormat(16_000, 2);
        // The recording started 40 minutes ago, past the cap on a single gap.
        var origin = TrackWriter.Now100ns() - TimeSpan.FromMinutes(40).Ticks;
        var samples = new float[1_600 * 2];
        for (var index = 0; index < samples.Length; index++) samples[index] = (float)(0.2 * Math.Sin(index * 0.3));
        var bytes = new byte[samples.Length * sizeof(float)];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        TrackLevels levels;
        using (var writer = new TrackWriter(path, format, origin))
        {
            var at = TrackWriter.Now100ns();
            for (var packet = 0; packet < 10; packet++) writer.Write(bytes, silent: false, at + packet * 1_000_000L, timestampError: false);
            writer.Dispose();
            levels = writer.Levels;
        }

        Assert.InRange(levels.ActiveSeconds, 0.9, 1.0);
        Assert.InRange(levels.Seconds, 40 * 60, 40 * 60 + 5);
        using var reader = new WaveFileReader(path);
        Assert.InRange(reader.TotalTime.TotalMinutes, 40, 40.1);
    }

    /// <summary>
    /// Opt-in with KRITZEL_LIVE_AUDIO=1: another process plays a quiet tone on
    /// the default output device and its loopback must hear it. Skipped while a
    /// call app holds an active sound session, so no meeting is disturbed.
    /// </summary>
    [Fact]
    public async Task The_default_devices_loopback_hears_another_process_playing()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_LIVE_AUDIO") != "1") return;
        using var devices = new MMDeviceEnumerator();
        if (!devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return;
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
        {
            var sessions = device.AudioSessionManager.Sessions;
            for (var index = 0; index < sessions.Count; index++)
            {
                using var session = sessions[index];
                if (session.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                try
                {
                    using var process = Process.GetProcessById((int)session.GetProcessID);
                    if (process.ProcessName.StartsWith("ms-teams", StringComparison.OrdinalIgnoreCase)
                        || process.ProcessName.StartsWith("Zoom", StringComparison.OrdinalIgnoreCase)) return;
                }
                catch (ArgumentException) { }
            }
        }

        var path = Path.Combine(root, "endpoint-1.wav");
        using var speakers = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        await using var recorder = new WasapiRecorderBuilder().WithDevice(speakers).WithLoopbackCapture().Build();
        TrackLevels levels;
        using (var writer = new TrackWriter(path, recorder.WaveFormat, TrackWriter.Now100ns()))
        {
            recorder.DataAvailable += (buffer, flags, _, qpc) => writer.Write(buffer, flags.HasFlag(AudioClientBufferFlags.Silent), qpc, false);
            recorder.StartRecording();
            // A separate process, so the test hears the device rather than itself,
            // and a tone at âˆ’40 dBFS that is barely audible in the room.
            var tone = Path.Combine(root, "tone.wav");
            using (var toneWriter = new WaveFileWriter(tone, new WaveFormat(48_000, 16, 1)))
                for (var index = 0; index < 48_000 * 3 / 2; index++) toneWriter.WriteSample((float)(0.01 * Math.Sin(index * 2 * Math.PI * 440 / 48_000)));
            using var beep = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -Command (New-Object System.Media.SoundPlayer '{tone}').PlaySync()")
            { UseShellExecute = false, CreateNoWindow = true })!;
            await beep.WaitForExitAsync();
            await Task.Delay(500);
            recorder.StopRecording();
            await Task.Delay(300);
            writer.Dispose();
            levels = writer.Levels;
        }
        Assert.True(levels.Peak > 0, "the loopback of the default output device heard nothing");
    }
}
