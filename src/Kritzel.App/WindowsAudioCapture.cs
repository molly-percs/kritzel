using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using Kritzel.App.Speech;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Kritzel.App;

/// <summary>
/// The microphone and the call, captured by WASAPI into crash-tolerant WAV
/// files, from which the call is also transcribed while it runs.
/// </summary>
/// <remarks>
/// The call side is recorded twice: once from the call app's own processes
/// (or the default output device, with every sound asked for), and once as a
/// loopback of every output device the call could be heard on, see
/// <see cref="EndpointLoopbacks"/>. On the test laptop the new Teams left the
/// app's track silent through whole meetings while the people in the call came
/// out of the speakers; the second recording is what the transcript falls back
/// to then, chosen by <see cref="CallTrackChoice"/> when the recording stops.
/// </remarks>
public sealed class WindowsAudioCapture : IAudioCapture, ICallTracks
{
    private readonly Lock watchGate = new();
    private WasapiRecorder? microphone;
    private WasapiRecorder? system;
    private TrackWriter? microphoneTrack;
    private TrackWriter? systemTrack;
    private EndpointLoopbacks? endpoints;
    private CallSideWatch? watch;
    private Timer? watchTimer;
    private SessionHandle? session;
    private string? appSource;
    private string? appFailure;
    private bool wholeSystem;
    private int ticks;
    private readonly List<object> switches = [];
    private long startedAt100ns;
    private volatile bool paused;
    private volatile bool running;
    private volatile bool callFromEndpoints;

    public bool IsRunning => running;
    public event EventHandler? CaptureStarted;

    /// <summary>A track stopped delivering audio because its device went away; the recording carries on with the other.</summary>
    public event EventHandler<string>? TrackLost;

    /// <summary>
    /// Set while the live check has found the call app's track silent and takes
    /// the call's sound from the output devices instead.
    /// </summary>
    public bool CallSoundFromEndpoints => callFromEndpoints;

    /// <summary>Whether an output device that may carry the call played sound in the last two seconds.</summary>
    public bool EndpointsHaveSound =>
        endpoints?.Combined() is { LastActive100ns: > 0 } levels
        && TrackWriter.Now100ns() - levels.LastActive100ns <= TimeSpan.FromSeconds(2).Ticks;

    /// <remarks>
    /// Runs on the thread pool: a recorder built on the UI thread may hand its
    /// events back through the UI's dispatcher, and a stop that waits for them
    /// there — at sleep, at sign-out — would wait for itself.
    /// </remarks>
    public Task StartAsync(SessionHandle session, string? processFamily, CancellationToken cancellationToken) =>
        Task.Run(() => StartCoreAsync(session, processFamily, cancellationToken), cancellationToken);

    private async Task StartCoreAsync(SessionHandle session, string? processFamily, CancellationToken cancellationToken)
    {
        if (microphone is not null || system is not null || endpoints is not null) throw new InvalidOperationException("Capture is already running.");
        cancellationToken.ThrowIfCancellationRequested();
        startedAt100ns = TrackWriter.Now100ns();
        this.session = session;
        wholeSystem = processFamily is null;
        appSource = null;
        appFailure = null;
        switches.Clear();
        try
        {
            microphone = await new WasapiRecorderBuilder().WithDefaultDeviceStreamRouting().BuildAsync();
            try
            {
                if (processFamily is null)
                {
                    system = new WasapiRecorderBuilder().WithLoopbackCapture().Build();
                    appSource = "default output device";
                }
                else
                {
                    var (targetId, how) = ChooseTarget(session, processFamily);
                    system = await new WasapiRecorderBuilder()
                        .WithProcessLoopback((uint)targetId, ProcessLoopbackMode.IncludeTargetProcessTree)
                        .BuildAsync();
                    appSource = how;
                }
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                // The device loopbacks below still hear the call; only when they
                // cannot start either is there nothing to record the call with.
                appFailure = $"{exception.GetType().Name}: {exception.Message}";
                system = null;
            }

            microphoneTrack = new TrackWriter(session.MicrophoneTrack, microphone.WaveFormat, startedAt100ns);
            microphone.DataAvailable += OnMicrophoneData;
            microphone.RecordingStopped += (_, args) => { if (args.Exception is not null) TrackLost?.Invoke(this, "mic"); };
            if (system is not null)
            {
                systemTrack = new TrackWriter(session.SystemTrack, system.WaveFormat, startedAt100ns);
                system.DataAvailable += OnSystemData;
                system.RecordingStopped += (_, args) => { if (args.Exception is not null) TrackLost?.Invoke(this, "system"); };
            }

            endpoints = new EndpointLoopbacks(session.Directory, startedAt100ns, processFamily, () => paused);
            endpoints.Refresh();
            if (system is null && endpoints.Count == 0)
                throw new InvalidOperationException(appFailure ?? "No output device could be recorded.");

            microphone.StartRecording();
            system?.StartRecording();
            watch = new CallSideWatch(startedAt100ns);
            ticks = 0;
            watchTimer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            running = true;
            CaptureStarted?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            await DisposeCaptureAsync();
            throw;
        }
    }

