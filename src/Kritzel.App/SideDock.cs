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
/// What it shows is <see cref="DockController"/>'s business; this is the glass,
/// the motion and the manners.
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
/// <para>
/// Everything that moves is a critically damped spring: it starts from where
/// it is and as fast as it is already going, so a pointer that comes back half
/// way through a fold turns the bar round without a jerk, and it slows into
/// place rather than stopping dead. Folding is a little quicker than opening,
/// because a bar the pointer has left should be out of the way at once.
/// </para>
/// </remarks>
internal sealed class SideDock : Window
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
    /// The window, always: room for the largest open bar on any edge. It is
    /// never resized, so no frame can show the glass of one size in the window
    /// of another. What a larger see-through window costs is a megabyte of
    /// picture, of which only the part that changed is drawn again. The window
    /// stands flush on the screen's edge and the glass floats
    /// <see cref="DockGeometry.Gap"/> inside it, so the window is that much
    /// larger across the edge and, for a glass kept the gap off an end of the
    /// edge, along it.
    /// </summary>
    internal static readonly Size Room = new(MaxOpenWidth + DockGeometry.Gap, TallestBar + DockGeometry.Gap);
    /// <summary>
    /// The corners of every button on the bar: a pill end looked odd on buttons
    /// 24 to 30 pixels tall, a square one would clash with the rounded glass.
    /// </summary>
    public const double DockButtonRadius = 6;
    /// <summary>The quiet strip's corners folded, and open around its buttons: their radius plus the 6 px margin.</summary>
    private const double QuietFoldedRadius = 3;
    private const double QuietOpenRadius = DockButtonRadius + 6;
    /// <summary>The round buttons of the pill: as wide as the folded strip less three pixels of glass on either side.</summary>
    public const double PillButton = DockGeometry.StripThickness - 6;
    /// <summary>How far the pointer must move with the button down before a press is a drag and not a click.</summary>
    private const double DragSlop = 4;
    /// <summary>
    /// The spring's response while the bar opens, in seconds: most of the way
    /// in about 150 ms, which reads as quick without the snap of a cut.
    /// </summary>
    internal const double OpenResponse = 0.28;
    /// <summary>Folding is quicker than opening: once the pointer has gone the bar should be out of the way at once.</summary>
    internal const double FoldResponse = 0.22;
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
    /// <summary>How long the pointer must rest on the bar before it opens, so a mouse on its way to a scroll bar does not open it.</summary>
    private static readonly TimeSpan OpenAfter = TimeSpan.FromMilliseconds(100);
    /// <summary>
    /// Longer for the quiet strip, which stands on the edge all day where scroll
    /// bars and window corners are: it should open for a pointer that means it.
    /// </summary>
    private static readonly TimeSpan QuietOpenAfter = TimeSpan.FromMilliseconds(250);
    /// <summary>
    /// The quiet strip has no clock to run and nothing moving, so it looks in
    /// ten times a second instead of thirty. Reading the pointer costs nothing,
    /// and at a quarter of a second between looks a resting pointer waited up
    /// to that long again before the strip even began to count, so it opened
    /// late or, to a pointer that had already given up, not at all.
    /// </summary>
    private static readonly TimeSpan QuietTick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ActiveTick = TimeSpan.FromMilliseconds(33);
    /// <summary>Short: a pointer that has left the bar should find it folded, not open behind it.</summary>
    private static readonly TimeSpan CloseAfter = TimeSpan.FromMilliseconds(60);
    /// <summary>
    /// The most one look at the pointer counts for: the pointer's clocks run on
    /// the wall clock, not on the springs' capped frames, but a window thread
    /// that stood still for seconds should not open the bar in one step.
    /// </summary>
    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(1);
    /// <summary>
    /// How long the pointer may be off the glass before the watchdog folds an
    /// open bar that only a pointer should hold open, whatever the frames think.
    /// </summary>
    internal static readonly TimeSpan WatchdogAfter = TimeSpan.FromMilliseconds(500);
    /// <summary>
    /// How long the screen's frames may stay away while something still moves
    /// before the idle clock takes a step in their place: more than two frames
    /// of a 60 Hz screen, so it never steps in between two frames that are
    /// coming, and less than the clock's own tick, so that with no frames at
    /// all — a window off every screen, a screen switched off — every tick steps.
    /// </summary>
    private static readonly TimeSpan FramesOverdue = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(160);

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
    private readonly TranslateTransform collapsedShift = new();
    private readonly TranslateTransform expandedShift = new();
    private readonly DispatcherTimer idleClock = new(DispatcherPriority.Render) { Interval = ActiveTick };
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private Spring width = new(CollapsedWidth, OpenResponse) { Tolerance = PixelRest };
    private Spring height = new(CollapsedHeight, OpenResponse) { Tolerance = PixelRest };
    /// <summary>From 0 folded to 1 open, moving with the size: what the crossfade follows.</summary>
    private Spring reveal = new(0, OpenResponse) { Tolerance = OpacityRest };
    private Spring slide = new(CollapsedWidth, SlideInResponse) { Tolerance = PixelRest };
    /// <summary>New content fades in over what was there; a spring too, so it eases in rather than ramping at a constant rate.</summary>
    private Spring contentFade = new(1, FadeResponse) { Tolerance = OpacityRest };
    /// <summary>The folded strip's size now: the full strip, or the quiet one while there is nothing to say.</summary>
    private Size folded = new(CollapsedWidth, CollapsedHeight);
    private bool quiet;
    private Rect placement;
    private Rect lastBar;
    /// <summary>Where the bar's middle stands along its edge, 0 to 1; see <see cref="Position"/>.</summary>
    private double position = 0.5;
    private DockEdge edge = DockEdge.Right;
    private double windowFade;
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
    private TimeSpan pointerOn;
    private TimeSpan pointerOff;
    /// <summary>
    /// Set by a click on one of the bar's buttons, which folds it: the pointer
    /// still resting there must leave the glass and come back before it opens
    /// the bar again, or the bar would open again under the very click that
    /// folded it.
    /// </summary>
    private bool disarmed;
    private bool buttonWasUp;
    /// <summary>The wall-clock time the pointer has been off the glass of a bar held open, for the watchdog.</summary>
    private readonly Stopwatch offGlass = new();
    private bool hovered;
    /// <summary>Whether the pointer was on the bar at the last look: the frames keep coming until the bar has answered it.</summary>
    private bool pointerOver;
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
    /// <summary>The glass's middle on the screen while floating, in device-independent pixels.</summary>
    private Spring floatX = new(0, FloatResponse) { Tolerance = PixelRest };
    private Spring floatY = new(0, FloatResponse) { Tolerance = PixelRest };
    /// <summary>
    /// 1 docked, the glass a <see cref="DockGeometry.Gap"/> in from the window's
    /// screen-edge side; 0 off the edge, in the window's middle: the glass's
    /// place in the window glides with it. Finer than a fade's rest,
    /// because it moves the glass by a hundred pixels from one end to the other.
    /// </summary>
    private Spring docked = new(1, DockResponse) { Tolerance = OpacityRest / 4 };
    /// <summary>
    /// 1 a pill, its ends round by half its thickness; 0 the panel, softly
    /// rounded at all four corners. A spring, so a recording that gives
    /// way to a question changes shape with the glass instead of in one frame.
    /// </summary>
    private Spring round = new(0, DockResponse) { Tolerance = OpacityRest };
    private bool pill;
    private Color? outline;
    private DockZones? zones;
    private (int X, int Y, int Width, int Height) lastNative;
    private bool hideFromCapture;
    private nint returnKeyboardTo;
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

        close = new Button
        {
            Content = new TextBlock { Text = "",FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8 },
            Width = 22,
            Height = 22,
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
        Rounding.SetRadius(close, new CornerRadius(DockButtonRadius));
        close.BorderThickness = new Thickness(0);
        close.Background = Brushes.Transparent;
        close.SetResourceReference(ForegroundProperty, Brand.Text);
        AutomationProperties(close, T("Close", "Schließen"));
        close.Click += (_, _) => Dismissed?.Invoke(this, EventArgs.Empty);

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
        expandedHost.RenderTransform = expandedShift;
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
    public bool Held => HeldOverride ?? (hovered || (KeyboardOnClick && (KeyboardOverride?.Invoke() ?? (IsKeyboardFocusWithin && IsActive))));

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

    /// <summary>
    /// The quiet strip: thin, fainter glass while folded, slower to open and
    /// slower to look in on itself. It grows to the full glass as it opens, so
    /// the buttons in it read as well as any other.
    /// </summary>
    /// <summary>The recording's and the progress bar's shape: a pill whose ends are half circles, which grows only along its edge.</summary>
    public bool Pill
    {
        get => pill;
        set
        {
            if (value == pill) return;
            pill = value;
            // Shown for the first time, the bar comes in already in its shape.
            if (!IsVisible) round.Snap(value ? 1 : 0);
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
    internal bool Disarmed => disarmed;

    /// <summary>Whether the open bar has a close button (and Esc means it).</summary>
    public bool Dismissable
    {
        get => close.Visibility == Visibility.Visible;
        set => close.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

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

    /// <summary>Whether the bar is pulled off its edge, with the drop zones showing: for the tests.</summary>
    internal bool Detached => detached;

    /// <summary>Whether the bar is off its edge or still gliding into a dock: for the tests.</summary>
    internal bool Floating => floating;

    /// <summary>The drop zones, or none while they have never been needed: for the tests.</summary>
    internal DockZones? Zones => zones;

    /// <summary>Whether the Esc key is down, whatever Windows says: a test sets it, as the bar never has the keyboard to hear it.</summary>
    internal Func<bool>? EscapeOverride { get; set; }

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

    /// <summary>
    /// Where the pointer is on the screen, in device-independent pixels; a test
    /// sets it to drag the bar and to point at it without a mouse. Set, it alone
    /// decides whether the pointer is on the bar.
    /// </summary>
    internal Func<Point>? PointerOverride { get; set; }

    /// <summary>Whether the main mouse button is down; a test sets it, having no mouse to press.</summary>
    internal Func<bool>? ButtonOverride { get; set; }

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
        traced(new DockEvent(kind, watch.Elapsed, expanded, hovered, pointerOver, width.Value, height.Value, reveal.Value, slide.Value,
            contentFade.Value, lastBar, lastNative, width.IsSettled && height.IsSettled, lastScreenFrame is not null, took, lastStep));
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
        contentFade.Snap(0);
        contentFade.Target = 1;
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
                // From hidden, the bar comes in already at its size: it slides,
                // and does not also grow on the way.
                var size = Opening ? OpenSize() : folded;
                width.Snap(size.Width);
                height.Snap(size.Height);
                reveal.Snap(Opening ? 1 : 0);
                slide.Snap(Depth);
                windowFade = 0;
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
        var size = Opening ? OpenSize() : folded;
        width.Snap(size.Width);
        height.Snap(size.Height);
        reveal.Snap(Opening ? 1 : 0);
        slide.Snap(shown ? 0 : Depth);
        contentFade.Snap(1);
        round.Snap(pill ? 1 : 0);
        windowFade = shown ? 1 : 0;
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

        var seconds = elapsed.TotalSeconds;
        var opening = Opening;
        var size = opening ? OpenSize() : folded;
        var growing = size.Width > width.Value || size.Height > height.Value;
        var started = Head(ref width, size.Width, growing ? OpenResponse : FoldResponse);
        started |= Head(ref height, size.Height, growing ? OpenResponse : FoldResponse);
        started |= Head(ref reveal, opening ? 1 : 0, opening ? OpenResponse : FoldResponse);
        started |= Head(ref slide, shown ? 0 : Depth, shown ? SlideInResponse : SlideOutResponse);
        started |= Head(ref round, pill ? 1 : 0, DockResponse);
        // A movement that starts in this frame starts from its first frame: the
        // time since the last one passed before anybody asked for it, and a
        // quiet bar's last frame can be a tenth of a second ago.
        var step = started ? Math.Min(seconds, 1 / 60.0) : seconds;
        lastStep = TimeSpan.FromSeconds(step);
        // A drag that polls the pointer itself as well as hearing WPF about it,
        // so a bar the pointer outruns still follows; then where the bar is
        // headed — the pointer while held, the dock after a drop.
        if (detached) Drag();
        var gliding = Float();
        if (ReducedMotion)
        {
            // Without animations the bar does not slide or grow: it is there or
            // not, and fades between the two in a moment.
            width.Snap(width.Target);
            height.Snap(height.Target);
            reveal.Snap(reveal.Target);
            slide.Snap(0);
            floatX.Snap(floatX.Target);
            floatY.Snap(floatY.Target);
            docked.Snap(docked.Target);
            round.Snap(round.Target);
            windowFade = Toward(windowFade, shown ? 1 : 0, seconds);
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
            windowFade = shown || !slide.IsSettled ? 1 : 0;
        }
        contentFade.Step(seconds);
        zones?.Step(seconds);
        // Arrived in the dock: from here the edge places the window again.
        if (floating && !detached && gliding && floatX.IsSettled && floatY.IsSettled && docked.IsSettled && width.IsSettled && height.IsSettled)
            floating = false;
        Apply();
        Trace(DockEventKind.Frame, Stopwatch.GetElapsedTime(frameBegan));

        var gone = !shown && (ReducedMotion ? windowFade <= 0 : slide.IsSettled);
        if (gone)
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
        var interval = quiet && !hovered && !expanded ? QuietTick : ActiveTick;
        if (idleClock.Interval != interval) idleClock.Interval = interval;
        // A pointer that has arrived or left, and that the bar has not yet
        // answered by opening or folding, keeps the frames coming until it has.
        var pointerPending = pointerOver != hovered;
        var zonesMoving = zones is { Busy: true };
        return pointerPending || floating || zonesMoving || !(width.IsSettled && height.IsSettled && reveal.IsSettled && slide.IsSettled && contentFade.IsSettled && docked.IsSettled && round.IsSettled && windowFade is 0 or 1);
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

    private static double Toward(double value, double target, double seconds)
    {
        var step = seconds / Fade.TotalSeconds;
        return value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);
    }

    /// <summary>
    /// How far the glass is from leaving the screen: its thickness across the
    /// edge and the gap it floats off the edge, the distance it slides to go.
    /// </summary>
    private double Depth => (DockGeometry.IsHorizontal(edge) ? height.Value : width.Value) + DockGeometry.Gap;

    /// <summary>
    /// The glass inside the window, always in the middle along the edge.
    /// Docked it stands <see cref="DockGeometry.Gap"/> in from the window's
    /// screen-edge side, moved <see cref="slide"/> toward the edge to hide;
    /// carried off its edge it stands in the window's middle, and it glides
    /// from the one to the other with <see cref="docked"/>. In the middle it is
    /// in the same place whichever edge it belongs to, so a drop onto another
    /// edge, which turns everything round at once, does not move the glass in
    /// its window.
    /// </summary>
    private Rect BarRect(double across, double tall)
    {
        var dock = Math.Clamp(docked.Value, 0, 1);
        var gap = DockGeometry.Gap;
        var along = Along(across, tall);
        var middleX = (Room.Width - across) / 2;
        var middleY = (Room.Height - tall) / 2;
        return edge switch
        {
            DockEdge.Left => new Rect(middleX + (gap - middleX) * dock - slide.Value, middleY + along, across, tall),
            DockEdge.Bottom => new Rect(middleX + along, middleY + (Room.Height - gap - tall - middleY) * dock + slide.Value, across, tall),
            _ => new Rect(middleX + (Room.Width - gap - across - middleX) * dock + slide.Value, middleY + along, across, tall),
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

    /// <summary>Draws the bar where the springs have it, and stands the window where that puts the glass on the screen.</summary>
    private void Apply()
    {
        // A spring that was already moving fast when its target changed can
        // swing a hair past it; the glass never reaches past the window for that.
        var across = Math.Clamp(width.Value, 0, Room.Width);
        var tall = Math.Clamp(height.Value, 0, Room.Height);
        var bar = BarRect(across, tall);
        // Redrawn only when the shape moved: on the frames where only the meter
        // moves, nothing about the glass has to be built again.
        // Floating off the edge, the glass is a whole rounded shape on every
        // side: the panel softly rounded at all four corners, the pill with
        // round ends of half its thickness. It used to stand flush on the
        // edge and run past it to square that side, which a gap has no use for.
        var pillness = Math.Clamp(round.Value, 0, 1);
        var thickness = DockGeometry.IsHorizontal(edge) ? tall : across;
        var radius = DockSurface.Radius + (thickness / 2 - DockSurface.Radius) * pillness;
        // The quiet strip is only softly rounded folded, a capsule read as a
        // sharp sliver; opened, its corners run parallel to its buttons': their
        // radius plus the margin around them.
        if (quiet && !pill)
            radius = QuietFoldedRadius + (QuietOpenRadius - QuietFoldedRadius) * Math.Clamp(reveal.Value, 0, 1);
        if (bar != lastBar || radius != lastRadius || outline != lastOutline)
        {
            lastBar = bar;
            lastRadius = radius;
            lastOutline = outline;
            surface.Update(bar, radius, outline, 1 - pillness);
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
        // Last, with the glass where it now is in the window.
        PlaceWindow();
        // Words come in over the second half of the opening and leave over the
        // first half of the folding, so the bar never shows half a sentence over
        // a half-grown panel; a sign that stays simply stays.
        var open = Math.Clamp(reveal.Value, 0, 1);
        var fade = Math.Clamp(contentFade.Value, 0, 1);
        collapsedHost.Opacity = (signStays ? 1 : Math.Clamp(1 - open * 2, 0, 1)) * fade;
        expandedHost.Opacity = Math.Clamp((open - 0.5) * 2, 0, 1) * fade;
        collapsedHost.IsHitTestVisible = signStays || open < 0.5;
        expandedHost.IsHitTestVisible = open >= 0.5;
        // The quiet strip's glass is fainter folded and full once open, along
        // the same reveal as the words, so it never jumps.
        surface.Opacity = quiet ? QuietGlass + (1 - QuietGlass) * open : 1;
        Opacity = windowFade;
    }

    /// <summary>Opens and closes on a resting pointer, not on one passing over.</summary>
    /// <remarks>
    /// <para>
    /// WPF's own word on the pointer is not enough to fold on. A window that
    /// shrinks or moves away under a still pointer, another window that opens
    /// over it, or a press whose release went to somebody else can each leave
    /// IsMouseOver or the press standing with nobody at the bar. So every look
    /// asks Windows where the pointer is and whether the button is still down,
    /// and nothing else.
    /// </para>
    /// <para>
    /// The look that first finds the pointer on the glass, or off it, starts
    /// that clock at nothing rather than crediting it with the whole time since
    /// the look before, when the pointer may still have been elsewhere: the
    /// strip opens a full open delay after the pointer was first seen resting.
    /// </para>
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
        // Folded by a click, the bar opens again only for a pointer that has
        // been seen off the glass in between.
        if (disarmed && !onGlass) disarmed = false;
        // A bar carried off its edge is not being pointed at to open it: it
        // folds as it is picked up, and stays folded while it floats.
        var over = (pressed && !detached) || (onGlass && !disarmed && !floating);
        var was = pointerOver;
        pointerOver = over;
        if (over)
        {
            pointerOn = was ? pointerOn + since : TimeSpan.Zero;
            pointerOff = TimeSpan.Zero;
            if (pointerOn >= (quiet ? QuietOpenAfter : OpenAfter)) hovered = true;
        }
        else
        {
            pointerOff = was ? TimeSpan.Zero : pointerOff + since;
            pointerOn = TimeSpan.Zero;
            if (pointerOff >= CloseAfter) hovered = false;
        }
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
        if (PointerOverride is { } pointer)
        {
            var glass = new Rect(placement.Left + bar.Left, placement.Top + bar.Top, bar.Width, bar.Height);
            return glass.Contains(pointer());
        }
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !GetCursorPos(out var cursor) || !GetWindowRect(handle, out var frame)) return false;
        // In Windows' own pixels: the window's rectangle is, and the glass
        // inside it is scaled from WPF's to them. Nothing reaches past the
        // window, whose screen-edge side is the screen's edge.
        var dpi = VisualTreeHelper.GetDpi(this);
        var left = Math.Max(frame.Left, Math.Floor(frame.Left + bar.Left * dpi.DpiScaleX));
        var top = Math.Max(frame.Top, Math.Floor(frame.Top + bar.Top * dpi.DpiScaleY));
        var right = Math.Min(frame.Right, Math.Ceiling(frame.Left + bar.Right * dpi.DpiScaleX));
        var bottom = Math.Min(frame.Bottom, Math.Ceiling(frame.Top + bar.Bottom * dpi.DpiScaleY));
        return cursor.X >= left && cursor.X < right && cursor.Y >= top && cursor.Y < bottom;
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
        var holding = expanded || hovered || pressed;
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
        hovered = false;
        pointerOver = false;
        pointerOn = TimeSpan.Zero;
        pointerOff = TimeSpan.Zero;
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
        disarmed = true;
        StandDown();
        FoldedOnClick?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lets go of the mouse if the bar or anything in it holds it.</summary>
    private void ReleaseCapture()
    {
        if (Mouse.Captured is DependencyObject captured && Within(captured, root)) Mouse.Capture(null);
    }

    /// <summary>Whether the main mouse button is down now, whichever physical button that is.</summary>
    private bool ButtonDown()
    {
        if (ButtonOverride is { } down) return down();
        const int swapped = 23;
        const int left = 0x01;
        const int right = 0x02;
        return (GetAsyncKeyState(GetSystemMetrics(swapped) != 0 ? right : left) & 0x8000) != 0;
    }

    /// <summary>A bar that went away or comes back starts with nobody at it, not with the pointer of before.</summary>
    private void ForgetPointer()
    {
        CancelPress();
        ReleaseCapture();
        hovered = false;
        pointerOver = false;
        disarmed = false;
        pointerOn = TimeSpan.Zero;
        pointerOff = TimeSpan.Zero;
        lastLook = watch.Elapsed;
        offGlass.Reset();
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
            placement = new Rect(floatX.Value - middle.X, floatY.Value - middle.Y, Room.Width, Room.Height);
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
        const uint noZOrder = 0x0004;
        const uint noActivate = 0x0010;
        const uint noOwnerZOrder = 0x0200;
        var began = Stopwatch.GetTimestamp();
        SetWindowPos(handle, 0, x, y, across, tall, noZOrder | noActivate | noOwnerZOrder);
        Trace(DockEventKind.Window, Stopwatch.GetElapsedTime(began));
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
        floatX.Target = centre.X;
        floatY.Target = centre.Y;
        if (zones is not null) zones.Hot = DockGeometry.ZoneAt(centre, area);
    }

    /// <summary>The bar leaves its edge: it keeps the pointer's hold on it, rounds all its corners and the zones appear.</summary>
    private void PullOff()
    {
        detached = true;
        floating = true;
        var glass = new Point(placement.Left + lastBar.Left + lastBar.Width / 2, placement.Top + lastBar.Top + lastBar.Height / 2);
        grab = pressPoint - glass;
        floatX.Snap(glass.X);
        floatY.Snap(glass.Y);
        docked.Target = 0;
        Cursor = Cursors.SizeAll;
        zones ??= new DockZones();
        zones.Show(AreaBox, hideFromCapture);
        Wake();
    }

    /// <summary>
    /// Where the bar is headed while it is off its edge: after a drop, into its
    /// dock — the window follows the springs until it has arrived. While it is
    /// carried the pointer sets the target instead. Returns whether the bar is floating.
    /// </summary>
    private bool Float()
    {
        if (!floating) return false;
        if (detached)
        {
            docked.Target = 0;
            return true;
        }
        docked.Target = 1;
        var size = Opening ? OpenSize() : folded;
        // Into the place the docked glass will stand, the gap off the edge, so
        // the hand-over to the window placed by its edge moves nothing.
        var box = DockGeometry.Place(edge, AreaBox, size.Width, size.Height, position, DockGeometry.Gap);
        floatX.Target = box.Centre.X;
        floatY.Target = box.Centre.Y;
        return true;
    }

    /// <summary>
    /// Lets go over a zone or anywhere else: the bar docks to the zone under its
    /// middle, or to the nearest edge, at the place along it where it was dropped.
    /// </summary>
    private void DropOn()
    {
        if (!pressed || !detached) return;
        var spot = DockGeometry.Drop(new DockPoint(floatX.Target, floatY.Target), AreaBox);
        detached = false;
        EndDrag();
        zones?.Hide();
        position = spot.Position;
        if (spot.Edge != edge) ChangeEdge(spot.Edge);
        // The place the bar can really stand: a bar dropped at an end of the
        // edge stands at the end, a gap short of it, and is stored there.
        var size = Opening ? OpenSize() : folded;
        position = DockGeometry.PositionAlong(edge, DockGeometry.Place(edge, AreaBox, size.Width, size.Height, position, DockGeometry.Gap).Centre, AreaBox);
        // Still under the pointer that dropped it, the bar must not open at once.
        disarmed = true;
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
        disarmed = true;
        Wake();
    }

    /// <summary>Whether Esc is held now, by Windows' own count: the bar never has the keyboard, so it cannot hear the key any other way.</summary>
    private bool EscapeDown() => EscapeOverride is { } down ? down() : (GetAsyncKeyState(0x1B) & 0x8000) != 0;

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
        if (!GetCursorPos(out var cursor)) return pressPoint;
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
        var foreground = GetForegroundWindow();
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
        if (previous != 0 && handle != 0 && GetForegroundWindow() == handle && IsWindow(previous)) SetForegroundWindow(previous);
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

    private static void AutomationProperties(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    private static DropShadowEffect FrozenShadow()
    {
        var shadow = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 1, BlurRadius = 2, Opacity = 0.55 };
        shadow.Freeze();
        return shadow;
    }

    /// <summary>
    /// A window without a taskbar button still turns up in Alt+Tab unless Windows
    /// is told it is a tool window; and one that is not to take the keyboard on a
    /// click is told so too.
    /// </summary>
    private void KeepOutOfTheWay()
    {
        var handle = new WindowInteropHelper(this).Handle;
        const int extendedStyle = -20;
        const long toolWindow = 0x80;
        const long noActivate = 0x08000000;
        SetWindowLongPtr(handle, extendedStyle, new nint(GetWindowLongPtr(handle, extendedStyle).ToInt64() | toolWindow | noActivate));
        // The size and place worked out before there was a window to move.
        PlaceWindow();
    }

    private void ApplyCaptureAffinity()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        const uint none = 0x0;
        const uint excludeFromCapture = 0x11;
        if (SetWindowDisplayAffinity(handle, hideFromCapture ? excludeFromCapture : none)) return;
        // Windows before 10 2004 knows no exclusion; the bar is then simply
        // visible in a shared screen, which is said once in the log, not on screen.
        var error = Marshal.GetLastWin32Error();
        if (affinityFailureLogged) return;
        affinityFailureLogged = true;
        App.WriteCrashLog(new Win32Exception(error, "The bar at the screen edge could not be hidden from screen capture."));
    }

    /// <summary>Whether Windows leaves the bar out of screen captures now: for the tests.</summary>
    internal bool IsExcludedFromCapture
    {
        get
        {
            var handle = new WindowInteropHelper(this).Handle;
            return handle != 0 && GetWindowDisplayAffinity(handle, out var affinity) && affinity == 0x11;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint window);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}

internal enum DockEventKind
{
    /// <summary>One step of the springs, drawn.</summary>
    Frame,
    /// <summary>Windows was asked to move the window.</summary>
    Window,
    /// <summary>New content was put on the bar.</summary>
    Content,
    Opened,
    Folded,
}

/// <summary>One thing the bar did and how it stood when it did it; see <see cref="SideDock.Traced"/>.</summary>
/// <param name="Bar">Where the glass is inside the window, as drawn.</param>
/// <param name="Native">The window as Windows was last asked to stand it, in the screen's own pixels.</param>
/// <param name="OnScreenFrame">Whether the last step was one of the screen's own frames rather than one on the idle clock.</param>
/// <param name="Took">For a frame, how long its own work took; for a move of the window, how long Windows took over it.</param>
/// <param name="Stepped">For a frame, how far in time the springs were stepped: the time since the screen's frame before, which is longer after a frame the window's thread was too busy for.</param>
internal readonly record struct DockEvent(
    DockEventKind Kind, TimeSpan At, bool Expanded, bool Hovered, bool PointerOver,
    double Width, double Height, double Reveal, double Slide, double ContentFade,
    Rect Bar, (int X, int Y, int Width, int Height) Native, bool GlassAtRest, bool OnScreenFrame, TimeSpan Took, TimeSpan Stepped)
{
    /// <summary>One line of the trace: plain numbers with a point, whatever the desk's language.</summary>
    public override string ToString() => FormattableString.Invariant(
        $"{Kind} {At.TotalMilliseconds:0.0} exp={Expanded} hov={Hovered} over={PointerOver} w={Width:0.00} h={Height:0.00} reveal={Reveal:0.000} slide={Slide:0.00} fade={ContentFade:0.00} ")
        + FormattableString.Invariant($"bar={Bar.Left:0.0}/{Bar.Top:0.0}/{Bar.Width:0.0}/{Bar.Height:0.0} native={Native.X}/{Native.Y}/{Native.Width}/{Native.Height} took={Took.TotalMilliseconds:0.00} step={Stepped.TotalMilliseconds:0.0} rest={GlassAtRest} screen={OnScreenFrame}");
}

/// <summary>
/// The beat of the screen: one call on the window's thread for every frame
/// Windows composes, for as long as it is running.
/// </summary>
/// <remarks>
/// <para>
/// WPF has such a beat of its own, CompositionTarget.Rendering, and the bar
/// moved on it until it was measured. Once frames have come steadily for a
/// moment WPF waits, before the next, to hear that the last was shown; for a
/// see-through window, which is shown by handing Windows a picture and not by
/// the graphics card's own turn of the page, it hears nothing, and the next
/// frame came only when something else asked for a redraw: two frames, then
/// none for fifty to a hundred milliseconds, in every opening and every fold.
/// The bar only seemed to escape that while it still resized its window
/// before each motion, which put WPF back to counting frames by the clock.
/// </para>
/// <para>
/// So the beat is taken from Windows itself: a thread that waits for each
/// composition of the desktop and then asks the window's thread for a frame.
/// A frame the window's thread has not got round to by the next beat is left
/// out rather than queued behind it. Where there is no composition to wait
/// for, the wait fails or returns at once, and the thread goes by the clock
/// so that it never spins.
/// </para>
/// </remarks>
internal sealed class ScreenBeat : IDisposable
{
    private static readonly TimeSpan ShortestBeat = TimeSpan.FromMilliseconds(2);
    private readonly Dispatcher dispatcher;
    private readonly Action<TimeSpan> frame;
    private readonly ManualResetEventSlim running = new(false);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Thread? thread;
    private int asked;
    private volatile bool disposed;

    /// <param name="frame">Called on the dispatcher's thread with the beat's own time of the composition just made.</param>
    public ScreenBeat(Dispatcher dispatcher, Action<TimeSpan> frame)
    {
        this.dispatcher = dispatcher;
        this.frame = frame;
    }

    public void Start()
    {
        if (disposed) return;
        // The thread is made for the first motion, not for a bar that never moves.
        if (thread is null)
        {
            thread = new Thread(Run) { IsBackground = true, Name = "kritzel dock beat" };
            thread.Start();
        }
        running.Set();
    }

    public void Stop() => running.Reset();

    public void Dispose()
    {
        disposed = true;
        // Wakes the thread so that it sees it is over; the event is left to the collector, as the thread may be in it still.
        running.Set();
    }

    private void Run()
    {
        while (true)
        {
            running.Wait();
            if (disposed) return;
            var before = clock.Elapsed;
            var composed = DwmFlush() == 0;
            var after = clock.Elapsed;
            if (!composed || after - before < ShortestBeat) Thread.Sleep(15);
            if (disposed) return;
            if (!running.IsSet || Interlocked.Exchange(ref asked, 1) == 1) continue;
            var at = clock.Elapsed;
            dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Volatile.Write(ref asked, 0);
                if (!disposed && running.IsSet) frame(at);
            });
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}

/// <summary>
/// The file KRITZEL_DOCK_TRACE=1 has the bar write what it does into, one line
/// per event, in the temp folder: for looking at a flicker on the machine it
/// happens on. Never opened unless asked for.
/// </summary>
internal static class DockTraceFile
{
    private static readonly object Gate = new();
    private static System.IO.StreamWriter? file;

    public static string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kritzel-dock-trace.log");

    public static void Write(DockEvent happened)
    {
        lock (Gate)
        {
            try
            {
                file ??= new System.IO.StreamWriter(new System.IO.FileStream(Path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.ReadWrite)) { AutoFlush = true };
                file.WriteLine(happened.ToString());
            }
            catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
            {
                // A trace that cannot be written is not worth disturbing the bar for.
            }
        }
    }
}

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
