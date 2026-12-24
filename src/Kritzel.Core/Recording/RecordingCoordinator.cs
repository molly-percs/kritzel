using Kritzel.Core.Sessions;

namespace Kritzel.Core.Recording;

public sealed record CaptureStopResult(int MicrophoneOffsetMs, int SystemOffsetMs);

public interface IAudioCapture : IAsyncDisposable
{
    /// <param name="processFamily">The call app whose audio to capture, or null for everything Windows plays.</param>
    Task StartAsync(
        SessionHandle session,
        string? processFamily,
        CancellationToken cancellationToken);

    Task<CaptureStopResult> StopAsync(CancellationToken cancellationToken);
    Task SetPausedAsync(bool paused, CancellationToken cancellationToken);
}

/// <summary>Who a pause belongs to, and so whose return ends it.</summary>
public enum PauseReason
{
    /// <summary>The person pressed the button. Only the person ends it.</summary>
    Manual,
    /// <summary>The recording waits for the visible guest. The guest ends it, or the person who does not want to wait.</summary>
    Guest,
}

/// <param name="Pause">Why the recording is paused, or null while it is not.</param>
public sealed record RecordingState(
    bool IsRecording,
    bool IsPaused,
    DateTimeOffset? StartedAt,
    string? SessionDirectory,
    SessionTrigger? Trigger,
    string? ProcessFamily,
    PauseReason? Pause = null)
{
    public static RecordingState Ready { get; } = new(false, false, null, null, null, null);
}

/// <summary>A recording that ended, and what became of it.</summary>
/// <param name="Discarded">Too short to have been a meeting, and deleted.</param>
/// <param name="Settled">
/// False when meta.json could not be written. The session then keeps its
/// in-progress marker and stays out of the queue, for recovery to adopt at the
/// next launch rather than a "transcription failed" banner now.
/// </param>
public sealed record CompletedRecording(SessionHandle Session, string Reason, bool Discarded, bool Settled);

/// <summary>A call that began, about which the person is to be asked.</summary>
public sealed record RecordingAsk(DateTimeOffset At, string? ProcessFamily);

