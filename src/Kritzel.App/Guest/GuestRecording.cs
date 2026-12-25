using Kritzel.Core.Recording;

namespace Kritzel.App.Guest;

/// <summary>The recording as the guest sees it: whether there is one, waiting for the guest, and its end.</summary>
internal sealed class GuestRecording : IGuestRecording, IDisposable
{
    private readonly RecordingCoordinator recorder;
    private bool wasRecording;

    public GuestRecording(RecordingCoordinator recorder)
    {
        this.recorder = recorder;
        wasRecording = recorder.State.IsRecording;
        recorder.StateChanged += OnStateChanged;
        recorder.GuestOverruled += OnOverruled;
    }

    public bool IsRecording => recorder.State.IsRecording;
    public GuestSession? Session => recorder.State is { IsRecording: true, SessionDirectory: { } directory, StartedAt: { } started } state
        ? new(directory, started, state.IsPaused) : null;
    public event EventHandler? Ended;
    public event EventHandler? Overruled;

    public Task PauseForGuestAsync() => recorder.PauseForGuestAsync();
    public Task ResumeForGuestAsync() => recorder.ResumeForGuestAsync();
    public Task RecordWithoutGuestAsync() => recorder.RecordWithoutGuestAsync();

    private void OnStateChanged(object? sender, RecordingState state)
    {
        // The state changes one step at a time, under the recorder's own lock.
        var ended = wasRecording && !state.IsRecording;
        wasRecording = state.IsRecording;
        if (ended) Ended?.Invoke(this, EventArgs.Empty);
    }

    private void OnOverruled(object? sender, EventArgs e) => Overruled?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        recorder.StateChanged -= OnStateChanged;
        recorder.GuestOverruled -= OnOverruled;
    }
}