    /// <summary>
    /// Once a second: every other second the set of devices is looked at again,
    /// so a headset plugged in or made the default mid-call is recorded from then
    /// on, and every second the live check judges the call app's track.
    /// </summary>
    private void Tick()
    {
        // A tick that comes while the last one is still busy is skipped.
        if (!watchGate.TryEnter()) return;
        try
        {
            if (!running || endpoints is not { } loopbacks || watch is null) return;
            microphoneTrack?.CatchUp();
            systemTrack?.CatchUp();
            loopbacks.CatchUp();
            if (++ticks % 2 == 0) loopbacks.Refresh();
            var now = TrackWriter.Now100ns();
            var appLevels = systemTrack?.Levels ?? TrackLevels.Silent;
            var change = watch.Update(now, appLevels, microphoneTrack?.Levels ?? TrackLevels.Silent, loopbacks.Combined());
            callFromEndpoints = watch.UsingEndpoints;
            if (change is null) return;
            var at = (now - startedAt100ns) / 10_000_000;
            switches.Add(new { at_seconds = at, to = watch.UsingEndpoints ? "endpoints" : "app", why = change });
            AppendTrace(change);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // A device that vanished between two looks; the next tick looks again.
        }
        finally
        {
            watchGate.Exit();
        }
    }

    /// <summary>
    /// The files to transcribe from while the call runs. The call side is chosen
    /// as it will be at the end, from what has been heard so far; when that
    /// changes on the way, its transcript starts over by itself.
    /// </summary>
    public (string Directory, IReadOnlyList<string> Microphone, IReadOnlyList<string> Call)? CallTracks()
    {
        lock (watchGate)
        {
            if (!running || session is not { } current || endpoints is not { } loopbacks) return null;
            var devices = loopbacks.Tracks();
            var decision = CallTrackChoice.Choose(systemTrack?.Levels, devices.Select(item => item.Track).ToList(), wholeSystem);
            IReadOnlyList<string> call = decision.UseEndpoints
                ? devices.Where(item => decision.Mixed.Contains(item.Track.Name)).Select(item => item.Path).ToList()
                : systemTrack is null ? [] : [current.SystemTrack];
            return (current.Directory, microphoneTrack is null ? [] : [current.MicrophoneTrack], call);
        }
    }

