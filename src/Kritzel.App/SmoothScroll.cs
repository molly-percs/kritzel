using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Kritzel.Core.Dock;

namespace Kritzel.App;

/// <summary>
/// Scrolling that follows the hand: a wheel notch glides 48 pixels instead of
/// jumping, a touchpad moves the page by the pixel, and every scrolling area in
/// the app does it the same way.
/// </summary>
/// <remarks>
/// <para>
/// The motion follows Apple's rules for direct manipulation. Content follows
/// the input continuously; a glide starts from where the page is drawn now and
/// never jumps; a new notch mid-glide moves the target and keeps the speed the
/// page already has, so turning the wheel quickly adds up to one smooth run
/// rather than a row of restarts; and the motion is a critically damped
/// spring, damping 1.0 and a response of 0.35 s, which arrives without
/// overshooting. With animations switched off in Windows it scrolls in plain
/// steps of the same size.
/// </para>
/// <para>
/// One class handler on <see cref="ScrollViewer"/> covers every window and
/// every list at once. It takes the bubbling wheel event, so the innermost
/// area under the pointer is asked first, and it passes the wheel on to the
/// area around it when there is nothing left to scroll in that direction. An
/// area that scrolls by item — a list with item scrolling, a combo box's
/// drop-down — is left to WPF, because its offsets count items, not pixels.
/// </para>
/// </remarks>
internal static class SmoothScroll
{
    private sealed class Glide(ScrollViewer viewer)
    {
        public ScrollViewer Viewer { get; } = viewer;
        public Spring Spring = new(viewer.VerticalOffset);
        /// <summary>The offset last asked of the viewer, to tell its own motion from somebody else's.</summary>
        public double Asked = viewer.VerticalOffset;
        public bool Running;
        public TimeSpan LastFrame;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Glides = new();
    private static readonly Stopwatch Watch = Stopwatch.StartNew();
    private static bool registered;

    private static bool ReducedMotion => !SystemParameters.ClientAreaAnimation;

    /// <summary>Turns it on for the whole app; called again, it does nothing.</summary>
    public static void Register()
    {
        if (registered) return;
        registered = true;
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnWheel));
    }

    private static void OnWheel(object sender, MouseWheelEventArgs args)
    {
        if (args.Handled || sender is not ScrollViewer viewer || !ByThePixel(viewer)) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        // WPF's own handling would swallow the wheel in an area with nothing
        // left to scroll that way, so the areas around it are asked here, from
        // the inside out, and the first that can move takes it.
        for (var area = viewer; area is not null && ByThePixel(area); area = Outer(area))
        {
            if (!Scroll(area, args.Delta)) continue;
            args.Handled = true;
            return;
        }
    }

    /// <summary>Moves the area for one wheel event; false when it has nothing left to scroll that way.</summary>
    private static bool Scroll(ScrollViewer viewer, int delta)
    {
        var glide = Glides.GetValue(viewer, static created => new Glide(created));
        // Moved by the scroll bar, the keyboard or a jump to a heading since the
        // last glide: start from where the page is, not from where it was sent.
        if (!glide.Running || Math.Abs(viewer.VerticalOffset - glide.Asked) > 2) Halt(glide, viewer.VerticalOffset);
        var from = glide.Spring.Target;
        var target = WheelScroll.Target(from, delta, viewer.ScrollableHeight);
        if (!glide.Running && Math.Abs(target - from) < 0.5) return false;
        if (ReducedMotion || !WheelScroll.IsNotch(delta))
        {
            // Under the fingers the page moves with them, at once.
            Halt(glide, target);
            Move(glide, target);
            return true;
        }
        glide.Spring.Target = target;
        if (glide.Running) return true;
        glide.Running = true;
        glide.LastFrame = Watch.Elapsed;
        CompositionTarget.Rendering += glide.Frame;
        return true;
    }

    private static ScrollViewer? Outer(DependencyObject area)
    {
        for (var parent = VisualTreeHelper.GetParent(area); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer outer) return outer;
        return null;
    }

    private static void Frame(this Glide glide, object? sender, EventArgs args)
    {
        var now = Watch.Elapsed;
        // After a stall a frame stands for a tenth of a second at most, so the
        // page carries on along its curve instead of leaping to the end.
        var seconds = Math.Min((now - glide.LastFrame).TotalSeconds, 0.1);
        glide.LastFrame = now;
        if (!glide.Viewer.IsVisible)
        {
            Halt(glide, glide.Spring.Target);
            Move(glide, glide.Spring.Target);
            return;
        }
        glide.Spring.Target = Math.Clamp(glide.Spring.Target, 0, glide.Viewer.ScrollableHeight);
        glide.Spring.Step(seconds);
        Move(glide, glide.Spring.Value);
        if (glide.Spring.IsSettled) Halt(glide, glide.Spring.Value);
    }

    private static void Move(Glide glide, double offset)
    {
        glide.Asked = offset;
        glide.Viewer.ScrollToVerticalOffset(offset);
    }

    private static void Halt(Glide glide, double at)
    {
        glide.Spring.Snap(at);
        if (!glide.Running) return;
        glide.Running = false;
        CompositionTarget.Rendering -= glide.Frame;
    }

    /// <summary>
    /// Whether the viewer's offsets are pixels: always without item scrolling,
    /// in a text box, whose own scrolling counts pixels, and in a list told to
    /// scroll by the pixel.
    /// </summary>
    private static bool ByThePixel(ScrollViewer viewer) =>
        !viewer.CanContentScroll
        || viewer.TemplatedParent is TextBoxBase
        || viewer.TemplatedParent is ItemsControl items && VirtualizingPanel.GetScrollUnit(items) == ScrollUnit.Pixel;
}
