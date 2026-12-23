using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class ProcessingHookTests
{
    [Fact]
    public async Task An_open_hook_does_not_block_the_next_session_or_run_twice()
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-hook-tests", Guid.NewGuid().ToString("N"));
        var sessions = new[] { Path.Combine(root, "first"), Path.Combine(root, "second") };
        foreach (var session in sessions)
        {
            Directory.CreateDirectory(session);
            await File.WriteAllTextAsync(Path.Combine(session, "meta.json"), JsonSerializer.Serialize(new { title = Path.GetFileName(session) }));
        }
        // A viewer stays open until the test releases it, like Notepad opened
        // by on_stop. No network, audio, credentials or user settings are used.
        const string script = "$PID | Set-Content -LiteralPath 'hook.pid'; Add-Content -LiteralPath 'hook.runs' -Value 'started'; "
            + "while (-not (Test-Path -LiteralPath 'release')) { Start-Sleep -Milliseconds 50 }";
        var settings = AppSettings.CreateDefault(root);
        settings.RecordingsDirectory = root;
        settings.Transcription.Enabled = false;
        settings.Analytics = false;
        settings.OnStop = new CommandHook
        {
            Executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))],
        };
        using var http = new HttpClient();
        await using var analytics = new AnalyticsService(root, () => settings, () => false, http);
        var processor = new ProcessingCoordinator(() => settings, () => true,
            new SecretStore(), new ModelManager(root, http), http, analytics);
        var completed = new ConcurrentDictionary<string, bool>();
        var bothDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repeated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        processor.StatusChanged += (_, status) =>
        {
            if (status.Stage != "complete" || status.SessionDirectory is null) return;
            if (!completed.TryAdd(status.SessionDirectory, true)) repeated.TrySetResult();
            if (completed.Count == 2) bothDone.TrySetResult();
        };
        try
        {
            processor.Start();
            await bothDone.Task.WaitAsync(TimeSpan.FromSeconds(20));
            foreach (var session in sessions)
            {
                await WaitForFileAsync(Path.Combine(session, "hook.runs"));
                var pid = int.Parse((await File.ReadAllTextAsync(Path.Combine(session, "hook.pid"))).Trim());
                using var hook = Process.GetProcessById(pid);
                Assert.False(hook.HasExited);
                Assert.True(ProcessingCoordinator.Ledger(session).HookRan);
            }
            // Reprocessing a settled session must not launch its hook again.
            processor.Enqueue(sessions[1]);
            await repeated.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(await File.ReadAllLinesAsync(Path.Combine(sessions[1], "hook.runs")));
        }
        finally
        {
            foreach (var session in sessions) await File.WriteAllTextAsync(Path.Combine(session, "release"), "release");
            await processor.DisposeAsync();
            foreach (var session in sessions)
            {
                var path = Path.Combine(session, "hook.pid");
                if (!File.Exists(path)) continue;
                var pid = int.Parse((await File.ReadAllTextAsync(path)).Trim());
                try
                {
                    using var hook = Process.GetProcessById(pid);
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try { await hook.WaitForExitAsync(limit.Token); }
                    catch (OperationCanceledException) { hook.Kill(entireProcessTree: true); await hook.WaitForExitAsync(); }
                }
                catch (ArgumentException) { }
            }
            // Windows can briefly retain the child's working-directory handle
            // after its exit is signalled. Wait for that handle to be released.
            for (var attempt = 0; ; attempt++)
            {
                try { Directory.Delete(root, recursive: true); break; }
                catch (IOException) when (attempt < 20) { await Task.Delay(100); }
            }
        }
    }

    [Fact]
    public async Task A_finished_transcript_is_filed_in_the_chosen_folder_once()
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-export-tests", Guid.NewGuid().ToString("N"));
        var recordings = Path.Combine(root, "recordings");
        var team = Path.Combine(root, "Beispiel GmbH", "Team - Protokolle");
        var session = Path.Combine(recordings, "2026.11.09-0901 Team- und Projekt-Wochenstart");
        Directory.CreateDirectory(session);
        var started = new DateTimeOffset(2026, 11, 9, 9, 1, 19, TimeSpan.FromHours(1));
        await File.WriteAllTextAsync(Path.Combine(session, "meta.json"), JsonSerializer.Serialize(new
        {
            started, ended = started.AddMinutes(21), duration_seconds = 1256, title = "Team- und Projekt-Wochenstart", trigger = "mic-activity",
        }));
        await File.WriteAllTextAsync(Path.Combine(session, "transcript.json"),
            """{"engine":"parakeet","model":"parakeet","created_at":"2026-11-09T08:30:18Z","segments":[{"start_ms":0,"end_ms":2000,"text":"Guten Morgen.","speaker":"me"}]}""");
        const string transcript = "# Team- und Projekt-Wochenstart\n\nengine: parakeet (parakeet)\n\n**[0:00] ich:** Guten Morgen.\n";
        await File.WriteAllTextAsync(Path.Combine(session, "transcript.md"), transcript);

        var settings = AppSettings.CreateDefault(root);
        settings.RecordingsDirectory = recordings;
        settings.Summary.Enabled = false;
        settings.SpeakerNames.Enabled = false;
        // The folder does not exist yet, as a library not synced before would not.
        settings.Export.Folder = team;
        using var http = new HttpClient();
        await using var analytics = new AnalyticsService(root, () => settings, () => false, http);
        var processor = new ProcessingCoordinator(() => settings, () => true, new SecretStore(), new ModelManager(root, http), http, analytics);
        var completions = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        processor.StatusChanged += (_, status) =>
        {
            if (status.Stage == "complete" && Interlocked.Increment(ref completions) is var count && count >= 1) done.TrySetResult();
        };
        try
        {
            processor.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var filed = Assert.Single(Directory.GetFiles(team));
            Assert.Equal($"{started.LocalDateTime:yyyy-MM-dd HHmm} Team- und Projekt-Wochenstart.md", Path.GetFileName(filed));
            Assert.Equal(transcript, await File.ReadAllTextAsync(filed));

            // Processed again, a meeting is not filed twice.
            done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            processor.Enqueue(session);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(Directory.GetFiles(team));
        }
        finally
        {
            await processor.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_summary_is_filed_in_its_own_folder_and_the_transcript_in_the_transcript_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-export-tests", Guid.NewGuid().ToString("N"));
        var recordings = Path.Combine(root, "recordings");
        var transcripts = Path.Combine(root, "Transkripte");
        var summaries = Path.Combine(root, "Zusammenfassungen");
        var session = Path.Combine(recordings, "2026.11.09-0901 Weekly");
        Directory.CreateDirectory(session);
        var started = new DateTimeOffset(2026, 11, 9, 9, 1, 19, TimeSpan.FromHours(1));
        await File.WriteAllTextAsync(Path.Combine(session, "meta.json"), JsonSerializer.Serialize(new
        {
            started, ended = started.AddMinutes(21), duration_seconds = 1256, title = "Weekly", trigger = "mic-activity",
        }));
        await File.WriteAllTextAsync(Path.Combine(session, "transcript.json"),
            """{"engine":"parakeet","model":"parakeet","created_at":"2026-11-09T08:30:18Z","segments":[{"start_ms":0,"end_ms":2000,"text":"Guten Morgen.","speaker":"me"}]}""");
        const string transcript = "# Weekly\n\nengine: parakeet (parakeet)\n\n**[0:00] ich:** Guten Morgen.\n";
        const string summary = "# Zusammenfassung\n\n- Budget steht\n";
        await File.WriteAllTextAsync(Path.Combine(session, "transcript.md"), transcript);
        // Written before, as a summary that was ready when the meeting is filed.
        await File.WriteAllTextAsync(Path.Combine(session, "summary.md"), summary);

        var settings = AppSettings.CreateDefault(root);
        settings.RecordingsDirectory = recordings;
        settings.Summary.Enabled = false;
        settings.SpeakerNames.Enabled = false;
        settings.Export.Folder = transcripts;
        settings.Export.SummaryFolder = summaries;
        using var http = new HttpClient();
        await using var analytics = new AnalyticsService(root, () => settings, () => false, http);
        var processor = new ProcessingCoordinator(() => settings, () => true, new SecretStore(), new ModelManager(root, http), http, analytics);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        processor.StatusChanged += (_, status) => { if (status.Stage == "complete") done.TrySetResult(); };
        try
        {
            processor.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var filedTranscript = Assert.Single(Directory.GetFiles(transcripts));
            Assert.Equal(transcript, await File.ReadAllTextAsync(filedTranscript));
            var filedSummary = Assert.Single(Directory.GetFiles(summaries));
            Assert.Equal(MeetingExport.SummaryFileName(started, "Weekly"), Path.GetFileName(filedSummary));
            Assert.Equal(summary, await File.ReadAllTextAsync(filedSummary));
        }
        finally
        {
            await processor.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WaitForFileAsync(string path)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!File.Exists(path)) await Task.Delay(25, limit.Token);
    }
}