    /// <summary>A line in the session's auto-record.log, in the format the recording coordinator writes there.</summary>
    private void AppendTrace(string what)
    {
        if (session is null) return;
        try
        {
            File.AppendAllText(Path.Combine(session.Directory, RecordingCoordinator.TraceFileName),
                $"{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ssK}  {what}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Diagnostics only; the recording does not depend on them.
        }
    }

    public Task<CaptureStopResult> StopAsync(CancellationToken cancellationToken) =>
        Task.Run(() => StopCoreAsync(cancellationToken), cancellationToken);

    private async Task<CaptureStopResult> StopCoreAsync(CancellationToken cancellationToken)
    {
        if (microphone is null) return new CaptureStopResult(0, 0);
        watchTimer?.Dispose();
        watchTimer = null;

        var microphoneStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var systemStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        microphone.RecordingStopped += (_, _) => microphoneStopped.TrySetResult();
        if (system is not null) system.RecordingStopped += (_, _) => systemStopped.TrySetResult();
        else systemStopped.TrySetResult();
        microphone.StopRecording();
        system?.StopRecording();
        try
        {
            await Task.WhenAll(microphoneStopped.Task, systemStopped.Task).WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
        }
        catch (TimeoutException)
        {
            // A device that went away does not always say it stopped; what was
            // written is on disk either way.
        }

        var result = new CaptureStopResult(microphoneTrack?.OffsetMs ?? 0, systemTrack?.OffsetMs ?? 0);
        var directory = session?.Directory;
        var systemPath = session?.SystemTrack;
        // The writers are read after they are closed, so the levels include
        // every packet that was still queued at the stop.
        var app = systemTrack;
        var mic = microphoneTrack;
        var loopbacks = endpoints;
        await DisposeCaptureAsync();
        var endpointTracks = loopbacks?.Tracks() ?? [];
        if (directory is not null && systemPath is not null)
        {
            try
            {
                CallTrackSettler.Settle(directory, systemPath, app?.Levels, endpointTracks, wholeSystem, Details(mic));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
            {
                // The app's track and the device loopbacks are all still on disk;
                // recovery at the next launch settles them.
            }
        }
        return result;
    }

    private Dictionary<string, object?> Details(TrackWriter? mic) => new()
    {
        ["mode"] = wholeSystem ? "all" : "app",
        ["app_source"] = appSource,
        ["app_failure"] = appFailure,
        ["microphone"] = CallTrackSettler.Describe(mic?.Levels ?? TrackLevels.Silent),
        ["live_switches"] = switches.ToList(),
    };

    public Task SetPausedAsync(bool value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        paused = value;
        return Task.CompletedTask;
    }

    private void OnMicrophoneData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        var silent = paused || flags.HasFlag(AudioClientBufferFlags.Silent);
        var invalidTime = flags.HasFlag(AudioClientBufferFlags.TimestampError);
        microphoneTrack?.Write(buffer, silent, qpcPosition, invalidTime);
    }

    private void OnSystemData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        var silent = paused || flags.HasFlag(AudioClientBufferFlags.Silent);
        var invalidTime = flags.HasFlag(AudioClientBufferFlags.TimestampError);
        systemTrack?.Write(buffer, silent, qpcPosition, invalidTime);
    }

    /// <summary>
    /// The process whose sound is the other side of the call: one of the call
    /// app's family playing outside its own tree when there is one, the app's
    /// oldest process with its tree otherwise. What was seen and what was taken
    /// is written beside the recording, so a call track that comes out silent
    /// says why.
    /// </summary>
    private static (int TargetId, string How) ChooseTarget(SessionHandle session, string processFamily)
    {
        IReadOnlyList<RenderSession> playing = [];
        try { playing = RenderSessions.Snapshot(); }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException) { }

        var outside = CallAudioTarget.OutsideTheTree(playing, processFamily);
        int targetId;
        string how;
        if (outside is not null)
        {
            targetId = outside.ProcessId;
            how = $"{outside.ProcessName} ({outside.ProcessId}): plays outside the {processFamily} tree";
        }
        else
        {
            var target = FindTargetProcess(processFamily)
                ?? throw new InvalidOperationException($"{processFamily} stopped before capture could start.");
            targetId = target.Id;
            how = $"{processFamily} ({target.Id}) with its process tree";
        }
        WriteDiagnostics(session, processFamily, how, playing);
        return (targetId, how);
    }

    private static void WriteDiagnostics(SessionHandle session, string processFamily, string how, IReadOnlyList<RenderSession> playing)
    {
        try
        {
            var report = new
            {
                call_app = processFamily,
                captured = how,
                playing = playing.Select(item => new
                {
                    process = item.ProcessName,
                    pid = item.ProcessId,
                    started_by = item.Ancestors.Take(4),
                    active = item.Active,
                    peak = Math.Round(item.Peak, 4),
                    of_the_call_app = CallAudioTarget.BelongsTo(item, CallAudioTarget.BaseName(processFamily)),
                    device = item.DeviceName,
                }),
            };
            File.WriteAllText(Path.Combine(session.Directory, "audio-sources.json"),
                System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Diagnostics only; the recording does not depend on them.
        }
    }

    private static Process? FindTargetProcess(string processFamily)
    {
        var name = Path.GetFileNameWithoutExtension(processFamily);
        return Process.GetProcessesByName(name).OrderBy(SafeStartTime).FirstOrDefault();
    }

    private static DateTime SafeStartTime(Process process)
    {
        try { return process.StartTime; }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { return DateTime.MaxValue; }
    }

    private async Task DisposeCaptureAsync()
    {
        running = false;
        callFromEndpoints = false;
        watchTimer?.Dispose();
        watchTimer = null;
        // A tick under way finishes before the loopbacks it uses go.
        lock (watchGate) { }
        if (microphone is not null)
        {
            microphone.DataAvailable -= OnMicrophoneData;
            await microphone.DisposeAsync();
        }
        if (system is not null)
        {
            system.DataAvailable -= OnSystemData;
            await system.DisposeAsync();
        }
        if (endpoints is not null)
        {
            await endpoints.DisposeAsync();
        }
        microphoneTrack?.Dispose();
        systemTrack?.Dispose();
        microphoneTrack = null;
        systemTrack = null;
        microphone = null;
        system = null;
        endpoints = null;
        watch = null;
        paused = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (microphone is not null || system is not null || endpoints is not null)
        {
            try
            {
                microphone?.StopRecording();
                system?.StopRecording();
            }
            finally
            {
                await DisposeCaptureAsync();
            }
        }
    }
}

