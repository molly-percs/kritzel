namespace Kritzel.Core.Dock;

/// <summary>
/// Whether somebody is at the bar, worked out from one look at the pointer
/// after the other: it has to rest on the glass for a moment before the bar
/// opens, and to be gone for a moment before it folds.
/// </summary>
/// <remarks>
/// The look that first finds the pointer on the glass, or off it, starts that
/// clock at nothing rather than crediting it with the whole time since the look
/// before, when the pointer may still have been elsewhere: the strip opens a
/// full open delay after the pointer was first seen resting.
/// </remarks>
public sealed class PointerVisit
{
    /// <summary>How long the pointer must rest on the bar before it opens, so a mouse on its way to a scroll bar does not open it.</summary>
    public static readonly TimeSpan OpenAfter = TimeSpan.FromMilliseconds(100);
    /// <summary>
    /// Longer for the quiet strip, which stands on the edge all day where scroll
    /// bars and window corners are: it should open for a pointer that means it.
    /// </summary>
    public static readonly TimeSpan QuietOpenAfter = TimeSpan.FromMilliseconds(250);
    /// <summary>Short: a pointer that has left the bar should find it folded, not open behind it.</summary>
    public static readonly TimeSpan CloseAfter = TimeSpan.FromMilliseconds(60);

    private TimeSpan on;
    private TimeSpan off;

    /// <summary>Whether the pointer was on the bar at the last look: the frames keep coming until the bar has answered it.</summary>
    public bool Over { get; private set; }

    /// <summary>The pointer has rested on the bar, and has not been gone for long.</summary>
    public bool Hovered { get; private set; }

    /// <summary>
    /// Set by a click on one of the bar's buttons, which folds it: the pointer
    /// still resting there must leave the glass and come back before it opens
    /// the bar again, or the bar would open again under the very click that
    /// folded it.
    /// </summary>
    public bool Disarmed { get; private set; }

    /// <param name="onGlass">Whether the pointer is on the glass now.</param>
    /// <param name="pressed">The bar is held down, which counts as being on it wherever the pointer is.</param>
    /// <param name="carried">
    /// The bar is off its edge. It is then not being pointed at to open it: it
    /// folds as it is picked up, and stays folded while it floats.
    /// </param>
    /// <param name="quiet">Whether it is the quiet strip, which opens later.</param>
    /// <param name="since">The wall-clock time since the last look.</param>
    public void Look(bool onGlass, bool pressed, bool carried, bool quiet, TimeSpan since)
    {
        if (!onGlass) Disarmed = false;
        var was = Over;
        Over = pressed || (onGlass && !Disarmed && !carried);
        if (Over)
        {
            on = was ? on + since : TimeSpan.Zero;
            off = TimeSpan.Zero;
            if (on >= (quiet ? QuietOpenAfter : OpenAfter)) Hovered = true;
        }
        else
        {
            off = was ? TimeSpan.Zero : off + since;
            on = TimeSpan.Zero;
            if (off >= CloseAfter) Hovered = false;
        }
    }

    /// <summary>The bar opens again only for a pointer that has been seen off the glass in between.</summary>
    public void Disarm() => Disarmed = true;

    /// <summary>Nobody is at the bar any more, whatever the clocks say.</summary>
    public void End()
    {
        Over = false;
        Hovered = false;
        on = TimeSpan.Zero;
        off = TimeSpan.Zero;
    }

    /// <summary>A bar that went away or comes back starts with nobody at it, not with the pointer of before.</summary>
    public void Forget()
    {
        End();
        Disarmed = false;
    }
}
