using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Kritzel.Core.Dock;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;

#pragma warning disable WPF0001 // The same native Fluent ThemeMode API as the app.

namespace Kritzel.App;

/// <summary>
/// The one small bar on the right screen edge through which kritzel says what
/// it is doing: bars while it records, a filling bar while it works, a check when it
/// is done, and — opened leftwards out of the edge — a question or a notice.
/// What it shows is <see cref="DockController"/>'s business; this is the glass
/// and the manners. How it moves is <see cref="DockMotion"/>'s, and what the
/// pointer and the keyboard do to it is in SideDock.Input.cs.
/// </summary>
/// <remarks>
/// <para>
/// The manners are the old meeting cards': it is shown without being activated
/// and stays out of the taskbar and Alt+Tab, so it never takes the keyboard from
/// the call it is about. Clicking a button or dragging the bar does not activate
/// it either; only a click into a question (to type a name, or to answer with
/// Enter or Esc) does, and the keyboard goes back to where it was as soon as the
/// question is gone.
/// </para>
/// <para>
/// The window is see-through (a layered window) and always the same size, the
/// largest the open bar gets (<see cref="Room"/>); only the glass moves inside
/// it, and where there is no glass the window is not there for the pointer
/// either. It used to be as small as the glass and was resized around it, a
/// frame before the glass grew and once it had folded, and that is what made
/// the bar flicker: Windows moves and resizes a window at once, but shows the
/// picture that belongs to the new size only when WPF has drawn it, and in
/// between it showed the old picture in the new place. Measured on the screen,
/// the strip was gone for one or two frames at the end of every fold, and
/// stood displaced by the difference in size for a frame at about every second
/// pointer that reached it. A window that is never resized has no such frame.
/// </para>
/// <para>
/// The glass moves on the screen's own frames, by the time WPF says each will
/// be shown at, and on nothing else while they come: steps taken between two
/// of them, on a timer, made WPF skip the frame after and the motion stutter.
/// </para>
/// </remarks>
internal sealed partial class SideDock : Window
{
    // Folded, a strip just off the edge: the first real calls found a 30-pixel
    // pill too present beside the shared screen and 16 pixels too thin to read,
    // and 22 pixels left the meter too little room to read at a glance.
    public const double CollapsedWidth = DockGeometry.StripThickness;
    public const double CollapsedHeight = DockGeometry.StripLength;
    /// <summary>
    /// The quiet strip while there is nothing to say: thin enough to sit beside a
    /// window's scroll bar all day, and still wide enough to find with the pointer.
    /// </summary>
    public const double IdleWidth = DockGeometry.IdleThickness;
    public const double IdleHeight = DockGeometry.IdleLength;
    /// <summary>How see-through the quiet strip's glass is, against the full glass of a bar with something to say.</summary>
    public const double QuietGlass = 0.55;
    /// <summary>The widest the open bar gets; it is only as wide as what it shows needs.</summary>
    public const double MaxOpenWidth = 220;
    private const double TallestBar = 300;
    /// <summary>
    /// The window, always: room for the largest open bar on any edge, plus a
    /// gap-sized margin on every side so an overlay close badge can protrude
    /// cleanly past the top-left corner without clipping.
    /// </summary>
    internal static readonly Size Room = new(MaxOpenWidth + 2 * DockGeometry.Gap, TallestBar + 2 * DockGeometry.Gap);
    /// <summary>
    /// The corners of every button on the bar: a pill end looked odd on buttons
    /// 24 to 30 pixels tall, a square one would clash with the rounded glass.
    /// </summary>
    public const double DockButtonRadius = 8;
    /// <summary>The glass between the open panel's edge and its buttons, which the panel's own corners are reckoned from.</summary>
    public const double PanelMargin = 10;
    /// <summary>The glass around the quiet strip's two buttons.</summary>
    public const double QuietMargin = 6;
    /// <summary>The close button in a panel's corner is a circle, like the badge on the finished card.</summary>
    public const double CloseSize = 22;
    /// <summary>The small floating circular dismiss badge protruding at the top-left corner of the finished-transcript card.</summary>
    public const double OverlayCloseSize = 18;
    public const double OverlayCloseOverhang = 5;
    /// <summary>The quiet strip is a full capsule when folded and smoothly rounded when open around its buttons.</summary>
    private const double QuietFoldedRadius = DockGeometry.IdleThickness / 2;
    internal const double QuietOpenRadius = DockButtonRadius + QuietMargin;
    /// <summary>The round buttons of the pill: as wide as the folded strip less three pixels of glass on either side.</summary>
    public const double PillButton = DockGeometry.StripThickness - 6;
    /// <summary>
    /// The quiet strip has no clock to run and nothing moving, so it looks in
    /// ten times a second instead of thirty. Reading the pointer costs nothing,
    /// and at a quarter of a second between looks a resting pointer waited up
    /// to that long again before the strip even began to count, so it opened
    /// late or, to a pointer that had already given up, not at all.
    /// </summary>
    private static readonly TimeSpan QuietTick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ActiveTick = TimeSpan.FromMilliseconds(33);
    /// <summary>
    /// The most one look at the pointer counts for: the pointer's clocks run on
    /// the wall clock, not on the springs' capped frames, but a window thread
    /// that stood still for seconds should not open the bar in one step.
    /// </summary>
    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(1);
    /// <summary>
    /// How long the screen's frames may stay away while something still moves
    /// before the idle clock takes a step in their place: more than two frames
    /// of a 60 Hz screen, so it never steps in between two frames that are
    /// coming, and less than the clock's own tick, so that with no frames at
    /// all — a window off every screen, a screen switched off — every tick steps.
    /// </summary>
    private static readonly TimeSpan FramesOverdue = TimeSpan.FromMilliseconds(40);

