using System.Diagnostics;
using System.Runtime.InteropServices;
using Kritzel.Core.Recording;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Kritzel.App;

/// <summary>
/// Every process Windows is playing sound for right now, on every output
/// device, with the chain of processes that started it.
/// </summary>
internal static class RenderSessions
{
    public static IReadOnlyList<RenderSession> Snapshot()
    {
        var processes = ProcessTable();
        var sessions = new List<RenderSession>();
        using var devices = new MMDeviceEnumerator();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                var deviceId = device.ID;
                string? deviceName = null;
                try { deviceName = device.FriendlyName; }
                catch (COMException) { }
                var list = device.AudioSessionManager.Sessions;
                for (var index = 0; index < list.Count; index++)
                {
                    using var session = list[index];
                    var id = (int)session.GetProcessID;
                    if (id == 0 || id == Environment.ProcessId || !processes.TryGetValue(id, out var process)) continue;
                    if (IsOwnWebView(id, processes, Environment.ProcessId, StartedAt)) continue;
                    sessions.Add(new RenderSession(id, process.Name, Ancestors(id, processes),
                        session.State == AudioSessionState.AudioSessionStateActive,
                        session.AudioMeterInformation.MasterPeakValue, deviceId, deviceName));
                }
            }
        }
        return sessions;
    }

    /// <summary>
    /// Whether this is the browser in which kritzel shows the visible guest. The
    /// guest is muted, but its audio process is listed all the same, and for a
    /// call in Edge it would pass for the call: msedgewebview2 begins with msedge.
    /// The name alone decides nothing, because the new Teams plays its calls
    /// through a WebView2 of its own; it has to descend from kritzel.
    /// </summary>
    /// <param name="startedAt">
    /// When a process started, or null when Windows does not say. Windows gives
    /// the number of a process that ended to a new one, so that kritzel can bear
    /// the number of another app's parent; what is older than kritzel is not its.
    /// </param>
    internal static bool IsOwnWebView(int id, IReadOnlyDictionary<int, (string Name, int Parent)> processes, int own, Func<int, DateTime?> startedAt)
    {
        if (!processes.TryGetValue(id, out var process) || !process.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var seen = new HashSet<int> { id };
        while (process.Parent != own)
        {
            if (!seen.Add(process.Parent)) return false;
            id = process.Parent;
            if (!processes.TryGetValue(id, out process)) return false;
        }
        return startedAt(id) is not { } child || startedAt(own) is not { } parent || child >= parent;
    }

    private static DateTime? StartedAt(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static List<string> Ancestors(int id, Dictionary<int, (string Name, int Parent)> processes)
    {
        var chain = new List<string>();
        var seen = new HashSet<int> { id };
        // A parent id can outlive its process and be reused by another, which
        // could loop; the set ends it.
        while (processes.TryGetValue(id, out var process) && seen.Add(process.Parent) && processes.TryGetValue(process.Parent, out var parent))
        {
            chain.Add(parent.Name);
            id = process.Parent;
        }
        return chain;
    }

    /// <summary>Every process's name and parent, from one snapshot of the process list.</summary>
    internal static Dictionary<int, (string Name, int Parent)> ProcessTable()
    {
        var table = new Dictionary<int, (string, int)>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle) return table;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                table[(int)entry.ProcessId] = (entry.ExeFile, (int)entry.ParentProcessId);
        }
        finally { CloseHandle(snapshot); }
        return table;
    }

    private const uint SnapProcess = 0x2;
    private static readonly nint InvalidHandle = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
