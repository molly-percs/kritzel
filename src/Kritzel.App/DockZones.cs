using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Kritzel.Core.Dock;

namespace Kritzel.App;

/// <summary>
/// The three places the bar can be dropped, shown while it is dragged: the whole
/// left edge, the whole right edge and the whole bottom edge of the work area,
/// each as a navy band that turns magenta while the bar is over it.
/// </summary>
/// <remarks>
/// <para>
/// One thin window per edge rather than one window over the work area: a
/// layered window is composed from a full picture of it whenever it changes,
/// and a screen-sized one would make the drag itself heavy. The strips are
/// click-through, never take the keyboard, stay out of the taskbar and Alt+Tab
/// and, like the bar, out of screen capture when that is switched on — a drop
/// target is as much nobody else's business as the bar.
/// </para>
/// <para>
/// They fade in when a drag detaches the bar and out when it ends, and the one
/// the bar is over eases to full strength, on the same critically damped
/// springs as the bar; the frames of the bar drive them.
/// </para>
/// </remarks>
internal sealed class DockZones
{
    private readonly ZoneStrip[] strips = DockGeometry.Edges.Select(edge => new ZoneStrip(edge)).ToArray();
    private Spring visible = new(0, 0.18) { Tolerance = 0.004 };
    private bool on;
    private DockEdge? hot;

    /// <summary>Whether the zones are wanted on screen: shown by a drag, gone with it.</summary>
    public bool Visible => on;

    /// <summary>The zone the bar is over, brightened; none when it is over no zone.</summary>
    public DockEdge? Hot
    {
        get => hot;
        set => hot = value;
    }

    /// <summary>Whether anything is still fading, so the bar's frames keep coming.</summary>
    public bool Busy
    {
        get
        {
            if (!on && visible.IsSettled && visible.Value == 0) return false;
            return !visible.IsSettled || strips.Any(strip => !strip.Settled(hot));
        }
    }

    public ZoneStrip Strip(DockEdge edge) => strips[(int)edge];

    public void Show(DockBox area, bool hideFromCapture)
    {
        foreach (var strip in strips) strip.Place(DockGeometry.Zone(strip.Edge, area), hideFromCapture);
        on = true;
        visible.Target = 1;
        foreach (var strip in strips) strip.Reveal();
    }

    public void Hide()
    {
        on = false;
        hot = null;
        visible.Target = 0;
    }

    public void Capture(bool hideFromCapture)
    {
        foreach (var strip in strips) strip.HideFromCapture = hideFromCapture;
    }

    /// <summary>One frame of fading; a hidden zone that has faded out goes off the screen.</summary>
    public void Step(double seconds)
    {
        if (!on && visible.IsSettled && visible.Value == 0) return;
        if (!SystemParameters.ClientAreaAnimation)
        {
            visible.Snap(visible.Target);
            foreach (var strip in strips) strip.Snap(visible.Value, hot);
        }
        else
        {
            visible.Step(Math.Min(seconds, 1 / 30.0));
            foreach (var strip in strips) strip.Step(Math.Min(seconds, 1 / 30.0), visible.Value, hot);
        }
        if (!on && visible.IsSettled)
        {
            visible.Snap(0);
            foreach (var strip in strips) strip.Conceal();
        }
    }

    /// <summary>Takes the strips off at once, without fading: the bar is closing.</summary>
    public void Close()
    {
        on = false;
        foreach (var strip in strips) strip.Close();
    }
}

/// <summary>
/// One drop zone: a band in the bar's own navy along an edge of the work area,
/// with a white line where it ends, that turns magenta while the bar is over it.
/// </summary>
/// <remarks>
/// The pale glow the zones were first drawn as was hard to make out on a light
/// desktop and said little about where the bar could go. A band of navy reads
/// on a white page, its white line on a dark one, and the magenta of the one
/// zone the bar would drop onto is unlike both and unlike anything behind it.
/// </remarks>
internal sealed class ZoneStrip : Window
{
    private readonly Border resting;
    private readonly Border lit;
    private Spring heat = new(0, 0.16) { Tolerance = 0.004 };
    private bool hideFromCapture;
    private bool closed;

