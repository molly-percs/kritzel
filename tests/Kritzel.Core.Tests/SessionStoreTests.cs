using System.Text.Json;
using Kritzel.Core.Sessions;

namespace Kritzel.Core.Tests;

public sealed class SessionStoreTests
{
    private static readonly DateTimeOffset Started =
        new(2026, 9, 20, 12, 34, 0, TimeSpan.Zero);

    [Fact]
    public void Starting_a_session_creates_a_sortable_folder_and_crash_marker()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);

        var session = store.Start(Started, "Weekly: sync?", SessionTrigger.MicrophoneActivity,
            processFamily: "Zoom.exe");

        Assert.Equal("2026.09.20-1234 Weekly sync", System.IO.Path.GetFileName(session.Directory));
        Assert.Equal("mic.wav", System.IO.Path.GetFileName(session.MicrophoneTrack));
        Assert.Equal("system.wav", System.IO.Path.GetFileName(session.SystemTrack));
        Assert.True(File.Exists(System.IO.Path.Combine(session.Directory, ".recording.json")));

        using var marker = JsonDocument.Parse(File.ReadAllText(
            System.IO.Path.Combine(session.Directory, ".recording.json")));
        Assert.Equal(42, marker.RootElement.GetProperty("pid").GetInt32());
        Assert.Equal("mic-activity", marker.RootElement.GetProperty("trigger").GetString());
        Assert.Equal("Zoom.exe", marker.RootElement.GetProperty("process_family").GetString());
    }

    [Fact]
    public void Completing_a_session_publishes_meta_before_removing_the_crash_marker()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var session = store.Start(Started, null, SessionTrigger.Manual, processFamily: null);

        store.Complete(session, Started.AddMinutes(4), "manual", micOffsetMs: 0, systemOffsetMs: 83);

        Assert.False(File.Exists(System.IO.Path.Combine(session.Directory, ".recording.json")));
        using var meta = JsonDocument.Parse(File.ReadAllText(
            System.IO.Path.Combine(session.Directory, "meta.json")));
        Assert.Equal(240, meta.RootElement.GetProperty("duration_seconds").GetInt32());
        Assert.Equal("mic.wav", meta.RootElement.GetProperty("files").GetProperty("mic").GetString());
        Assert.Equal(83, meta.RootElement.GetProperty("start_offset_ms").GetProperty("system").GetInt32());
        Assert.Equal("windows", meta.RootElement.GetProperty("platform").GetString());
    }

    [Fact]
    public void A_finished_session_takes_its_meetings_name_in_meta_and_in_its_folder()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var session = store.Start(Started, null, SessionTrigger.MicrophoneActivity, "ms-teams.exe");
        store.Complete(session, Started.AddMinutes(28), "call-ended", 0, 0);
        File.WriteAllText(System.IO.Path.Combine(session.Directory, "mic.wav"), "sound");

        var renamed = SessionStore.Retitle(session.Directory, "[internal] Website & Webshop: Stand-up");

        Assert.Equal("2026.09.20-1234 [internal] Website & Webshop Stand-up", System.IO.Path.GetFileName(renamed));
        Assert.False(Directory.Exists(session.Directory));
        Assert.True(File.Exists(System.IO.Path.Combine(renamed, "mic.wav")));
        using var meta = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(renamed, "meta.json")));
        // The name as it was said, colon and all: only the folder has to be a file name.
        Assert.Equal("[internal] Website & Webshop: Stand-up", meta.RootElement.GetProperty("title").GetString());
        Assert.Equal("call-ended", meta.RootElement.GetProperty("stop_reason").GetString());
        Assert.Equal(1680, meta.RootElement.GetProperty("duration_seconds").GetInt32());
    }

    [Fact]
    public void A_meeting_renamed_by_hand_carries_the_name_into_its_transcripts_and_summaries()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var session = store.Start(Started, null, SessionTrigger.Manual, null);
        store.Complete(session, Started.AddMinutes(5), "manual", 0, 0);
        var transcript = "# 2026.09.20-1234\r\n\r\nengine: parakeet (v3)\r\n\r\n**[0:00] Anna:** # not a heading\r\n";
        File.WriteAllText(System.IO.Path.Combine(session.Directory, "transcript.md"), transcript);
        File.WriteAllText(System.IO.Path.Combine(session.Directory, "summary.md"), "\n# Wochenplanung\n## Kernaussage\nAlles gut.\n");
        File.WriteAllText(System.IO.Path.Combine(session.Directory, "transcript.json"), "{}");
        var archived = System.IO.Path.Combine(session.Directory, "transcripts", "abc");
        Directory.CreateDirectory(archived);
        File.WriteAllText(System.IO.Path.Combine(archived, "transcript.md"), "# 2026.09.20-1234\n\nalt\n");
        // Somebody's own first line is theirs, not a heading of ours.
        File.WriteAllText(System.IO.Path.Combine(archived, "summary.md"), "Notiz von Hand\n");

        var renamed = SessionStore.Rename(session.Directory, "  Weekly:\nWebsite  ");

        Assert.Equal("2026.09.20-1234 Weekly Website", System.IO.Path.GetFileName(renamed));
        Assert.Equal(transcript.Replace("# 2026.09.20-1234", "# Weekly: Website"), File.ReadAllText(System.IO.Path.Combine(renamed, "transcript.md")));
        Assert.Equal("\n# Weekly: Website\n## Kernaussage\nAlles gut.\n", File.ReadAllText(System.IO.Path.Combine(renamed, "summary.md")));
        Assert.Equal("{}", File.ReadAllText(System.IO.Path.Combine(renamed, "transcript.json")));
        Assert.Equal("# Weekly: Website\n\nalt\n", File.ReadAllText(System.IO.Path.Combine(renamed, "transcripts", "abc", "transcript.md")));
        Assert.Equal("Notiz von Hand\n", File.ReadAllText(System.IO.Path.Combine(renamed, "transcripts", "abc", "summary.md")));
        using var meta = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(renamed, "meta.json")));
        Assert.Equal("Weekly: Website", meta.RootElement.GetProperty("title").GetString());
        Assert.Throws<ArgumentException>(() => SessionStore.Rename(renamed, " \n "));
    }

    [Fact]
    public void A_renamed_meeting_keeps_the_date_on_the_bold_title_line_of_its_summary()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var session = store.Start(Started, null, SessionTrigger.Manual, null);
        store.Complete(session, Started.AddMinutes(5), "manual", 0, 0);
        File.WriteAllText(System.IO.Path.Combine(session.Directory, "summary.md"),
            "**2026.09.20-1234 | 20.09.2026**\r\n\r\n**Kernbotschaft:** Alles gut\r\n");
        var archived = System.IO.Path.Combine(session.Directory, "transcripts", "abc");
        Directory.CreateDirectory(archived);
        // A bold first line without the date is somebody's own and stays.
        File.WriteAllText(System.IO.Path.Combine(archived, "summary.md"), "**Wichtig**\nNotiz\n");

        var renamed = SessionStore.Rename(session.Directory, "Weekly: Website");

        Assert.Equal("**Weekly: Website | 20.09.2026**\r\n\r\n**Kernbotschaft:** Alles gut\r\n", File.ReadAllText(System.IO.Path.Combine(renamed, "summary.md")));
        Assert.Equal("**Wichtig**\nNotiz\n", File.ReadAllText(System.IO.Path.Combine(renamed, "transcripts", "abc", "summary.md")));
    }

    [Fact]
    public void Two_meetings_of_one_name_in_one_minute_keep_apart()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var first = store.Start(Started, null, SessionTrigger.Manual, null);
        store.Complete(first, Started.AddMinutes(1), "manual", 0, 0);
        var second = store.Start(Started, null, SessionTrigger.Manual, null);
        store.Complete(second, Started.AddMinutes(1), "manual", 0, 0);

        var one = SessionStore.Retitle(first.Directory, "Weekly");
        var two = SessionStore.Retitle(second.Directory, "Weekly");

        Assert.Equal("2026.09.20-1234 Weekly", System.IO.Path.GetFileName(one));
        Assert.Equal("2026.09.20-1234 Weekly-2", System.IO.Path.GetFileName(two));
    }

    [Fact]
    public void A_folder_that_cannot_be_renamed_still_gets_its_title()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var session = store.Start(Started, null, SessionTrigger.Manual, null);
        store.Complete(session, Started.AddMinutes(1), "manual", 0, 0);

        string kept;
        // A track some other program still has open, as a player or a sync client might.
        using (new FileStream(System.IO.Path.Combine(session.Directory, "mic.wav"), FileMode.Create, FileAccess.Write, FileShare.None))
            kept = SessionStore.Retitle(session.Directory, "Weekly");

        Assert.Equal(session.Directory, kept);
        using var meta = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(kept, "meta.json")));
        Assert.Equal("Weekly", meta.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public void An_orphaned_marker_is_adopted_as_an_interrupted_session()
    {
        using var root = new TemporaryDirectory();
        var store = new SessionStore(root.Path, processId: 42);
        var session = store.Start(Started, "Call", SessionTrigger.MicrophoneActivity, "Zoom.exe");
        File.WriteAllBytes(session.MicrophoneTrack, [1, 2, 3]);

        var recovered = store.RecoverInterrupted(
            now: Started.AddMinutes(2), processIsAlive: _ => false);

        Assert.Single(recovered);
        Assert.Equal(session.Directory, recovered[0]);
        Assert.True(File.Exists(System.IO.Path.Combine(session.Directory, "meta.json")));
        Assert.False(File.Exists(System.IO.Path.Combine(session.Directory, ".recording.json")));
        using var meta = JsonDocument.Parse(File.ReadAllText(
            System.IO.Path.Combine(session.Directory, "meta.json")));
        Assert.Equal("interrupted", meta.RootElement.GetProperty("stop_reason").GetString());
    }
}
