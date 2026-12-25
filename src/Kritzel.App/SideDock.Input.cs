using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Kritzel.Core.Dock;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;

namespace Kritzel.App;

/// <summary>What the pointer and the keyboard do to the bar: rest on it, press it, drag it along its edge or carry it to another, answer it.</summary>
internal sealed partial class SideDock
{
    /// <summary>How far the pointer must move with the button down before a press is a drag and not a click.</summary>
    private const double DragSlop = 4;
    /// <summary>
    /// How long the pointer may be off the glass before the watchdog folds an
    /// open bar that only a pointer should hold open, whatever the frames think.
    /// </summary>
    internal static readonly TimeSpan WatchdogAfter = TimeSpan.FromMilliseconds(500);

    /// <summary>Whether somebody is at the bar, from the looks the frames take at the pointer.</summary>
    private readonly PointerVisit visit = new();
    private bool buttonWasUp;
    /// <summary>The wall-clock time the pointer has been off the glass of a bar held open, for the watchdog.</summary>
    private readonly Stopwatch offGlass = new();
    private bool pressed;
    private bool dragging;
    private Point pressPoint;
    /// <summary>The window's middle along the edge when the press began.</summary>
    private double pressCentre;
    /// <summary>Pulled off its edge and following the pointer, the drop zones showing.</summary>
    private bool detached;
    /// <summary>Off its edge or on its way back to one: the window is placed from the floating springs, not from the edge.</summary>
    private bool floating;
    /// <summary>Where the pointer holds the glass, measured from the glass's middle, so the bar does not jump to the pointer.</summary>
    private Vector grab;
    private DockZones? zones;
    private nint returnKeyboardTo;

    /// <summary>
    /// Somebody is at the bar: the pointer has rested on it, or the keyboard is
    /// in it. Its clocks stand still meanwhile, and a sign opens to words.
    /// </summary>
    /// <remarks>
    /// The keyboard counts only for what takes the keyboard — a question with
    /// its name field, a notice — and only while the bar is the active window:
    /// a bar that lost the foreground to a click elsewhere can keep its focused
    /// element as far as WPF is concerned, and a quiet strip, a recording or a
    /// progress pill whose button had once had the focus would then stay open with
    /// nobody at it.
    /// </remarks>
    public bool Held => HeldOverride ?? (visit.Hovered || (KeyboardOnClick && (KeyboardOverride?.Invoke() ?? (IsKeyboardFocusWithin && IsActive))));

    /// <summary>Whether the keyboard is in the bar, whatever WPF says: a test sets it, as taking the keyboard for real would take it from the person at the desk.</summary>
    internal Func<bool>? KeyboardOverride { get; set; }

    /// <summary>Somebody at the bar or not, whatever the pointer says: for pictures of the opened signs.</summary>
    /// <remarks>It wakes the frames as a real pointer arriving or leaving does.</remarks>
    internal bool? HeldOverride
    {
        get => heldOverride;
        set
        {
            heldOverride = value;
            Wake();
        }
    }

    private bool? heldOverride;

    /// <summary>
    /// Whether a click into the open bar takes the keyboard, for Enter, Esc and
    /// the name field. Only questions and notices do: a click on the check or on
    /// the quiet strip's buttons leaves the keyboard with the window that has it.
    /// </summary>
    public bool KeyboardOnClick { get; set; }

    /// <summary>
    /// Whether a click on one of the open bar's buttons folds it at once, and
    /// keeps it folded until the pointer has left and come back: for the quiet
    /// strip, the recording and the progress bar, whose buttons are the end of the visit.
    /// </summary>
    public bool FoldOnClick { get; set; }

    /// <summary>
    /// Whether only a pointer on the glass should hold the bar open now: then
    /// the watchdog folds it once the pointer has been off the glass for longer
    /// than <see cref="WatchdogAfter"/>, whatever the frames believe.
    /// </summary>
    public bool HoverOnly { get; set; }

    /// <summary>A click on one of the buttons folded the bar: the controller's moment to end what was keeping it open by itself.</summary>
    public event EventHandler? FoldedOnClick;

    /// <summary>
    /// Stops the frames from looking at the pointer, standing for a fault in the
    /// frame logic that leaves the bar believing somebody is at it: for the test
    /// that shows the watchdog folds it all the same.
    /// </summary>
    internal bool PointerTrackingSuspended { get; set; }

    /// <summary>Whether the bar was folded by a click and waits for the pointer to leave before it opens again: for the tests.</summary>
    internal bool Disarmed => visit.Disarmed;

