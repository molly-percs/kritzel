using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace Kritzel.App;

/// <summary>
/// The app's colours, and what each one is for. Every window asks for these by the resource keys below, never
/// by value, so light and dark — and glass or no glass — are one switch.
/// </summary>
/// <remarks>
/// The split is roughly 60 % neutral surface, 30 % navy and
/// 10 % magenta: navy carries the words, magenta the one thing to press, and
/// orange and green only say "paused" and "done".
/// </remarks>
internal static class Brand
{
    public static readonly Color Navy = Rgb(0x1F2D5C);
    public static readonly Color Indigo = Rgb(0x3A4678);
    public static readonly Color Lavender = Rgb(0x7782B0);
    public static readonly Color Plum = Rgb(0x803673);
    public static readonly Color Rose = Rgb(0xF08095);
    public static readonly Color Orange = Rgb(0xF2850F);
    public static readonly Color Magenta = Rgb(0xE0146E);
    public static readonly Color Gray = Rgb(0xD9DBE0);
    public static readonly Color White = Rgb(0xFFFFFF);
    /// <summary>Only for the check mark: "done" needs a green, and nothing else does.</summary>
    public static readonly Color Green = Rgb(0x2DB37D);

    // Words.
    public const string Text = "Brand.Text";
    public const string TextSecondary = "Brand.TextSecondary";
    public const string TextTertiary = "Brand.TextTertiary";
    public const string AccentText = "Brand.AccentText";
    public const string Good = "Brand.Good";
    public const string Caution = "Brand.Caution";
    public const string Critical = "Brand.Critical";

    // The one action, and what sits on it.
    public const string Accent = "Brand.Accent";
    public const string AccentHover = "Brand.AccentHover";
    public const string AccentPressed = "Brand.AccentPressed";
    public const string OnAccent = "Brand.OnAccent";

    // State marks: dots, badges, bars. Never text — see Good, Caution, Critical.
    public const string Recording = "Brand.Recording";
    public const string Paused = "Brand.Paused";
    public const string Done = "Brand.Done";

    // Surfaces, from the back forwards.
    public const string WindowBackground = "Brand.WindowBackground";
    /// <summary>The same without glass, for the window that draws its own edge and so has no blurred desktop behind it.</summary>
    public const string WindowSolid = "Brand.WindowSolid";
    public const string WindowShadow = "Brand.WindowShadow";
    public const string Surface = "Brand.Surface";
    public const string SurfaceHover = "Brand.SurfaceHover";
    public const string SurfaceStroke = "Brand.SurfaceStroke";
    public const string Shadow = "Brand.Shadow";
    public const string Inset = "Brand.Inset";
    public const string InsetHover = "Brand.InsetHover";
    public const string Divider = "Brand.Divider";
    public const string ControlFill = "Brand.ControlFill";
    public const string ControlFillHover = "Brand.ControlFillHover";
    public const string ControlFillPressed = "Brand.ControlFillPressed";
    public const string ControlStroke = "Brand.ControlStroke";
    public const string Selection = "Brand.Selection";
    public const string ToggleOff = "Brand.ToggleOff";
    /// <summary>A switch that is off: a quiet filled track, as an outline beside the filled magenta one looked heavier than "on".</summary>
    public const string ToggleTrack = "Brand.ToggleTrack";
    public const string Focus = "Brand.Focus";
    public const string DisabledFill = "Brand.DisabledFill";
    public const string DisabledText = "Brand.DisabledText";

    /// <summary>Whether the dictionary holds the dark set, as a bool: <see cref="Glass"/> reads it for the title bar.</summary>
    public const string IsDark = "Brand.IsDark";
    /// <summary>Whether the window background is see-through, as a bool: <see cref="Glass"/> reads it for the backdrop.</summary>
    public const string IsGlass = "Brand.IsGlass";

    /// <summary>Every colour one theme needs. Text colours are the ones the contrast test checks.</summary>
    public sealed record Palette(
        Color Text, Color TextSecondary, Color TextTertiary, Color AccentText,
        Color Good, Color Caution, Color Critical,
        Color Accent, Color AccentHover, Color AccentPressed, Color OnAccent,
        Color WindowBackground, Color Surface, Color SurfaceHover, Color SurfaceStroke, Color Shadow,
        Color Inset, Color InsetHover, Color Divider,
        Color ControlFill, Color ControlFillHover, Color ControlFillPressed, Color ControlStroke,
        Color Selection, Color ToggleOff, Color Focus, Color DisabledFill, Color DisabledText);

