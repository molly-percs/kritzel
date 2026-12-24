namespace Kritzel.Core.Dock;

/// <summary>What the bar is meant to look like once nothing moves any more.</summary>
/// <param name="Open">Its words are out, rather than only its sign.</param>
/// <param name="Shown">On the screen, rather than gone over its edge.</param>
/// <param name="Pill">Its ends are half circles, rather than softly rounded.</param>
/// <param name="Lying">It lies along the bottom edge, rather than standing on a side.</param>
public readonly record struct DockPose(double Width, double Height, bool Open, bool Shown, bool Pill, bool Lying);

/// <summary>
/// Everything about the bar that moves, on its way from wherever it is to a
/// <see cref="DockPose"/>. The window only draws what this says.
/// </summary>
/// <remarks>
/// All of it is critically damped springs: each starts from where it is and as
/// fast as it is already going, so a pointer that comes back half way through a
/// fold turns the bar round without a jerk, and it slows into place rather than
/// stopping dead. Folding is a little quicker than opening, because a bar the
/// pointer has left should be out of the way at once.
/// </remarks>
public sealed class DockMotion
{
    /// <summary>
    /// The spring's response while the bar opens, in seconds: most of the way
    /// in about 150 ms, which reads as quick without the snap of a cut.
    /// </summary>
    public const double OpenResponse = 0.28;
    /// <summary>Folding is quicker than opening: once the pointer has gone the bar should be out of the way at once.</summary>
    public const double FoldResponse = 0.22;
    private const double SlideInResponse = 0.3;
    private const double SlideOutResponse = 0.24;
    private const double FadeResponse = 0.2;
    /// <summary>
    /// How tightly a bar pulled off its edge follows the pointer: a hair of lag
    /// so it glides rather than jerks, short enough to feel held.
    /// </summary>
    private const double FloatResponse = 0.07;
    /// <summary>The glide into a dock after a drop, and the rounding of the corners that goes with it.</summary>
    private const double DockResponse = 0.24;
    /// <summary>
    /// A quarter of a pixel, half of one of the screen's own at the usual 200 %:
    /// closer than that the glass looks arrived and its last step onto its
    /// place is too small to see as one, where half a pixel still showed as a
    /// twitch at the end of a fold. A spring that waited for a hundredth would
    /// redraw the see-through window for as long again as the visible movement took.
    /// </summary>
    private const double PixelRest = 0.25;
    /// <summary>The same for the crossfade and the fade of new content, where a step this small is invisible.</summary>
    private const double OpacityRest = 0.004;
    /// <summary>How long the whole bar takes to fade in or out where Windows is set to show no animations.</summary>
    private const double FadeSeconds = 0.16;

    private Spring width = new(DockGeometry.StripThickness, OpenResponse) { Tolerance = PixelRest };
    private Spring height = new(DockGeometry.StripLength, OpenResponse) { Tolerance = PixelRest };
    private Spring reveal = new(0, OpenResponse) { Tolerance = OpacityRest };
    private Spring slide = new(DockGeometry.StripThickness, SlideInResponse) { Tolerance = PixelRest };
    private Spring contentFade = new(1, FadeResponse) { Tolerance = OpacityRest };
    private Spring round = new(0, DockResponse) { Tolerance = OpacityRest };
    // Finer than a fade's rest, because it moves the glass by a hundred pixels from one end to the other.
    private Spring docked = new(1, DockResponse) { Tolerance = OpacityRest / 4 };
    private Spring floatX = new(0, FloatResponse) { Tolerance = PixelRest };
    private Spring floatY = new(0, FloatResponse) { Tolerance = PixelRest };

    public double Width => width.Value;
    public double Height => height.Value;

    /// <summary>From 0 folded to 1 open, moving with the size: what the crossfade follows.</summary>
    public double Reveal => reveal.Value;

    /// <summary>How far the glass has gone from its place toward the screen's edge, to leave over it.</summary>
    public double Slide => slide.Value;

    /// <summary>New content fades in over what was there; a spring too, so it eases in rather than ramping at a constant rate.</summary>
    public double ContentFade => contentFade.Value;

    /// <summary>
    /// 1 a pill, its ends round by half its thickness; 0 the panel, softly
    /// rounded at all four corners. A spring, so a recording that gives
    /// way to a question changes shape with the glass instead of in one frame.
    /// </summary>
    public double Round => round.Value;

    /// <summary>
    /// 1 docked, the glass a <see cref="DockGeometry.Gap"/> in from the window's
    /// screen-edge side; 0 off the edge, in the window's middle: the glass's
    /// place in the window glides with it.
    /// </summary>
    public double Docked => docked.Value;

    /// <summary>The glass's middle on the screen while it is off its edge, in device-independent pixels.</summary>
    public DockPoint Centre => new(floatX.Value, floatY.Value);

    /// <summary>Where that middle is headed: the pointer while the bar is carried, the dock after a drop.</summary>
    public DockPoint Heading => new(floatX.Target, floatY.Target);

    /// <summary>How solid the whole window is; between 0 and 1 only where Windows is set to show no animations.</summary>
    public double Opacity { get; private set; }

    public bool GlassAtRest => width.IsSettled && height.IsSettled;

    /// <summary>A bar let go of has arrived in its dock.</summary>
    public bool Landed => GlassAtRest && docked.IsSettled && floatX.IsSettled && floatY.IsSettled;

