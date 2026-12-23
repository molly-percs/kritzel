using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class SessionInventoryTests
{
    [Fact]
    public async Task Scan_reads_disk_state_and_orders_newest_first()
    {
        using var temp = new TemporaryDirectory();
        var old = Path.Combine(temp.Path, "20260920-090000-old");
        var latest = Path.Combine(temp.Path, "20260920-100000-latest");
        Directory.CreateDirectory(old);
        Directory.CreateDirectory(latest);
        await File.WriteAllTextAsync(Path.Combine(old, "meta.json"),
            "{\"title\":\"Старый\",\"started_at\":\"2026-09-20T09:00:00Z\",\"duration_seconds\":20,\"trigger\":\"manual\"}");
        await File.WriteAllTextAsync(Path.Combine(latest, "meta.json"),
            "{\"title\":\"Новый\",\"started_at\":\"2026-09-20T10:00:00Z\",\"duration_seconds\":60,\"trigger\":\"auto\"}");
        await File.WriteAllTextAsync(Path.Combine(latest, "transcript.json"), "{\"engine\":\"local\",\"model\":\"parakeet\",\"created_at\":\"2026-09-20T10:02:00Z\",\"segments\":[]}");
        await File.WriteAllTextAsync(Path.Combine(latest, "summary.md"), "# Summary");
        await File.WriteAllBytesAsync(Path.Combine(latest, "audio.m4a"), [1, 2, 3]);

        var sessions = await SessionInventory.ScanAsync(temp.Path);

        Assert.Equal(["Новый", "Старый"], sessions.Select(item => item.Title));
        Assert.Equal(ProcessingStep.Done, sessions[0].Transcript);
        Assert.Equal(ProcessingStep.Done, sessions[0].Summary);
        Assert.True(sessions[0].HasAudio);
        Assert.Equal("local", sessions[0].Engine);
        Assert.Equal(ProcessingStep.Pending, sessions[1].Transcript);
    }

    [Fact]
    public async Task A_cancelled_transcription_waits_for_Finish_and_says_why()
    {
        using var temp = new TemporaryDirectory();
        var session = Path.Combine(temp.Path, "20260920-110000-cancelled");
        Directory.CreateDirectory(session);
        await File.WriteAllTextAsync(Path.Combine(session, "meta.json"), "{\"title\":\"Abgebrochen\",\"started_at\":\"2026-09-20T11:00:00Z\"}");
        await File.WriteAllBytesAsync(Path.Combine(session, "mic.wav"), [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(session, "transcribe.cancelled"), "Transcription cancelled; Finish resumes it");

        var item = await SessionInventory.ReadAsync(session);

        Assert.Equal(ProcessingStep.Deferred, item.Transcript);
        Assert.Equal("Transcription cancelled; Finish resumes it", item.Problem);
        Assert.True(item.HasAudio);
    }
}