    /// <summary>
    /// The colours for one appearance. With glass the window and its cards let
    /// some of the desktop through; without it — transparency effects off, or no
    /// backdrop to show through — every surface is opaque and edged in navy.
    /// </summary>
    public static Palette For(bool dark, bool glass) => dark
        ? new Palette(
            // On navy the rose, green and orange are too dark to read as words,
            // so words take lighter tints of them (marks do not).
            Text: White,
            TextSecondary: Rgb(0xD5DAEE),
            TextTertiary: Rgb(0xC1C8E0),
            AccentText: Rgb(0xFF9FB8),
            Good: Rgb(0x6CDFAD),
            Caution: Rgb(0xFFB569),
            Critical: Rgb(0xFF9FB8),
            Accent: Magenta,
            AccentHover: Rgb(0xCC1064),
            AccentPressed: Rgb(0xB30D58),
            OnAccent: White,
            // Dark acrylic over a white desktop is a mid grey; the tint is thick
            // enough that the window stays navy over it.
            WindowBackground: glass ? Argb(0xE0, Rgb(0x131B3A)) : Rgb(0x131B3A),
            Surface: glass ? Argb(0x12, White) : Rgb(0x1E274A),
            SurfaceHover: glass ? Argb(0x1A, White) : Rgb(0x252E51),
            SurfaceStroke: glass ? Argb(0x24, White) : Argb(0x38, White),
            Shadow: Argb(0x59, Rgb(0x000000)),
            Inset: Argb(0x0A, White),
            InsetHover: Argb(0x14, White),
            Divider: Argb(0x1F, White),
            ControlFill: Argb(0x17, White),
            ControlFillHover: Argb(0x1F, White),
            ControlFillPressed: Argb(0x0F, White),
            ControlStroke: Argb(0x24, White),
            Selection: Argb(0x47, Lavender),
            ToggleOff: Rgb(0xC1C8E0),
            // Seen only by who works with the keyboard: clear of its surroundings, and no black frame.
            Focus: Rgb(0xA3AFDD),
            DisabledFill: Argb(0x29, White),
            DisabledText: Argb(0x8C, White))
        : new Palette(
            Text: Navy,
            TextSecondary: Rgb(0x434F80),
            TextTertiary: Rgb(0x555F8C),
            AccentText: Rgb(0xC20F62),
            // Green and orange as words are darkened until they read on white glass.
            Good: Rgb(0x146A48),
            Caution: Rgb(0x914E05),
            Critical: Rgb(0xC20F62),
            Accent: Magenta,
            AccentHover: Rgb(0xCB1063),
            AccentPressed: Rgb(0xB40D58),
            OnAccent: White,
            WindowBackground: glass ? Argb(0xA6, Rgb(0xF1F4FA)) : Rgb(0xF1F4FA),
            Surface: glass ? Argb(0xB8, White) : White,
            SurfaceHover: glass ? Argb(0xD9, White) : Rgb(0xF7F9FD),
            SurfaceStroke: glass ? Argb(0xE6, White) : Argb(0x29, Navy),
            Shadow: Argb(0x1A, Rgb(0x000000)),
            Inset: Argb(0x0A, Navy),
            InsetHover: Argb(0x14, Navy),
            Divider: Argb(0x1A, Navy),
            ControlFill: Argb(0xD9, White),
            ControlFillHover: White,
            ControlFillPressed: Argb(0xB3, White),
            ControlStroke: Argb(0x1F, Navy),
            Selection: Argb(0x38, Lavender),
            ToggleOff: Rgb(0x555F8C),
            Focus: Rgb(0x7F8BC0),
            DisabledFill: Argb(0x1F, Navy),
            DisabledText: Argb(0x8C, Navy));

