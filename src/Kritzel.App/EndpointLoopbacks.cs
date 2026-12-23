using System.IO;
using System.Runtime.InteropServices;
using Kritzel.Core.Recording;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Kritzel.App;

internal delegate void EndpointAudioHandler(ReadOnlySpan<byte> data, WaveFormat format, bool silent, long qpcPosition, bool invalidTime);

/// <summary>
/// A loopback of every output device the call could be heard on, each into a
/// file of its own beside the call app's track: the default device for media,
/// the default device for calls, and every device the call app has a sound
/// session on. On the test laptop the defaults were a monitor's speakers while
/// Teams played the call on the laptop's own, so the defaults alone would have
/// missed the call as surely as the app's own track did.
/// </summary>
/// <remarks>
/// <see cref="Refresh"/> looks at the devices again, so a headset plugged in or
/// made the default during the call is recorded from then on. A device that is
/// recorded already keeps its file; one that went away and came back starts a
/// new one. Every file starts at the recording's start, padded with silence, so
/// they can be mixed without any offsets.
/// </remarks>
internal sealed class EndpointLoopbacks(string directory, long origin100ns, string? processFamily, Func<bool> paused) : IAsyncDisposable
{
    private sealed class Track(string name, string deviceId, string? deviceName, MMDevice device, WasapiRecorder recorder, TrackWriter writer)
    {
        public string Name { get; } = name;
        public string DeviceId { get; } = deviceId;
        public string? DeviceName { get; } = deviceName;
        public MMDevice Device { get; } = device;
        public WasapiRecorder Recorder { get; } = recorder;
        public TrackWriter Writer { get; } = writer;
        public HashSet<string> Roles { get; } = new(StringComparer.Ordinal);
        public volatile bool Ended;
    }

    private readonly Lock gate = new();
    private readonly List<Track> tracks = [];
    private MMDeviceEnumerator? devices;
    private volatile Track? live;
    private bool disposed;

    /// <summary>Packets of the device that live recognition hears while <see cref="ForwardLive"/> is set.</summary>
    public event EndpointAudioHandler? DataAvailable;

    /// <summary>Set by the live check while the call is taken from the devices rather than the app.</summary>
    public bool ForwardLive { get; set; }

    public int Count
    {
        get { lock (gate) return tracks.Count; }
    }

    public void Refresh()
    {
        lock (gate)
        {
            if (disposed) return;
            devices ??= new MMDeviceEnumerator();
            var wanted = new Dictionary<string, (string? Name, HashSet<string> Roles)>(StringComparer.Ordinal);
            void Want(string id, string? name, string role)
            {
                if (!wanted.TryGetValue(id, out var entry)) wanted[id] = entry = (name, new HashSet<string>(StringComparer.Ordinal));
                entry.Roles.Add(role);
            }
            foreach (var (role, windowsRole) in new[] { ("default", Role.Multimedia), ("communications", Role.Communications) })
            {
                try
                {
                    if (!devices.HasDefaultAudioEndpoint(DataFlow.Render, windowsRole)) continue;
                    using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, windowsRole);
                    Want(device.ID, SafeName(device), role);
                }
                catch (COMException) { }
            }
            IReadOnlyList<RenderSession> playing = [];
            try { playing = RenderSessions.Snapshot(); }
            catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException) { }
            var family = processFamily is null ? "" : CallAudioTarget.BaseName(processFamily);
            foreach (var session in playing)
            {
                if (session.DeviceId is null) continue;
                if (family.Length > 0 && CallAudioTarget.BelongsTo(session, family)) Want(session.DeviceId, session.DeviceName, "call app");
                else if (family.Length == 0 && session.Active) Want(session.DeviceId, session.DeviceName, "playing");
            }

