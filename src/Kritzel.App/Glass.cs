using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Kritzel.App;

/// <summary>
/// The window as a pane of glass: Windows 11's acrylic behind it and a brand
/// tint over that, title bar included (<see cref="WindowFrame"/>). Where there is
/// no glass to be had — transparency effects off, high contrast, or a Windows
/// without system backdrops — the same window is opaque, in the same colours.
/// </summary>
internal static class Glass
{
    private const int UseImmersiveDarkMode = 20;
    private const int SystemBackdropType = 38;
    private const int CaptionColor = 35;
    private const int BackdropNone = 1;
    /// <summary>DWMSBT_TRANSIENTWINDOW: acrylic, the blurred desktop rather than Mica's wallpaper tint.</summary>
    private const int BackdropAcrylic = 3;

    /// <summary>
    /// Makes <paramref name="window"/> glass, now and whenever the brand changes.
    /// Call it in the constructor: the backdrop is set once the window has a handle.
    /// </summary>
    public static void Apply(Window window)
    {
        window.SetResourceReference(Control.BackgroundProperty, Brand.WindowBackground);
        window.SetResourceReference(Control.ForegroundProperty, Brand.Text);
        WindowFrame.Apply(window);
        // For Ui.Actions: the buttons of a window are measured together.
        Grid.SetIsSharedSizeScope(window, true);
        window.SourceInitialized += (_, _) => Refresh(window);
        EventHandler changed = (_, _) => Refresh(window);
        BrandTheme.Changed += changed;
        window.Closed += (_, _) => BrandTheme.Changed -= changed;
    }

    /// <summary>
    /// Sets the backdrop and title bar to what the window's brand resources say.
    /// The Fluent theme sets its own Mica backdrop when it styles a window, and
    /// again when Windows changes mode; this runs after it and has the last word.
    /// </summary>
    public static void Refresh(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        var dark = window.TryFindResource(Brand.IsDark) is true;
        var glass = window.TryFindResource(Brand.IsGlass) is true;
        var darkValue = dark ? 1 : 0;
        DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref darkValue, sizeof(int));
        // Windows' own caption, which the surface now covers, would shine through it.
        var none = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(handle, CaptionColor, ref none, sizeof(int));
        var backdrop = glass ? BackdropAcrylic : BackdropNone;
        var applied = DwmSetWindowAttribute(handle, SystemBackdropType, ref backdrop, sizeof(int)) == 0;
        if (glass && applied)
        {
            // The backdrop shows only where nothing is drawn: the frame is
            // extended over the whole window and WPF clears to transparent, so
            // the tinted background is all that stands between it and the words.
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(handle, ref margins);
            if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
            window.SetResourceReference(Control.BackgroundProperty, Brand.WindowBackground);
        }
        else if (glass)
        {
            // Asked for glass and refused, a see-through tint would lie over
            // nothing and show black: this window alone takes its opaque colour.
            window.Background = new SolidColorBrush(Brand.For(dark, glass: false).WindowBackground);
        }
    }

    /// <summary>The backdrop the window has now, as DWM reports it: for the tests.</summary>
    public static int CurrentBackdrop(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        return handle != 0 && DwmGetWindowAttribute(handle, SystemBackdropType, out var value, sizeof(int)) == 0 ? value : -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
}

/// <summary>
/// A card that casts a soft shadow — 4 px down, about 30 px of blur — drawn as
/// rings around it rather than by a shadow effect, which would render the card's
/// words through an off-screen bitmap and lose their ClearType edges.
/// </summary>
internal sealed class GlassCard : Border
{
    public static readonly DependencyProperty ShadowBrushProperty = DependencyProperty.Register(
        nameof(ShadowBrush), typeof(Brush), typeof(GlassCard), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? ShadowBrush
    {
        get => (Brush?)GetValue(ShadowBrushProperty);
        set => SetValue(ShadowBrushProperty, value);
    }

    /// <summary>How far the shadow runs out beyond the card, on every side alike. Less where something ends close by.</summary>
    public static readonly DependencyProperty ShadowReachProperty = DependencyProperty.Register(
        nameof(ShadowReach), typeof(double), typeof(GlassCard), new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double ShadowReach
    {
        get => (double)GetValue(ShadowReachProperty);
        set => SetValue(ShadowReachProperty, value);
    }

    /// <summary>How much lower than the card the shadow lies.</summary>
    public const double ShadowOffset = 4;
    private const int Rings = 12;

    protected override void OnRender(DrawingContext context)
    {
        if (ShadowBrush is SolidColorBrush { Color.A: > 0 } shadow && RenderSize.Width > 0 && RenderSize.Height > 0)
        {
            var radius = CornerRadius.TopLeft;
            var card = new RectangleGeometry(new Rect(RenderSize), radius, radius);
            // Each ring reaches a little further and is equally faint, so where they
            // overlap near the card the shadow is densest and it fades outwards.
            // Inside the card nothing is drawn: through a see-through card it
            // would only darken the glass.
            // At the card's edge all of them overlap to about 60 % of the shadow's
            // colour, where a Gaussian blur of that edge would be.
            var step = ShadowReach / Rings;
            var ring = new SolidColorBrush(shadow.Color) { Opacity = 0.6 / Rings };
            ring.Freeze();
            for (var index = 1; index <= Rings; index++)
            {
                var spread = index * step;
                var area = new Rect(-spread, ShadowOffset - spread, RenderSize.Width + 2 * spread, RenderSize.Height + 2 * spread);
                var outer = new RectangleGeometry(area, radius + spread, radius + spread);
                context.DrawGeometry(ring, null, new CombinedGeometry(GeometryCombineMode.Exclude, outer, card));
            }
        }
        base.OnRender(context);
    }
}

/// <summary>The brand's styles, loaded from BrandStyles.xaml for <see cref="BrandTheme"/> to copy.</summary>
public partial class BrandStyles : ResourceDictionary
{
    public BrandStyles() => InitializeComponent();
}