    /// <summary>Whether the bar is pulled off its edge, with the drop zones showing: for the tests.</summary>
    internal bool Detached => detached;

    /// <summary>Whether the bar is off its edge or still gliding into a dock: for the tests.</summary>
    internal bool Floating => floating;

    /// <summary>The drop zones, or none while they have never been needed: for the tests.</summary>
    internal DockZones? Zones => zones;

    /// <summary>Whether the Esc key is down, whatever Windows says: a test sets it, as the bar never has the keyboard to hear it.</summary>
    internal Func<bool>? EscapeOverride { get; set; }

    /// <summary>
    /// Where the pointer is on the screen, in device-independent pixels; a test
    /// sets it to drag the bar and to point at it without a mouse. Set, it alone
    /// decides whether the pointer is on the bar.
    /// </summary>
    internal Func<Point>? PointerOverride { get; set; }

    /// <summary>Whether the main mouse button is down; a test sets it, having no mouse to press.</summary>
    internal Func<bool>? ButtonOverride { get; set; }

    /// <summary>Opens and closes on a resting pointer, not on one passing over.</summary>
    /// <remarks>
    /// WPF's own word on the pointer is not enough to fold on. A window that
    /// shrinks or moves away under a still pointer, another window that opens
    /// over it, or a press whose release went to somebody else can each leave
    /// IsMouseOver or the press standing with nobody at the bar. So every look
    /// asks Windows where the pointer is and whether the button is still down,
    /// and nothing else.
    /// </remarks>
    /// <param name="since">The wall-clock time since the last look, at most <see cref="LongestLook"/>.</param>
    private void TrackPointer(TimeSpan since)
    {
        var buttonDown = ButtonDown();
        var onGlass = PointerOnBar();
        // A press is over once the button is up, wherever the pointer is and
        // whether or not a release ever reached the bar; and nothing of the
        // bar's may hold the mouse with the button up. On the glass it is
        // ended only once the button was up at the look before too: these
        // looks run ahead of input, and the release a moment old may still be
        // on its way to the button it clicks, which a capture taken away first
        // would rob of its click.
        if (detached && EscapeDown()) Revert();
        if (!buttonDown && (!onGlass || buttonWasUp))
        {
            FinishPress();
            ReleaseCapture();
        }
        buttonWasUp = !buttonDown;
        visit.Look(onGlass, pressed && !detached, floating, quiet, since);
    }