/// <summary>
/// One track's WAV file, kept on the recording's timeline. Loopback capture sends
/// nothing at all while nothing plays, and a device change leaves a hole; either
/// way the missing time is written as silence, measured from the packet's own QPC
/// timestamp — from the moment the recording started, so both files begin at the
/// same instant and stay aligned even when a crash loses everything held in
/// memory. A single gap is padded up to a cap, so a clock that jumps cannot write
/// gigabytes of zeros.
/// </summary>
/// <remarks>
/// The WASAPI callback only copies the packet into a queue. Writing — the gaps
/// above all, which can be minutes of zeros — happens on a thread of its own, so
/// the capture thread never stalls and the audio after a gap is not lost to a
/// buffer overrun.
/// </remarks>
internal sealed class TrackWriter : IDisposable
{
    private static readonly long MaximumGap100ns = TimeSpan.FromMinutes(30).Ticks;
    private readonly Lock gate = new();
    private readonly WaveFileWriter writer;
    private readonly WaveFormat format;
    private readonly long origin100ns;
    private readonly byte[] zeros;
    private readonly System.Threading.Channels.Channel<Packet> packets =
        System.Threading.Channels.Channel.CreateUnbounded<Packet>(new() { SingleReader = true, SingleWriter = true });
    private readonly Task drain;
    private long framesWritten;
    private long lastFlush100ns;
    private bool closed;
    private readonly LevelMeter? meter;

    private readonly record struct Packet(byte[] Data, int Length, bool Silent, long At100ns);

    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>How many channels the device delivers; the file has one whenever they can be folded.</summary>
    private readonly int sourceChannels;