    /// <summary>
    /// High contrast is the user's own palette, and a brand has no business in it:
    /// every key is a system colour, so the windows read as Windows draws them.
    /// </summary>
    public static Palette HighContrast() => new(
        Text: SystemColors.WindowTextColor,
        TextSecondary: SystemColors.WindowTextColor,
        TextTertiary: SystemColors.GrayTextColor,
        AccentText: SystemColors.HotTrackColor,
        Good: SystemColors.WindowTextColor,
        Caution: SystemColors.WindowTextColor,
        Critical: SystemColors.WindowTextColor,
        Accent: SystemColors.HighlightColor,
        AccentHover: SystemColors.HighlightColor,
        AccentPressed: SystemColors.HighlightColor,
        OnAccent: SystemColors.HighlightTextColor,
        WindowBackground: SystemColors.WindowColor,
        Surface: SystemColors.WindowColor,
        SurfaceHover: SystemColors.WindowColor,
        SurfaceStroke: SystemColors.WindowTextColor,
        Shadow: Colors.Transparent,
        Inset: SystemColors.WindowColor,
        InsetHover: SystemColors.WindowColor,
        Divider: SystemColors.WindowTextColor,
        ControlFill: SystemColors.ControlColor,
        ControlFillHover: SystemColors.ControlColor,
        ControlFillPressed: SystemColors.ControlColor,
        ControlStroke: SystemColors.WindowTextColor,
        Selection: SystemColors.HighlightColor,
        ToggleOff: SystemColors.WindowTextColor,
        Focus: SystemColors.WindowTextColor,
        DisabledFill: SystemColors.ControlColor,
        DisabledText: SystemColors.GrayTextColor);

    /// <summary>
    /// What stands behind the window in the screenshots, in place of the blurred
    /// desktop the acrylic would show: the light and dark extremes the contrast
    /// test checks against are around these.
    /// </summary>
    public static Color Backdrop(bool dark) => dark ? Rgb(0x1B2136) : Rgb(0xE4E7F0);

