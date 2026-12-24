using System.IO;

namespace Kritzel.App.Speech;

/// <summary>
/// Listens to the voices of a call while it runs, beside <see cref="CallTranscriber"/>
/// and in a process of its own, so that little is left to do after hanging up.
/// It shows nothing during the call, and nothing depends on it: what it has not
/// done by the end, the pass after the call does.
/// </summary>
internal sealed class CallVoices : IAsyncDisposable
{
    /// <summary>Beside the recording: the finished turns, see <see cref="VoiceTracker"/>.</summary>
    public const string NotesFile = ".voices.json";

    private readonly ICallTracks capture;
    private readonly IVoiceService voices;
    private readonly Func<bool> enabled;
    private readonly TimeSpan pace;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock gate = new();
    private Task running = Task.CompletedTask;

    /// <param name="enabled">Whether calls are to be worked on while they run.</param>
    public CallVoices(ICallTracks capture, IVoiceService voices, Func<bool> enabled, TimeSpan? pace = null)
    {
        (this.capture, this.voices, this.enabled, this.pace) = (capture, voices, enabled, pace ?? TimeSpan.FromSeconds(3));
        capture.CaptureStarted += OnStarted;
    }

    private void OnStarted(object? sender, EventArgs args)
    {
        lock (gate) running = Task.WhenAll(running, Task.Run(() => FollowAsync(lifetime.Token)));
    }

    private async Task FollowAsync(CancellationToken cancellationToken)
    {
        if (capture.CallTracks() is not { } first) return;
        var troubles = 0;
        try
        {
            while (capture.CallTracks() is { } tracks && tracks.Directory == first.Directory)
            {
                var more = false;
                if (enabled() && voices.Ready)
                {
                    try
                    {
                        // One step at a time, so that the last meeting gets its turn in between.
                        var job = new SpeechJob(tracks.Microphone, tracks.Call, Path.Combine(tracks.Directory, NotesFile), Finished: false, Budget: 0);
                        more = (await voices.RunAsync(job, cancellationToken).ConfigureAwait(false)).More;
                        troubles = 0;
                    }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        // Mostly the recording that just ended and moved its files.
                        if (++troubles == 3) return;
                    }
                }
                if (!more) await Task.Delay(pace, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        capture.CaptureStarted -= OnStarted;
        await lifetime.CancelAsync().ConfigureAwait(false);
        await running.ConfigureAwait(false);
    }
}