    /// <param name="format">What the device delivers. The file may hold less: see <see cref="Write"/>.</param>
    public TrackWriter(string path, WaveFormat format, long origin100ns)
    {
        sourceChannels = format.Channels;
        var floats = format.BitsPerSample == 32
            && (format.Encoding == WaveFormatEncoding.IeeeFloat
                || (format is WaveFormatExtensible extensible && extensible.SubFormat == IeeeFloatSubFormat));
        // Anything else — 16-bit devices, in practice none under WASAPI's
        // shared mode — is written as it comes.
        if (floats && sourceChannels > 1) format = WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, 1);
        else sourceChannels = 1;
        this.format = format;
        this.origin100ns = origin100ns;
        writer = new WaveFileWriter(path, format);
        // Only float tracks are measured, and shared-mode WASAPI delivers nothing else.
        if (IsFloat(format)) meter = new LevelMeter(format.SampleRate);
        zeros = new byte[Math.Max(format.BlockAlign, format.AverageBytesPerSecond / 10 / format.BlockAlign * format.BlockAlign)];
        drain = Task.Run(DrainAsync);
    }

    private static bool IsFloat(WaveFormat format) => format.BitsPerSample == 32 && format.Channels == 1
        && (format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format is WaveFormatExtensible extensible && extensible.SubFormat == IeeeFloatSubFormat));

    /// <summary>How loud the track has been so far; silent for a format that is not measured.</summary>
    public TrackLevels Levels => meter?.Snapshot() ?? TrackLevels.Silent;

    /// <summary>Always zero: every track starts at the recording's start, padded with silence until its first sound.</summary>
    public int OffsetMs => 0;

    public static long Now100ns() => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    /// <summary>Called on the capture thread: copies and queues, nothing more.</summary>
    /// <remarks>
    /// Only the one channel every reader of the track makes of it is kept, and
    /// made here exactly as <see cref="AudioPreprocessor"/> made it from the
    /// whole file: the mean of left and right for stereo, the first channel of
    /// a microphone array. The samples that reach transcription and the kept
    /// audio are the same bit for bit, and a four-channel array's half hour is
    /// 330 MB on disk instead of 1.3 GB.
    /// </remarks>
    public void Write(ReadOnlySpan<byte> buffer, bool silent, long qpc100ns, bool timestampError)
    {
        var length = sourceChannels == 1 ? buffer.Length : buffer.Length / (sourceChannels * sizeof(float)) * sizeof(float);
        var copy = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
        if (sourceChannels == 1) buffer.CopyTo(copy);
        else if (!silent)
        {
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer);
            var folded = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(copy.AsSpan(0, length));
            if (sourceChannels == 2)
                for (var frame = 0; frame < folded.Length; frame++) folded[frame] = source[2 * frame] * 0.5f + source[2 * frame + 1] * 0.5f;
            else
                for (var frame = 0; frame < folded.Length; frame++) folded[frame] = source[frame * sourceChannels];
        }
        var at = qpc100ns > 0 && !timestampError ? qpc100ns : Now100ns();
        packets.Writer.TryWrite(new Packet(copy, length, silent, at));
    }

    private async Task DrainAsync()
    {
        await foreach (var packet in packets.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                lock (gate) WritePacket(packet);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // A full disk or a closed file: the rest of this track is lost, and
                // the recording carries on with what was written.
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(packet.Data);
            }
        }
    }

    private void WritePacket(Packet packet)
    {
        var expected = (packet.At100ns - origin100ns) * format.SampleRate / 10_000_000;
        var missing = expected - framesWritten;
        // Anything under 50 ms is the ordinary jitter of packet timestamps.
        if (missing > format.SampleRate / 20)
        {
            // A track that begins late, a headset plugged in during the meeting,
            // rightly starts with as much silence as the recording is old.
            var limit = Math.Max(MaximumGap100ns, Now100ns() - origin100ns);
            var gap = Math.Min(missing, limit * format.SampleRate / 10_000_000);
            WriteSilence(gap * format.BlockAlign);
            meter?.AddSilence(gap);
            framesWritten += gap;
        }
        if (packet.Silent)
        {
            WriteSilence(packet.Length);
            meter?.AddSilence(packet.Length / format.BlockAlign);
        }
        else
        {
            writer.Write(packet.Data, 0, packet.Length);
            meter?.Add(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(packet.Data.AsSpan(0, packet.Length)), packet.At100ns);
        }
        framesWritten += packet.Length / format.BlockAlign;
        // Flush rewrites the header's lengths, so a crash leaves a file every
        // reader can open with all but the last few seconds in it.
        if (packet.At100ns - lastFlush100ns > TimeSpan.FromSeconds(5).Ticks)
        {
            writer.Flush();
            lastFlush100ns = packet.At100ns;
        }
    }

    /// <summary>How long a packet may take from the device to here; what is older and missing was silence.</summary>
    private static readonly long Patience100ns = TimeSpan.FromSeconds(2).Ticks;

    /// <summary>
    /// Writes the silence a device does not send packets for, up to two seconds
    /// ago, so that both files of a running call grow alike and can be
    /// transcribed while they do.
    /// </summary>
    public void CatchUp()
    {
        // Packets still waiting come first; they fill their own gaps.
        if (packets.Reader.TryPeek(out _)) return;
        lock (gate)
        {
            if (closed) return;
            var now = Now100ns();
            var missing = (now - Patience100ns - origin100ns) * format.SampleRate / 10_000_000 - framesWritten;
            if (missing < format.SampleRate) return;
            try
            {
                WriteSilence(missing * format.BlockAlign);
                writer.Flush();
            }
            catch (IOException) { return; }
            meter?.AddSilence(missing);
            framesWritten += missing;
            lastFlush100ns = now;
        }
    }

    private void WriteSilence(long bytes)
    {
        while (bytes > 0)
        {
            var piece = (int)Math.Min(bytes, zeros.Length);
            writer.Write(zeros, 0, piece);
            bytes -= piece;
        }
    }

    public void Dispose()
    {
        packets.Writer.TryComplete();
        drain.Wait(TimeSpan.FromSeconds(30));
        lock (gate)
        {
            closed = true;
            writer.Dispose();
        }
    }
}