    /// <summary>
    /// A one-pixel dark shadow under white words. The glass is light enough to
    /// show the desktop through it, and over a white page the shadow is what
    /// keeps a letter's edge from fading into it. Frozen, so one serves all.
    /// </summary>
    public static readonly DropShadowEffect TextShadow = FrozenShadow();

    private readonly Rect? fixedArea;
    private readonly Grid root = new();
    private readonly DockSurface surface = new();
    private readonly Grid layer = new() { Background = Brushes.Transparent };
    private readonly RectangleGeometry clip = new() { RadiusX = DockSurface.Radius, RadiusY = DockSurface.Radius };
    private readonly Border collapsedHost = new() { Width = CollapsedWidth, Height = CollapsedHeight, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
    /// <summary>A canvas lets the open words be measured at their own width rather than the window's, which follows them.</summary>
    private readonly Canvas stage = new();
    private readonly Grid expandedHost = new() { MaxWidth = MaxOpenWidth, MaxHeight = TallestBar };
    private readonly ContentPresenter expandedContent = new();
    /// <summary>Under the words, which end 10 px above the glass's edge: the line sits 8 px under the buttons.</summary>
    private readonly Border countdown = new() { Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(12, -2, 12, 8), Visibility = Visibility.Collapsed };
    private readonly ScaleTransform countdownScale = new(1, 1);
    private readonly Button close;
    private readonly Button overlayClose;
    private readonly TranslateTransform collapsedShift = new();
    private readonly TranslateTransform expandedShift = new();
    private readonly ScaleTransform expandedScale = new(1, 1);
    private readonly TranslateTransform overlayCloseShift = new();
    private bool overlayDismissable;
    private readonly DispatcherTimer idleClock = new(DispatcherPriority.Render) { Interval = ActiveTick };
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly DockMotion motion = new();
    /// <summary>The folded strip's size now: the full strip, or the quiet one while there is nothing to say.</summary>
    private Size folded = new(CollapsedWidth, CollapsedHeight);
    private bool quiet;
    private Rect placement;
    private Rect lastBar;
    /// <summary>Where the bar's middle stands along its edge, 0 to 1; see <see cref="Position"/>.</summary>
    private double position = 0.5;
    private DockEdge edge = DockEdge.Right;
    private bool shown;
    private bool expanded;
    private bool signStays;
    private bool rendering;
    private long frameBegan;
    /// <summary>How far the springs were stepped in the last frame, which a stalled frame makes longer than the time between two of the screen's.</summary>
    private TimeSpan lastStep;
    private TimeSpan lastFrame;
    /// <summary>The beat's time for the last of the screen's frames; none when the last step was not one of them.</summary>
    private TimeSpan? lastScreenFrame;
    private readonly ScreenBeat beat;
    /// <summary>When the pointer was last looked at, apart from <see cref="lastFrame"/>, which a waking frame resets.</summary>
    private TimeSpan lastLook;
    private bool pill;
    private Color? outline;
    private (int X, int Y, int Width, int Height) lastNative;
    private bool hideFromCapture;
    private static bool affinityFailureLogged;

    /// <param name="area">The work area to sit on the right edge of, instead of the primary screen's — off the screen, for a test that renders it.</param>
    public SideDock(Rect? area = null)
    {
        fixedArea = area;
        Title = "kritzel";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // A navy object reads the same in light and dark Windows: white words,
        // the brand's dark set of controls, whatever the rest of kritzel wears.
        ThemeMode = ThemeMode.Dark;
        BrandTheme.Apply(Resources, dark: true, glass: true);
        // Its fields stand in line with its buttons, which are smaller than a window's.
        Resources["ControlCornerRadius"] = new CornerRadius(DockButtonRadius);

        close = new Button
        {
            Content = new TextBlock { Text = "",FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8 },
            Width = CloseSize,
            Height = CloseSize,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 5, 5, 0),
            MinWidth = 0,
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Focusable = false,
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.Hand,
        };
        close.SetResourceReference(StyleProperty, "Brand.Button");
        Rounding.SetRadius(close, new CornerRadius(CloseSize / 2));
        close.BorderThickness = new Thickness(0);
        close.Background = Brushes.Transparent;
        close.SetResourceReference(ForegroundProperty, Brand.Text);
        close.Click += (_, _) => Dismissed?.Invoke(this, EventArgs.Empty);

        overlayClose = new Button
        {
            Content = new TextBlock { Text = "\uE8BB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 7.5 },
            Width = OverlayCloseSize,
            Height = OverlayCloseSize,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Focusable = false,
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.Hand,
            RenderTransform = overlayCloseShift,
        };
        overlayClose.SetResourceReference(StyleProperty, "Brand.Button");
        Rounding.SetRadius(overlayClose, new CornerRadius(OverlayCloseSize / 2));
        // No face of its own: the surface draws the badge from the card's glass
        // and edge, and the button adds only the light under the pointer.
        overlayClose.BorderThickness = new Thickness(0);
        overlayClose.Background = Brushes.Transparent;
        overlayClose.SetResourceReference(ForegroundProperty, Brand.Text);
        Say();
        overlayClose.Click += (_, _) => Dismissed?.Invoke(this, EventArgs.Empty);
        overlayClose.MouseEnter += (_, _) => Wake();
        overlayClose.MouseLeave += (_, _) => Wake();

        var countdownFill = new Border { CornerRadius = new CornerRadius(1), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = countdownScale };
        countdownFill.SetResourceReference(Border.BackgroundProperty, Brand.Accent);
        countdown.Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        countdown.Child = countdownFill;

        // The words, the line under them, and the close button over their top
        // right corner.
        expandedHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        expandedHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        expandedHost.Children.Add(expandedContent);
        Grid.SetRow(countdown, 1);
        expandedHost.Children.Add(countdown);
        expandedHost.Children.Add(close);
        expandedHost.RenderTransform = new TransformGroup { Children = { expandedScale, expandedShift } };
        collapsedHost.RenderTransform = collapsedShift;
        stage.Children.Add(expandedHost);
        layer.Children.Add(collapsedHost);
        layer.Children.Add(stage);
        // The layer is see-through but not empty, so the pointer resting between
        // two buttons is still on the bar; clipped to the glass, it answers the
        // pointer nowhere else, and Windows hands those clicks to what is behind.
        layer.Clip = clip;
        layer.PreviewMouseLeftButtonDown += (_, args) => Pressed(args.OriginalSource as DependencyObject);
        layer.PreviewMouseMove += (_, _) => PointerMoved();
        layer.PreviewMouseLeftButtonUp += (_, args) => args.Handled |= Released(args.OriginalSource as DependencyObject);
        // Capture taken by another window, or by Windows for a dialog, ends the
        // press without a release ever arriving, and the bar must not wait for one.
        layer.LostMouseCapture += (_, _) => CancelPress();
        // Every button's click, the ones whose own handlers mark it handled too.
        layer.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => ButtonClicked()), handledEventsToo: true);
        // The quiet strip looks in on itself only ten times a second; a pointer
        // that WPF sees arrive or leave starts the smooth frames at once. The
        // frames still decide by the pointer's position alone, so a word from
        // WPF only ever makes them look sooner.
        layer.MouseEnter += (_, _) => Wake();
        layer.MouseLeave += (_, _) => Wake();
        surface.IsHitTestVisible = false;