    /// <summary>One colour painted over another, the way the compositor does.</summary>
    public static Color Over(Color top, Color bottom)
    {
        var alpha = top.A / 255.0;
        byte Mix(byte up, byte down) => (byte)Math.Round(up * alpha + down * (1 - alpha));
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    /// <summary>The WCAG 2 contrast ratio of two opaque colours, from 1 to 21.</summary>
    public static double Contrast(Color first, Color second)
    {
        var (lighter, darker) = (Luminance(first), Luminance(second));
        if (lighter < darker) (lighter, darker) = (darker, lighter);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var fraction = value / 255.0;
            return fraction <= 0.04045 ? fraction / 12.92 : Math.Pow((fraction + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    public static System.Drawing.Color ToDrawing(Color color) => System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);

    private static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static Color Argb(byte alpha, Color color) => Color.FromArgb(alpha, color.R, color.G, color.B);
}

/// <summary>
/// Puts the brand into a resource dictionary — the application's, or a single
/// window's — light or dark as chosen in the settings, or as Windows is.
/// </summary>
/// <remarks>
/// The controls WPF draws itself (text fields, lists, menus, the tab strip) are
/// the Fluent theme's. Its accent brushes are copies of the Windows accent colour
/// made when the theme dictionary loads, and its templates look each one up by
/// its own key — overriding the system accent colours does nothing, which was
/// tried. So the brushes are replaced key by key, as entries of the dictionary
/// itself: a dictionary's own entries win over the theme dictionary merged into
/// it, and survive the theme swapping that merged dictionary when Windows
/// changes mode.
/// </remarks>
internal static class BrandTheme
{
    private static Application? application;
    private static string appearance = "system";

    /// <summary>Raised after the application's brand has been re-applied, on its thread.</summary>
    public static event EventHandler? Changed;

    /// <summary>Applies the brand to the application, as Windows has it now, and follows Windows from here on.</summary>
    public static void Apply(Application app)
    {
        application = app;
        Refresh();
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)
                app.Dispatcher.BeginInvoke(Refresh);
        };
        SystemParameters.StaticPropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SystemParameters.HighContrast)) app.Dispatcher.BeginInvoke(Refresh);
        };
    }

    /// <summary>Light, dark, or whatever Windows shows apps in: the setting <c>appearance</c>.</summary>
    public static void Choose(string chosen)
    {
        if (application is null || chosen == appearance) return;
        appearance = chosen;
        KeepPlaces(application.Windows.OfType<Window>(), () =>
        {
#pragma warning disable WPF0001 // See App.OnStartup.
            application.ThemeMode = chosen switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System };
#pragma warning restore WPF0001
            Refresh();
        });
    }

    /// <summary>
    /// Leaves every page scrolled to where it is. Another theme gives the
    /// scrolling areas new templates, and with them they begin at the top.
    /// </summary>
    internal static void KeepPlaces(IEnumerable<Window> windows, Action change)
    {
        var open = windows.ToArray();
        var places = open.SelectMany(Areas).Where(area => area.VerticalOffset > 0).Select(area => (Area: area, Place: area.VerticalOffset)).ToArray();
        change();
        foreach (var window in open) window.UpdateLayout();
        foreach (var (area, place) in places) area.ScrollToVerticalOffset(place);

        static IEnumerable<System.Windows.Controls.ScrollViewer> Areas(DependencyObject root)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is System.Windows.Controls.ScrollViewer area) yield return area;
                foreach (var nested in Areas(child)) yield return nested;
            }
        }
    }

    private static void Refresh()
    {
        if (application is null) return;
        Apply(application.Resources, appearance == "system" ? SystemUsesDarkMode() : appearance == "dark", GlassAvailable(), SystemParameters.HighContrast);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Puts the brand's styles and colours into <paramref name="resources"/> as
    /// its own entries. Applying again with other arguments swaps the colours in
    /// place; everything that refers to them by key follows.
    /// </summary>
    public static void Apply(ResourceDictionary resources, bool dark, bool glass, bool highContrast = false)
    {
        glass &= !highContrast;
        var palette = highContrast ? Brand.HighContrast() : Brand.For(dark, glass);
        if (!resources.Contains("Brand.Styles"))
        {
            var styles = new BrandStyles();
            foreach (var key in styles.Keys) resources[key] = styles[key];
            resources["Brand.Styles"] = true;
        }
        // Implicit styles go by exact type, so ClickCheckBox — a CheckBox of its
        // own — would be drawn as Windows 7 drew check boxes. It gets the Fluent
        // theme's, whose brushes are the ones replaced below.
        if (!resources.Contains(typeof(ClickCheckBox)) && resources[typeof(System.Windows.Controls.CheckBox)] is Style fluentCheckBox)
            resources[typeof(ClickCheckBox)] = new Style(typeof(ClickCheckBox), fluentCheckBox);

        // The Fluent theme's own fields and lists had 4-pixel corners beside our
        // rounder buttons.
        resources["ControlCornerRadius"] = new CornerRadius(Rounding.Control);
        resources["OverlayCornerRadius"] = new CornerRadius(Rounding.Popup);
        resources[Brand.IsDark] = dark;
        resources[Brand.IsGlass] = glass;
        foreach (var (name, color) in new (string, Color)[]
        {
            ("Brand.Navy", Brand.Navy), ("Brand.Indigo", Brand.Indigo), ("Brand.Lavender", Brand.Lavender),
            ("Brand.Plum", Brand.Plum), ("Brand.Rose", Brand.Rose), ("Brand.Orange", Brand.Orange),
            ("Brand.Magenta", Brand.Magenta), ("Brand.Gray", Brand.Gray), ("Brand.Green", Brand.Green),
        })
            resources[name] = Frozen(color);

        Put(resources, palette.Text, Brand.Text);
        Put(resources, palette.TextSecondary, Brand.TextSecondary);
        Put(resources, palette.TextTertiary, Brand.TextTertiary);
        Put(resources, palette.AccentText, Brand.AccentText);
        Put(resources, palette.Good, Brand.Good);
        Put(resources, palette.Caution, Brand.Caution);
        Put(resources, palette.Critical, Brand.Critical);
        Put(resources, palette.Accent, Brand.Accent);
        Put(resources, palette.AccentHover, Brand.AccentHover);
        Put(resources, palette.AccentPressed, Brand.AccentPressed);
        Put(resources, palette.OnAccent, Brand.OnAccent);
        Put(resources, highContrast ? SystemColors.HighlightColor : Brand.Magenta, Brand.Recording);
        Put(resources, highContrast ? SystemColors.WindowTextColor : Brand.Orange, Brand.Paused);
        Put(resources, highContrast ? SystemColors.WindowTextColor : Brand.Green, Brand.Done);
        Put(resources, palette.WindowBackground, Brand.WindowBackground);
        Put(resources, highContrast ? palette.WindowBackground : Brand.For(dark, glass: false).WindowBackground, Brand.WindowSolid);
        Put(resources, highContrast ? Colors.Transparent : Color.FromArgb((byte)(dark ? 0x99 : 0x59), 0, 0, 0), Brand.WindowShadow);
        Put(resources, palette.Surface, Brand.Surface);
        Put(resources, palette.SurfaceHover, Brand.SurfaceHover);
        Put(resources, palette.SurfaceStroke, Brand.SurfaceStroke);
        Put(resources, palette.Shadow, Brand.Shadow);
        Put(resources, palette.Inset, Brand.Inset);
        Put(resources, palette.InsetHover, Brand.InsetHover);
        Put(resources, palette.Divider, Brand.Divider);
        Put(resources, palette.ControlFill, Brand.ControlFill);
        Put(resources, palette.ControlFillHover, Brand.ControlFillHover);
        Put(resources, palette.ControlFillPressed, Brand.ControlFillPressed);
        Put(resources, palette.ControlStroke, Brand.ControlStroke);
        Put(resources, palette.Selection, Brand.Selection);
        Put(resources, palette.ToggleOff, Brand.ToggleOff);
        Put(resources, highContrast ? palette.ToggleOff : dark ? Color.FromRgb(0x6F, 0x79, 0xA3) : Color.FromRgb(0x8D, 0x95, 0xB5), Brand.ToggleTrack);
        Put(resources, palette.Focus, Brand.Focus);
        Put(resources, palette.DisabledFill, Brand.DisabledFill);
        Put(resources, palette.DisabledText, Brand.DisabledText);

        if (highContrast)
        {
            // The Fluent theme has its own high-contrast set; ours would only be in its way.
            foreach (var key in FluentKeys) resources.Remove(key);
            return;
        }
        Put(resources, palette.Text, PrimaryText);
        Put(resources, palette.TextSecondary, SecondaryText);
        Put(resources, palette.TextTertiary, TertiaryText);
        Put(resources, palette.AccentText, AccentTextKeys);
        Put(resources, palette.Accent, AccentFill);
        Put(resources, palette.AccentHover, AccentFillHover);
        Put(resources, palette.AccentPressed, AccentFillPressed);
        Put(resources, palette.OnAccent, OnAccentKeys);
        Put(resources, palette.Selection, SelectionKeys);
        Put(resources, palette.Text, SelectedText);
        Put(resources, palette.Surface, SurfaceKeys);
        Put(resources, palette.SurfaceStroke, SurfaceStrokeKeys);
        Put(resources, palette.Divider, DividerKeys);
        Put(resources, palette.ControlStroke, ControlStrokeKeys);
        Put(resources, palette.ToggleOff, ToggleOffKeys);
        Put(resources, palette.Focus, FocusRing);
        // The line under the field being typed in, which the theme draws in the Windows accent colour.
        resources[FocusedFieldBorder] = FocusedField(palette.ControlStroke, palette.Accent);
        Put(resources, palette.ControlFill, FocusedFieldFill);
        Put(resources, palette.Good, "SystemFillColorSuccessBrush");
        Put(resources, palette.Caution, "SystemFillColorCautionBrush");
        Put(resources, palette.Critical, "SystemFillColorCriticalBrush");
    }

    /// <summary>Whether Windows shows apps dark: the same setting the Fluent theme follows.</summary>
    public static bool SystemUsesDarkMode() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    /// <summary>
    /// Whether a see-through window can be had: Windows 11 22H2 or later (the
    /// first with system backdrops), transparency effects on, high contrast off.
    /// </summary>
    public static bool GlassAvailable() =>
        Environment.OSVersion.Version.Build >= 22621
        && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0
        && !SystemParameters.HighContrast;

    private static void Put(ResourceDictionary resources, Color color, params string[] keys)
    {
        var brush = Frozen(color);
        foreach (var key in keys) resources[key] = brush;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private const string FocusedFieldBorder = "TextControlBorderBrushFocused";
    private const string FocusRing = "FocusStrokeColorOuterBrush";
    private const string FocusedFieldFill = "TextControlBackgroundFocused";

    /// <summary>The theme's own shape for it: a hairline all around that is the accent in its lowest two pixels.</summary>
    private static LinearGradientBrush FocusedField(Color stroke, Color accent)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 2),
            RelativeTransform = new ScaleTransform { ScaleY = -1, CenterY = 0.5 },
            GradientStops = { new GradientStop(accent, 1), new GradientStop(stroke, 1) },
        };
        brush.Freeze();
        return brush;
    }

    // The Fluent theme's own keys, by the role they play. The lists come from
    // the theme dictionary itself, grouped by the colour each key carries.
    private static readonly string[] PrimaryText =
    [
        "TextFillColorPrimaryBrush", "WindowForeground", "PageForeground", "LabelForeground",
        "ButtonForeground", "ButtonForegroundPointerOver", "RepeatButtonForeground", "ToggleButtonForeground",
        "CheckBoxForegroundUnchecked", "CheckBoxForegroundChecked", "CheckBoxForegroundIndeterminate", "RadioButtonForeground",
        "TextControlForeground", "TextControlForegroundFocused", "TextControlForegroundPointerOver",
        "ComboBoxForeground", "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed", "ComboBoxForegroundPointerOver",
        "ComboBoxForegroundPressed", "ComboBoxDropDownForeground", "ComboBoxItemForeground", "ComboBoxItemForegroundSelected",
        "ListBoxItemForeground", "ListViewItemForeground", "TreeViewItemForeground", "ContextMenuForeground", "MenuBarForeground",
        "ToolTipForeground", "ToolTipForegroundBrush", "DataGridColumnHeaderForeground", "GridViewColumnHeaderForeground",
        "TabViewForeground", "TabViewItemForegroundSelected", "ExpanderHeaderForeground", "GroupBoxHeaderForeground",
        "CardForeground", "CardForegroundPointerOver", "MessageBoxForeground", "ContentDialogForeground",
    ];
    private static readonly string[] SecondaryText =
    [
        "TextFillColorSecondaryBrush", "TextControlPlaceholderForeground", "TextControlButtonForeground",
        "TextControlButtonForegroundPointerOver", "ButtonForegroundPressed", "RepeatButtonForegroundPressed",
        "ToggleButtonForegroundPressed", "CardForegroundPressed", "ComboBoxDropDownGlyphForeground",
        "ComboBoxDropDownGlyphForegroundFocused", "ComboBoxDropDownGlyphForegroundFocusedPressed", "ComboBoxEditableDropDownGlyphForeground",
        "TabViewItemForeground", "TabViewItemForegroundPointerOver",
    ];
    private static readonly string[] TertiaryText = ["TextFillColorTertiaryBrush", "ScrollBarThumbFill", "ScrollBarButtonArrowForeground"];
    private static readonly string[] AccentTextKeys =
    [
        "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
        "HyperlinkForeground", "HyperlinkForegroundPointerOver", "HyperlinkButtonForeground", "HyperlinkButtonForegroundPointerOver",
    ];
    private static readonly string[] AccentFill =
    [
        "AccentFillColorDefaultBrush", "AccentButtonBackground", "ToggleButtonBackgroundChecked",
        "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillIndeterminate",
        "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundStrokeIndeterminate",
        "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke",
        "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "ToggleSwitchStrokeOnPointerOver",
        "ComboBoxBorderBrushFocused", "TextControlFocusedBorderBrush", "DatePickerBorderBrushFocused", "DatePickerFocusedBorderBrush",
        "ComboBoxItemPillFillBrush", "ListViewItemPillFillBrush", "NavigationViewSelectionIndicatorForeground",
        "TreeViewItemSelectionIndicatorForeground", "ProgressBarForeground", "ProgressRingForegroundThemeBrush",
        "SliderThumbBackground", "CalendarViewSelectedBackground", "CalendarViewSelectedBorderBrush", "CalendarViewTodayBackground",
        "SystemFillColorAttentionBrush",
    ];
    private static readonly string[] AccentFillHover =
    [
        "AccentFillColorSecondaryBrush", "AccentButtonBackgroundPointerOver", "ToggleButtonBackgroundCheckedPointerOver",
        "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillIndeterminatePointerOver",
        "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver",
        "RadioButtonCheckOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedStrokePointerOver",
        "ToggleSwitchFillOnPointerOver", "SliderThumbBackgroundPointerOver",
    ];
    private static readonly string[] AccentFillPressed =
    [
        "AccentFillColorTertiaryBrush", "AccentButtonBackgroundPressed", "ToggleButtonBackgroundCheckedPressed",
        "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundFillIndeterminatePressed",
        "CheckBoxCheckBackgroundStrokeCheckedPressed", "CheckBoxCheckBackgroundStrokeIndeterminatePressed",
        "RadioButtonCheckOuterEllipseCheckedFillPressed", "RadioButtonCheckOuterEllipseCheckedStrokePressed",
    ];
    private static readonly string[] OnAccentKeys =
    [
        "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSelectedTextBrush", "AccentButtonForeground",
        "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed", "ToggleButtonForegroundChecked",
        "CheckBoxCheckGlyphForeground", "RadioButtonCheckGlyphFill", "ToggleSwitchKnobFillOn",
        "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
    ];
    private static readonly string[] SelectionKeys =
    [
        "AccentFillColorSelectedTextBackgroundBrush", "TextControlSelectionHighlightColor",
        "ListBoxItemSelectedBackgroundThemeBrush", "ListBoxItemSelectedBackgroundPointerOverThemeBrush",
        "ListBoxItemBackgroundSelectedPressedThemeBrush", "ListBoxItemSelectedBackgroundPressedThemeBrush",
        "DataGridRowSelectedBackgroundThemeBrush", "DataGridRowSelectedUnfocusedBackgroundThemeBrush",
    ];
    private static readonly string[] SelectedText =
    [
        "ListBoxItemSelectedForegroundThemeBrush", "DataGridRowSelectedForegroundThemeBrush", "DataGridRowSelectedUnfocusedForegroundThemeBrush",
    ];
    private static readonly string[] SurfaceKeys = ["CardBackgroundFillColorDefaultBrush", "CardBackground"];
    private static readonly string[] SurfaceStrokeKeys = ["CardStrokeColorDefaultBrush"];
    private static readonly string[] DividerKeys = ["DividerStrokeColorDefaultBrush"];
    private static readonly string[] ControlStrokeKeys = ["ControlStrokeColorDefaultBrush"];
    private static readonly string[] ToggleOffKeys =
    [
        "ToggleSwitchStrokeOff", "ToggleSwitchStrokeOffPointerOver", "ToggleSwitchKnobFillOff", "ToggleSwitchKnobFillOffPointerOver",
        "CheckBoxCheckBackgroundStrokeUnchecked", "CheckBoxCheckBackgroundStrokeUncheckedPointerOver",
        "RadioButtonOuterEllipseStroke", "RadioButtonOuterEllipseStrokePointerOver",
    ];

    private static IEnumerable<string> FluentKeys =>
        PrimaryText.Concat(SecondaryText).Concat(TertiaryText).Concat(AccentTextKeys).Concat(AccentFill).Concat(AccentFillHover)
            .Concat(AccentFillPressed).Concat(OnAccentKeys).Concat(SelectionKeys).Concat(SelectedText).Concat(SurfaceKeys)
            .Concat(SurfaceStrokeKeys).Concat(DividerKeys).Concat(ControlStrokeKeys).Concat(ToggleOffKeys)
            .Concat([FocusedFieldBorder, FocusedFieldFill, FocusRing, "SystemFillColorSuccessBrush", "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush"]);
}

