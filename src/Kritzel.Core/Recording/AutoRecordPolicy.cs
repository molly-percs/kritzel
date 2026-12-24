using static Kritzel.Core.Localization.Localized;

namespace Kritzel.Core.Recording;

public enum AutoRecordAction
{
    None,
    Start,
    Stop,
    /// <summary>A call has begun; ask the person whether to record it.</summary>
    Ask,
    /// <summary>The call ended before the question was answered; take it back.</summary>
    Withdraw,
}

/// <summary>What the policy wants done, and for a stop, why.</summary>
public readonly record struct AutoRecordDecision(AutoRecordAction Action, string? StopReason = null)
{
    public static AutoRecordDecision None => new(AutoRecordAction.None);
    public static AutoRecordDecision Start => new(AutoRecordAction.Start);
    public static AutoRecordDecision Stop(string reason) => new(AutoRecordAction.Stop, reason);
    public static AutoRecordDecision Ask => new(AutoRecordAction.Ask);
    public static AutoRecordDecision Withdraw => new(AutoRecordAction.Withdraw);
}

/// <param name="AskFirst">
/// A call that would have started a recording asks the person instead, once.
/// Recording by itself is then still what notices the call; it only no longer
/// decides alone.
/// </param>
public sealed record AutoRecordOptions(
    bool Enabled,
    TimeSpan StartDelay,
    TimeSpan StopDelay,
    TimeSpan MinimumDuration,
    TimeSpan SilenceStop,
    TimeSpan MaximumDuration,
    bool AskFirst = false);

/// <param name="MicrophoneOwner">The first configured call app found holding the microphone.</param>
/// <param name="CallAppsOnMicrophone">
/// Every configured call app holding the microphone, so that a recording can
/// follow its own call rather than whichever app happens to be found first.
/// Null when the observer cannot say, and the owner then stands for all of them.
/// </param>
public sealed record AudioObservation(
    DateTimeOffset At,
    bool ConfiguredCallProcessOwnsMicrophone,
    string? MicrophoneOwner,
    bool MicrophoneHasSound,
    bool CallAudioHasSound,
    IReadOnlyList<string>? CallAppsOnMicrophone = null);

public enum AutoRecordPhase
{
    /// <summary>Nothing of ours is recording and nothing holds the loop back.</summary>
    Watching,
    /// <summary>A recording is running, ours or the person's; the stop rules own it.</summary>
    Recording,
    /// <summary>
    /// A recording ended while its call may well still be going — the person
    /// stopped it, or a backstop did. Nothing starts again until the mic has been
    /// let go for the stop delay: the call is over, and the next one is a new call.
    /// </summary>
    StandingDown,
    /// <summary>A start failed. Nothing is tried again before the wait is over.</summary>
    BackingOff,
    /// <summary>
    /// The person has been asked whether to record this call and has not said.
    /// The question is asked once a call: it stands until it is answered or the
    /// call is over, whichever comes first.
    /// </summary>
    AwaitingAnswer,
}

/// <summary>
/// Decides on its own when a meeting starts and ends, as an explicit state
/// machine. Timestamps alone would re-arm by themselves: after a backstop stop an
/// app that never lets go of the microphone, exactly what the backstops exist
/// for, would be recorded again seconds later.
/// </summary>
/// <remarks>
/// The duration ceiling applies to every recording, manual ones included and
/// with auto-record off; the other stop rules only to automatic recordings. If
/// you pressed the button, only you decide when it stops.
/// </remarks>
public sealed class AutoRecordPolicy(AutoRecordOptions initial)
{
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(10);
    private static readonly HashSet<string> BackstopReasons = ["max-duration", "silence"];

    private AutoRecordOptions options = initial;
    private DateTimeOffset? microphoneHeldSince;
    private DateTimeOffset? microphoneReleasedSince;
    private DateTimeOffset? bothTracksSilentSince;
    private DateTimeOffset? recordingStartedAt;
    private DateTimeOffset? backingOffUntil;
    private bool manualRecording;
    private string? recordingCallApp;
    private bool standingDownAfterManualStop;
    private bool standingDownAfterDecline;
    private int startFailures;
    private bool silenceHeld;

    public AutoRecordPhase Phase { get; private set; } = AutoRecordPhase.Watching;

    /// <summary>What the policy is thinking, for the window: "why didn't it record?"</summary>
    public string LastDecision { get; private set; } = T("Waiting for a call", "Warten auf einen Call");

    public bool Enabled => options.Enabled;

    public AutoRecordOptions Options => options;

    public void Update(AutoRecordOptions value)
    {
        options = value;
        if (!value.Enabled) microphoneHeldSince = null;
    }

