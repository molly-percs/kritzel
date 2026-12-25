using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Kritzel.App;

/// <summary>
/// How kritzel starts the programs it works with in the background: its own
/// speech worker, claude and codex, and Windows PowerShell for OneNote. None of them may put a window or a console on the screen, not even
/// for the moment it takes to start, because the person is in a meeting.
/// </summary>
internal static class BackgroundProcess
{
    /// <summary>
    /// A start that shows nothing. Without the shell, Windows creates the process
    /// itself, and <c>CreateNoWindow</c> becomes CREATE_NO_WINDOW: a console
    /// program gets a console that is never drawn. Whatever it starts in turn —
    /// cmd.exe behind an npm .cmd shim, node behind that, git behind claude —
    /// inherits that invisible console instead of opening one of its own, so no
    /// grandchild flashes either. The hidden window style is passed on to the
    /// process as its first show command, which covers a program that opens a
    /// window anyway.
    /// </summary>
    public static ProcessStartInfo StartInfo(string executable, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>Windows PowerShell from the system folder, so no other powershell.exe on PATH is picked up.</summary>
    public static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>
    /// The switches every PowerShell kritzel starts is given: no profile, which
    /// could print, prompt or open something of its own; no prompts, which would
    /// wait for an answer nobody can see; a hidden window, should one exist; and
    /// the execution policy bypassed for this one process only, which changes no
    /// setting on the computer.
    /// </summary>
    public static IReadOnlyList<string> PowerShellSwitches { get; } =
        ["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass"];

    /// <summary>
    /// Puts a process behind everything else on the computer, or lets it work at
    /// full speed again. Behind means idle priority and Windows' efficiency mode
    /// (EcoQoS): the cores that need little power, at low clocks. It changes how
    /// fast the work is done, never its result.
    /// </summary>
    public static void Yield(Process process, bool behind)
    {
        try
        {
            process.PriorityClass = behind ? ProcessPriorityClass.Idle : ProcessPriorityClass.BelowNormal;
            SavePower(process, behind);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Windows' efficiency mode alone, for a process that may be slow but must keep its turn, as one in a call has to.</summary>
    public static void SavePower(Process process, bool save)
    {
        try
        {
            var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = save ? ExecutionSpeed : 0 };
            SetProcessInformation(process.Handle, PowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private const int PowerThrottling = 4;
    private const uint ExecutionSpeed = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(nint process, int informationClass, ref PowerThrottlingState information, uint size);
}