/// <summary>
/// A button that gives under the finger: it shrinks to 97 % in a tenth of a
/// second when pressed and settles back when let go, from wherever it is. With
/// Windows' animations off it only dims for a moment instead.
/// </summary>
internal static class Press
{
    public static readonly DependencyProperty FeedbackProperty = DependencyProperty.RegisterAttached(
        "Feedback", typeof(bool), typeof(Press), new PropertyMetadata(false, OnFeedbackChanged));

    public static bool GetFeedback(DependencyObject element) => (bool)element.GetValue(FeedbackProperty);

    public static void SetFeedback(DependencyObject element, bool value) => element.SetValue(FeedbackProperty, value);

    private static readonly Duration Down = new(TimeSpan.FromMilliseconds(100));
    private static readonly Duration Up = new(TimeSpan.FromMilliseconds(160));

    private static void OnFeedbackChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not ButtonBase button || args.NewValue is not true) return;
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        // Events on the button itself rather than a property-change subscription,
        // which would hold every button of every closed window for good.
        button.PreviewMouseLeftButtonDown += (_, _) => Animate(button, true);
        button.PreviewMouseLeftButtonUp += (_, _) => Animate(button, false);
        button.LostMouseCapture += (_, _) => Animate(button, false);
        button.PreviewKeyDown += (_, key) => { if (key.Key == System.Windows.Input.Key.Space && !key.IsRepeat) Animate(button, true); };
        button.PreviewKeyUp += (_, key) => { if (key.Key == System.Windows.Input.Key.Space) Animate(button, false); };
    }

    private static void Animate(ButtonBase button, bool pressed)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (!SystemParameters.ClientAreaAnimation)
        {
            button.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(pressed ? 0.8 : 1, Down) { EasingFunction = ease });
            return;
        }
        if (button.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            button.RenderTransform = scale = new ScaleTransform(1, 1);
        var to = pressed ? 0.97 : 1;
        var duration = pressed ? Down : Up;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, duration) { EasingFunction = ease });
    }
}

