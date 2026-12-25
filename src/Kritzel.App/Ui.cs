using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBox = System.Windows.Controls.TextBox;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

/// <summary>
/// The parts every kritzel window is built from: a section is a heading over a glass card; a card holds rows divided by hairlines;
/// a row is an optional control on the left, a title with a line of detail, and
/// whatever sits on the right. One set of measurements, so no two rows that
/// ought to match come out a few pixels apart.
/// </summary>
internal static class Ui
{
    public const double Gutter = 24;
    public const double SectionGap = 28;
    public const double HeaderGap = 8;
    /// <summary>A switch's width plus its gap: what options under a switched row are indented by.</summary>
    public const double Indent = 56;

    // The brand's text colours, each at least 4.5:1 on every surface it is used on.
    public const string Primary = Brand.Text;
    public const string Secondary = Brand.TextSecondary;
    public const string Tertiary = Brand.TextTertiary;
    public const string Good = Brand.Good;
    public const string Caution = Brand.Caution;
    public const string Critical = Brand.Critical;

    public static T Brush<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    public static TextBlock Title(string text) => new TextBlock
    {
        Text = text,
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
    }.Brush(TextBlock.ForegroundProperty, Primary);

    public static TextBlock Detail(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 0),
    }.Brush(TextBlock.ForegroundProperty, Secondary);

    public static TextBlock Status(string text = "", string color = Secondary) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    }.Brush(TextBlock.ForegroundProperty, color);

    public static TextBlock Heading(string text) => new TextBlock
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 0, HeaderGap),
    }.Brush(TextBlock.ForegroundProperty, Primary);

    public static CheckBox Switch(string accessibleName)
    {
        var toggle = new ClickCheckBox();
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "Toggle");
        System.Windows.Automation.AutomationProperties.SetName(toggle, accessibleName);
        return toggle;
    }

    /// <summary>A section: a heading over its content.</summary>
    public static FrameworkElement Section(string title, UIElement content)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, SectionGap) };
        stack.Children.Add(Heading(title));
        stack.Children.Add(content);
        return stack;
    }

    /// <summary>
    /// Rows on one glass card, divided by hairlines that start where the words
    /// do, as in a grouped list.
    /// </summary>
    public static Border Box(params UIElement[] rows)
    {
        var stack = new StackPanel();
        for (var index = 0; index < rows.Length; index++)
        {
            if (index > 0)
                stack.Children.Add(new Border { Height = 1, Margin = new Thickness(16, 0, 0, 0) }.Brush(Border.BackgroundProperty, Brand.Divider));
            stack.Children.Add(rows[index]);
        }
        var box = new GlassCard { Child = stack };
        box.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        return box;
    }

    /// <summary>A line that takes no room while it has nothing to say.</summary>
    public static TextBlock GoneWhenEmpty(TextBlock line)
    {
        var empty = new Trigger { Property = TextBlock.TextProperty, Value = "" };
        empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        line.Style = new Style(typeof(TextBlock)) { Triggers = { empty } };
        return line;
    }

    private sealed class BesideDetail : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
            value is "" ? VerticalAlignment.Center : VerticalAlignment.Top;

        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>
    /// A row: a switch or symbol on the left, the words in the middle, anything
    /// on the right. The label toggles its switch, as a switch's label should.
    /// </summary>
    public static Grid Row(UIElement? leading, TextBlock title, TextBlock? detail = null, params UIElement[] trailing)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (leading is FrameworkElement lead)
        {
            lead.Margin = new Thickness(0, 1, 16, 0);
            // Beside the title when there is a line under it, in the middle when there is none.
            if (detail is null) lead.VerticalAlignment = VerticalAlignment.Center;
            else lead.SetBinding(FrameworkElement.VerticalAlignmentProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = detail, Converter = new BesideDetail() });
            grid.Children.Add(lead);
        }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(title);
        if (detail is not null) words.Children.Add(GoneWhenEmpty(detail));
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (leading is CheckBox toggle)
        {
            words.Cursor = Cursors.Hand;
            words.MouseLeftButtonUp += (_, args) =>
            {
                if (args.OriginalSource is Hyperlink or Run { Parent: Hyperlink }) return;
                if (!toggle.IsEnabled) return;
                toggle.IsChecked = toggle.IsChecked != true;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
            };
        }
        if (trailing.Length > 0)
        {
            var right = Actions(trailing);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        return grid;
    }

    /// <summary>A glyph from Segoe Fluent Icons, in the place a switch would take.</summary>
    /// <summary>
    /// What stands at the right end of a row. Buttons one under another are as wide as
    /// the widest of them, in each place counted from the right, so the same action is
    /// always found in the same spot. That holds within a window or, in the settings, a page:
    /// whatever is the nearest Grid.IsSharedSizeScope.
    /// </summary>
    public static Grid Actions(params UIElement[] items)
    {
        var line = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        for (var index = 0; index < items.Length; index++)
        {
            var fromRight = items.Length - 1 - index;
            var column = new ColumnDefinition { Width = GridLength.Auto };
            // Drop-downs and fields have a width of their own, which no button should take on.
            if (items[index] is Button) column.SharedSizeGroup = $"Action{fromRight}";
            line.ColumnDefinitions.Add(column);
            // The gap is on the right, where it is the same for every button of a column.
            if (items[index] is FrameworkElement element) element.Margin = new Thickness(0, 0, fromRight > 0 ? 8 : 0, 0);
            Grid.SetColumn(items[index], index);
            line.Children.Add(items[index]);
        }
        return line;
    }

    public static TextBlock Symbol(string glyph) => new TextBlock
    {
        Text = glyph,
        FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = 18,
        Width = 40,
        TextAlignment = TextAlignment.Center,
    }.Brush(TextBlock.ForegroundProperty, Secondary);

    public static TextBlock Link(string text, string url)
    {
        var link = new Hyperlink(new Run(text + " ↗")) { NavigateUri = new Uri(url) };
        link.RequestNavigate += (_, args) =>
        {
            KritzelRuntime.Open(args.Uri.AbsoluteUri);
            args.Handled = true;
        };
        return new TextBlock(link) { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>
    /// A button: the quiet kind, or with <paramref name="accent"/> the magenta
    /// one — which a view has at most one of, for the one thing it is for.
    /// <paramref name="small"/> is the round-ended size of the bar at the screen edge.
    /// </summary>
    public static Button Button(string text, Action onClick, bool accent = false, bool small = false)
    {
        var button = new Button { Content = text, MinWidth = small ? 0 : 80 };
        button.SetResourceReference(FrameworkElement.StyleProperty, (accent, small) switch
        {
            (true, true) => "Brand.SmallAccentButton",
            (true, false) => "AccentButtonStyle",
            (false, true) => "Brand.SmallButton",
            _ => "Brand.Button",
        });
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>A few short choices side by side, all in view: for two or three words, where a dropdown would hide them.</summary>
    /// <returns>The control, and what marks the choice in force without counting as one.</returns>
    public static (Border View, Action<string> Show) Segments(string accessibleName, IReadOnlyList<(string Value, string Name)> choices, Action<string> choose)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var pill = new Pill();
        foreach (var (value, name) in choices)
        {
            var segment = new System.Windows.Controls.RadioButton { Content = name, Tag = value };
            segment.SetResourceReference(FrameworkElement.StyleProperty, "Brand.Segment");
            System.Windows.Automation.AutomationProperties.SetName(segment, $"{accessibleName}: {name}");
            // On its way at once; what is chosen may take the windows a moment.
            segment.Click += (_, _) => { pill.MoveTo(segment); choose(value); };
            line.Children.Add(segment);
        }
        // Another font or language makes the words another length: there without sliding.
        line.SizeChanged += (_, _) => { if (line.Children.OfType<System.Windows.Controls.RadioButton>().FirstOrDefault(segment => segment.IsChecked == true) is { } chosen) pill.MoveTo(chosen, slide: false); };
        var layers = new Grid();
        layers.Children.Add(pill);
        layers.Children.Add(line);
        var view = new Border { Child = layers, Padding = new Thickness(2), CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center }
            .Brush(Border.BackgroundProperty, Brand.InsetHover);
        return (view, chosen =>
        {
            foreach (var segment in line.Children.OfType<System.Windows.Controls.RadioButton>())
            {
                segment.IsChecked = segment.Tag as string == chosen;
                if (segment.IsChecked == true) pill.MoveTo(segment);
            }
        });
    }

    /// <summary>What marks the chosen one of a few words: a light pill with a breath of shadow and no frame, which slides from one to the next.</summary>
    private sealed class Pill : Border
    {
        private static readonly System.Windows.Media.Animation.KeySpline Ease = new(0.23, 1, 0.32, 1);
        private readonly TranslateTransform shift = new();
        private double at = double.NaN;

        public Pill()
        {
            CornerRadius = new CornerRadius(7);
            HorizontalAlignment = HorizontalAlignment.Left;
            Width = 0;
            RenderTransform = shift;
            this.Brush(BackgroundProperty, Brand.ControlFillHover);
            // High contrast has no shades to tell the chosen one by.
            if (SystemParameters.HighContrast) { BorderThickness = new Thickness(1); this.Brush(BorderBrushProperty, Brand.Text); }
            else Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 270, Opacity = 0.16 };
        }

        public void MoveTo(FrameworkElement target, bool slide = true)
        {
            if (target.ActualWidth <= 0 || VisualTreeHelper.GetParent(target) is not UIElement line) return;
            var (x, width) = (target.TranslatePoint(default, line).X, target.ActualWidth);
            if (x == at && slide) return;
            slide &= !double.IsNaN(at) && SystemParameters.ClientAreaAnimation;
            at = x;
            Go(shift, TranslateTransform.XProperty, x);
            Go(this, WidthProperty, width);

            void Go(System.Windows.Media.Animation.IAnimatable what, DependencyProperty property, double to)
            {
                if (!slide)
                {
                    what.BeginAnimation(property, null);
                    ((DependencyObject)what).SetValue(property, to);
                    return;
                }
                var motion = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(220) };
                motion.KeyFrames.Add(new System.Windows.Media.Animation.SplineDoubleKeyFrame(to, System.Windows.Media.Animation.KeyTime.FromPercent(1), Ease));
                what.BeginAnimation(property, motion);
            }
        }
    }

    /// <summary>A text field with the grey words it shows while empty — the default, said as what happens.</summary>
    public static (Grid View, TextBox Box) Field(string placeholder, double width = double.NaN, bool multiline = false)
    {
        var box = new TextBox
        {
            Width = width,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            MinHeight = multiline ? 120 : 0,
            MaxHeight = multiline ? 320 : double.PositiveInfinity,
        };
        System.Windows.Automation.AutomationProperties.SetHelpText(box, placeholder);
        var hint = new TextBlock
        {
            Text = placeholder,
            IsHitTestVisible = false,
            Margin = new Thickness(11, multiline ? 7 : 0, 11, 0),
            VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            // A multiline field's grey text wraps like the text typed there would,
            // so a default as long as the notes prompt is read whole.
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 14,
        }.Brush(TextBlock.ForegroundProperty, Tertiary);
        var grid = new Grid { Width = width, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        grid.Children.Add(box);
        grid.Children.Add(hint);
        // The empty field grows to hold its grey text, which would otherwise run
        // out past the field's lower edge.
        if (multiline)
            hint.SizeChanged += (_, _) =>
            {
                var needed = hint.ActualHeight + hint.Margin.Top + 14;
                box.MinHeight = Math.Max(120, needed);
                box.MaxHeight = Math.Max(320, needed);
            };
        void Update() => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update();
        Update();
        return (grid, box);
    }

    public static (Grid View, PasswordBox Box) Secret(string placeholder, double width = double.NaN)
    {
        var box = new PasswordBox { Width = width };
        System.Windows.Automation.AutomationProperties.SetHelpText(box, placeholder);
        var hint = new TextBlock
        {
            Text = placeholder,
            IsHitTestVisible = false,
            Margin = new Thickness(11, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
        }.Brush(TextBlock.ForegroundProperty, Tertiary);
        var grid = new Grid { Width = width, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        grid.Children.Add(box);
        grid.Children.Add(hint);
        void Update() => hint.Visibility = box.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.PasswordChanged += (_, _) => Update();
        Update();
        return (grid, box);
    }

    /// <summary>
    /// Sizes a window to what it wants, but never past the screen it opens on:
    /// at 150% on a 1080p panel the work area is about 670 logical pixels tall,
    /// and a window taller than that opens with its title bar above the screen,
    /// where it cannot be dragged back.
    /// </summary>
    public static void FitToWorkArea(Window window, double width, double height)
    {
        var area = SystemParameters.WorkArea;
        window.Width = Math.Min(width, area.Width - 24);
        window.Height = Math.Min(height, area.Height - 24);
        window.MinWidth = Math.Min(window.MinWidth, window.Width);
        window.MinHeight = Math.Min(window.MinHeight, window.Height);
        window.MaxHeight = area.Height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = area.Left + (area.Width - window.Width) / 2;
        window.Top = area.Top + Math.Max(0, (area.Height - window.Height) / 2);
    }

    /// <summary>
    /// Keeps a window that grows with its content on the screen: the status
    /// window, sized to fit, gained the live transcript's 240 pixels below where it
    /// stood and ran under the taskbar. It moves up as far as it must, and is
    /// never taller than the work area.
    /// </summary>
    public static void KeepOnScreen(Window window)
    {
        window.MaxHeight = SystemParameters.WorkArea.Height;
        window.SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            if (window.Top + window.ActualHeight > area.Bottom)
                window.Top = Math.Max(area.Top, area.Bottom - window.ActualHeight);
        };
    }

    /// <summary>A page that scrolls by the pixel and glides on the wheel, as every scrolling area in kritzel does.</summary>
    public static ScrollViewer Scroll(UIElement content)
    {
        SmoothScroll.Register();
        return new()
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // By the pixel, not by the child: a page of cards scrolled a whole
            // card at a time jumps.
            CanContentScroll = false,
            Focusable = false,
        };
    }

    public static void ShowError(Window? owner, string title, string message) =>
        _ = owner is null
            ? System.Windows.MessageBox.Show(message, Caption(title), MessageBoxButton.OK, MessageBoxImage.Warning)
            : System.Windows.MessageBox.Show(owner, message, Caption(title), MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>A message box's title in the form every kritzel window has: "kritzel - what it is about".</summary>
    public static string Caption(string title) => $"kritzel - {title}";

    /// <summary>
    /// Runs a settings change and says why when it could not be made — which, with
    /// config.json unreadable, is by design.
    /// </summary>
    public static bool TryUpdate(Window? owner, Action change)
    {
        try
        {
            change();
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            ShowError(owner, Core.Localization.Localized.T("Save failed", "Speichern fehlgeschlagen"), exception.Message);
            return false;
        }
    }

    public static Window? OwnerOf(DependencyObject element) => Window.GetWindow(element);

    public static string Megabytes(long bytes) =>
        Core.Localization.Localized.T($"{bytes / 1_000_000:N0} MB", $"{bytes / 1_000_000:N0} MB");
}