        root.Width = Room.Width;
        root.Height = Room.Height;
        root.Children.Add(surface);
        root.Children.Add(layer);
        root.Children.Add(overlayClose);
        Content = root;
        UpdateFolded();
        Apply();
        beat = new ScreenBeat(Dispatcher, OnScreenFrame);
        if (Environment.GetEnvironmentVariable("KRITZEL_DOCK_TRACE") == "1") Traced = DockTraceFile.Write;

        idleClock.Tick += (_, _) =>
        {
            Watchdog();
            // While the screen's own frames come, they alone move the bar. A
            // step from this clock between two of them made WPF draw out of
            // turn and skip the frame after, which showed as a stutter in
            // every opening and fold. Frames that have stopped coming with
            // the motion unfinished, as when the screen is off, are stood in for.
            if (rendering && watch.Elapsed - lastFrame < FramesOverdue) return;
            if (Frame(null)) Wake();
        };
        // The idle clock carries the watchdog and the pointer's looks while no
        // smooth frames run, so it runs whenever the window is on screen, by
        // whichever way it got there, and only then.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) idleClock.Start();
            else idleClock.Stop();
        };
        SourceInitialized += (_, _) =>
        {
            KeepOutOfTheWay();
            ApplyCaptureAffinity();
        };
        Loaded += (_, _) => Apply();
        KeyDown += OnKeyDown;
        // The keyboard leaving with the foreground lets go of the bar, which
        // the frames then answer by folding it.
        Deactivated += (_, _) => Wake();
        Closed += (_, _) =>
        {
            idleClock.Stop();
            StopRendering();
            beat.Dispose();
            zones?.Close();
        };
    }

    /// <summary>Raised once per frame while the bar is on screen, before it moves: the controller's moment to count down and feed the bars.</summary>
    public event Action<TimeSpan>? Tick;

    /// <summary>The close button, or Esc.</summary>
    public event EventHandler? Dismissed;

    /// <summary>Enter.</summary>
    public event EventHandler? Primary;

    /// <summary>A click on the folded sign, on the sign that stays while the bar is open, or beside the buttons of an open bar that asks nothing.</summary>
    public event EventHandler? SignClicked;

    /// <summary>
    /// The bar was dragged along its edge or docked to another: the edge it is
    /// on and where its middle now is along it, as a share of the edge's length.
    /// </summary>
    public event Action<DockEdge, double>? Moved;

    /// <summary>
    /// The bar docked to another edge: what is built for an edge — the order and
    /// direction of the buttons, the meter's bars — has to be built again.
    /// </summary>
    public event EventHandler? EdgeChanged;

    /// <summary>Whether the bar is wanted on screen; it slides in or out from the edge.</summary>
    public bool Shown => shown;

    public bool Expanded => expanded;

    /// <summary>The time left for the question shown, from 1 to 0, as a line along the bottom; null for none.</summary>
    public double? Countdown
    {
        set
        {
            countdown.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            if (value is { } left) countdownScale.ScaleX = Math.Clamp(left, 0, 1);
        }
    }

    /// <summary>Whether a click on the folded bar does something — then the pointer says so.</summary>
    public bool SignIsButton
    {
        set => collapsedHost.Cursor = value ? Cursors.Hand : null;
    }

    /// <summary>The recording's and the progress bar's shape: a pill whose ends are half circles, which grows only along its edge.</summary>
    public bool Pill
    {
        get => pill;
        set
        {
            if (value == pill) return;
            pill = value;
            Wake();
        }
    }

    /// <summary>A line round the glass in this colour, or none: the pill of a call being recorded.</summary>
    public Color? Outline
    {
        get => outline;
        set
        {
            if (value == outline) return;
            outline = value;
            Apply();
        }
    }

    /// <summary>
    /// The quiet strip: thin, fainter glass while folded, slower to open and
    /// slower to look in on itself. It grows to the full glass as it opens, so
    /// the buttons in it read as well as any other.
    /// </summary>
    public bool Quiet
    {
        get => quiet;
        set
        {
            if (value == quiet) return;
            quiet = value;
            UpdateFolded();
            idleClock.Interval = value ? QuietTick : ActiveTick;
            Wake();
        }
    }

    /// <summary>The folded strip for this edge and this kind of strip: upright on the sides, lying down on the bottom.</summary>
    private void UpdateFolded()
    {
        var (across, tall) = DockGeometry.FoldedSize(edge, quiet);
        folded = new Size(across, tall);
        collapsedHost.Width = across;
        collapsedHost.Height = tall;
        // The sign sits on the screen-edge side of the window, in the middle along the edge.
        collapsedHost.HorizontalAlignment = edge switch
        {
            DockEdge.Left => HorizontalAlignment.Left,
            DockEdge.Bottom => HorizontalAlignment.Center,
            _ => HorizontalAlignment.Right,
        };
        collapsedHost.VerticalAlignment = edge == DockEdge.Bottom ? VerticalAlignment.Bottom : VerticalAlignment.Center;
    }

    /// <summary>
    /// The screen edge the bar is docked to. Set from the settings; a bar being
    /// dragged keeps the edge it is dropped on, and one on its way into a dock
    /// takes the new edge at once so its size and corners glide with it.
    /// </summary>
    public DockEdge Edge
    {
        get => edge;
        set
        {
            if (value == edge || detached) return;
            ChangeEdge(value);
        }
    }

    private void ChangeEdge(DockEdge next)
    {
        edge = next;
        UpdateFolded();
        EdgeChanged?.Invoke(this, EventArgs.Empty);
        Apply();
        Wake();
    }

    /// <summary>Whether the open bar has a close button (and Esc means it).</summary>
    public bool Dismissable
    {
        get => close.Visibility == Visibility.Visible;
        set => close.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Whether the open bar shows a small protruding circular close badge at its top-left corner.</summary>
    public bool OverlayDismissable
    {
        get => overlayDismissable;
        set
        {
            if (value == overlayDismissable) return;
            overlayDismissable = value;
            overlayClose.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Apply();
        }
    }

    /// <summary>The protruding overlay close badge, for layout checks in tests.</summary>
    internal Button OverlayCloseButton => overlayClose;

    /// <summary>Where the protruding overlay close badge stands inside the window.</summary>
    internal Rect OverlayCloseRect => new(lastBar.Left - OverlayCloseOverhang, lastBar.Top - OverlayCloseOverhang, OverlayCloseSize, OverlayCloseSize);

    /// <summary>
    /// Keeps the bar out of screen sharing, recordings of the screen and
    /// screenshots — Windows leaves it out of every capture and the person at
    /// the screen still sees it.
    /// </summary>
    public bool HideFromCapture
    {
        get => hideFromCapture;
        set
        {
            hideFromCapture = value;
            ApplyCaptureAffinity();
            zones?.Capture(value);
        }
    }

    /// <summary>
    /// Where the bar's middle stands along its edge, 0 to 1: from the top of the
    /// work area on the side edges, from its left on the bottom edge.
    /// </summary>
    public double Position
    {
        get => position;
        set
        {
            var next = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;
            if (next == position || dragging) return;
            position = next;
            Apply();
        }
    }

    /// <summary>The element the bar is drawn into, without the window around it: for the tests' pictures.</summary>
    internal FrameworkElement Surface => root;

    /// <summary>Where the glass is inside the window, as drawn now.</summary>
    internal Rect Bar => surface.Bar;

    /// <summary>The line round the glass as drawn now, and how round its corners are: for the tests.</summary>
    internal Color? SurfaceOutline => surface.Outline;

    internal double CornerRadius => surface.CornerRadius;

    /// <summary>Where the window stands on the work area, in device-independent pixels.</summary>
    internal Rect Placement => placement;

    /// <summary>What the folded bar shows: for the tests, which check it fits the strip.</summary>
    internal FrameworkElement? Sign => collapsedHost.Child as FrameworkElement;

    /// <summary>The words of the open bar, as laid out: for the tests.</summary>
    internal FrameworkElement Words => expandedHost;

    /// <summary>Frames drawn and the time our own work in them took: for the measurement of what a hover costs.</summary>
    internal int FrameCount { get; set; }
    internal TimeSpan FrameTime { get; set; }
    internal bool Animating => rendering;

    /// <summary>Without animations or with them, whatever Windows is set to: a test sets it, as it cannot change the desk's settings.</summary>
    internal bool? ReducedMotionOverride { get; set; }

    /// <summary>
    /// Told of every frame, of every move Windows was asked to make with the
    /// window, of new content and of every opening and folding, each with the
    /// bar as it stood then: for the tests that hold the motion to its
    /// promises, and for the file KRITZEL_DOCK_TRACE=1 writes into the temp
    /// folder. Nobody listening costs one null check.
    /// </summary>
    internal Action<DockEvent>? Traced { get; set; }

    /// <param name="took">How long the frame's own work or the call to Windows took.</param>
    private void Trace(DockEventKind kind, TimeSpan took = default)
    {
        if (Traced is not { } traced) return;
        traced(new DockEvent(kind, watch.Elapsed, expanded, visit.Hovered, visit.Over, motion.Width, motion.Height, motion.Reveal, motion.Slide,
            motion.ContentFade, lastBar, lastNative, motion.GlassAtRest, lastScreenFrame is not null, took, lastStep));
    }

    /// <summary>
    /// What the bar shows: a sign for when it is folded and the words for when it
    /// is open. Whatever was there is replaced at once and the new fades in.
    /// </summary>
    /// <param name="signStays">
    /// The sign stays where it is while the bar opens, and the words take the
    /// room to its left: for the check, which opens only to a button
    /// beside it and should not blink out and back in to do it.
    /// </param>
    public void SetContent(UIElement? sign, UIElement? words, bool signStays = false)
    {
        ReturnKeyboard();
        Detach(sign);
        Detach(words);
        collapsedHost.Child = sign;
        expandedContent.Content = words;
        this.signStays = signStays;
        // Without a background of its own the open part lets the pointer reach
        // the sign under it, which is then still a button.
        expandedHost.Background = signStays ? null : Brushes.Transparent;
        // Laid out now, when the content changes, and not on the first frame of
        // the hover that opens it: that frame should only move the glass.
        expandedHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        motion.FadeInContent();
        Trace(DockEventKind.Content);
        Wake();
    }

    /// <summary>Slides the bar in from the edge, or out to it.</summary>
    public void Present(bool on)
    {
        if (on == shown) return;
        shown = on;
        if (on)
        {
            if (!IsVisible)
            {
                // From hidden, the bar comes in already at its size and in its
                // shape: it slides, and does not also grow on the way.
                motion.Place(Pose with { Shown = false });
                ForgetPointer();
                // Drawn and placed before it is shown, so the first picture on screen is already the right one.
                Apply();
                Show();
                // The clocks start once the window is there: building it the
                // first time takes a moment that nobody saw the bar in.
                lastLook = watch.Elapsed;
                idleClock.Start();
            }
        }
        else ReturnKeyboard();
        Wake();
    }

    public void Expand(bool open)
    {
        if (open == expanded) return;
        expanded = open;
        if (!open) ReturnKeyboard();
        Trace(open ? DockEventKind.Opened : DockEventKind.Folded);
        Wake();
    }

    /// <summary>Puts everything where it is headed at once: no motion, for pictures and for tests.</summary>
    internal void Settle()
    {
        UpdateLayout();
        motion.Settle(Pose);
        Apply();
        UpdateLayout();
    }

    /// <summary>One frame of the motion, a chosen time long: for tests that look at every frame of it.</summary>
    internal void Advance(double seconds)
    {
        motion.Step(Pose, seconds, reduced: false);
        Apply();
        UpdateLayout();
    }

    /// <summary>
    /// The open bar's size: its words' own width, up to <see cref="MaxOpenWidth"/>,
    /// and their height, but never smaller than the folded strip. Measured as the
    /// canvas measures them, so asking every frame costs nothing once laid out.
    /// </summary>
    private Size OpenSize()
    {
        expandedHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var wanted = expandedHost.DesiredSize;
        return new Size(
            Math.Clamp(Math.Ceiling(wanted.Width), folded.Width, MaxOpenWidth),
            Math.Clamp(Math.Ceiling(wanted.Height), folded.Height, TallestBar));
    }

    /// <summary>Open, and with something to open to: a sign with no words stays a sign, pointed at or not.</summary>
    private bool Opening => expanded && expandedContent.Content is not null;

    /// <summary>How large the glass is to be: as its words need it, or as the folded strip.</summary>
    private Size WantedSize => Opening ? OpenSize() : folded;

    /// <summary>What the bar is on its way to.</summary>
    private DockPose Pose
    {
        get
        {
            var size = WantedSize;
            return new(size.Width, size.Height, Opening, shown, pill, DockGeometry.IsHorizontal(edge));
        }
    }

    private bool ReducedMotion => ReducedMotionOverride ?? !SystemParameters.ClientAreaAnimation;

    private void Wake()
    {
        if (rendering || !IsVisible) return;
        rendering = true;
        lastFrame = watch.Elapsed;
        lastScreenFrame = null;
        beat.Start();
    }

    private void StopRendering()
    {
        if (!rendering) return;
        rendering = false;
        beat.Stop();
    }

    private void OnScreenFrame(TimeSpan composed)
    {
        // A beat that was already on its way when the motion ended.
        if (!rendering) return;
        var started = Stopwatch.GetTimestamp();
        var moving = Frame(composed);
        FrameCount++;
        FrameTime += Stopwatch.GetElapsedTime(started);
        if (!moving) StopRendering();
    }

    /// <summary>One step of everything. Returns whether anything still moves, so smooth frames are spent only on motion.</summary>
    /// <param name="screenFrame">
    /// For one of the screen's own frames, when Windows composed the frame
    /// before it, on the beat's clock; null for a step on the idle clock.
    /// </param>
    private bool Frame(TimeSpan? screenFrame)
    {
        frameBegan = Stopwatch.GetTimestamp();
        var now = watch.Elapsed;
        var elapsed = now - lastFrame;
        if (screenFrame is { } composed)
        {
            // From one of the screen's frames to the next the glass moves by
            // the time between the two as the screen shows them, not by when
            // this thread got round to each: the thread is a few milliseconds
            // early or late from frame to frame, and steps measured by its
            // clock were uneven by as much, which the eye reads as a judder.
            if (lastScreenFrame is { } before && composed > before) elapsed = composed - before;
            lastScreenFrame = composed;
        }
        else lastScreenFrame = null;
        if (elapsed <= TimeSpan.Zero) return true;
        lastFrame = now;
        // The pointer's clocks run on the wall clock, and only the springs and
        // the controller's clocks take the capped step: with the cap on the
        // pointer's too, the quiet strip's looks a quarter of a second apart
        // each counted for less than they were, and its open delay took three
        // times as long as it said. The controller's clocks keep the cap, as a
        // question's time should not run out in a stall nobody could answer in;
        // they run while the bar has something to say, when frames come thirty
        // times a second and the cap does not bite.
        var real = now - lastLook;
        lastLook = now;
        if (real > LongestLook) real = LongestLook;
        // After a stall a frame stands for at most a tenth of a second, not the whole stall.
        if (elapsed > TimeSpan.FromMilliseconds(100)) elapsed = TimeSpan.FromMilliseconds(100);

        if (!PointerTrackingSuspended) TrackPointer(real);
        Tick?.Invoke(elapsed);

        // A drag that polls the pointer itself as well as hearing WPF about it,
        // so a bar the pointer outruns still follows; then where the bar is
        // headed — the pointer while held, the dock after a drop.
        if (detached) Drag();
        if (floating && !detached) motion.Land(DockCentre);
        var seconds = elapsed.TotalSeconds;
        lastStep = TimeSpan.FromSeconds(motion.Step(Pose, seconds, ReducedMotion));
        zones?.Step(seconds);
        // Arrived in the dock: from here the edge places the window again.
        if (floating && !detached && motion.Landed) floating = false;
        Apply();
        Trace(DockEventKind.Frame, Stopwatch.GetElapsedTime(frameBegan));

        if (!shown && motion.Gone(ReducedMotion))
        {
            idleClock.Stop();
            StopRendering();
            Hide();
            ForgetPointer();
            return false;
        }
        // An open bar looks for the pointer as often as a frame comes, so one
        // the pointer left without a word from WPF still folds on time; only
        // the folded quiet strip looks in just a few times a second.
        var interval = quiet && !visit.Hovered && !expanded ? QuietTick : ActiveTick;
        if (idleClock.Interval != interval) idleClock.Interval = interval;
        // A pointer that has arrived or left, and that the bar has not yet
        // answered by opening or folding, keeps the frames coming until it has.
        var pointerPending = visit.Over != visit.Hovered;
        var zonesMoving = zones is { Busy: true };
        return pointerPending || floating || zonesMoving || !motion.AtRest;
    }

    /// <summary>
    /// The glass inside the window, always in the middle along the edge.
    /// Docked it stands <see cref="DockGeometry.Gap"/> in from the window's
    /// screen-edge side, moved <see cref="DockMotion.Slide"/> toward the edge to hide;
    /// carried off its edge it stands in the window's middle, and it glides
    /// from the one to the other with <see cref="DockMotion.Docked"/>. In the middle it is
    /// in the same place whichever edge it belongs to, so a drop onto another
    /// edge, which turns everything round at once, does not move the glass in
    /// its window.
    /// </summary>
    private Rect BarRect(double across, double tall)
    {
        var dock = Math.Clamp(motion.Docked, 0, 1);
        var gap = DockGeometry.Gap;
        var along = Along(across, tall);
        var middleX = (Room.Width - across) / 2;
        var middleY = (Room.Height - tall) / 2;
        return edge switch
        {
            DockEdge.Left => new Rect(middleX + (gap - middleX) * dock - motion.Slide, middleY + along, across, tall),
            DockEdge.Bottom => new Rect(middleX + along, middleY + (Room.Height - gap - tall - middleY) * dock + motion.Slide, across, tall),
            _ => new Rect(middleX + (Room.Width - gap - across - middleX) * dock + motion.Slide, middleY + along, across, tall),
        };
    }

    /// <summary>
    /// How far the glass's middle stands from the window's along the edge.
    /// Both are kept on the work area at the bar's place along the edge, each
    /// by its own length, the glass a gap short of either end; in the middle
    /// of an edge they coincide, and at an end the glass stands nearer the end
    /// than the window can. As the glass is never longer than the window less
    /// that gap, it always fits inside it.
    /// </summary>
    /// <remarks>
    /// The window stays where it is while the glass grows and folds inside it,
    /// at the ends of an edge too. A window that followed the glass's middle
    /// there moved on every frame of a hover, and Windows shows a moved
    /// see-through window with its old picture until WPF has drawn the new
    /// one, so the glass shook by the length of each step.
    /// </remarks>
    private double Along(double across, double tall)
    {
        var area = AreaBox;
        var glass = DockGeometry.Place(edge, area, across, tall, position, DockGeometry.Gap).Centre;
        var window = DockGeometry.Place(edge, area, Room.Width, Room.Height, position).Centre;
        return DockGeometry.IsHorizontal(edge) ? glass.X - window.X : glass.Y - window.Y;
    }

    private double lastRadius = DockSurface.Radius;
    private Color? lastOutline;
    private double lastBadgeShown;

    /// <summary>Draws the bar where the springs have it, and stands the window where that puts the glass on the screen.</summary>
    private void Apply()
    {
        // A spring that was already moving fast when its target changed can
        // swing a hair past it; the glass never reaches past the window for that.
        var across = Math.Clamp(motion.Width, 0, Room.Width);
        var tall = Math.Clamp(motion.Height, 0, Room.Height);
        var bar = BarRect(across, tall);
        // Redrawn only when the shape moved: on the frames where only the meter
        // moves, nothing about the glass has to be built again.
        // Floating off the edge, the glass is a whole rounded shape on every
        // side: the panel softly rounded at all four corners, the pill with
        // round ends of half its thickness. It used to stand flush on the
        // edge and run past it to square that side, which a gap has no use for.
        var pillness = Math.Clamp(motion.Round, 0, 1);
        var thickness = DockGeometry.IsHorizontal(edge) ? tall : across;
        var radius = DockSurface.Radius + (thickness / 2 - DockSurface.Radius) * pillness;
        // The quiet strip is only softly rounded folded, a capsule read as a
        // sharp sliver; opened, its corners run parallel to its buttons': their
        // radius plus the margin around them.
        if (quiet && !pill)
            radius = QuietFoldedRadius + (QuietOpenRadius - QuietFoldedRadius) * Math.Clamp(motion.Reveal, 0, 1);
        var badgeShown = overlayDismissable ? Math.Clamp((motion.Reveal - 0.5) * 2, 0, 1) * Math.Clamp(motion.ContentFade, 0, 1) : 0;
        if (bar != lastBar || radius != lastRadius || outline != lastOutline || badgeShown != lastBadgeShown)
        {
            lastBadgeShown = badgeShown;
            lastBar = bar;
            lastRadius = radius;
            lastOutline = outline;
            surface.Update(bar, radius, outline, 1 - pillness, badgeShown > 0 ? OverlayCloseRect : Rect.Empty, badgeShown);
            clip.Rect = bar.Width > 0 && bar.Height > 0 ? bar : Rect.Empty;
            clip.RadiusX = clip.RadiusY = radius;
        }
        // The sign stands on the window's screen-edge side and goes wherever
        // the glass's screen-edge side goes: toward the edge to leave, toward
        // the window's middle when the bar is carried.
        // Along the edge it follows the glass's middle, which at an end of the
        // edge is off the window's.
        collapsedShift.X = edge switch
        {
            DockEdge.Left => bar.Left,
            DockEdge.Bottom => bar.Left + bar.Width / 2 - Room.Width / 2,
            _ => bar.Right - Room.Width,
        };
        collapsedShift.Y = edge == DockEdge.Bottom ? bar.Bottom - Room.Height : bar.Top + bar.Height / 2 - Room.Height / 2;
        var words = expandedHost.DesiredSize;
        // The words sit against the screen-edge side of the glass and in the
        // middle along it, as the sign does.
        expandedShift.X = edge switch
        {
            DockEdge.Left => bar.Left,
            DockEdge.Bottom => Math.Round(bar.Left + (bar.Width - words.Width) / 2),
            _ => bar.Right - words.Width,
        };
        expandedShift.Y = edge == DockEdge.Bottom
            ? bar.Bottom - words.Height
            : Math.Round(bar.Top + (bar.Height - words.Height) / 2);
        // The quiet strip's buttons nearly fill its glass, so they grow and
        // shrink with it: standing still, they were sliced off by the folding
        // glass while they could still be seen.
        var fit = quiet && words.Width > 0 && words.Height > 0 ? Math.Min(1, Math.Min(bar.Width / words.Width, bar.Height / words.Height)) : 1;
        expandedScale.ScaleX = expandedScale.ScaleY = fit;
        if (fit < 1)
        {
            expandedShift.X = bar.Left + (bar.Width - words.Width * fit) / 2;
            expandedShift.Y = bar.Top + (bar.Height - words.Height * fit) / 2;
        }
        if (quiet && !signStays)
        {
            // Both come from and go to the middle of the glass, so the grip
            // takes over where the buttons went.
            var (offX, offY) = ((bar.Width - folded.Width) / 2, (bar.Height - folded.Height) / 2);
            if (edge == DockEdge.Bottom) collapsedShift.Y -= offY;
            else collapsedShift.X += edge == DockEdge.Left ? offX : -offX;
        }
        overlayCloseShift.X = bar.Left - OverlayCloseOverhang;
        overlayCloseShift.Y = bar.Top - OverlayCloseOverhang;
        // Last, with the glass where it now is in the window.
        PlaceWindow();
        // Words come in over the second half of the opening and leave over the
        // first half of the folding, so the bar never shows half a sentence over
        // a half-grown panel; a sign that stays simply stays.
        var open = Math.Clamp(motion.Reveal, 0, 1);
        var fade = Math.Clamp(motion.ContentFade, 0, 1);
        collapsedHost.Opacity = (signStays ? 1 : Math.Clamp(1 - open * (quiet ? 3 : 2), 0, 1)) * fade;
        // On the quiet strip the buttons shrink with the glass and so may be
        // seen for longer: the glass is never empty between them and the grip.
        expandedHost.Opacity = (quiet ? Math.Clamp((open - 0.3) / 0.55, 0, 1) : Math.Clamp((open - 0.5) * 2, 0, 1)) * fade;
        overlayClose.Opacity = expandedHost.Opacity;
        collapsedHost.IsHitTestVisible = signStays || open < 0.5;
        expandedHost.IsHitTestVisible = open >= 0.5;
        overlayClose.IsHitTestVisible = overlayDismissable && open >= 0.5;
        // The quiet strip's glass is fainter folded and full once open, along
        // the same reveal as the words, so it never jumps.
        surface.Opacity = quiet ? QuietGlass + (1 - QuietGlass) * open : 1;
        Opacity = motion.Opacity;
    }

    private Rect Area => fixedArea ?? SystemParameters.WorkArea;

    private DockBox AreaBox => new(Area.Left, Area.Top, Area.Width, Area.Height);

    /// <summary>
    /// Stands the window flush on its edge of the work area, with the glass
    /// floating the gap off that edge inside it, its middle at the chosen
    /// place along it but never past either end of the area; or, while
    /// the bar is off its edge, with the glass's middle where the floating
    /// springs have it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The window is kept on the area by its own, unchanging size, so a hover
    /// never moves it; the glass inside it moves toward an end of the edge
    /// instead (<see cref="Along"/>), and so it never steps aside from under
    /// the pointer that reached the folded strip there.
    /// </para>
    /// <para>
    /// Position and size go to Windows in one SetWindowPos: set one after the
    /// other through WPF, they were two moves, and the bar stood off the screen's
    /// edge for a frame in between. The size is the same on every call, and a
    /// frame that moves nothing makes no call; in the middle of an edge a
    /// hover makes none at all.
    /// </para>
    /// </remarks>
    private void PlaceWindow()
    {
        var area = Area;
        if (floating)
        {
            var middle = new Point(lastBar.Left + lastBar.Width / 2, lastBar.Top + lastBar.Height / 2);
            placement = new Rect(motion.Centre.X - middle.X, motion.Centre.Y - middle.Y, Room.Width, Room.Height);
        }
        else
        {
            var box = DockGeometry.Place(edge, AreaBox, Room.Width, Room.Height, position);
            placement = new Rect(box.Left, box.Top, box.Width, box.Height);
        }
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            Left = placement.Left;
            Top = placement.Top;
            Width = placement.Width;
            Height = placement.Height;
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        var across = (int)Math.Round(placement.Width * dpi.DpiScaleX);
        var tall = (int)Math.Round(placement.Height * dpi.DpiScaleY);
        var x = (int)Math.Round(placement.Left * dpi.DpiScaleX);
        var y = (int)Math.Round(placement.Top * dpi.DpiScaleY);
        // Docked, flush on the screen's own pixels at the edge, whatever the rounding of the size.
        if (!floating)
        {
            switch (edge)
            {
                case DockEdge.Right: x = (int)Math.Round(area.Right * dpi.DpiScaleX) - across; break;
                case DockEdge.Left: x = (int)Math.Round(area.Left * dpi.DpiScaleX); break;
                default: y = (int)Math.Round(area.Bottom * dpi.DpiScaleY) - tall; break;
            }
        }
        if (lastNative == (x, y, across, tall)) return;
        lastNative = (x, y, across, tall);
        var began = Stopwatch.GetTimestamp();
        DockNative.Place(handle, x, y, across, tall);
        Trace(DockEventKind.Window, Stopwatch.GetElapsedTime(began));
    }

    internal static void Detach(UIElement? element)
    {
        switch (element is FrameworkElement { Parent: { } parent } ? parent : null)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator: decorator.Child = null; break;
            case ContentPresenter presenter: presenter.Content = null; break;
            case ContentControl control: control.Content = null; break;
        }
    }

    /// <summary>The words that belong to the bar itself, in the language of the moment.</summary>
    internal void Say()
    {
        AutomationProperties(close, T("Close", "Schließen"));
        AutomationProperties(overlayClose, T("Close", "Schließen"));
        overlayClose.ToolTip = T("Close", "Schließen");
    }

    private static void AutomationProperties(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    private static DropShadowEffect FrozenShadow()
    {
        var shadow = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 1, BlurRadius = 2, Opacity = 0.55 };
        shadow.Freeze();
        return shadow;
    }

    private void KeepOutOfTheWay()
    {
        DockNative.KeepOutOfTheWay(new WindowInteropHelper(this).Handle);
        // The size and place worked out before there was a window to move.
        PlaceWindow();
    }

    private void ApplyCaptureAffinity()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || DockNative.HideFromCapture(handle, hideFromCapture)) return;
        // The bar is then simply visible in a shared screen, which is said once
        // in the log, not on screen.
        var error = Marshal.GetLastWin32Error();
        if (affinityFailureLogged) return;
        affinityFailureLogged = true;
        App.WriteCrashLog(new Win32Exception(error, "The bar at the screen edge could not be hidden from screen capture."));
    }

    /// <summary>Whether Windows leaves the bar out of screen captures now: for the tests.</summary>
    internal bool IsExcludedFromCapture => DockNative.IsHiddenFromCapture(new WindowInteropHelper(this).Handle);
}