    /// <summary>Nothing moves, apart from a bar off its edge.</summary>
    public bool AtRest => GlassAtRest && reveal.IsSettled && slide.IsSettled && contentFade.IsSettled
        && docked.IsSettled && round.IsSettled && Opacity is 0 or 1;

    /// <summary>Whether a bar on its way out is off the screen.</summary>
    public bool Gone(bool reduced) => reduced ? Opacity <= 0 : slide.IsSettled;

    /// <summary>Puts the bar at a pose at once, all but the fade of its content.</summary>
    public void Place(DockPose at)
    {
        width.Snap(at.Width);
        height.Snap(at.Height);
        reveal.Snap(at.Open ? 1 : 0);
        slide.Snap(at.Shown ? 0 : Depth(at));
        round.Snap(at.Pill ? 1 : 0);
        Opacity = at.Shown ? 1 : 0;
    }

    /// <summary>Puts everything at a pose at once: no motion, for pictures and for tests.</summary>
    public void Settle(DockPose at)
    {
        Place(at);
        contentFade.Snap(1);
    }

    /// <summary>What the bar shows has been replaced, and the new fades in.</summary>
    public void FadeInContent()
    {
        contentFade.Snap(0);
        contentFade.Target = 1;
    }

    /// <summary>The bar leaves its edge with the glass's middle where it is now.</summary>
    public void Lift(DockPoint centre)
    {
        floatX.Snap(centre.X);
        floatY.Snap(centre.Y);
        docked.Target = 0;
    }

    /// <summary>Off its edge, the glass's middle follows the pointer.</summary>
    public void Follow(DockPoint centre) => (floatX.Target, floatY.Target, docked.Target) = (centre.X, centre.Y, 0);

    /// <summary>Let go of, it glides into the dock where the glass has its middle here.</summary>
    public void Land(DockPoint centre) => (floatX.Target, floatY.Target, docked.Target) = (centre.X, centre.Y, 1);

    /// <summary>One frame on the way to a pose.</summary>
    /// <param name="to">Where the bar is headed now, which may be somewhere else than in the frame before.</param>
    /// <param name="seconds">The time since the frame before.</param>
    /// <param name="reduced">Without animations the bar does not slide or grow: it is there or not, and fades between the two in a moment.</param>
    /// <returns>How far the springs were stepped, which is less than <paramref name="seconds"/> when a movement starts.</returns>
    public double Step(DockPose to, double seconds, bool reduced)
    {
        // A movement that starts in this frame starts from its first frame: the
        // time since the last one passed before anybody asked for it, and a
        // quiet bar's last frame can be a tenth of a second ago.
        var step = Aim(to) ? Math.Min(seconds, 1 / 60.0) : seconds;
        if (reduced)
        {
            width.Snap(width.Target);
            height.Snap(height.Target);
            reveal.Snap(reveal.Target);
            slide.Snap(0);
            floatX.Snap(floatX.Target);
            floatY.Snap(floatY.Target);
            docked.Snap(docked.Target);
            round.Snap(round.Target);
            Opacity = Toward(Opacity, to.Shown ? 1 : 0, seconds / FadeSeconds);
        }
        else
        {
            width.Step(step);
            height.Step(step);
            reveal.Step(step);
            slide.Step(step);
            // The floating bar follows with its own, capped step: a pointer that
            // has been still for a while must not make the first frame of a
            // drag a leap.
            floatX.Step(Math.Min(seconds, 1 / 30.0));
            floatY.Step(Math.Min(seconds, 1 / 30.0));
            docked.Step(step);
            round.Step(step);
            Opacity = to.Shown || !slide.IsSettled ? 1 : 0;
        }
        contentFade.Step(seconds);
        return step;
    }

    /// <summary>Points every spring at the pose. Returns whether a movement starts with it.</summary>
    private bool Aim(DockPose to)
    {
        var growing = to.Width > width.Value || to.Height > height.Value;
        var started = Head(ref width, to.Width, growing ? OpenResponse : FoldResponse);
        started |= Head(ref height, to.Height, growing ? OpenResponse : FoldResponse);
        started |= Head(ref reveal, to.Open ? 1 : 0, to.Open ? OpenResponse : FoldResponse);
        started |= Head(ref slide, to.Shown ? 0 : Depth(to), to.Shown ? SlideInResponse : SlideOutResponse);
        started |= Head(ref round, to.Pill ? 1 : 0, DockResponse);
        return started;
    }

    /// <summary>
    /// Points a spring at <paramref name="target"/> with the response for the
    /// way it is going. Its value and speed carry on, so a bar called back half
    /// way turns round from where it is. Returns whether it was at rest before,
    /// that is whether a movement starts now.
    /// </summary>
    private static bool Head(ref Spring spring, double target, double response)
    {
        spring.Response = response;
        if (spring.Target == target) return false;
        var wasAtRest = spring.IsSettled;
        spring.Target = target;
        return wasAtRest;
    }

    private static double Toward(double value, double target, double step) =>
        value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);

    /// <summary>
    /// How far the glass is from leaving the screen: its thickness across the
    /// edge and the gap it floats off the edge, the distance it slides to go.
    /// </summary>
    private double Depth(DockPose pose) => (pose.Lying ? height.Value : width.Value) + DockGeometry.Gap;
}