    public void SetEnabled(bool value) => Update(options with { Enabled = value });

    /// <summary>
    /// While the recording waits for the guest, silence says nothing about the
    /// call: people sit in the lobby and wait too. The silence limit begins
    /// anew once the wait is over.
    /// </summary>
    public void HoldSilence(bool value)
    {
        silenceHeld = value;
        if (value) bothTracksSilentSince = null;
    }

    /// <summary>The call app an automatic recording follows, or null for a manual one.</summary>
    public string? RecordingCallApp => recordingCallApp;

    /// <param name="callApp">
    /// The call app whose microphone use started an automatic recording. The
    /// recording then ends when that app lets go, whatever other call app holds
    /// the microphone at the time: a browser tab or a second messenger with the
    /// microphone open would otherwise keep a finished Teams call recording on.
    /// </param>
    public void RecordingStarted(DateTimeOffset at, bool manual, string? callApp = null)
    {
        Phase = AutoRecordPhase.Recording;
        recordingStartedAt = at;
        manualRecording = manual;
        recordingCallApp = manual ? null : callApp;
        microphoneReleasedSince = null;
        bothTracksSilentSince = null;
        backingOffUntil = null;
        silenceHeld = false;
        if (!manual) startFailures = 0;
    }

    /// <summary>A recording ended; <paramref name="reason"/> is its stop reason.</summary>
    public void RecordingStopped(string reason)
    {
        var manual = reason is "manual";
        recordingStartedAt = null;
        manualRecording = false;
        recordingCallApp = null;
        microphoneHeldSince = null;
        microphoneReleasedSince = null;
        bothTracksSilentSince = null;
        standingDownAfterDecline = false;
        if (manual || BackstopReasons.Contains(reason))
        {
            Phase = AutoRecordPhase.StandingDown;
            standingDownAfterManualStop = manual;
        }
        else Phase = AutoRecordPhase.Watching;
    }

    /// <summary>
    /// The person said no to recording this call. That holds for the call: it is
    /// not asked again until the microphone has been let go and taken up anew.
    /// </summary>
    public void Declined()
    {
        if (Phase != AutoRecordPhase.AwaitingAnswer) return;
        Phase = AutoRecordPhase.StandingDown;
        standingDownAfterDecline = true;
        standingDownAfterManualStop = false;
        microphoneHeldSince = null;
    }

    /// <summary>
    /// An automatic start failed. The first retry is soon, in case the refusal was a
    /// device changing hands; after that each wait doubles, up to ten minutes.
    /// </summary>
    public TimeSpan StartFailed(DateTimeOffset at)
    {
        startFailures++;
        var wait = TimeSpan.FromTicks(Math.Min(
            LongestRetry.Ticks,
            FirstRetry.Ticks * (long)Math.Pow(2, Math.Min(startFailures - 1, 10))));
        backingOffUntil = at + wait;
        microphoneHeldSince = null;
        Phase = AutoRecordPhase.BackingOff;
        return wait;
    }

    /// <summary>The duration ceiling, which holds for every recording whatever else is on.</summary>
    public bool CeilingReached(DateTimeOffset now) =>
        recordingStartedAt is { } started && now - started >= options.MaximumDuration;

