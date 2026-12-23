using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Kritzel.Core.Processing;

namespace Kritzel.App.Speech;

/// <summary>What takes speech jobs: the worker process, or a stand-in under test.</summary>
internal interface ISpeechService
{
    Task<SpeechOutcome> RunAsync(SpeechJob job, Action<double, double>? progress, Action<string, IReadOnlyList<TimedWord>>? found, CancellationToken cancellationToken);
}

/// <summary>How far this computer's NPU is from transcribing.</summary>
internal enum AcceleratorState
{
    /// <summary>There is none kritzel knows how to use.</summary>
    None,
    /// <summary>It is there, its model is not.</summary>
    Available,
    /// <summary>Its driver is translating the model.</summary>
    Preparing,
    Ready,
    /// <summary>The driver could not translate the model. A new driver gets another try.</summary>
    Failed,
}

/// <summary>
/// Keeps one <see cref="SpeechWorker"/> and hands it the jobs one after another:
/// the running call's and the last meeting's take turns. The worker starts with
/// the first job and ends when there has been none for two minutes.
/// </summary>
/// <param name="recording">
/// Whether a call is being recorded. Then the worker gets only the computing
/// time nobody else wants, on the cores that need little power.
/// </param>
internal sealed class SpeechService(ModelManager models, Func<bool> recording) : ISpeechService, IAsyncDisposable
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim turn = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private Worker? worker;
    private Task? preparation;
    private bool npuFailed;
    private int jobs;

    /// <summary>What recognised last, "Intel(R) AI Boost" or "CPU, 4 threads"; null before the first job.</summary>
    public string? Device { get; private set; }

    public async Task<SpeechOutcome> RunAsync(SpeechJob job, Action<double, double>? progress, Action<string, IReadOnlyList<TimedWord>>? found, CancellationToken cancellationToken)
    {
        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            jobs++;
            var background = recording();
            try { return await RunOnceAsync(job, background, progress, found, cancellationToken).ConfigureAwait(false); }
            catch (WorkerDiedException) when (worker is { UsesNpu: true } && !cancellationToken.IsCancellationRequested)
            {
                // Once is enough: until kritzel starts again the processor does it.
                npuFailed = true;
                AcceleratorChanged?.Invoke(this, EventArgs.Empty);
                StopWorker();
                return await RunOnceAsync(job, background, progress, found, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (JobFailedException)
        {
            // This recording's files; the worker is ready for the next one.
            throw;
        }
        catch
        {
            // Whatever else went wrong or was cancelled, the next job gets a
            // fresh worker; what this one finished is in its notes.
            StopWorker();
            throw;
        }
        finally
        {
            _ = StopWhenIdleAsync(jobs);
            turn.Release();
        }
    }

    private async Task<SpeechOutcome> RunOnceAsync(SpeechJob job, bool background, Action<double, double>? progress,
        Action<string, IReadOnlyList<TimedWord>>? found, CancellationToken cancellationToken)
    {
        if (worker is null or { Exited: true })
        {
            StopWorker();
            worker = new Worker(models.PathOf(SpeechModels.Parakeet), NpuModel());
        }
        worker.Priority(background);
        if (!worker.Ready)
        {
            Device = (await worker.ReadAsync(cancellationToken).ConfigureAwait(false)).Text;
            worker.Ready = true;
        }
        await worker.SendAsync(job, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            var reply = await worker.ReadAsync(cancellationToken).ConfigureAwait(false);
            switch (reply.Kind)
            {
                case "progress": progress?.Invoke(reply.Done, reply.Total); break;
                case "words": found?.Invoke(reply.Text!, reply.Words!); break;
                case "done": return new SpeechOutcome(reply.More, reply.Done, reply.Total, reply.Words ?? [], reply.Call ?? []);
            }
        }
    }

    // MARK: NPU

    public AcceleratorState Accelerator
    {
        get
        {
            if (Npu.Driver is null) return AcceleratorState.None;
            if (!models.IsReady(SpeechModels.ParakeetNpu)) return AcceleratorState.Available;
            var npu = new Npu(models.PathOf(SpeechModels.ParakeetNpu));
            return npu.Ready && !npuFailed ? AcceleratorState.Ready : npu.Undecided ? AcceleratorState.Preparing : AcceleratorState.Failed;
        }
    }

    public event EventHandler? AcceleratorChanged;

    private string NpuModel()
    {
        if (npuFailed || !models.IsReady(SpeechModels.ParakeetNpu)) return "";
        var model = models.PathOf(SpeechModels.ParakeetNpu);
        var npu = new Npu(model);
        if (npu.Ready) return model;
        if (npu.Undecided) PrepareNpu();
        return "";
    }

    /// <summary>
    /// Has the NPU's driver translate the model, once and in the background. The
    /// jobs in between run on the processor, and the first one after it on the NPU.
    /// </summary>
    public void PrepareNpu()
    {
        if (preparation is { IsCompleted: false } || !models.IsReady(SpeechModels.ParakeetNpu)) return;
        var model = models.PathOf(SpeechModels.ParakeetNpu);
        if (!new Npu(model).Undecided) return;
        preparation = Task.Run(async () =>
        {
            using var process = Process.Start(BackgroundProcess.StartInfo(Environment.ProcessPath!, [SpeechWorker.PrepareArgument, model]));
            if (process is null) return;
            BackgroundProcess.Yield(process, true);
            try { await process.WaitForExitAsync(lifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { process.Kill(); return; }
            AcceleratorChanged?.Invoke(this, EventArgs.Empty);
            // The worker that is there now was started for the processor.
            if (!new Npu(model).Ready) return;
            await turn.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try { StopWorker(); }
            finally { turn.Release(); }
        });
    }

    // MARK: worker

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

    internal sealed class WorkerDiedException(string message) : IOException(message);
    internal sealed class JobFailedException(string message) : IOException(message);

    private sealed class Worker : IDisposable
    {
        private readonly Process process;
        private readonly StringBuilder complaints = new();

        public Worker(string model, string npuModel)
        {
            UsesNpu = npuModel.Length > 0;
            var start = BackgroundProcess.StartInfo(Environment.ProcessPath!, [SpeechWorker.Argument, model, npuModel]);
            start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = new UTF8Encoding(false);
            process = Process.Start(start) ?? throw new WorkerDiedException("The speech worker did not start.");
            process.ErrorDataReceived += (_, line) =>
            {
                lock (complaints) if (line.Data is { Length: > 0 } text && complaints.Length < 4000) complaints.AppendLine(text);
            };
            process.BeginErrorReadLine();
        }

        public bool UsesNpu { get; }
        public bool Ready { get; set; }
        public bool Exited => process.HasExited;

        public void Priority(bool background) => BackgroundProcess.Yield(process, background);

        public async Task SendAsync(SpeechJob job, CancellationToken cancellationToken)
        {
            try
            {
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(job).AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) { throw Died(); }
        }

        public async Task<SpeechReply> ReadAsync(CancellationToken cancellationToken)
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith(SpeechWorker.Prefix, StringComparison.Ordinal)) continue;
                var reply = JsonSerializer.Deserialize<SpeechReply>(line[SpeechWorker.Prefix.Length..])!;
                return reply.Kind == "error" ? throw (Ready ? new JobFailedException(reply.Text!) : new WorkerDiedException(reply.Text!)) : reply;
            }
            throw Died();
        }

        private WorkerDiedException Died()
        {
            process.WaitForExit(2000);
            lock (complaints)
                return new WorkerDiedException($"The speech worker ended{(process.HasExited ? $" ({process.ExitCode})" : "")}. {complaints}".Trim());
        }

        public void Dispose()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
    }
}
