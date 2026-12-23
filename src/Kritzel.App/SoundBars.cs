using System.Windows;
using System.Windows.Media;
using Kritzel.Core.Dock;
using Orientation = System.Windows.Controls.Orientation;

namespace Kritzel.App;

/// <summary>
/// Rounded bars, five unless told otherwise, that move with the voice in the room and on the call: the
/// sign that kritzel is listening. Magenta while recording; orange and still
/// while paused; small dots when nobody is talking.
/// </summary>
/// <remarks>
/// <para>
/// Side by side, each bar grows up and down from the middle line. Stacked, as on
/// the slim strip at the screen edge, each is a short line that grows left and
/// right from the strip's middle, the way a level meter on its side would: the
/// strip has height to spare and hardly any width.
/// </para>
/// <para>
/// Drawn in one OnRender from the levels a <see cref="LevelEnvelope"/> gives,
/// with brushes made once: it redraws up to thirty times a second for as long
/// as a meeting lasts, and nothing in that loop should allocate.
/// </para>
/// </remarks>
internal sealed class SoundBars : FrameworkElement
{
    private static readonly SolidColorBrush Live = Frozen(Brand.Magenta);
    private static readonly SolidColorBrush Still = Frozen(Brand.Orange);

    private LevelEnvelope envelope = new();
    private double[] shown = new double[LevelEnvelope.BarCount];
    private bool paused;

    public SoundBars()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    /// <summary>Horizontal: side by side, growing up and down. Vertical: stacked top to bottom, growing left and right from the middle.</summary>
    public Orientation Orientation
    {
        get => orientation;
        set
        {
            if (orientation == value) return;
            orientation = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    private Orientation orientation = Orientation.Horizontal;

    /// <summary>
    /// How many bars stand in the meter. The envelope spreads the levels over
    /// them, so a longer row still moves like one voice and not like the same
    /// five bars repeated.
    /// </summary>
    public int Count
    {
        get => shown.Length;
        init
        {
            envelope = new LevelEnvelope(value);
            shown = new double[value];
        }
    }

    /// <summary>How thick one bar is; a dot is this across.</summary>
    public double BarWidth { get; init; } = 3.5;

    public double Gap { get; init; } = 3;

    /// <summary>The longest a bar gets.</summary>
    public double TallestBar { get; init; } = 26;

    /// <summary>Paused, the bars stand where they were, in orange.</summary>
    public bool Paused
    {
        get => paused;
        set
        {
            if (paused == value) return;
            paused = value;
            InvalidateVisual();
        }
    }

    public bool IsSilent => envelope.IsSilent;

    /// <summary>Takes the newest peak, 0 to 1, <paramref name="elapsed"/> after the last; paused, it is ignored.</summary>
    public void Feed(double peak, TimeSpan elapsed)
    {
        if (paused) return;
        envelope.Step(peak, elapsed);
        var changed = false;
        for (var index = 0; index < shown.Length; index++)
        {
            var height = envelope.Bars[index];
            if (Math.Abs(height - shown[index]) < 0.002) continue;
            shown[index] = height;
            changed = true;
        }
        if (changed) InvalidateVisual();
    }

    /// <summary>
    /// Sets the levels directly, 0 (a dot) to 1 — for pictures of the bars at a
    /// given level. Levels given for another number of bars are spread over
    /// these, so one pose fits a meter of any length.
    /// </summary>
    public void Show(params double[] heights)
    {
        var spread = heights.Length == shown.Length ? heights : LevelEnvelope.Spread(heights, shown.Length);
        for (var index = 0; index < shown.Length; index++) shown[index] = Math.Clamp(spread[index], 0, 1);
        InvalidateVisual();
    }

    /// <summary>Back to dots: a new recording starts from silence, not from the last one's last word.</summary>
    public void Reset()
    {
        envelope.Reset();
        Array.Clear(shown);
        InvalidateVisual();
    }

    private double Across => shown.Length * BarWidth + (shown.Length - 1) * Gap;

    protected override Size MeasureOverride(Size availableSize) =>
        Orientation == Orientation.Vertical ? new(TallestBar, Across) : new(Across, TallestBar);

    protected override void OnRender(DrawingContext context)
    {
        var brush = paused ? Still : Live;
        var radius = BarWidth / 2;
        if (Orientation == Orientation.Vertical)
        {
            var top = (ActualHeight - Across) / 2;
            var centre = ActualWidth / 2;
            for (var index = 0; index < shown.Length; index++)
            {
                // Centred on the strip's middle line and growing both ways, so
                // the meter sits in the middle of the glass at every level;
                // anchored on the screen's edge it hugged one side of the strip.
                var length = BarWidth + (TallestBar - BarWidth) * shown[index];
                var y = top + index * (BarWidth + Gap);
                context.DrawRoundedRectangle(brush, null, new Rect(centre - length / 2, y, length, BarWidth), radius, radius);
            }
            return;
        }
        var left = (ActualWidth - Across) / 2;
        var middle = ActualHeight / 2;
        for (var index = 0; index < shown.Length; index++)
        {
            // From a dot up to the full height, centred on the middle line, so a
            // bar grows both ways like a level meter rather than like a bar
            // chart standing on a floor.
            var height = BarWidth + (TallestBar - BarWidth) * shown[index];
            var x = left + index * (BarWidth + Gap);
            context.DrawRoundedRectangle(brush, null, new Rect(x, middle - height / 2, BarWidth, height), radius, radius);
        }
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