/// <summary>
/// How round a button's corners are. The brand's button templates read it, so
/// one template serves the ordinary 10-pixel button and the bar's round-ended
/// small one alike. The templates read it by TemplateBinding: a Binding path to
/// it found nothing at run time and drew square corners without a word.
/// </summary>
public static class Rounding
{
    /// <summary>Buttons, fields, lists and drop-downs in the windows: one radius for whatever stands on a card.</summary>
    public const double Control = 10;
    /// <summary>Menus and drop-down lists: their lines' radius plus the 4 px around them.</summary>
    public const double Popup = Control + 4;

    // One in the other, corners run side by side when the outer radius is the
    // inner one plus the distance between them. So each level is made of the next.

    /// <summary>How far in from a card's edge its controls stand.</summary>
    public const double ControlInset = 12;
    public const double Card = Control + ControlInset;
    /// <summary>How far in from a card's edge a line of a list lights up, and how round it is for that.</summary>
    public const double LineInset = 8;
    public const double Line = Card - LineInset;
    /// <summary>In the small window: between two cards, and between a card and the window's edge.</summary>
    public const double CardGap = 14;
    public const double SmallWindow = Card + CardGap;

    // The same for BrandStyles.xaml, which cannot make a corner of a number.
    public static readonly CornerRadius CardCorner = new(Card);
    public static readonly CornerRadius LineCorner = new(Line);
    /// <summary>The focus ring of a line, 2 px inside it.</summary>
    public static readonly CornerRadius LineFocusCorner = new(Line - 2);
    public static readonly CornerRadius SmallWindowCorner = new(SmallWindow);

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius", typeof(CornerRadius), typeof(Rounding), new FrameworkPropertyMetadata(new CornerRadius(Control)));

    public static CornerRadius GetRadius(DependencyObject element) => (CornerRadius)element.GetValue(RadiusProperty);

    public static void SetRadius(DependencyObject element, CornerRadius value) => element.SetValue(RadiusProperty, value);

    /// <summary>
    /// Rounds what a control draws inside itself: a table's header and rows, or
    /// a tab's page, run square into corners their own border cannot cut.
    /// </summary>
    /// <param name="bottomOnly">Leaves the top corners square, where the page hangs from its tabs.</param>
    public static void Clip(FrameworkElement element, bool bottomOnly = false)
    {
        element.SizeChanged += (_, args) =>
        {
            var above = bottomOnly ? Control : 0;
            var shape = new RectangleGeometry(new Rect(0, -above, args.NewSize.Width, args.NewSize.Height + above), Control, Control);
            shape.Freeze();
            element.Clip = shape;
        };
    }
}
