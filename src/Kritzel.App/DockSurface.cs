using System.Windows;
using System.Windows.Media;

namespace Kritzel.App;

/// <summary>
/// The bar's glass: navy, see-through, edged in white, and rounded at all four
/// corners, as it floats a gap off the screen's edge rather than standing on it.
/// </summary>
/// <remarks>
/// <para>
/// One rectangle and one radius, changed in place — no figure built anew on
/// every frame.
/// </para>
/// <para>
/// It has no shadow. Windows sends a click on any pixel of a see-through window
/// that is not fully transparent to that window, so even a faint shadow caught
/// clicks meant for the scroll bar or the button beside the bar; and the white
/// edge already lifts the glass off a desktop of either colour.
/// </para>
/// </remarks>
internal sealed class DockSurface : FrameworkElement
{
    /// <summary>
    /// A touch darker and more solid than the 60 % it had, which people found a
    /// little too faint, and still well short of the 90 % that read as a solid
    /// block beside the shared screen. White words reach 4.5:1 or better even
    /// over a pure white page; the one-pixel shadow under the words
    /// (<see cref="SideDock.TextShadow"/>) does the rest.
    /// </summary>
    public const double GlassOpacity = 0.70;
    /// <summary>Softly rounded at every corner, not a half-circle pill end; on a strip thinner than twice this, as round as it is thin.</summary>
    public const double Radius = 10;

    /// <summary>
    /// The brand's navy, one tone over the whole bar. The navy-to-plum gradient
    /// it wore for a while looked busy on so small a thing and put a warm stain
    /// at its foot, and people asked for the one colour back.
    /// </summary>
    public static Color Glass { get; } = Color.FromArgb((byte)Math.Round(255 * GlassOpacity), Brand.Navy.R, Brand.Navy.G, Brand.Navy.B);

    private static readonly Brush Fill = FrozenBrush(Glass);
    private static readonly Pen Edge = FrozenPen(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF));

    /// <summary>How thick the line round a call's pill is: two pixels of the screen at 200 %, plainly there and still finer than the buttons' edges.</summary>
    public const double OutlineWidth = 1.5;

    private Rect bar;
    private double radius = Radius;
    private Pen? outline;
    private double edgeLine = 1;

    public DockSurface() => SnapsToDevicePixels = true;

    public Rect Bar => bar;

    /// <summary>The colour of the line round the glass, or none: for the tests.</summary>
    public Color? Outline => (outline?.Brush as SolidColorBrush)?.Color;

    /// <summary>How round the glass's corners are now: for the tests.</summary>
    public double CornerRadius => radius;

    /// <param name="corner">The corners' radius: <see cref="Radius"/> for the panel, half the thickness for a pill.</param>
    /// <param name="line">The colour of a line round the glass in place of the faint white edge, or none.</param>
    /// <param name="faintEdge">How much of the faint white edge shows, 1 for the panel and 0 for the pill.</param>
    public void Update(Rect where, double corner, Color? line, double faintEdge)
    {
        bar = where;
        radius = corner;
        edgeLine = Math.Clamp(faintEdge, 0, 1);
        if (Outline != line)
        {
            outline = line is { } colour ? new Pen(FrozenBrush(colour), OutlineWidth) : null;
            outline?.Freeze();
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (bar.Width <= 0 || bar.Height <= 0) return;
        var shape = bar;
        context.DrawRoundedRectangle(Fill, null, shape, radius, radius);
        if (outline is { } line)
        {
            // Inside the glass by half its width, so all of it shows.
            var half = OutlineWidth / 2;
            var within = new Rect(shape.Left + half, shape.Top + half, Math.Max(0, shape.Width - OutlineWidth), Math.Max(0, shape.Height - OutlineWidth));
            context.DrawRoundedRectangle(null, line, within, Math.Max(0, radius - half), Math.Max(0, radius - half));
            return;
        }
        // The pill has no edge line: its round shape stands out by itself, and
        // the line fades out as the panel turns into one and back in as it returns.
        var faint = edgeLine;
        if (faint <= 0) return;
        // The edge half a pixel in, so the one-pixel line lands on whole pixels.
        var inner = new Rect(shape.Left + 0.5, shape.Top + 0.5, Math.Max(0, shape.Width - 1), Math.Max(0, shape.Height - 1));
        context.PushOpacity(faint);
        context.DrawRoundedRectangle(null, Edge, inner, Math.Max(0, radius - 0.5), Math.Max(0, radius - 0.5));
        context.Pop();
    }

    private static Pen FrozenPen(Color color)
    {
        var pen = new Pen(FrozenBrush(color), 1);
        pen.Freeze();
        return pen;
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