    public ZoneStrip(DockEdge edge)
    {
        Edge = edge;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Strongest at the screen's edge and still plainly there where it ends,
        // so the whole depth of the zone shows and not only a glow at the edge.
        resting = Band(Brand.Navy, 0xD0, Brand.Indigo, 0x8C, line: 0xD9, lineWidth: 1.5);
        lit = Band(Brand.Magenta, 0xF0, Brand.Magenta, 0xB8, line: 0xFF, lineWidth: 2);
        lit.Opacity = 0;
        var grid = new Grid();
        // The bottom zone runs the whole width, so the side zones stop above
        // it: drawn over each other, the two bands made a darker square in
        // each bottom corner that looked like a fourth and fifth place to drop.
        if (edge != DockEdge.Bottom) grid.Margin = new Thickness(0, 0, 0, DockGeometry.ZoneThickness);
        grid.Children.Add(resting);
        grid.Children.Add(lit);
        Content = grid;
        Opacity = 0;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20;
            const long toolWindow = 0x80;
            const long noActivate = 0x08000000;
            const long transparent = 0x20;
            SetWindowLongPtr(handle, extendedStyle, new nint(GetWindowLongPtr(handle, extendedStyle).ToInt64() | toolWindow | noActivate | transparent));
            ApplyCapture();
        };
    }

    public DockEdge Edge { get; }

    /// <summary>Where the strip stands on the screen: for the tests.</summary>
    public Rect Bounds => new(Left, Top, Width, Height);

    /// <summary>How bright the strip is as a whole, 0 to 1, and how far it is lit as the bar's target: for the tests.</summary>
    public double Level => Opacity;

    public double Heat => heat.Value;

    public bool HideFromCapture
    {
        get => hideFromCapture;
        set
        {
            hideFromCapture = value;
            ApplyCapture();
        }
    }

    /// <summary>Whether Windows leaves the strip out of screen captures now: for the tests.</summary>
    public bool IsExcludedFromCapture
    {
        get
        {
            var handle = new WindowInteropHelper(this).Handle;
            return handle != 0 && GetWindowDisplayAffinity(handle, out var affinity) && affinity == 0x11;
        }
    }

    public void Place(DockBox box, bool hide)
    {
        hideFromCapture = hide;
        Left = box.Left;
        Top = box.Top;
        Width = box.Width;
        Height = box.Height;
    }

    public void Reveal()
    {
        if (closed || IsVisible) return;
        Opacity = 0;
        Show();
        ApplyCapture();
    }

    public void Conceal()
    {
        if (closed || !IsVisible) return;
        Hide();
    }

    public bool Settled(DockEdge? hot)
    {
        heat.Target = hot == Edge ? 1 : 0;
        return heat.IsSettled;
    }

    public void Step(double seconds, double visible, DockEdge? hot)
    {
        heat.Target = hot == Edge ? 1 : 0;
        heat.Step(seconds);
        Paint(visible);
    }

    public void Snap(double visible, DockEdge? hot)
    {
        heat.Snap(hot == Edge ? 1 : 0);
        Paint(visible);
    }

    private void Paint(double visible)
    {
        Opacity = Math.Clamp(visible, 0, 1);
        lit.Opacity = Math.Clamp(heat.Value, 0, 1);
    }

    public new void Close()
    {
        closed = true;
        base.Close();
    }

    /// <param name="atEdge">The colour on the screen's edge, and how solid it is there.</param>
    /// <param name="inward">The colour where the zone ends, and how solid it still is.</param>
    /// <param name="line">How solid the white line along the zone's inner side is.</param>
    private Border Band(Color atEdge, byte atEdgeAlpha, Color inward, byte inwardAlpha, byte line, double lineWidth)
    {
        // The gradient runs from the screen's edge inward.
        var (start, end) = Edge switch
        {
            DockEdge.Left => (new Point(0, 0.5), new Point(1, 0.5)),
            DockEdge.Bottom => (new Point(0.5, 1), new Point(0.5, 0)),
            _ => (new Point(1, 0.5), new Point(0, 0.5)),
        };
        var fill = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(atEdgeAlpha, atEdge.R, atEdge.G, atEdge.B), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(inwardAlpha, inward.R, inward.G, inward.B), 1));
        fill.Freeze();
        var inner = new SolidColorBrush(Color.FromArgb(line, 0xFF, 0xFF, 0xFF));
        inner.Freeze();
        // On the side away from the screen's edge, where the zone ends.
        var thickness = Edge switch
        {
            DockEdge.Left => new Thickness(0, 0, lineWidth, 0),
            DockEdge.Bottom => new Thickness(0, lineWidth, 0, 0),
            _ => new Thickness(lineWidth, 0, 0, 0),
        };
        return new Border { Background = fill, BorderBrush = inner, BorderThickness = thickness };
    }

    private void ApplyCapture()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        const uint none = 0x0;
        const uint excludeFromCapture = 0x11;
        SetWindowDisplayAffinity(handle, hideFromCapture ? excludeFromCapture : none);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}