    /// <summary>
    /// Whether the pointer is on the bar as drawn now, by geometry alone: inside
    /// the glass, or, while it is docked, in the gap between the glass and the
    /// screen's edge beside it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked of Windows' pointer position and the glass's own rectangle, and of
    /// nothing else. WPF's IsMouseOver stayed on the wrong side for a pointer
    /// that jumped onto the strip or off it without moving across it, as it does
    /// at the screen's edge and when the window resizes under it; and the
    /// window Windows reports under the pointer was, for a bar shown by a test
    /// host, the window behind it. A tooltip over the glass is inside the glass
    /// as well, which is what it should count as.
    /// </para>
    /// <para>
    /// The gap counts because people find a bar on the screen's edge by pushing
    /// the pointer against the edge, where it then rests in the gap and not on
    /// the glass: the strip opens for it there, and an open bar stays open for
    /// a pointer that slides off it toward the edge. It counts for that alone.
    /// Nothing is drawn in the gap and the layer that takes clicks is clipped
    /// to the glass, so a click there still goes to the window behind, as
    /// anywhere else around the glass; the hover needs no hit-testing, being
    /// worked out from the pointer's position, so the two never disagree.
    /// </para>
    /// </remarks>
    private bool PointerOnBar()
    {
        if (!IsVisible || lastBar.Width <= 0 || lastBar.Height <= 0) return false;
        var bar = floating ? lastBar : WithGap(lastBar);
        var hasOverlay = overlayDismissable && overlayClose.IsHitTestVisible;
        var overlay = OverlayCloseRect;
        if (PointerOverride is { } pointer)
        {
            var point = pointer();
            var glass = new Rect(placement.Left + bar.Left, placement.Top + bar.Top, bar.Width, bar.Height);
            if (glass.Contains(point)) return true;
            return hasOverlay && new Rect(placement.Left + overlay.Left, placement.Top + overlay.Top, overlay.Width, overlay.Height).Contains(point);
        }
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !DockNative.GetCursorPos(out var cursor) || !DockNative.GetWindowRect(handle, out var frame)) return false;
        // In Windows' own pixels: the window's rectangle is, and the glass
        // inside it is scaled from WPF's to them. Nothing reaches past the
        // window, whose screen-edge side is the screen's edge.
        var dpi = VisualTreeHelper.GetDpi(this);
        bool Inside(Rect rect)
        {
            var left = Math.Max(frame.Left, Math.Floor(frame.Left + rect.Left * dpi.DpiScaleX));
            var top = Math.Max(frame.Top, Math.Floor(frame.Top + rect.Top * dpi.DpiScaleY));
            var right = Math.Min(frame.Right, Math.Ceiling(frame.Left + rect.Right * dpi.DpiScaleX));
            var bottom = Math.Min(frame.Bottom, Math.Ceiling(frame.Top + rect.Bottom * dpi.DpiScaleY));
            return cursor.X >= left && cursor.X < right && cursor.Y >= top && cursor.Y < bottom;
        }
        return Inside(bar) || (hasOverlay && Inside(overlay));
    }

    /// <summary>The glass and the gap beside it, out to the window's screen-edge side, at the glass's own place along the edge.</summary>
    private Rect WithGap(Rect bar) => edge switch
    {
        DockEdge.Left => new Rect(0, bar.Top, Math.Max(0, bar.Right), bar.Height),
        DockEdge.Bottom => new Rect(bar.Left, bar.Top, bar.Width, Math.Max(0, Room.Height - bar.Top)),
        _ => new Rect(bar.Left, bar.Top, Math.Max(0, Room.Width - bar.Left), bar.Height),
    };

    /// <summary>
    /// The last line of defence: an open bar that only a pointer should hold
    /// open, with the pointer off its glass for longer than
    /// <see cref="WatchdogAfter"/> by the wall clock, is folded, whatever the
    /// frames, WPF or a lost release believe. It runs on the idle clock, apart
    /// from the frame logic it guards.
    /// </summary>
    private void Watchdog()
    {
        var holding = expanded || visit.Hovered || pressed;
        if (!IsVisible || HeldOverride is not null || !HoverOnly || !holding || PointerOnBar() || (pressed && ButtonDown()))
        {
            // A real drag, button down, may take the pointer off the glass.
            offGlass.Reset();
            return;
        }
        if (!offGlass.IsRunning)
        {
            offGlass.Start();
            return;
        }
        if (offGlass.Elapsed <= WatchdogAfter) return;
        offGlass.Reset();
        StandDown();
    }

    /// <summary>
    /// Folds the bar now and forgets everybody at it: the pointer's clocks, a
    /// press and any capture. The controller's next frame agrees, as nobody
    /// holds the bar any more.
    /// </summary>
    private void StandDown()
    {
        CancelPress();
        ReleaseCapture();
        visit.End();
        if (expanded)
        {
            expanded = false;
            ReturnKeyboard();
        }
        Wake();
    }

    /// <summary>
    /// A click on one of the bar's buttons ends the visit where that is what
    /// the button means: the bar folds at once and stays folded until the
    /// pointer has left the glass and come back.
    /// </summary>
    private void ButtonClicked()
    {
        if (!FoldOnClick) return;
        visit.Disarm();
        StandDown();
        FoldedOnClick?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lets go of the mouse if the bar or anything in it holds it.</summary>
    private void ReleaseCapture()
    {
        if (Mouse.Captured is DependencyObject captured && Within(captured, root)) Mouse.Capture(null);
    }

    /// <summary>Whether the main mouse button is down now, whichever physical button that is.</summary>
    private bool ButtonDown() => ButtonOverride?.Invoke() ?? DockNative.MainButtonDown();

    /// <summary>A bar that went away or comes back starts with nobody at it, not with the pointer of before.</summary>
    private void ForgetPointer()
    {
        CancelPress();
        ReleaseCapture();
        visit.Forget();
        lastLook = watch.Elapsed;
        offGlass.Reset();
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            // Esc while the bar is being carried puts it back, as it does for a
            // question: it ends what is going on.
            if (detached) Revert();
            else Dismissed?.Invoke(this, EventArgs.Empty);
        }
        else if (args.Key == Key.Enter)
        {
            args.Handled = true;
            Primary?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// A press on a button is the button's. A press into the name field takes
    /// the keyboard, as a click into the old card did. Anywhere else it may
    /// become a drag, along the edge or away from it, and is a click only if it
    /// does not.
    /// </summary>
    /// <param name="source">What the pointer was pressed on.</param>
    internal void Pressed(DependencyObject? source)
    {
        if (Within<ButtonBase>(source)) return;
        if (Within<TextBoxBase>(source))
        {
            if (expanded && KeyboardOnClick) TakeKeyboard();
            return;
        }
        pressed = true;
        dragging = false;
        detached = false;
        pressPoint = Pointer();
        pressCentre = GlassCentreAlong();
        // The subtree keeps the clicks for the elements under the pointer while
        // the drag follows the pointer even when it outruns the window. A test
        // that plays the pointer has no real mouse for Windows to capture.
        if (PointerOverride is null) Mouse.Capture(layer, CaptureMode.SubTree);
    }

    internal void PointerMoved() => Drag();

    /// <summary>The glass's middle on the screen along its edge, in device-independent pixels.</summary>
    private double GlassCentreAlong() => DockGeometry.IsHorizontal(edge)
        ? placement.Left + lastBar.Left + lastBar.Width / 2
        : placement.Top + lastBar.Top + lastBar.Height / 2;

    /// <summary>
    /// One look at a drag: it is a slide along the edge until the pointer has
    /// gone far enough inward, and then the bar is off its edge and follows the
    /// pointer with the drop zones showing. Asked of the mouse's own events and
    /// again by every frame, so a pointer that outruns the window is still followed.
    /// </summary>
    private void Drag()
    {
        if (!pressed) return;
        var pointer = Pointer();
        var dx = pointer.X - pressPoint.X;
        var dy = pointer.Y - pressPoint.Y;
        if (!detached)
        {
            if (!dragging && Math.Max(Math.Abs(dx), Math.Abs(dy)) < DragSlop) return;
            dragging = true;
            if (!DockGeometry.Detaches(edge, dx, dy))
            {
                Cursor = DockGeometry.IsHorizontal(edge) ? Cursors.SizeWE : Cursors.SizeNS;
                position = PositionAt(pressCentre + DockGeometry.Along(edge, dx, dy));
                Apply();
                // Stored as where the glass really is, so a bar dragged past the
                // end of the edge is at the end and not somewhere it could not go.
                position = PositionAt(GlassCentreAlong());
                return;
            }
            PullOff();
        }
        // The glass's middle follows the pointer, kept on the work area, and the
        // zone it is over lights up.
        var area = AreaBox;
        var centre = new DockPoint(
            Math.Clamp(pointer.X - grab.X, area.Left, area.Right - 1),
            Math.Clamp(pointer.Y - grab.Y, area.Top, area.Bottom - 1));
        motion.Follow(centre);
        if (zones is not null) zones.Hot = DockGeometry.ZoneAt(centre, area);
    }

    /// <summary>The bar leaves its edge: it keeps the pointer's hold on it, rounds all its corners and the zones appear.</summary>
    private void PullOff()
    {
        detached = true;
        floating = true;
        var glass = new Point(placement.Left + lastBar.Left + lastBar.Width / 2, placement.Top + lastBar.Top + lastBar.Height / 2);
        grab = pressPoint - glass;
        motion.Lift(new DockPoint(glass.X, glass.Y));
        Cursor = Cursors.SizeAll;
        zones ??= new DockZones();
        zones.Show(AreaBox, hideFromCapture);
        Wake();
    }

    /// <summary>
    /// The middle of the glass as it will stand in its dock, the gap off the
    /// edge, so the hand-over from a bar gliding there to the window placed by
    /// its edge moves nothing.
    /// </summary>
    private DockPoint DockCentre
    {
        get
        {
            var size = WantedSize;
            return DockGeometry.Place(edge, AreaBox, size.Width, size.Height, position, DockGeometry.Gap).Centre;
        }
    }

    /// <summary>
    /// Lets go over a zone or anywhere else: the bar docks to the zone under its
    /// middle, or to the nearest edge, at the place along it where it was dropped.
    /// </summary>
    private void DropOn()
    {
        if (!pressed || !detached) return;
        var spot = DockGeometry.Drop(motion.Heading, AreaBox);
        detached = false;
        EndDrag();
        zones?.Hide();
        position = spot.Position;
        if (spot.Edge != edge) ChangeEdge(spot.Edge);
        // The place the bar can really stand: a bar dropped at an end of the
        // edge stands at the end, a gap short of it, and is stored there.
        position = DockGeometry.PositionAlong(edge, DockCentre, AreaBox);
        // Still under the pointer that dropped it, the bar must not open at once.
        visit.Disarm();
        Wake();
        // Three decimals are a pixel on any screen, and read better in the settings.
        Moved?.Invoke(edge, Math.Round(position, 3));
    }

    /// <summary>Esc or a lost capture while carried: the bar glides back to where it was and nothing is saved.</summary>
    private void Revert()
    {
        if (!detached) return;
        detached = false;
        EndDrag();
        zones?.Hide();
        visit.Disarm();
        Wake();
    }

    /// <summary>Whether Esc is held now, by Windows' own count: the bar never has the keyboard, so it cannot hear the key any other way.</summary>
    private bool EscapeDown() => EscapeOverride?.Invoke() ?? DockNative.EscapeDown();

    /// <returns>Whether the release was a drag's, which nothing under it is to take for a click.</returns>
    internal bool Released(DependencyObject? source)
    {
        if (!pressed) return false;
        if (detached)
        {
            DropOn();
            return true;
        }
        var wasDragging = dragging;
        EndDrag();
        if (wasDragging)
        {
            Moved?.Invoke(edge, Math.Round(position, 3));
            return true;
        }
        if (Within(source, collapsedHost) && (!expanded || signStays))
            SignClicked?.Invoke(this, EventArgs.Empty);
        else if (expanded && KeyboardOnClick) TakeKeyboard();
        // On an open bar that asks nothing, the panel beside its buttons is as
        // good as the sign: the finished transcript opens to the recordings there.
        else if (expanded) SignClicked?.Invoke(this, EventArgs.Empty);
        return false;
    }

    /// <summary>
    /// Ends a press whose release will not come: the capture went elsewhere, or
    /// the button is found up without a release having reached the bar. A drag
    /// along the edge keeps the place it got to, and nothing is clicked; a bar
    /// carried off its edge goes back to it, as the capture was not let go on purpose.
    /// </summary>
    internal void CancelPress()
    {
        if (!pressed) return;
        if (detached)
        {
            Revert();
            return;
        }
        var wasDragging = dragging;
        EndDrag();
        if (wasDragging) Moved?.Invoke(edge, Math.Round(position, 3));
    }

    /// <summary>
    /// The button is found up with no release having reached the bar: for a bar
    /// being carried that is the drop it was waiting for, as the window under
    /// a fast pointer may never see the release; for anything else it is a press that ended.
    /// </summary>
    private void FinishPress()
    {
        if (!pressed) return;
        if (detached) DropOn();
        else CancelPress();
    }

    private void EndDrag()
    {
        if (!pressed) return;
        pressed = false;
        dragging = false;
        Cursor = null;
        if (layer.IsMouseCaptured) layer.ReleaseMouseCapture();
    }

    /// <summary>A place along the work area, in screen pixels, as the share <see cref="Position"/> keeps.</summary>
    private double PositionAt(double along)
    {
        var area = AreaBox;
        return DockGeometry.PositionAlong(edge, DockGeometry.IsHorizontal(edge) ? new DockPoint(along, 0) : new DockPoint(0, along), area);
    }

    /// <summary>The pointer on the screen in device-independent pixels, whatever window it is over.</summary>
    private Point Pointer()
    {
        if (PointerOverride is { } pointer) return pointer();
        if (!DockNative.GetCursorPos(out var cursor)) return pressPoint;
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Point(cursor.X / dpi.DpiScaleX, cursor.Y / dpi.DpiScaleY);
    }

    private static bool Within<T>(DependencyObject? element) where T : DependencyObject
    {
        for (; element is not null; element = ParentOf(element))
            if (element is T) return true;
        return false;
    }

    private static bool Within(DependencyObject? element, DependencyObject ancestor)
    {
        for (; element is not null; element = ParentOf(element))
            if (element == ancestor) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        (element is Visual ? VisualTreeHelper.GetParent(element) : null) ?? LogicalTreeHelper.GetParent(element);

    private void TakeKeyboard()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        var foreground = DockNative.GetForegroundWindow();
        if (foreground == handle) return;
        returnKeyboardTo = foreground;
        Activate();
    }

    /// <summary>Hands the keyboard back to the window that had it before a click into a question took it.</summary>
    private void ReturnKeyboard()
    {
        var previous = returnKeyboardTo;
        returnKeyboardTo = 0;
        // Only the bar's own focus: clearing the thread's would take the caret
        // out of whichever kritzel window has it.
        if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
        var handle = new WindowInteropHelper(this).Handle;
        if (previous != 0 && handle != 0 && DockNative.GetForegroundWindow() == handle && DockNative.IsWindow(previous)) DockNative.SetForegroundWindow(previous);
    }
}