public sealed class RecordingCoordinator(
    SessionStore sessions,
    AutoRecordPolicy autoRecord,
    IAudioCapture capture,
    Func<bool>? wholeSystemAudio = null,
    Func<string>? describeMicrophoneUse = null) : IAsyncDisposable
{
    /// <summary>
    /// The trace of what the call detection saw and decided while a recording ran,
    /// kept in the session folder beside audio-sources.json. A recording that did
    /// not end with its call could only be guessed at without it: whether the call
    /// app still held the microphone, and since when, is gone once the call is.
    /// </summary>
    public const string TraceFileName = "auto-record.log";

    private readonly SemaphoreSlim gate = new(1, 1);
    private string? traceKey;
    private AudioObservation? lastObservation;
    private SessionHandle? current;
    private DateTimeOffset? pausedAt;
    private TimeSpan pausedFor;
    /// <summary>The guest wants the recording to wait, whoever paused it first.</summary>
    private bool guestWaits;
    /// <summary>The person chose to record without the guest, which holds until this recording ends.</summary>
    private bool guestOverruled;
    private DateTimeOffset? lastTick;
    private string? askedFamily;
    private bool askOpen;

    public RecordingState State { get; private set; } = RecordingState.Ready;
    public AutoRecordPolicy Policy => autoRecord;

    public event EventHandler<RecordingState>? StateChanged;
    public event EventHandler<CompletedRecording>? RecordingCompleted;
    /// <summary>An automatic start failed; the argument is how long until the next try.</summary>
    public event EventHandler<(Exception Error, TimeSpan RetryIn)>? AutomaticStartFailed;
    /// <summary>A call began and the settings say to ask before recording it. Answer with <see cref="AnswerAskAsync"/>.</summary>
    public event EventHandler<RecordingAsk>? StartAsked;
    /// <summary>The question no longer stands: the call ended, or a recording began another way.</summary>
    public event EventHandler? AskWithdrawn;
    /// <summary>The person resumed a recording that waited for the guest. The guest no longer matters to this recording.</summary>
    public event EventHandler? GuestOverruled;

    public void SetSessionsRoot(string rootDirectory) => sessions.RootDirectory = rootDirectory;

    public async Task StartManualAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is not null) return;
            await StartCoreAsync(now, SessionTrigger.Manual, null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ObserveAsync(AudioObservation observation, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var decision = autoRecord.Observe(observation);
            lastObservation = observation;
            if (current is not null) TraceDecision(observation, decision);
            if (decision.Action == AutoRecordAction.Start && current is null)
            {
                try
                {
                    await StartCoreAsync(observation.At, SessionTrigger.MicrophoneActivity,
                        observation.MicrophoneOwner, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    var wait = autoRecord.StartFailed(observation.At);
                    AutomaticStartFailed?.Invoke(this, (exception, wait));
                }
            }
            else if (decision.Action == AutoRecordAction.Stop && current is not null)
            {
                await StopCoreAsync(observation.At, decision.StopReason!, cancellationToken).ConfigureAwait(false);
            }
            else if (decision.Action == AutoRecordAction.Ask && current is null)
            {
                askedFamily = observation.MicrophoneOwner;
                askOpen = true;
                StartAsked?.Invoke(this, new RecordingAsk(observation.At, askedFamily));
            }
            else if (decision.Action == AutoRecordAction.Withdraw && askOpen)
            {
                askOpen = false;
                AskWithdrawn?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The person's answer to <see cref="StartAsked"/>. A yes starts the recording
    /// as the automatic one it would have been, so it also ends with the call; a
    /// no holds for the rest of this call. An answer that comes after the
    /// question was withdrawn does nothing.
    /// </summary>
    public async Task AnswerAskAsync(bool record, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!askOpen || current is not null) return;
            askOpen = false;
            var family = askedFamily;
            if (!record)
            {
                autoRecord.Declined();
                return;
            }
            try
            {
                await StartCoreAsync(now, SessionTrigger.MicrophoneActivity, family, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var wait = autoRecord.StartFailed(now);
                AutomaticStartFailed?.Invoke(this, (exception, wait));
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// How long the once-a-second tick may go missing before the process is taken
    /// to have been frozen rather than merely busy.
    /// </summary>
    public static readonly TimeSpan FrozenGap = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Stops a recording that has reached the duration ceiling, or that the
    /// computer slept through. Checked on its own clock, apart from the call
    /// monitor, so the ceiling holds for a manual recording with auto-record off
    /// and even when the monitor keeps failing.
    /// </summary>
    /// <remarks>
    /// Modern Standby freezes a desktop app without the suspend broadcast that
    /// <c>PowerModeChanged</c> waits for: on the test laptop a recording went into
    /// standby after 59 s, woke eleven minutes later and was stopped by the ceiling
    /// as a 736-second meeting with a minute of audio. A tick that arrives long
    /// after the last one is that sleep, seen from the far side; the recording ends
    /// as <c>sleep</c> at the last moment it was known to be running.
    /// </remarks>
    public async Task EnforceCeilingAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = lastTick;
            lastTick = now;
            if (current is null) return;
            // Only a gap inside this recording: one begun just after waking still
            // has the tick from before the sleep behind it.
            if (previous is { } alive && alive >= current.StartedAt && now - alive >= FrozenGap)
                await StopCoreAsync(alive, "sleep", cancellationToken).ConfigureAwait(false);
            else if (autoRecord.CeilingReached(now))
                await StopCoreAsync(now, "max-duration", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task StopAsync(DateTimeOffset now, string reason, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is null) return;
            await StopCoreAsync(now, reason, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task TogglePauseAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is null) return;
            if (!State.IsPaused)
            {
                await SetPauseAsync(PauseReason.Manual, cancellationToken).ConfigureAwait(false);
                return;
            }
            // Resuming while the guest is still missing is a decision against
            // waiting for it, and has to outlast the guest's next change.
            await SetPauseAsync(null, cancellationToken).ConfigureAwait(false);
            if (!guestWaits) return;
            OverruleGuest();
            GuestOverruled?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Pauses because the guest is not in the call. A pause the person made stays
    /// theirs, and a person who chose to record without the guest is not overruled.
    /// </summary>
    public async Task PauseForGuestAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is null || guestOverruled || guestWaits) return;
            if (!State.IsPaused) await SetPauseAsync(PauseReason.Guest, cancellationToken).ConfigureAwait(false);
            guestWaits = true;
            autoRecord.HoldSilence(true);
            TraceGuest("waiting for the guest");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The guest is in the call: ends the guest's own pause and no other.</summary>
    public async Task ResumeForGuestAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is null || !guestWaits) return;
            if (State.Pause == PauseReason.Guest) await SetPauseAsync(null, cancellationToken).ConfigureAwait(false);
            guestWaits = false;
            autoRecord.HoldSilence(false);
            TraceGuest("the guest is in the call");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// "Record without the guest": the recording goes on whoever paused it, since
    /// that is what the button says, and the guest pauses it no more.
    /// </summary>
    public async Task RecordWithoutGuestAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is null) return;
            if (State.IsPaused) await SetPauseAsync(null, cancellationToken).ConfigureAwait(false);
            OverruleGuest();
        }
        finally
        {
            gate.Release();
        }
    }

    private void OverruleGuest()
    {
        if (!guestOverruled) TraceGuest("recording without the guest");
        guestOverruled = true;
        guestWaits = false;
        autoRecord.HoldSilence(false);
    }

    private void TraceGuest(string what)
    {
        var now = DateTimeOffset.Now;
        Trace(now, what, Recent(now));
    }

    private async Task SetPauseAsync(PauseReason? reason, CancellationToken cancellationToken)
    {
        await capture.SetPausedAsync(reason is not null, cancellationToken).ConfigureAwait(false);
        if (reason is not null) pausedAt = DateTimeOffset.UtcNow;
        else if (pausedAt is { } started)
        {
            pausedFor += DateTimeOffset.UtcNow - started;
            pausedAt = null;
        }
        Publish(State with { IsPaused = reason is not null, Pause = reason });
    }

    private async Task StartCoreAsync(
        DateTimeOffset now,
        SessionTrigger trigger,
        string? processFamily,
        CancellationToken cancellationToken)
    {
        var session = sessions.Start(now, null, trigger, processFamily);
        var captured = wholeSystemAudio?.Invoke() == true ? null : processFamily;
        try
        {
            await capture.StartAsync(session, captured, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Nothing was recorded, so there is nothing to keep: a folder left
            // behind would be queued, fail to transcribe, and say so.
            SessionStore.Discard(session);
            Publish(RecordingState.Ready);
            throw;
        }
        current = session;
        guestWaits = guestOverruled = false;
        pausedAt = null;
        pausedFor = TimeSpan.Zero;
        // A recording begun by hand while the question stood answers it.
        if (askOpen)
        {
            askOpen = false;
            AskWithdrawn?.Invoke(this, EventArgs.Empty);
        }
        autoRecord.RecordingStarted(now, trigger == SessionTrigger.Manual, processFamily);
        traceKey = null;
        Trace(now, trigger == SessionTrigger.Manual
            ? "started by hand; only the person or the duration ceiling stops it"
            : $"started for {processFamily ?? "a call"}; stops {(int)autoRecord.Options.StopDelay.TotalSeconds} s after it lets go of the microphone",
            Recent(now));
        Publish(new RecordingState(true, false, now, session.Directory, trigger, processFamily));
    }

    /// <summary>
    /// Writes a line when what the policy thinks changes, not every second: the
    /// countdowns are left out of the comparison, so a call that holds the
    /// microphone for an hour leaves one line, and its release a second.
    /// </summary>
    private void TraceDecision(AudioObservation observation, AutoRecordDecision decision)
    {
        // A stop is written by the stop itself, with its reason.
        if (decision.Action == AutoRecordAction.Stop) return;
        var key = new string(autoRecord.LastDecision.Where(character => !char.IsDigit(character)).ToArray())
            + "|" + Holders(observation);
        if (key == traceKey) return;
        traceKey = key;
        Trace(observation.At, autoRecord.LastDecision, observation);
    }

    /// <summary>
    /// The last look at the microphone if it is still news. With automatic
    /// recording off nothing looks between recordings, and a look from an hour ago
    /// would put a call into the trace that ended long since.
    /// </summary>
    private AudioObservation? Recent(DateTimeOffset now) =>
        lastObservation is { } seen && (now - seen.At).Duration() <= TimeSpan.FromSeconds(5) ? seen : null;

    private static string Holders(AudioObservation? observation) => observation switch
    {
        null => "not looked yet",
        { CallAppsOnMicrophone: { Count: > 0 } apps } => string.Join(", ", apps),
        { CallAppsOnMicrophone: not null } => "none",
        { MicrophoneOwner: { } owner } => owner,
        _ => "none",
    };

    private void Trace(DateTimeOffset at, string what, AudioObservation? observation)
    {
        if (current is not { } session) return;
        var line = $"{at:yyyy-MM-ddTHH:mm:ssK}  {what} | call apps on the microphone: {Holders(observation)}";
        if (observation is not null)
            line += $" | mic sound: {(observation.MicrophoneHasSound ? "yes" : "no")}, call sound: {(observation.CallAudioHasSound ? "yes" : "no")}";
        try
        {
            if (describeMicrophoneUse?.Invoke() is { Length: > 0 } use) line += " | " + use;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // What Windows says about the microphone only explains a decision; a
            // failure to ask leaves the line without it.
            line += $" | microphone use unknown: {exception.GetType().Name}";
        }
        try
        {
            File.AppendAllText(Path.Combine(session.Directory, TraceFileName), line + Environment.NewLine);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Diagnostics only; the recording does not depend on them.
        }
    }

    private async Task StopCoreAsync(DateTimeOffset now, string reason, CancellationToken cancellationToken)
    {
        var session = current!;
        // A stop by hand is written down with what the microphone looked like at
        // that moment: whether the call app still held it is what tells "the call
        // was still on" apart from "the end of the call went unnoticed".
        Trace(now, $"stopped: {reason}", Recent(now));
        CaptureStopResult result;
        try
        {
            result = await capture.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The tracks are on disk whatever the device did on the way out.
            result = new CaptureStopResult(0, 0);
        }
        if (pausedAt is { } pausedSince) pausedFor += DateTimeOffset.UtcNow - pausedSince;
        current = null;
        pausedAt = null;
        var paused = pausedFor;
        pausedFor = TimeSpan.Zero;
        autoRecord.RecordingStopped(reason);
        Publish(RecordingState.Ready);

        var manual = session.Trigger == SessionTrigger.Manual;
        if (AutoRecordPolicy.ShouldDiscard(manual, reason, now - session.StartedAt, autoRecord.Options))
        {
            SessionStore.Discard(session);
            RecordingCompleted?.Invoke(this, new CompletedRecording(session, reason, Discarded: true, Settled: true));
            return;
        }

        var settled = true;
        try
        {
            sessions.Complete(session, now, reason, result.MicrophoneOffsetMs, result.SystemOffsetMs,
                Math.Max(0, (int)paused.TotalSeconds));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            settled = false;
        }
        RecordingCompleted?.Invoke(this, new CompletedRecording(session, reason, Discarded: false, settled));
    }

    private void Publish(RecordingState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    public async ValueTask DisposeAsync()
    {
        gate.Dispose();
        await capture.DisposeAsync().ConfigureAwait(false);
    }
}