    public AutoRecordDecision Observe(AudioObservation observation)
    {
        if (recordingStartedAt is { } started) return ObserveRecording(observation, started);

        var owned = observation.ConfiguredCallProcessOwnsMicrophone;
        if (owned) microphoneReleasedSince = null;
        else microphoneReleasedSince ??= observation.At;
        var callOver = !owned && observation.At - microphoneReleasedSince >= options.StopDelay;
        // A new call is a new episode: whatever failed during the last one says
        // nothing about this one.
        if (callOver) startFailures = 0;

        switch (Phase)
        {
            case AutoRecordPhase.AwaitingAnswer when !callOver:
                LastDecision = T("Prompt open, waiting for your answer",
                    "Rückfrage offen, Antwort ausstehend");
                return AutoRecordDecision.None;
            case AutoRecordPhase.AwaitingAnswer:
                // The call ended with the question still open, and takes it along.
                Phase = AutoRecordPhase.Watching;
                microphoneHeldSince = null;
                LastDecision = T("Waiting for a call", "Warten auf einen Call");
                return AutoRecordDecision.Withdraw;
            case AutoRecordPhase.StandingDown when !callOver:
                LastDecision = standingDownAfterDecline
                    ? T("Call declined without recording", "Call ohne Aufnahme abgelehnt")
                    : standingDownAfterManualStop
                    ? T("Paused after a manual stop until the call ends", "Pause nach manuellem Stopp bis zum Call-Ende")
                    : T("Safety limit reached, waiting for the microphone to be released",
                        "Sicherheitsgrenze erreicht, Warten auf Freigabe des Mikrofons");
                return AutoRecordDecision.None;
            case AutoRecordPhase.BackingOff when backingOffUntil is { } until && observation.At < until:
                var seconds = (int)Math.Ceiling((until - observation.At).TotalSeconds);
                LastDecision = T($"Recording start failed, retry in {seconds} s",
                                 $"Aufnahmestart fehlgeschlagen, neuer Versuch in {seconds} s");
                return AutoRecordDecision.None;
            case AutoRecordPhase.StandingDown or AutoRecordPhase.BackingOff or AutoRecordPhase.Recording:
                Phase = AutoRecordPhase.Watching;
                break;
        }

        if (!options.Enabled)
        {
            microphoneHeldSince = null;
            LastDecision = T("Automatic recording off", "Automatische Aufnahme aus");
            return AutoRecordDecision.None;
        }
        if (!owned)
        {
            microphoneHeldSince = null;
            LastDecision = T("Waiting for a call", "Warten auf einen Call");
            return AutoRecordDecision.None;
        }

        microphoneHeldSince ??= observation.At;
        var held = observation.At - microphoneHeldSince.Value;
        if (held >= options.StartDelay)
        {
            if (!options.AskFirst) return AutoRecordDecision.Start;
            Phase = AutoRecordPhase.AwaitingAnswer;
            return AutoRecordDecision.Ask;
        }
        var remaining = (int)Math.Ceiling((options.StartDelay - held).TotalSeconds);
        LastDecision = T($"Microphone in use by {observation.MicrophoneOwner}, start in {remaining} s",
                         $"Mikrofon bei {observation.MicrophoneOwner}, Start in {remaining} s");
        return AutoRecordDecision.None;
    }

    private AutoRecordDecision ObserveRecording(AudioObservation observation, DateTimeOffset started)
    {
        if (observation.At - started >= options.MaximumDuration) return AutoRecordDecision.Stop("max-duration");
        if (manualRecording)
        {
            LastDecision = T("Manual recording, runs until you stop it",
                             "Manuelle Aufnahme, läuft bis zum Stopp");
            return AutoRecordDecision.None;
        }

        if (CallHoldsMicrophone(observation)) microphoneReleasedSince = null;
        else microphoneReleasedSince ??= observation.At;

        if (silenceHeld || observation.MicrophoneHasSound || observation.CallAudioHasSound) bothTracksSilentSince = null;
        else bothTracksSilentSince ??= observation.At;

        if (microphoneReleasedSince is { } released && observation.At - released >= options.StopDelay)
            return AutoRecordDecision.Stop("call-ended");
        if (bothTracksSilentSince is { } silent && observation.At - silent >= options.SilenceStop)
            return AutoRecordDecision.Stop("silence");

        var app = recordingCallApp ?? observation.MicrophoneOwner ?? T("The call app", "Die Call-App");
        if (microphoneReleasedSince is { } since)
        {
            var remaining = (int)Math.Ceiling((options.StopDelay - (observation.At - since)).TotalSeconds);
            LastDecision = T($"{app} released the microphone, stop in {remaining} s",
                             $"{app} hat das Mikrofon freigegeben, Stopp in {remaining} s");
        }
        else LastDecision = T($"{app} holds the microphone, the call is still running",
                              $"{app} hält das Mikrofon, der Call läuft noch");
        return AutoRecordDecision.None;
    }

    /// <summary>
    /// Whether the call an automatic recording follows still holds the microphone.
    /// A recording that knows its app asks after that app alone when the observer
    /// lists every holder; otherwise any configured call app keeps it going, which
    /// is all an observer that names only one owner allows.
    /// </summary>
    private bool CallHoldsMicrophone(AudioObservation observation)
    {
        if (recordingCallApp is { } app && observation.CallAppsOnMicrophone is { } holders)
            return holders.Contains(app, StringComparer.OrdinalIgnoreCase);
        return observation.ConfiguredCallProcessOwnsMicrophone;
    }

    /// <summary>
    /// Whether a finished automatic recording was too short to have been a meeting.
    /// The length compared is the meeting's, not the file's: the recording runs on
    /// for as long as the stop rule waits, and left in terms of the file the
    /// comparison could never be true.
    /// </summary>
    public static bool ShouldDiscard(bool manual, string reason, TimeSpan duration, AutoRecordOptions options)
    {
        if (manual) return false;
        TimeSpan? quiet = reason switch
        {
            "call-ended" => options.StopDelay,
            "silence" => options.SilenceStop,
            _ => null,
        };
        return quiet is { } trailing && duration - trailing < options.MinimumDuration;
    }
}
