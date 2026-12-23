namespace Kritzel.Core.Dock;

/// <summary>
/// Where a turn of the mouse wheel or a stroke on a touchpad sends a scrolled
/// page: the arithmetic behind the app's smooth scrolling, kept apart from WPF
/// so it can be tested on its own.
/// </summary>
/// <remarks>
/// A wheel reports its notches in steps of 120, and one notch moves the page
/// 48 pixels, about three lines of text: WPF's own step, only reached in a
/// glide instead of a jump. A precision touchpad reports small deltas many
/// times a second, and those move the page one pixel each, so the page stays
/// under the fingers and can be placed to the line.
/// </remarks>
public static class WheelScroll
{
    public const int NotchDelta = 120;
    public const double NotchPixels = 48;

    /// <summary>Whether a delta comes from a notched wheel, which glides, rather than from a touchpad, which the page follows directly.</summary>
    public static bool IsNotch(int delta) => delta != 0 && delta % NotchDelta == 0;

    /// <summary>The offset to head for from <paramref name="from"/>, kept between the top and <paramref name="scrollable"/>.</summary>
    /// <param name="from">The offset the page is already heading for, so quick notches add up instead of restarting.</param>
    /// <param name="delta">The wheel's delta: positive turns away from the user and scrolls up.</param>
    public static double Target(double from, int delta, double scrollable)
    {
        var pixels = IsNotch(delta) ? delta / (double)NotchDelta * NotchPixels : delta;
        return Math.Clamp(from - pixels, 0, Math.Max(0, scrollable));
    }
}
