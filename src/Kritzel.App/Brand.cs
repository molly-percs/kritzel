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
    public static readonly Color Navy = Rgb(0x212B55);
    public static readonly Color Indigo = Rgb(0x3C4370);
    public static readonly Color Lavender = Rgb(0x7A7EAA);
    public static readonly Color Plum = Rgb(0x883369);
    public static readonly Color Rose = Rgb(0xEF798A);
    public static readonly Color Orange = Rgb(0xEF7D00);
    public static readonly Color Magenta = Rgb(0xE50064);
    public static readonly Color Gray = Rgb(0xD8D8D8);
    public static readonly Color White = Rgb(0xFFFFFF);
    /// <summary>Only for the check mark: "done" needs a green, and nothing else does.</summary>
    public static readonly Color Green = Rgb(0x2FB574);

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
    public const string AccentWash = "Brand.AccentWash";

    // State marks: dots, badges, bars. Never text — see Good, Caution, Critical.
    public const string Recording = "Brand.Recording";
    public const string Paused = "Brand.Paused";
    public const string Done = "Brand.Done";

    // Surfaces, from the back forwards.
    public const string WindowBackground = "Brand.WindowBackground";
    public const string Surface = "Brand.Surface";
    public const string SurfaceHover = "Brand.SurfaceHover";
    public const string SurfaceStroke = "Brand.SurfaceStroke";
    public const string Shadow = "Brand.Shadow";
    public const string Inset = "Brand.Inset";
    public const string InsetHover = "Brand.InsetHover";
    public const string InsetStroke = "Brand.InsetStroke";
    public const string Divider = "Brand.Divider";
    public const string ControlFill = "Brand.ControlFill";
    public const string ControlFillHover = "Brand.ControlFillHover";
    public const string ControlFillPressed = "Brand.ControlFillPressed";
    public const string ControlStroke = "Brand.ControlStroke";
    public const string Selection = "Brand.Selection";
    public const string ToggleOff = "Brand.ToggleOff";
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
        Color Accent, Color AccentHover, Color AccentPressed, Color OnAccent, Color AccentWash,
        Color WindowBackground, Color Surface, Color SurfaceHover, Color SurfaceStroke, Color Shadow,
        Color Inset, Color InsetHover, Color InsetStroke, Color Divider,
        Color ControlFill, Color ControlFillHover, Color ControlFillPressed, Color ControlStroke,
        Color Selection, Color ToggleOff, Color Focus, Color DisabledFill, Color DisabledText);

    /// <summary>
    /// The colours for one appearance. With glass the window and its cards let
    /// some of the desktop through; without it — transparency effects off, or no
    /// backdrop to show through — every surface is opaque and edged in navy.
    /// </summary>
    public static Palette For(bool dark, bool glass) => dark
        ? new Palette(
            // On navy the master's rose, green and orange are too dark to read
            // as words, so words take lighter tints of them; marks keep the
            // master's own (Recording, Paused, Done).
            Text: White,
            TextSecondary: Rgb(0xD6D8EC),
            TextTertiary: Rgb(0xC3C6DE),
            AccentText: Rgb(0xFF9EB0),
            Good: Rgb(0x6EE0A6),
            Caution: Rgb(0xFFB060),
            Critical: Rgb(0xFF9EB0),
            Accent: Magenta,
            AccentHover: Rgb(0xD1005B),
            AccentPressed: Rgb(0xB80050),
            OnAccent: White,
            AccentWash: Argb(0x29, Magenta),
            // Dark acrylic over a white desktop is a mid grey; the tint is thick
            // enough that the window stays navy over it.
            WindowBackground: glass ? Argb(0xE0, Rgb(0x141A35)) : Rgb(0x141A35),
            Surface: glass ? Argb(0x12, White) : Rgb(0x1F2644),
            SurfaceHover: glass ? Argb(0x1A, White) : Rgb(0x262D4B),
            SurfaceStroke: glass ? Argb(0x24, White) : Argb(0x38, White),
            Shadow: Argb(0x59, Rgb(0x000000)),
            Inset: Argb(0x0A, White),
            InsetHover: Argb(0x14, White),
            InsetStroke: Argb(0x2E, White),
            Divider: Argb(0x1F, White),
            ControlFill: Argb(0x17, White),
            ControlFillHover: Argb(0x1F, White),
            ControlFillPressed: Argb(0x0F, White),
            ControlStroke: Argb(0x33, White),
            Selection: Argb(0x47, Lavender),
            ToggleOff: Rgb(0xC3C6DE),
            Focus: White,
            DisabledFill: Argb(0x29, White),
            DisabledText: Argb(0x8C, White))
        : new Palette(
            Text: Navy,
            TextSecondary: Rgb(0x464C7A),
            TextTertiary: Rgb(0x585C86),
            AccentText: Rgb(0xC8005A),
            // Green and orange as words are darkened until they read on white glass.
            Good: Rgb(0x156B40),
            Caution: Rgb(0x944C00),
            Critical: Rgb(0xC8005A),
            Accent: Magenta,
            AccentHover: Rgb(0xCF005A),
            AccentPressed: Rgb(0xB8004F),
            OnAccent: White,
            AccentWash: Argb(0x14, Magenta),
            WindowBackground: glass ? Argb(0xA6, Rgb(0xF2F3F9)) : Rgb(0xF2F3F9),
            Surface: glass ? Argb(0xB8, White) : White,
            SurfaceHover: glass ? Argb(0xD9, White) : Rgb(0xF8F8FC),
            SurfaceStroke: glass ? Argb(0xE6, White) : Argb(0x29, Navy),
            Shadow: Argb(0x1A, Rgb(0x000000)),
            Inset: Argb(0x0A, Navy),
            InsetHover: Argb(0x14, Navy),
            InsetStroke: Argb(0x24, Navy),
            Divider: Argb(0x1A, Navy),
            ControlFill: Argb(0xD9, White),
            ControlFillHover: White,
            ControlFillPressed: Argb(0xB3, White),
            ControlStroke: Argb(0x33, Navy),
            Selection: Argb(0x38, Lavender),
            ToggleOff: Rgb(0x585C86),
            Focus: Navy,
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
        AccentWash: SystemColors.WindowColor,
        WindowBackground: SystemColors.WindowColor,
        Surface: SystemColors.WindowColor,
        SurfaceHover: SystemColors.WindowColor,
        SurfaceStroke: SystemColors.WindowTextColor,
        Shadow: Colors.Transparent,
        Inset: SystemColors.WindowColor,
        InsetHover: SystemColors.WindowColor,
        InsetStroke: SystemColors.WindowTextColor,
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
    public static Color Backdrop(bool dark) => dark ? Rgb(0x1A1F33) : Rgb(0xE3E6EE);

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
/// window's — and keeps it in step with Windows' light or dark mode.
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

    private static void Refresh()
    {
        if (application is null) return;
        Apply(application.Resources, SystemUsesDarkMode(), GlassAvailable(), SystemParameters.HighContrast);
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
        Put(resources, palette.AccentWash, Brand.AccentWash);
        Put(resources, highContrast ? SystemColors.HighlightColor : Brand.Magenta, Brand.Recording);
        Put(resources, highContrast ? SystemColors.WindowTextColor : Brand.Orange, Brand.Paused);
        Put(resources, highContrast ? SystemColors.WindowTextColor : Brand.Green, Brand.Done);
        Put(resources, palette.WindowBackground, Brand.WindowBackground);
        Put(resources, palette.Surface, Brand.Surface);
        Put(resources, palette.SurfaceHover, Brand.SurfaceHover);
        Put(resources, palette.SurfaceStroke, Brand.SurfaceStroke);
        Put(resources, palette.Shadow, Brand.Shadow);
        Put(resources, palette.Inset, Brand.Inset);
        Put(resources, palette.InsetHover, Brand.InsetHover);
        Put(resources, palette.InsetStroke, Brand.InsetStroke);
        Put(resources, palette.Divider, Brand.Divider);
        Put(resources, palette.ControlFill, Brand.ControlFill);
        Put(resources, palette.ControlFillHover, Brand.ControlFillHover);
        Put(resources, palette.ControlFillPressed, Brand.ControlFillPressed);
        Put(resources, palette.ControlStroke, Brand.ControlStroke);
        Put(resources, palette.Selection, Brand.Selection);
        Put(resources, palette.ToggleOff, Brand.ToggleOff);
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
        "CardForeground", "CardForegroundPointerOver", "MessageBoxForeground", "ContentDialogForeground", "FocusStrokeColorOuterBrush",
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
            .Concat(["SystemFillColorSuccessBrush", "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush"]);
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
/// one template serves the ordinary 8-pixel button and the bar's round-ended
/// small one alike. The templates read it by TemplateBinding: a Binding path to
/// it found nothing at run time and drew square corners without a word.
/// </summary>
public static class Rounding
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius", typeof(CornerRadius), typeof(Rounding), new FrameworkPropertyMetadata(new CornerRadius(8)));

    public static CornerRadius GetRadius(DependencyObject element) => (CornerRadius)element.GetValue(RadiusProperty);

    public static void SetRadius(DependencyObject element, CornerRadius value) => element.SetValue(RadiusProperty, value);
}
