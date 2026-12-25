using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;

namespace Kritzel.App;

/// <summary>
/// The title bar as part of the window. Windows draws its own in one opaque
/// colour, which over glass always looked like a strip put on top: the body
/// lets the desktop through and the strip does not. So the window's surface
/// reaches up to its edge and carries the icon, the title and the buttons,
/// from the template Brand.Window. Everything else stays Windows' own: the
/// borders, moving, snapping, double-click and the layouts on the maximize button.
/// </summary>
internal static class WindowFrame
{
    public const double Height = 32;

    private const int NcCalcSize = 0x83;
    private const int NcHitTest = 0x84;
    private const int NcMouseMove = 0xA0;
    private const int NcLeftDown = 0xA1;
    private const int NcLeftUp = 0xA2;
    private const int NcLeftDoubleClick = 0xA3;
    private const int NcRightUp = 0xA5;
    private const int NcMouseLeave = 0x2A2;
    private const int MouseMove = 0x200;
    private const int StyleChanging = 0x7C;
    private const int SystemCommand = 0x112;
    private const int KeyMenu = 0xF100;
    private const int StyleIndex = -16;
    private const int SystemMenuStyle = 0x80000;
    private const int HitClient = 1;
    private const int HitCaption = 2;
    private const int HitMaximize = 9;
    private const int HitTop = 12;

    /// <summary>The window whose menu is open, while it is.</summary>
    [ThreadStatic] private static nint menuOf;

