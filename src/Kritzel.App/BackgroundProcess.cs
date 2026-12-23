using System.Diagnostics;
using System.IO;

namespace Kritzel.App;

/// <summary>
/// How kritzel starts the programs it works with in the background: the local
/// transcriber, claude and codex, Windows PowerShell for OneNote and the live
/// decoder. None of them may put a window or a console on the screen, not even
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
}