            foreach (var (id, (name, roles)) in wanted)
            {
                var current = tracks.FirstOrDefault(track => track.DeviceId == id && !track.Ended);
                current ??= TryStart(id, name);
                if (current is not null) current.Roles.UnionWith(roles);
            }
            ChooseLive();
        }
    }

    private Track? TryStart(string id, string? name)
    {
        MMDevice? device = null;
        WasapiRecorder? recorder = null;
        try
        {
            device = devices!.GetDevice(id);
            recorder = new WasapiRecorderBuilder().WithDevice(device).WithLoopbackCapture().Build();
            var trackName = $"endpoint-{tracks.Count + 1}";
            var writer = new TrackWriter(Path.Combine(directory, trackName + ".wav"), recorder.WaveFormat, origin100ns);
            var track = new Track(trackName, id, name ?? SafeName(device), device, recorder, writer);
            var format = recorder.WaveFormat;
            recorder.DataAvailable += (buffer, flags, _, qpc) =>
            {
                var silent = paused() || flags.HasFlag(AudioClientBufferFlags.Silent);
                var invalidTime = flags.HasFlag(AudioClientBufferFlags.TimestampError);
                writer.Write(buffer, silent, qpc, invalidTime);
                if (ForwardLive && ReferenceEquals(live, track)) DataAvailable?.Invoke(buffer, format, silent, qpc, invalidTime);
            };
            // A device pulled out ends its track; the next look starts a new one
            // if it comes back.
            recorder.RecordingStopped += (_, args) => { if (args.Exception is not null) track.Ended = true; };
            recorder.StartRecording();
            tracks.Add(track);
            return track;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            // A device that cannot be recorded is left out; the others still are.
            recorder?.Dispose();
            device?.Dispose();
            return null;
        }
    }

    /// <summary>The device live recognition hears: the one with the most recent sound, among those of the call app first.</summary>
    private void ChooseLive()
    {
        var preferred = Preferred(tracks.Select(track => (track, levels: track.Writer.Levels)).ToList());
        live = preferred.OrderByDescending(item => item.levels.LastActive100ns).Select(item => item.track).FirstOrDefault();
    }

    private static List<(Track track, TrackLevels levels)> Preferred(List<(Track track, TrackLevels levels)> all)
    {
        var call = all.Where(item => item.track.Roles.Contains("call app")).ToList();
        return call.Count > 0 ? call : all;
    }

    /// <summary>
    /// The devices' levels as one, for the live check: the devices the call app
    /// plays on when there are any, every device otherwise, so music on another
    /// device does not count as the call.
    /// </summary>
    public TrackLevels Combined()
    {
        lock (gate)
        {
            var levels = Preferred(tracks.Select(track => (track, levels: track.Writer.Levels)).ToList()).Select(item => item.levels).ToList();
            if (levels.Count == 0) return TrackLevels.Silent;
            return new TrackLevels(levels.Max(item => item.Peak), levels.Max(item => item.Rms), levels.Max(item => item.ActiveSeconds),
                levels.Max(item => item.Seconds), levels.Max(item => item.LastActive100ns));
        }
    }

    /// <summary>Every device recorded, with its levels; read after <see cref="DisposeAsync"/> for the final ones.</summary>
    public IReadOnlyList<(EndpointTrack Track, string Path, IReadOnlyCollection<string> Roles)> Tracks()
    {
        lock (gate)
        {
            return tracks.Select(track => (new EndpointTrack(track.Name, track.DeviceName, track.Roles.Contains("call app"), track.Writer.Levels),
                Path.Combine(directory, track.Name + ".wav"), (IReadOnlyCollection<string>)track.Roles.ToList())).ToList();
        }
    }

    private static string? SafeName(MMDevice device)
    {
        try { return device.FriendlyName; }
        catch (COMException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        List<Track> stopping;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            stopping = [.. tracks];
        }
        foreach (var track in stopping)
        {
            try { track.Recorder.StopRecording(); }
            catch (COMException) { }
            await track.Recorder.DisposeAsync();
            track.Writer.Dispose();
            track.Device.Dispose();
        }
        devices?.Dispose();
    }
}