    public static void Apply(Window window)
    {
        window.SetResourceReference(Control.TemplateProperty, "Brand.Window");
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => window.WindowState = WindowState.Minimized));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => window.Close()));
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            HwndSource.FromHwnd(handle)!.AddHook((nint source, int message, nint word, nint data, ref bool handled) =>
                Answer(window, source, message, word, data, ref handled));
            // Without it Windows draws no buttons of its own, which shone through
            // the glass beside ours.
            SetWindowLong(handle, StyleIndex, GetWindowLong(handle, StyleIndex) & ~SystemMenuStyle);
            // Windows measured the frame before there was anybody to answer.
            SetWindowPos(handle, 0, 0, 0, 0, 0, 0x37 /* no move, size, order or activation; the frame changed */);
        };
        window.Loaded += (_, _) => Name(window);
        window.Activated += (_, _) => Name(window);
    }

    /// <summary>
    /// A small window of one size that is itself a card, with corners that run
    /// beside those of the cards in it, a smooth edge and its own shadow. Windows
    /// has one radius for its windows; this one is drawn by kritzel to the edge.
    /// </summary>
    public static void ApplyRound(Window window)
    {
        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = true;
        window.SetResourceReference(Control.BackgroundProperty, Brand.WindowSolid);
        window.SetResourceReference(Control.ForegroundProperty, Brand.Text);
        window.SetResourceReference(Control.TemplateProperty, "Brand.RoundWindow");
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => window.WindowState = WindowState.Minimized));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => window.Close()));
        window.MouseLeftButtonDown += (_, args) =>
        {
            if (args.ButtonState == MouseButtonState.Pressed && window.Template?.FindName("TitleBar", window) is FrameworkElement bar
                && new Rect(bar.RenderSize).Contains(args.GetPosition(bar))) window.DragMove();
        };
        window.Loaded += (_, _) => Name(window);
        window.Activated += (_, _) => Name(window);
    }

    /// <summary>The buttons are signs; a screen reader gets their words, in the language of the moment.</summary>
    private static void Name(Window window)
    {
        void Say(string part, string name) { if (Part(window, part) is { } button) AutomationProperties.SetName(button, name); }
        Say("Minimize", T("Minimize", "Minimieren"));
        Say("Maximize", window.WindowState == WindowState.Maximized ? T("Restore", "Verkleinern") : T("Maximize", "Maximieren"));
        Say("Close", T("Close", "Schließen"));
    }

    private static Button? Part(Window window, string name) => window.Template?.FindName(name, window) as Button;

    private static nint Answer(Window window, nint handle, int message, nint word, nint data, ref bool handled)
    {
        switch (message)
        {
            case NcCalcSize when word != 0:
                // Windows' own frame on three sides; at the top the surface begins
                // where the window does. Maximized, a window reaches past the
                // screen by its border, and only there is that left out.
                var top = Marshal.ReadInt32(data, 4);
                DefWindowProc(handle, message, word, data);
                Marshal.WriteInt32(data, 4, IsZoomed(handle) ? top + Border(handle) : top);
                handled = true;
                return 0;
            case NcHitTest:
                var found = DefWindowProc(handle, message, word, data);
                handled = true;
                return found == HitClient ? Hit(window, handle, data) : found;
            // The maximize button is Windows' for the sake of the snap layouts it
            // shows above it, so its pointer never reaches WPF.
            case NcMouseMove when word == HitMaximize:
                Press(window, Mouse.LeftButton == MouseButtonState.Pressed && Part(window, "Maximize")?.Tag is "down" ? "down" : "over");
                var track = new Track { Size = Marshal.SizeOf<Track>(), Flags = 0x12 /* leaving, outside the client area */, Window = handle };
                TrackMouseEvent(ref track);
                break;
            case NcLeftDown or NcLeftDoubleClick when word == HitMaximize:
                Press(window, "down");
                handled = true;
                break;
            case NcLeftUp when word == HitMaximize:
                if (Part(window, "Maximize")?.Tag is "down")
                    window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                Press(window, null);
                handled = true;
                break;
            case NcMouseMove or NcMouseLeave or MouseMove:
                Press(window, null);
                break;
            case NcRightUp when word == HitCaption:
                ShowMenu(window, handle, window.PointFromScreen(Point(data)));
                handled = true;
                break;
            case SystemCommand when (word & 0xFFF0) == KeyMenu && data == ' ':
                ShowMenu(window, handle, new Point(0, Height));
                handled = true;
                break;
            // WPF writes the whole style again when a window changes how it may be sized.
            case StyleChanging when word == StyleIndex && menuOf != handle:
                Marshal.WriteInt32(data, 4, Marshal.ReadInt32(data, 4) & ~SystemMenuStyle);
                break;
        }
        return 0;
    }

    /// <summary>
    /// Windows' menu for a window: Alt+Space, or a right click on the title bar.
    /// It is there only with the style taken away above, which comes back for as
    /// long as the menu is open.
    /// </summary>
    private static void ShowMenu(Window window, nint handle, Point at)
    {
        if (PresentationSource.FromVisual(window)?.CompositionTarget is not { } target) return;
        menuOf = handle;
        try
        {
            SetWindowLong(handle, StyleIndex, GetWindowLong(handle, StyleIndex) | SystemMenuStyle);
            SystemCommands.ShowSystemMenu(window, target.TransformFromDevice.Transform(window.PointToScreen(at)));
        }
        finally
        {
            menuOf = 0;
            SetWindowLong(handle, StyleIndex, GetWindowLong(handle, StyleIndex) & ~SystemMenuStyle);
        }
    }

    private static int Hit(Window window, nint handle, nint data)
    {
        if (PresentationSource.FromVisual(window) is null) return HitClient;
        var at = window.PointFromScreen(Point(data));
        if (at.Y >= Height) return HitClient;
        foreach (var name in new[] { "Minimize", "Maximize", "Close" })
            if (Part(window, name) is { IsVisible: true } button && new Rect(button.RenderSize).Contains(window.TranslatePoint(at, button)))
                return name == "Maximize" ? HitMaximize : HitClient;
        var edge = Border(handle) / PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice.M22;
        return at.Y < edge && window.WindowState == WindowState.Normal && window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip
            ? HitTop : HitCaption;
    }

    private static void Press(Window window, string? state)
    {
        if (Part(window, "Maximize") is { } button && !Equals(button.Tag, state)) button.Tag = state;
    }

    private static Point Point(nint data) => new((short)((long)data & 0xFFFF), (short)(((long)data >> 16) & 0xFFFF));

    /// <summary>How far a window's border reaches, in the pixels of the screen it is on.</summary>
    private static int Border(nint handle)
    {
        var dpi = GetDpiForWindow(handle);
        return GetSystemMetricsForDpi(33 /* SM_CYSIZEFRAME */, dpi) + GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, dpi);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Track
    {
        public int Size, Flags;
        public nint Window;
        public int Hover;
    }

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint window, int message, nint word, nint data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref Track track);
}
