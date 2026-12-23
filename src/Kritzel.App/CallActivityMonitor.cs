using System.Diagnostics;
using System.Runtime.InteropServices;
using Kritzel.Core.Recording;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Kritzel.App;

public sealed class CallActivityMonitor : IDisposable
{
    private const float SoundThreshold = 0.0025f;
    private static readonly TimeSpan LookAgain = TimeSpan.FromMinutes(1);
    private readonly MMDeviceEnumerator devices = new();
    private readonly MMDeviceNotificationClient changes;
    private volatile CallProcessMatcher matcher;
    private MMDevice[]? microphones;
    private MMDevice[]? speakers;
    private DateTime lookAgainAt;
    private volatile bool stale = true;
    private volatile string activeCapture = "not looked yet";

    public CallActivityMonitor(CallProcessMatcher matcher)
    {
        this.matcher = matcher;
        // Raised on the thread Windows reports them on: they only set a flag.
        changes = devices.CreateNotificationClient(useSynchronizationContext: false);
        changes.DeviceAdded += (_, _) => stale = true;
        changes.DeviceRemoved += (_, _) => stale = true;
        changes.DeviceStateChanged += (_, _) => stale = true;
    }

    /// <summary>Replaced when the lists of call apps change; takes effect on the next look.</summary>
    public CallProcessMatcher Matcher
    {
        get => matcher;
        set => matcher = value;
    }

    /// <remarks>
    /// This runs every second for as long as kritzel does, so the devices and
    /// their session managers are kept between looks instead of being asked
    /// for again each time: on a quiet computer asking was most of the work.
    /// Windows says when a device comes or goes, and the list is read afresh
    /// then, once a minute regardless, and after anything goes wrong — a
    /// headset that vanished a moment before its notice arrived.
    /// </remarks>
    public AudioObservation Observe(DateTimeOffset now)
    {
        var utc = DateTime.UtcNow;
        if (stale || utc >= lookAgainAt)
        {
            stale = false;
            lookAgainAt = utc + LookAgain;
            Forget();
        }
        try
        {
            return Look(now);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or InvalidOperationException)
        {
            Forget();
            return Look(now);
        }
    }

    private void Forget()
    {
        foreach (var device in microphones ?? []) device.Dispose();
        foreach (var device in speakers ?? []) device.Dispose();
        microphones = speakers = null;
    }

    private MMDevice[] Endpoints(DataFlow flow)
    {
        using var found = devices.EnumerateAudioEndPoints(flow, DeviceState.Active);
        return [.. found];
    }

    /// <summary>The device's sessions as they are now; the manager is the device's own and stays with it.</summary>
    private static SessionCollection Sessions(MMDevice device)
    {
        var manager = device.AudioSessionManager;
        manager.RefreshSessions();
        return manager.Sessions;
    }

    private AudioObservation Look(DateTimeOffset now)
    {
        string? owner = null;
        var holders = new List<string>();
        var capturing = new List<string>();
        var microphoneHasSound = false;
        foreach (var device in microphones ??= Endpoints(DataFlow.Capture))
        {
            var sessions = Sessions(device);
            for (var index = 0; index < sessions.Count; index++)
            {
                using var session = sessions[index];
                if (session.State != AudioSessionState.AudioSessionStateActive)
                {
                    continue;
                }

                var processId = session.GetProcessID;
                var processName = ProcessName(processId);
                capturing.Add(processId == (uint)Environment.ProcessId ? $"kritzel itself ({processId})" : $"{processName ?? "?"} ({processId})");
                var matched = processName is null ? null : matcher.Match(processName);
                if (matched is null)
                {
                    continue;
                }

                owner ??= matched;
                if (!holders.Contains(matched, StringComparer.OrdinalIgnoreCase)) holders.Add(matched);
                microphoneHasSound |= session.AudioMeterInformation.MasterPeakValue > SoundThreshold;
            }
        }
        activeCapture = capturing.Count == 0 ? "none" : string.Join(", ", capturing);

        var callAudioHasSound = owner is not null && RenderSessionHasSound(owner);
        return new AudioObservation(
            now,
            owner is not null,
            owner,
            microphoneHasSound,
            callAudioHasSound,
            holders);
    }

    /// <summary>
    /// What Windows says about the microphone, in one line for the trace in the
    /// session folder: every process with a running capture session at the last
    /// look, and which apps the privacy settings list as using the microphone now.
    /// The second comes from another part of Windows than the first, so where the
    /// two disagree the trace shows it.
    /// </summary>
    public string DescribeMicrophoneUse() =>
        $"capturing at the last look: {activeCapture} | in use per privacy settings: {ConsentInUse()}";

    private static string ConsentInUse()
    {
        const string store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        var inUse = new List<string>();
        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(store);
            if (root is null) return "unknown";
            CollectInUse(root, inUse);
            using var unpackaged = root.OpenSubKey("NonPackaged");
            if (unpackaged is not null) CollectInUse(unpackaged, inUse);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return "unknown";
        }
        return inUse.Count == 0 ? "none" : string.Join(", ", inUse);
    }

    /// <summary>
    /// An app counts as using the microphone while its last start is later than
    /// its last stop; Windows writes a stop of zero while the use is going on.
    /// </summary>
    private static void CollectInUse(Microsoft.Win32.RegistryKey parent, List<string> inUse)
    {
        foreach (var name in parent.GetSubKeyNames())
        {
            if (name == "NonPackaged") continue;
            using var app = parent.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is not long started || started == 0) continue;
            var stopped = app.GetValue("LastUsedTimeStop") as long? ?? 0;
            if (stopped >= started) continue;
            // Unpackaged apps are keyed by their path with # for each backslash.
            inUse.Add(name.Contains('#') ? name[(name.LastIndexOf('#') + 1)..] : name);
        }
    }

    private bool RenderSessionHasSound(string owner)
    {
        foreach (var device in speakers ??= Endpoints(DataFlow.Render))
        {
            var sessions = Sessions(device);
            for (var index = 0; index < sessions.Count; index++)
            {
                using var session = sessions[index];
                var processName = ProcessName(session.GetProcessID);
                // The call may be heard from a media process of the app's
                // own family rather than the app — ms-teams_modulehost for
                // ms-teams — and silence there is no reason to stop.
                if (processName is not null
                    && (string.Equals(matcher.Match(processName), owner, StringComparison.OrdinalIgnoreCase)
                        || CallAudioTarget.BaseName(processName).StartsWith(CallAudioTarget.BaseName(owner), StringComparison.OrdinalIgnoreCase))
                    && session.AudioMeterInformation.MasterPeakValue > SoundThreshold)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string? ProcessName(uint processId)
    {
        if (processId == 0 || processId == (uint)Environment.ProcessId) return null;
        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            return process.ProcessName + ".exe";
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        changes.Dispose();
        Forget();
        devices.Dispose();
    }
}
