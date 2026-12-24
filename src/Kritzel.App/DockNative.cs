using System.Runtime.InteropServices;

namespace Kritzel.App;

/// <summary>What the bar and its drop zones have to ask Windows itself, because WPF has no word for it.</summary>
internal static class DockNative
{
    private const uint ExcludedFromCapture = 0x11;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X, Y;
    }

    /// <summary>A window on the screen, in the screen's own pixels.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Frame
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>
    /// A window without a taskbar button still turns up in Alt+Tab unless Windows
    /// is told it is a tool window; and one that is not to take the keyboard on a
    /// click is told so too.
    /// </summary>
    /// <param name="clickThrough">Clicks go to whatever is behind the window.</param>
    public static void KeepOutOfTheWay(nint window, bool clickThrough = false)
    {
        const int extendedStyle = -20;
        const long toolWindow = 0x80;
        const long noActivate = 0x08000000;
        const long transparent = 0x20;
        SetWindowLongPtr(window, extendedStyle,
            new nint(GetWindowLongPtr(window, extendedStyle).ToInt64() | toolWindow | noActivate | (clickThrough ? transparent : 0)));
    }

    /// <summary>
    /// Leaves the window out of screen sharing, recordings of the screen and
    /// screenshots, or lets it back in. False, with the reason in the last error,
    /// on a Windows before 10 2004, which knows no exclusion.
    /// </summary>
    public static bool HideFromCapture(nint window, bool hide) => SetWindowDisplayAffinity(window, hide ? ExcludedFromCapture : 0);

    public static bool IsHiddenFromCapture(nint window) =>
        window != 0 && GetWindowDisplayAffinity(window, out var affinity) && affinity == ExcludedFromCapture;

    /// <summary>Position and size in one move, which leaves the keyboard and the order of the windows alone.</summary>
    public static void Place(nint window, int x, int y, int width, int height)
    {
        const uint noZOrder = 0x0004;
        const uint noActivate = 0x0010;
        const uint noOwnerZOrder = 0x0200;
        SetWindowPos(window, 0, x, y, width, height, noZOrder | noActivate | noOwnerZOrder);
    }

    /// <summary>Whether the main mouse button is down now, whichever physical button that is.</summary>
    public static bool MainButtonDown()
    {
        const int swapped = 23;
        const int left = 0x01;
        const int right = 0x02;
        return IsDown(GetSystemMetrics(swapped) != 0 ? right : left);
    }

    public static bool EscapeDown() => IsDown(0x1B);

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(nint window, out Frame frame);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
