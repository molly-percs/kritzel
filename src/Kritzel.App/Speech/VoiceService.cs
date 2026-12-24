using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>What tells voices apart: the worker process, or a stand-in under test.</summary>
internal interface IVoiceService
{
    /// <summary>Whether voices are to be told apart now: wanted, and with everything there that it takes.</summary>
    bool Ready { get; }

    /// <summary>Whether it is off for this run of kritzel, because it broke down more than once.</summary>
    bool GivenUp { get; }

    /// <exception cref="IOException">It did not work this time.</exception>
    Task<VoicesOutcome> RunAsync(SpeechJob job, CancellationToken cancellationToken);
}

/// <summary>
/// Keeps one <see cref="VoicesWorker"/> and hands it the jobs one after
/// another. It works like <see cref="SpeechService"/>, with one difference:
/// nothing depends on it. A job that fails is not repeated, and after two
/// breakdowns there are no more until kritzel starts again.
/// </summary>
/// <param name="wanted">Whether the person wants voices told apart.</param>
/// <param name="recording">Whether a call is being recorded; then the worker stays behind everything else on the computer.</param>
internal sealed class VoiceService(ModelManager models, Func<bool> wanted, Func<bool> recording) : IVoiceService, IAsyncDisposable
{
    /// <summary>Longer than the speech worker's: when this one ends between the call and the answer to "Keep the recording?", it has to listen to everything again.</summary>
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A step takes a second or two. One that takes this long never comes back, and a transcript is waiting.
    /// During a call nothing waits, and a computer that is busy with other things may leave the worker standing for minutes.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    private const int Breakdowns = 2;

    /// <summary>Four at most, as for the words: every step waits for its slowest thread.</summary>
    internal static int Threads => SherpaRecognizer.Threads;

    private readonly SemaphoreSlim turn = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private volatile Worker? worker;
    private int breakdowns;
    private int jobs;

    private bool Possible => SherpaVoices.Installed && wanted() && models.IsReady(SpeechModels.Voices);

    public bool Ready => breakdowns < Breakdowns && Possible;

    public bool GivenUp => breakdowns >= Breakdowns && Possible;

    public async Task<VoicesOutcome> RunAsync(SpeechJob job, CancellationToken cancellationToken)
    {
        // The step the call left behind is in the way of this one, and it began at the lowest priority.
        if (!recording() && worker is { } busy) BackgroundProcess.Yield(busy.Process, false);
        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            jobs++;
            if (breakdowns >= Breakdowns) throw new IOException("Telling voices apart is off until kritzel starts again.");
            worker ??= new Worker(Path.Combine(models.PathOf(SpeechModels.Voices), SpeechModels.VoicesFile), recording);
            BackgroundProcess.Yield(worker.Process, recording());
            return await worker.RunAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (JobFailedException)
        {
            // This recording's files; the worker is ready for the next one.
            throw;
        }
        catch (Exception exception)
        {
            StopWorker();
            if (exception is not OperationCanceledException) breakdowns++;
            throw;
        }
        finally
        {
            _ = StopWhenIdleAsync(jobs);
            turn.Release();
        }
    }

    private void StopWorker()
    {
        worker?.Dispose();
        worker = null;
    }

    private async Task StopWhenIdleAsync(int after)
    {
        try
        {
            await Task.Delay(Idle, lifetime.Token).ConfigureAwait(false);
            await turn.WaitAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        try { if (jobs == after) StopWorker(); }
        finally { turn.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await turn.WaitAsync().ConfigureAwait(false);
        StopWorker();
        turn.Release();
    }

    private sealed class JobFailedException(string message) : IOException(message);

    private sealed class Worker : IDisposable
    {
        private readonly StringBuilder complaints = new();
        private readonly Func<bool> recording;

        public Worker(string model, Func<bool> recording)
        {
            this.recording = recording;
            var start = BackgroundProcess.StartInfo(Environment.ProcessPath!, [VoicesWorker.Argument, model, Threads.ToString()]);
            start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = new UTF8Encoding(false);
            // Half a minute of sound at a time leaves large pieces behind; without this they add up to 40 MB.
            start.Environment["DOTNET_GCConserveMemory"] = "9";
            Process = Process.Start(start) ?? throw new IOException("The voices worker did not start.");
            Process.ErrorDataReceived += (_, line) =>
            {
                lock (complaints) if (line.Data is { Length: > 0 } text && complaints.Length < 4000) complaints.AppendLine(text);
            };
            Process.BeginErrorReadLine();
        }

        public Process Process { get; }

        public async Task<VoicesOutcome> RunAsync(SpeechJob job, CancellationToken cancellationToken)
        {
            await Process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(job).AsMemory(), cancellationToken).ConfigureAwait(false);
            await Process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            while (true)
            {
                var reply = await ReadAsync(cancellationToken).ConfigureAwait(false);
                switch (reply.Kind)
                {
                    case "done": return reply.Outcome!;
                    case "error": throw new JobFailedException(reply.Text!);
                    case "died": throw new IOException(reply.Text);
                }
            }
        }

        private async Task<VoicesReply> ReadAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                var reading = Process.StandardOutput.ReadLineAsync(cancellationToken).AsTask();
                for (var during = recording(); ; during = recording())
                {
                    try
                    {
                        await reading.WaitAsync(Patience, cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    catch (TimeoutException)
                    {
                        if (!during) throw new IOException("The voices worker does not answer.");
                    }
                }
                if (await reading.ConfigureAwait(false) is not { } line) break;
                if (line.StartsWith(SpeechWorker.Prefix, StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<VoicesReply>(line[SpeechWorker.Prefix.Length..])!;
            }
            Process.WaitForExit(2000);
            lock (complaints)
                throw new IOException($"The voices worker ended{(Process.HasExited ? $" ({Process.ExitCode})" : "")}. {complaints}".Trim());
        }

        public void Dispose()
        {
            try { if (!Process.HasExited) Process.Kill(); }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            Process.Dispose();
        }
    }
}
