using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;

namespace Kritzel.Core.Tests;

public sealed class RecordingCoordinatorTests
{
    private static readonly DateTimeOffset Started =
        new(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Manual_start_and_stop_leave_a_complete_session()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);

        await coordinator.StartManualAsync(Started);

        Assert.True(coordinator.State.IsRecording);
        Assert.Equal(SessionTrigger.Manual, coordinator.State.Trigger);
        Assert.True(File.Exists(Path.Combine(coordinator.State.SessionDirectory!, ".recording.json")));
        Assert.Equal(coordinator.State.SessionDirectory, capture.StartedSession?.Directory);

        await coordinator.StopAsync(Started.AddMinutes(2), "manual");

        Assert.False(coordinator.State.IsRecording);
        Assert.True(capture.Stopped);
        Assert.True(File.Exists(Path.Combine(capture.StartedSession!.Directory, "meta.json")));
        Assert.False(File.Exists(Path.Combine(capture.StartedSession.Directory, ".recording.json")));
    }

    [Fact]
    public async Task Completed_session_is_published_only_after_meta_is_durable()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);
        SessionHandle? completed = null;
        coordinator.RecordingCompleted += (_, recording) =>
        {
            Assert.True(File.Exists(Path.Combine(recording.Session.Directory, "meta.json")));
            Assert.True(recording.Settled);
            completed = recording.Session;
        };

        await coordinator.StartManualAsync(Started);
        await coordinator.StopAsync(Started.AddMinutes(1), "manual");

        Assert.Equal(capture.StartedSession, completed);
    }

    [Fact]
    public async Task Pause_and_resume_keep_the_same_session_and_publish_state()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);
        await coordinator.StartManualAsync(Started);

        await coordinator.TogglePauseAsync();
        Assert.True(coordinator.State.IsPaused);
        Assert.True(capture.Paused);

        await coordinator.TogglePauseAsync();
        Assert.False(coordinator.State.IsPaused);
        Assert.False(capture.Paused);
    }

    [Fact]
    public async Task Automatic_observations_start_the_matching_process_family()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);

        await coordinator.ObserveAsync(Observation(Started, "Zoom.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "Zoom.exe"));

        Assert.True(coordinator.State.IsRecording);
        Assert.Equal(SessionTrigger.MicrophoneActivity, coordinator.State.Trigger);
        Assert.Equal("Zoom.exe", capture.ProcessFamily);
    }

    [Fact]
    public async Task Capture_start_failure_leaves_no_folder_behind()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture { StartException = new InvalidOperationException("no microphone") };
        var coordinator = Coordinator(root.Path, capture);

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartManualAsync(Started));

        Assert.False(coordinator.State.IsRecording);
        Assert.Empty(Directory.GetDirectories(root.Path));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(44, true)]
    [InlineData(45, false)]
    public async Task Default_three_second_start_still_discards_only_short_automatic_recordings(
        int recordedCallSeconds, bool discard)
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var defaults = new Kritzel.Core.Configuration.AutoRecordSettings();
        var options = new AutoRecordOptions(true,
            TimeSpan.FromSeconds(defaults.StartDelaySeconds), TimeSpan.FromSeconds(defaults.StopDelaySeconds),
            TimeSpan.FromSeconds(defaults.MinimumDurationSeconds), TimeSpan.FromMinutes(defaults.SilenceStopMinutes),
            TimeSpan.FromMinutes(defaults.MaximumDurationMinutes));
        await using var coordinator = new RecordingCoordinator(
            new SessionStore(root.Path, processId: 99), new AutoRecordPolicy(options), capture);
        bool? discarded = null;
        coordinator.RecordingCompleted += (_, recording) => discarded = recording.Discarded;

        await coordinator.ObserveAsync(Observation(Started, "Zoom.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(2), "Zoom.exe"));
        Assert.False(coordinator.State.IsRecording);
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(3), "Zoom.exe"));
        Assert.True(coordinator.State.IsRecording);

        var released = Started.AddSeconds(3 + recordedCallSeconds);
        await coordinator.ObserveAsync(Released(released));
        await coordinator.ObserveAsync(Released(released.AddSeconds(defaults.StopDelaySeconds)));

        Assert.False(coordinator.State.IsRecording);
        Assert.Equal(discard, discarded);
        Assert.Equal(!discard, Directory.Exists(capture.StartedSession!.Directory));
    }

    [Fact]
    public async Task A_failing_automatic_start_backs_off_instead_of_retrying_every_second()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture { StartException = new InvalidOperationException("device busy") };
        var coordinator = Coordinator(root.Path, capture);
        var failures = 0;
        coordinator.AutomaticStartFailed += (_, _) => failures++;

        for (var second = 0; second <= 40; second++)
            await coordinator.ObserveAsync(Observation(Started.AddSeconds(second), "Zoom.exe"));

        Assert.Equal(1, failures);
        Assert.Equal(AutoRecordPhase.BackingOff, coordinator.Policy.Phase);
        Assert.Empty(Directory.GetDirectories(root.Path));
    }

    [Fact]
    public async Task A_short_automatic_recording_is_discarded()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        CompletedRecording? completed = null;
        coordinator.RecordingCompleted += (_, recording) => completed = recording;

        await coordinator.ObserveAsync(Observation(Started, "Zoom.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "Zoom.exe"));
        await coordinator.ObserveAsync(Released(Started.AddSeconds(20)));
        await coordinator.ObserveAsync(Released(Started.AddSeconds(35)));

        Assert.True(completed!.Discarded);
        Assert.Empty(Directory.GetDirectories(root.Path));
    }

    [Fact]
    public async Task The_ceiling_stops_a_manual_recording_without_the_call_monitor()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.StartManualAsync(Started);

        await coordinator.EnforceCeilingAsync(Started.AddHours(5));

        Assert.False(coordinator.State.IsRecording);
        Assert.Contains("max-duration", File.ReadAllText(Path.Combine(Directory.GetDirectories(root.Path)[0], "meta.json")));
    }

    [Fact]
    public async Task A_recording_slept_through_ends_as_sleep_where_the_ticks_stopped()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.StartManualAsync(Started);
        for (var second = 1; second <= 59; second++) await coordinator.EnforceCeilingAsync(Started.AddSeconds(second));

        // Modern Standby: no tick for eleven minutes, then one after waking.
        await coordinator.EnforceCeilingAsync(Started.AddSeconds(736));

        Assert.False(coordinator.State.IsRecording);
        var meta = File.ReadAllText(Path.Combine(Directory.GetDirectories(root.Path)[0], "meta.json"));
        Assert.Contains("\"sleep\"", meta);
        Assert.Contains("\"duration_seconds\": 59", meta);
    }

    [Fact]
    public async Task A_busy_second_or_a_start_after_waking_is_not_sleep()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.EnforceCeilingAsync(Started.AddMinutes(-30)); // the last tick before the lid closed
        await coordinator.StartManualAsync(Started);

        await coordinator.EnforceCeilingAsync(Started.AddSeconds(1));
        await coordinator.EnforceCeilingAsync(Started.AddSeconds(20));

        Assert.True(coordinator.State.IsRecording);
    }

    [Fact]
    public async Task Asked_first_nothing_records_until_the_answer_is_yes()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture, askFirst: true);
        RecordingAsk? asked = null;
        coordinator.StartAsked += (_, ask) => asked = ask;

        await coordinator.ObserveAsync(Observation(Started, "ms-teams.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "ms-teams.exe"));

        Assert.Equal("ms-teams.exe", asked?.ProcessFamily);
        Assert.False(coordinator.State.IsRecording);
        Assert.Empty(Directory.GetDirectories(root.Path));

        await coordinator.AnswerAskAsync(record: true, Started.AddSeconds(15));

        // Begun as the automatic recording it would have been, so that it also
        // ends with the call rather than running on like one begun by hand.
        Assert.True(coordinator.State.IsRecording);
        Assert.Equal(SessionTrigger.MicrophoneActivity, coordinator.State.Trigger);
        Assert.Equal("ms-teams.exe", capture.ProcessFamily);
    }

    [Fact]
    public async Task A_no_records_nothing_for_the_rest_of_the_call()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture(), askFirst: true);
        var asks = 0;
        coordinator.StartAsked += (_, _) => asks++;
        await coordinator.ObserveAsync(Observation(Started, "ms-teams.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "ms-teams.exe"));

        await coordinator.AnswerAskAsync(record: false, Started.AddSeconds(15));
        for (var minute = 1; minute <= 30; minute++)
            await coordinator.ObserveAsync(Observation(Started.AddMinutes(minute), "ms-teams.exe"));

        Assert.False(coordinator.State.IsRecording);
        Assert.Equal(1, asks);
        Assert.Empty(Directory.GetDirectories(root.Path));
    }

    [Fact]
    public async Task A_question_is_withdrawn_when_the_call_ends_or_a_recording_starts_by_hand()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture(), askFirst: true);
        var withdrawn = 0;
        coordinator.AskWithdrawn += (_, _) => withdrawn++;

        await coordinator.ObserveAsync(Observation(Started, "ms-teams.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "ms-teams.exe"));
        await coordinator.ObserveAsync(Released(Started.AddSeconds(20)));
        await coordinator.ObserveAsync(Released(Started.AddSeconds(35)));
        Assert.Equal(1, withdrawn);

        // An answer that arrives after the question went is no answer.
        await coordinator.AnswerAskAsync(record: true, Started.AddSeconds(40));
        Assert.False(coordinator.State.IsRecording);

        await coordinator.ObserveAsync(Observation(Started.AddMinutes(5), "ms-teams.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddMinutes(5).AddSeconds(12), "ms-teams.exe"));
        await coordinator.StartManualAsync(Started.AddMinutes(6));
        Assert.Equal(2, withdrawn);
        Assert.Equal(SessionTrigger.Manual, coordinator.State.Trigger);
    }

    [Fact]
    public async Task An_automatic_recording_follows_the_app_that_started_it_and_traces_why_it_stopped()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        await using var coordinator = new RecordingCoordinator(
            new SessionStore(root.Path, processId: 99),
            new AutoRecordPolicy(new AutoRecordOptions(true, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(15),
                TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(10), TimeSpan.FromHours(5))),
            capture,
            describeMicrophoneUse: () => "capturing at the last look: test");

        await coordinator.ObserveAsync(Holding(Started, "ms-teams.exe"));
        await coordinator.ObserveAsync(Holding(Started.AddSeconds(12), "ms-teams.exe"));
        Assert.True(coordinator.State.IsRecording);
        Assert.Equal("ms-teams.exe", coordinator.Policy.RecordingCallApp);
        var directory = coordinator.State.SessionDirectory!;

        for (var minute = 1; minute <= 5; minute++)
            await coordinator.ObserveAsync(Holding(Started.AddMinutes(minute), "ms-teams.exe", "chrome.exe"));
        await coordinator.ObserveAsync(Holding(Started.AddMinutes(6), "chrome.exe"));
        await coordinator.ObserveAsync(Holding(Started.AddMinutes(6).AddSeconds(15), "chrome.exe"));

        Assert.False(coordinator.State.IsRecording);
        var trace = File.ReadAllLines(Path.Combine(directory, RecordingCoordinator.TraceFileName));
        Assert.Contains("started for ms-teams.exe", trace[0]);
        Assert.Contains("capturing at the last look: test", trace[0]);
        // One line while the call holds on, however long, not one a second.
        Assert.Single(trace, line => line.Contains("ms-teams.exe, chrome.exe"));
        Assert.Contains("stopped: call-ended", trace[^1]);
        Assert.Contains("call apps on the microphone: chrome.exe", trace[^1]);
    }

    [Fact]
    public async Task A_manual_stop_is_traced_with_what_held_the_microphone_then()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.ObserveAsync(Holding(Started, "ms-teams.exe"));
        await coordinator.ObserveAsync(Holding(Started.AddSeconds(12), "ms-teams.exe"));
        var directory = coordinator.State.SessionDirectory!;

        await coordinator.ObserveAsync(Holding(Started.AddMinutes(2), "ms-teams.exe"));
        await coordinator.StopAsync(Started.AddMinutes(2).AddSeconds(1), "manual");

        var trace = File.ReadAllLines(Path.Combine(directory, RecordingCoordinator.TraceFileName));
        Assert.Contains("stopped: manual", trace[^1]);
        Assert.Contains("call apps on the microphone: ms-teams.exe", trace[^1]);
    }

    [Fact]
    public async Task The_guests_return_ends_the_guests_pause()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);
        await coordinator.PauseForGuestAsync();
        Assert.False(capture.Paused);
        await coordinator.StartManualAsync(Started);
        Assert.Null(coordinator.State.Pause);

        await coordinator.PauseForGuestAsync();
        Assert.True(capture.Paused);
        Assert.True(coordinator.State.IsPaused);
        Assert.Equal(PauseReason.Guest, coordinator.State.Pause);

        await coordinator.ResumeForGuestAsync();
        Assert.False(capture.Paused);
        Assert.False(coordinator.State.IsPaused);
        Assert.Null(coordinator.State.Pause);

        // It may be lost again, and the recording waits again.
        await coordinator.PauseForGuestAsync();
        Assert.Equal(PauseReason.Guest, coordinator.State.Pause);
    }

    [Fact]
    public async Task The_guests_return_leaves_the_persons_pause_alone()
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);
        var overruled = 0;
        coordinator.GuestOverruled += (_, _) => overruled++;
        await coordinator.StartManualAsync(Started);

        await coordinator.TogglePauseAsync();
        await coordinator.PauseForGuestAsync();
        Assert.Equal(PauseReason.Manual, coordinator.State.Pause);
        await coordinator.ResumeForGuestAsync();
        Assert.True(capture.Paused);
        Assert.Equal(PauseReason.Manual, coordinator.State.Pause);

        // The guest is in the call, so this resume is no word against it.
        await coordinator.TogglePauseAsync();
        Assert.False(capture.Paused);
        Assert.Equal(0, overruled);
        await coordinator.PauseForGuestAsync();
        Assert.True(capture.Paused);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task The_person_who_records_without_the_guest_is_not_overruled(bool pausedByHandFirst, bool byResuming)
    {
        using var root = new TemporaryDirectory();
        var capture = new InspectableCapture();
        var coordinator = Coordinator(root.Path, capture);
        var overruled = 0;
        coordinator.GuestOverruled += (_, _) => overruled++;
        await coordinator.StartManualAsync(Started);
        if (pausedByHandFirst) await coordinator.TogglePauseAsync();
        await coordinator.PauseForGuestAsync();

        if (byResuming) await coordinator.TogglePauseAsync();
        else await coordinator.RecordWithoutGuestAsync();
        Assert.False(capture.Paused);
        Assert.Equal(byResuming ? 1 : 0, overruled);

        await coordinator.PauseForGuestAsync();
        Assert.False(coordinator.State.IsPaused);
        // A pause of their own still works, and the guest does not end it.
        await coordinator.TogglePauseAsync();
        await coordinator.ResumeForGuestAsync();
        Assert.Equal(PauseReason.Manual, coordinator.State.Pause);

        // The next recording asks for the guest anew.
        await coordinator.StopAsync(Started.AddMinutes(2), "manual");
        await coordinator.StartManualAsync(Started.AddMinutes(3));
        await coordinator.PauseForGuestAsync();
        Assert.Equal(PauseReason.Guest, coordinator.State.Pause);
    }

    [Fact]
    public async Task Waiting_for_the_guest_is_no_silence_that_ends_a_recording()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.ObserveAsync(Observation(Started, "Zoom.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "Zoom.exe"));
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(1)));
        await coordinator.PauseForGuestAsync();
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(12)));
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(30)));
        Assert.True(coordinator.State.IsRecording);

        // From here on silence counts again, from its beginning.
        await coordinator.ResumeForGuestAsync();
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(31)));
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(40)));
        Assert.True(coordinator.State.IsRecording);
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(41)));
        Assert.False(coordinator.State.IsRecording);
    }

    [Fact]
    public async Task A_call_that_ends_while_waiting_for_the_guest_ends_the_recording()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.ObserveAsync(Observation(Started, "Zoom.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "Zoom.exe"));
        await coordinator.PauseForGuestAsync();
        await coordinator.ObserveAsync(Released(Started.AddMinutes(5)));
        await coordinator.ObserveAsync(Released(Started.AddMinutes(5).AddSeconds(15)));
        Assert.False(coordinator.State.IsRecording);
    }

    [Fact]
    public async Task A_pause_by_hand_still_lets_silence_end_an_automatic_recording()
    {
        using var root = new TemporaryDirectory();
        var coordinator = Coordinator(root.Path, new InspectableCapture());
        await coordinator.ObserveAsync(Observation(Started, "Zoom.exe"));
        await coordinator.ObserveAsync(Observation(Started.AddSeconds(12), "Zoom.exe"));
        await coordinator.TogglePauseAsync();
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(1)));
        await coordinator.ObserveAsync(Silent(Started.AddMinutes(11)));
        Assert.False(coordinator.State.IsRecording);
    }

    private static AudioObservation Silent(DateTimeOffset at) => new(at, true, "Zoom.exe", false, false);

    private static AudioObservation Holding(DateTimeOffset at, params string[] apps) =>
        new(at, true, apps[0], true, true, apps);

    private static AudioObservation Released(DateTimeOffset at) => new(at, false, null, false, false);

    private static RecordingCoordinator Coordinator(string root, InspectableCapture capture, bool askFirst = false)
    {
        var options = new AutoRecordOptions(
            Enabled: true,
            StartDelay: TimeSpan.FromSeconds(12),
            StopDelay: TimeSpan.FromSeconds(15),
            MinimumDuration: TimeSpan.FromSeconds(45),
            SilenceStop: TimeSpan.FromMinutes(10),
            MaximumDuration: TimeSpan.FromHours(5),
            AskFirst: askFirst);
        return new RecordingCoordinator(
            new SessionStore(root, processId: 99), new AutoRecordPolicy(options), capture);
    }

    private static AudioObservation Observation(DateTimeOffset at, string process) => new(
        At: at,
        ConfiguredCallProcessOwnsMicrophone: true,
        MicrophoneOwner: process,
        MicrophoneHasSound: true,
        CallAudioHasSound: true);

    private sealed class InspectableCapture : IAudioCapture
    {
        public SessionHandle? StartedSession { get; private set; }
        public string? ProcessFamily { get; private set; }
        public bool Stopped { get; private set; }
        public Exception? StartException { get; init; }
        public bool Paused { get; private set; }

        public Task StartAsync(
            SessionHandle session,
            string? processFamily,
            CancellationToken cancellationToken)
        {
            StartedSession = session;
            ProcessFamily = processFamily;
            if (StartException is not null)
            {
                return Task.FromException(StartException);
            }
            return Task.CompletedTask;
        }

        public Task<CaptureStopResult> StopAsync(CancellationToken cancellationToken)
        {
            Stopped = true;
            return Task.FromResult(new CaptureStopResult(0, 0));
        }

        public Task SetPausedAsync(bool paused, CancellationToken cancellationToken)
        {
            Paused = paused;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
