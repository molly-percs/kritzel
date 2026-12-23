using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace Kritzel.App;

/// <summary>
/// How loud it is right now on the default microphone and on every output device,
/// about thirty times a second: what the bars at the screen edge move with. It
/// reads the meters Windows keeps for every endpoint anyway — the same ones
/// <see cref="CallActivityMonitor"/> reads per app — so it opens no stream and
/// takes nothing from the recording.
/// </summary>
/// <remarks>
/// Every output device is read, not only the default one: on the test laptop
/// the default was a monitor's speakers while Teams played the call on the
/// laptop's own, and the bars stood still through the whole call.
/// </remarks>
/// <remarks>
/// It runs only between <see cref="Start"/> and <see cref="Stop"/>, on a timer
/// thread of its own; the bars read <see cref="Peak"/> whenever they draw. The
/// default devices are looked up again every two seconds and after any error,
/// so a headset plugged in mid-meeting moves the bars from then on, and one
/// pulled out leaves them at rest instead of throwing.
/// </remarks>
internal sealed class AudioLevels : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(2);

    private readonly object gate = new();
    private readonly Timer timer;
    private MMDeviceEnumerator? devices;
    private MMDevice? microphone;
    private MMDevice?[] speakers = [];
    private DateTime nextCheck;
    private int busy;
    private bool running;
    private bool disposed;
    private double peak;

    public AudioLevels() => timer = new Timer(_ => Sample(), null, Timeout.Infinite, Timeout.Infinite);

    /// <summary>The louder of the two endpoints' peaks since the last sample, 0 to 1.</summary>
    public double Peak => Volatile.Read(ref peak);

    public void Start()
    {
        lock (gate)
        {
            if (running || disposed) return;
            running = true;
            nextCheck = DateTime.MinValue;
            timer.Change(TimeSpan.Zero, Interval);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (!running) return;
            running = false;
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            Volatile.Write(ref peak, 0);
        }
    }

    private void Sample()
    {
        // A tick that comes while the last is still in a COM call is skipped,
        // not queued behind it.
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try
        {
            lock (gate)
            {
                if (!running) return;
                var now = DateTime.UtcNow;
                if (now >= nextCheck)
                {
                    nextCheck = now + Recheck;
                    Reacquire();
                }
                var loudest = Read(ref microphone);
                for (var index = 0; index < speakers.Length; index++) loudest = Math.Max(loudest, Read(ref speakers[index]));
                Volatile.Write(ref peak, loudest);
            }
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    /// <summary>The device's meter, or 0 when the device is gone — and then it is let go, to be looked up again.</summary>
    private double Read(ref MMDevice? device)
    {
        if (device is null) return 0;
        try { return device.AudioMeterInformation.MasterPeakValue; }
        catch (Exception exception) when (exception is COMException or InvalidCastException or ObjectDisposedException)
        {
            device.Dispose();
            device = null;
            nextCheck = DateTime.MinValue;
            return 0;
        }
    }

    private void Reacquire()
    {
        try
        {
            devices ??= new MMDeviceEnumerator();
            Replace(ref microphone, DataFlow.Capture);
            ReplaceSpeakers();
        }
        catch (COMException)
        {
            // No audio service, or none yet: the bars rest, and the next check tries again.
        }
    }

    /// <summary>Every active output device, read afresh: a headset plugged in mid-meeting moves the bars from then on.</summary>
    private void ReplaceSpeakers()
    {
        using var found = devices!.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var fresh = found.ToArray();
        foreach (var device in speakers) device?.Dispose();
        speakers = fresh;
    }

    private void Replace(ref MMDevice? current, DataFlow flow)
    {
        MMDevice? fresh = null;
        if (devices!.HasDefaultAudioEndpoint(flow, Role.Communications)) fresh = devices.GetDefaultAudioEndpoint(flow, Role.Communications);
        else if (devices.HasDefaultAudioEndpoint(flow, Role.Multimedia)) fresh = devices.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        if (fresh is not null && current is not null && fresh.ID == current.ID)
        {
            fresh.Dispose();
            return;
        }
        current?.Dispose();
        current = fresh;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            running = false;
            timer.Dispose();
            microphone?.Dispose();
            foreach (var device in speakers) device?.Dispose();
            devices?.Dispose();
            microphone = null;
            speakers = [];
            devices = null;
        }
    }
}
