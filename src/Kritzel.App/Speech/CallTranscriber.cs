using System.IO;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>A stretch of the running call's transcript.</summary>
public sealed record LiveLine(TimeSpan At, string Speaker, string Text);

/// <summary>The recorder, as far as transcribing during the call is concerned.</summary>
internal interface ICallTracks
{
    event EventHandler? CaptureStarted;

    /// <summary>The files being recorded and the session they belong to; null when nothing is recorded.</summary>
    (string Directory, IReadOnlyList<string> Microphone, IReadOnlyList<string> Call)? CallTracks();
}

/// <summary>
/// Transcribes a call while it runs, from the files as they grow, so that the
/// transcript is ready moments after hanging up. Nothing depends on it: what it
/// has not done by the end, the pass after the call does.
/// </summary>
internal sealed class CallTranscriber : IAsyncDisposable
{
    /// <summary>Beside the recording: the words so far, see <see cref="SpeechTranscriber"/>.</summary>
    public const string NotesFile = ".speech.json";

    private readonly ICallTracks capture;
    private readonly ISpeechService speech;
    private readonly Func<bool> enabled;
    private readonly TimeSpan pace;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock gate = new();
    private Task running = Task.CompletedTask;

    /// <param name="enabled">Whether calls are to be transcribed while they run, on this computer and with its model there.</param>
    public CallTranscriber(ICallTracks capture, ISpeechService speech, Func<bool> enabled, TimeSpan? pace = null)
    {
        (this.capture, this.speech, this.enabled, this.pace) = (capture, speech, enabled, pace ?? TimeSpan.FromSeconds(3));
        capture.CaptureStarted += OnStarted;
    }

    public event EventHandler<LiveLine>? LineReady;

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
                if (enabled())
                {
                    try
                    {
                        // One window at a time, so that the last meeting's transcript gets its turn in between.
                        var job = new SpeechJob(tracks.Microphone, tracks.Call, Path.Combine(tracks.Directory, NotesFile), Finished: false, Budget: 0);
                        var outcome = await speech.RunAsync(job, null, Publish, cancellationToken).ConfigureAwait(false);
                        more = outcome.More;
                        troubles = 0;
                    }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        // Mostly the recording that just ended and moved its files.
                        // What fails again and again is left to the pass after the call.
                        if (++troubles == 3) return;
                    }
                }
                if (!more) await Task.Delay(pace, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void Publish(string side, IReadOnlyList<TimedWord> words)
    {
        var speaker = side == SpeechTranscriber.MicrophoneSide ? SpeakerLabels.Me : SpeakerLabels.Them;
        foreach (var segment in TimedWords.Segments(words, speaker))
            LineReady?.Invoke(this, new LiveLine(TimeSpan.FromMilliseconds(segment.StartMs), speaker, segment.Text));
    }

    public async ValueTask DisposeAsync()
    {
        capture.CaptureStarted -= OnStarted;
        await lifetime.CancelAsync().ConfigureAwait(false);
        await running.ConfigureAwait(false);
    }
}
