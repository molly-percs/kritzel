using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

public sealed class AutoRecordPolicyTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Configured_call_must_hold_the_microphone_for_the_start_delay()
    {
        var policy = new AutoRecordPolicy(new AutoRecordOptions(
            Enabled: true,
            StartDelay: TimeSpan.FromSeconds(12),
            StopDelay: TimeSpan.FromSeconds(15),
            MinimumDuration: TimeSpan.FromSeconds(45),
            SilenceStop: TimeSpan.FromMinutes(10),
            MaximumDuration: TimeSpan.FromHours(5)));

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon, micOwner: "Zoom.exe")));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddSeconds(11), micOwner: "Zoom.exe")));
        Assert.Equal(AutoRecordDecision.Start,
            policy.Observe(Observation(Noon.AddSeconds(12), micOwner: "Zoom.exe")));
    }

    [Fact]
    public void An_unconfigured_process_never_starts_a_recording()
    {
        var policy = Policy();

        policy.Observe(Observation(Noon, micOwner: "audacity.exe", configured: false));

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddMinutes(1), micOwner: "audacity.exe", configured: false)));
    }

    [Fact]
    public void An_automatic_recording_stops_after_the_call_releases_the_microphone()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false);

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddSeconds(60), micOwner: null)));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddSeconds(74), micOwner: null)));
        Assert.Equal(AutoRecordDecision.Stop("call-ended"),
            policy.Observe(Observation(Noon.AddSeconds(75), micOwner: null)));
    }

    [Fact]
    public void Manual_stop_suppresses_restart_until_the_call_has_ended()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false);
        policy.RecordingStopped("manual");

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddMinutes(2), micOwner: "Zoom.exe")));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddMinutes(3), micOwner: null)));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddMinutes(3).AddSeconds(14), micOwner: null)));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddMinutes(3).AddSeconds(15), micOwner: null)));

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Observation(Noon.AddMinutes(4), micOwner: "Zoom.exe")));
        Assert.Equal(AutoRecordDecision.Start,
            policy.Observe(Observation(Noon.AddMinutes(4).AddSeconds(12), micOwner: "Zoom.exe")));
    }

    [Fact]
    public void Two_silent_tracks_stop_a_stuck_call_after_the_silence_limit()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false);

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(SilentObservation(Noon.AddMinutes(1), "Zoom.exe")));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(SilentObservation(Noon.AddMinutes(10).AddSeconds(59), "Zoom.exe")));
        Assert.Equal(AutoRecordDecision.Stop("silence"),
            policy.Observe(SilentObservation(Noon.AddMinutes(11), "Zoom.exe")));
    }

    [Fact]
    public void Automatic_stop_rearms_policy_for_the_next_call()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false);

        policy.RecordingStopped("call-ended");
        policy.Observe(Observation(Noon.AddMinutes(2), micOwner: "Teams.exe"));

        Assert.Equal(AutoRecordDecision.Start,
            policy.Observe(Observation(Noon.AddMinutes(2).AddSeconds(12), micOwner: "Teams.exe")));
    }

    [Fact]
    public void Automatic_recording_can_be_enabled_without_restarting_the_app()
    {
        var policy = new AutoRecordPolicy(new AutoRecordOptions(
            Enabled: false,
            StartDelay: TimeSpan.FromSeconds(12),
            StopDelay: TimeSpan.FromSeconds(15),
            MinimumDuration: TimeSpan.FromSeconds(45),
            SilenceStop: TimeSpan.FromMinutes(10),
            MaximumDuration: TimeSpan.FromHours(5)));

        policy.Observe(Observation(Noon, micOwner: "Zoom.exe"));
        policy.SetEnabled(true);
        policy.Observe(Observation(Noon.AddMinutes(1), micOwner: "Zoom.exe"));

        Assert.Equal(AutoRecordDecision.Start,
            policy.Observe(Observation(Noon.AddMinutes(1).AddSeconds(12), micOwner: "Zoom.exe")));
    }

    [Fact]
    public void A_backstop_stop_does_not_rearm_while_the_app_still_holds_the_mic()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false);
        policy.Observe(SilentObservation(Noon.AddMinutes(1), "Zoom.exe"));
        Assert.Equal(AutoRecordDecision.Stop("silence"),
            policy.Observe(SilentObservation(Noon.AddMinutes(11), "Zoom.exe")));
        policy.RecordingStopped("silence");

        for (var second = 5; second <= 120; second += 5)
            Assert.Equal(AutoRecordDecision.None,
                policy.Observe(SilentObservation(Noon.AddMinutes(11).AddSeconds(second), "Zoom.exe")));
        Assert.Equal(AutoRecordPhase.StandingDown, policy.Phase);

        policy.Observe(Observation(Noon.AddMinutes(20), micOwner: null));
        policy.Observe(Observation(Noon.AddMinutes(20).AddSeconds(15), micOwner: null));
        policy.Observe(Observation(Noon.AddMinutes(21), micOwner: "Zoom.exe"));
        Assert.Equal(AutoRecordDecision.Start,
            policy.Observe(Observation(Noon.AddMinutes(21).AddSeconds(12), micOwner: "Zoom.exe")));
    }

    [Fact]
    public void The_duration_ceiling_stops_a_manual_recording_too()
    {
        var policy = Policy();
        policy.SetEnabled(false);
        policy.RecordingStarted(Noon, manual: true);

        Assert.False(policy.CeilingReached(Noon.AddHours(4)));
        Assert.True(policy.CeilingReached(Noon.AddHours(5)));
        Assert.Equal(AutoRecordDecision.Stop("max-duration"),
            policy.Observe(Observation(Noon.AddHours(5), micOwner: null)));
    }

    [Fact]
    public void A_failing_start_backs_off_doubling_up_to_ten_minutes()
    {
        var policy = Policy();
        Assert.Equal(TimeSpan.FromSeconds(30), policy.StartFailed(Noon));
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddSeconds(29), micOwner: "Zoom.exe")));
        Assert.Equal(TimeSpan.FromSeconds(60), policy.StartFailed(Noon.AddSeconds(45)));
        Assert.Equal(TimeSpan.FromSeconds(120), policy.StartFailed(Noon.AddMinutes(2)));
        for (var attempt = 0; attempt < 10; attempt++) policy.StartFailed(Noon.AddMinutes(3));
        Assert.Equal(TimeSpan.FromMinutes(10), policy.StartFailed(Noon.AddMinutes(4)));
    }

    [Theory]
    [InlineData(false, "call-ended", 59, true)]
    [InlineData(false, "call-ended", 61, false)]
    [InlineData(false, "max-duration", 20, false)]
    [InlineData(true, "call-ended", 5, false)]
    public void Only_short_automatic_meetings_are_discarded_measured_without_the_stop_wait(
        bool manual, string reason, int seconds, bool discard)
    {
        var options = new AutoRecordOptions(true, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(10), TimeSpan.FromHours(5));
        Assert.Equal(discard, AutoRecordPolicy.ShouldDiscard(manual, reason, TimeSpan.FromSeconds(seconds), options));
    }

    [Fact]
    public void Asking_first_asks_once_a_call_instead_of_starting()
    {
        var policy = Policy(askFirst: true);

        policy.Observe(Observation(Noon, micOwner: "ms-teams.exe"));
        Assert.Equal(AutoRecordDecision.Ask, policy.Observe(Observation(Noon.AddSeconds(12), micOwner: "ms-teams.exe")));
        Assert.Equal(AutoRecordPhase.AwaitingAnswer, policy.Phase);

        // The question stands; it is not put again every second of the call.
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddSeconds(13), micOwner: "ms-teams.exe")));
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddMinutes(20), micOwner: "ms-teams.exe")));
    }

    [Fact]
    public void A_no_holds_for_the_call_and_the_next_call_is_asked_about_again()
    {
        var policy = Policy(askFirst: true);
        policy.Observe(Observation(Noon, micOwner: "ms-teams.exe"));
        policy.Observe(Observation(Noon.AddSeconds(12), micOwner: "ms-teams.exe"));

        policy.Declined();

        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddMinutes(30), micOwner: "ms-teams.exe")));
        Assert.Equal(AutoRecordPhase.StandingDown, policy.Phase);

        // The call ends, and another begins.
        policy.Observe(Observation(Noon.AddMinutes(31), micOwner: null));
        policy.Observe(Observation(Noon.AddMinutes(31).AddSeconds(15), micOwner: null));
        policy.Observe(Observation(Noon.AddMinutes(40), micOwner: "ms-teams.exe"));
        Assert.Equal(AutoRecordDecision.Ask,
            policy.Observe(Observation(Noon.AddMinutes(40).AddSeconds(12), micOwner: "ms-teams.exe")));
    }

    [Fact]
    public void A_call_that_ends_unanswered_takes_its_question_with_it()
    {
        var policy = Policy(askFirst: true);
        policy.Observe(Observation(Noon, micOwner: "ms-teams.exe"));
        policy.Observe(Observation(Noon.AddSeconds(12), micOwner: "ms-teams.exe"));

        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddSeconds(20), micOwner: null)));
        Assert.Equal(AutoRecordDecision.Withdraw, policy.Observe(Observation(Noon.AddSeconds(35), micOwner: null)));
        Assert.Equal(AutoRecordPhase.Watching, policy.Phase);
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddSeconds(36), micOwner: null)));
    }

    [Fact]
    public void A_yes_records_until_the_call_releases_the_microphone()
    {
        var policy = Policy(askFirst: true);
        policy.Observe(Observation(Noon, micOwner: "ms-teams.exe"));
        policy.Observe(Observation(Noon.AddSeconds(12), micOwner: "ms-teams.exe"));

        policy.RecordingStarted(Noon.AddSeconds(15), manual: false);

        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddMinutes(10), micOwner: "ms-teams.exe")));
        policy.Observe(Observation(Noon.AddMinutes(20), micOwner: null));
        Assert.Equal(AutoRecordDecision.Stop("call-ended"),
            policy.Observe(Observation(Noon.AddMinutes(20).AddSeconds(15), micOwner: null)));
    }

    [Fact]
    public void A_teams_recording_ends_with_teams_although_a_browser_still_holds_the_microphone()
    {
        // Chrome and Edge are call apps by default, so a tab with the microphone
        // open counted as the call going on: the Teams recording never ended.
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false, callApp: "ms-teams.exe");

        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Holders(Noon.AddMinutes(10), "chrome.exe", "ms-teams.exe")));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Holders(Noon.AddMinutes(20), "chrome.exe")));
        Assert.Equal(AutoRecordDecision.None,
            policy.Observe(Holders(Noon.AddMinutes(20).AddSeconds(14), "chrome.exe")));
        Assert.Equal(AutoRecordDecision.Stop("call-ended"),
            policy.Observe(Holders(Noon.AddMinutes(20).AddSeconds(15), "chrome.exe")));
    }

    [Fact]
    public void A_recording_follows_its_call_app_by_name_whatever_the_case()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false, callApp: "Zoom.exe");

        Assert.Equal(AutoRecordDecision.None, policy.Observe(Holders(Noon.AddMinutes(1), "zoom.exe")));
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Holders(Noon.AddMinutes(2), "ZOOM.EXE", "msedge.exe")));
        Assert.Contains("Zoom.exe", policy.LastDecision);
    }

    [Fact]
    public void A_teams_meeting_still_connected_but_muted_keeps_its_recording()
    {
        // Teams holds the microphone for as long as it is in a meeting, muted or
        // not, so a call somebody only listens to has not ended and its
        // recording runs on.
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false, callApp: "ms-teams.exe");

        for (var second = 1; second <= 44; second++)
            Assert.Equal(AutoRecordDecision.None, policy.Observe(new AudioObservation(
                Noon.AddSeconds(second), true, "ms-teams.exe",
                MicrophoneHasSound: second < 37, CallAudioHasSound: false, ["ms-teams.exe"])));
        Assert.Contains("ms-teams.exe", policy.LastDecision);

        // Had it not been stopped, it would have ended with the meeting.
        var left = Noon.AddMinutes(24).AddSeconds(11);
        policy.Observe(Holders(left.AddSeconds(-1), "ms-teams.exe"));
        policy.Observe(Holders(left));
        Assert.Equal(AutoRecordDecision.Stop("call-ended"), policy.Observe(Holders(left.AddSeconds(15))));
    }

    [Fact]
    public void A_manual_recording_runs_on_when_the_call_app_lets_go()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: true, callApp: "ms-teams.exe");

        Assert.Null(policy.RecordingCallApp);
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Holders(Noon.AddMinutes(1), "ms-teams.exe")));
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Holders(Noon.AddMinutes(2))));
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Holders(Noon.AddMinutes(30))));
    }

    [Fact]
    public void Without_a_list_of_holders_any_call_app_still_keeps_a_recording_going()
    {
        var policy = Policy();
        policy.RecordingStarted(Noon, manual: false, callApp: "ms-teams.exe");

        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddMinutes(1), micOwner: "chrome.exe")));
        Assert.Equal(AutoRecordDecision.None, policy.Observe(Observation(Noon.AddMinutes(2), micOwner: "chrome.exe")));
    }

    private static AudioObservation Holders(DateTimeOffset at, params string[] apps) => new(
        At: at,
        ConfiguredCallProcessOwnsMicrophone: apps.Length > 0,
        MicrophoneOwner: apps.FirstOrDefault(),
        MicrophoneHasSound: apps.Length > 0,
        CallAudioHasSound: apps.Length > 0,
        CallAppsOnMicrophone: apps);

    private static AutoRecordPolicy Policy(bool askFirst = false) => new(new AutoRecordOptions(
        Enabled: true,
        StartDelay: TimeSpan.FromSeconds(12),
        StopDelay: TimeSpan.FromSeconds(15),
        MinimumDuration: TimeSpan.FromSeconds(45),
        SilenceStop: TimeSpan.FromMinutes(10),
        MaximumDuration: TimeSpan.FromHours(5),
        AskFirst: askFirst));

    private static AudioObservation Observation(
        DateTimeOffset at,
        string? micOwner,
        bool configured = true) => new(
            At: at,
            ConfiguredCallProcessOwnsMicrophone: configured && micOwner is not null,
            MicrophoneOwner: micOwner,
            MicrophoneHasSound: micOwner is not null,
            CallAudioHasSound: micOwner is not null);

    private static AudioObservation SilentObservation(DateTimeOffset at, string micOwner) => new(
        At: at,
        ConfiguredCallProcessOwnsMicrophone: true,
        MicrophoneOwner: micOwner,
        MicrophoneHasSound: false,
        CallAudioHasSound: false);
}
