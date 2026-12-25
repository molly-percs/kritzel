using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>What the model picker reads and changes: the runtime in the app, a list in a test.</summary>
internal interface IModelMenu
{
    IReadOnlyList<CatalogModel> Models(ModelProvider provider);
    ModelChoice? Current { get; }
    /// <summary>Whether summaries are off, which having no model does not mean yet.</summary>
    bool Off { get; }
    /// <summary>Null turns summaries off.</summary>
    void Choose(ModelChoice? choice);
    IReadOnlyList<FavouriteModel> Favourites { get; }
    void SetFavourite(FavouriteModel model, bool on);
    /// <summary>Shows where the way to a provider is set up.</summary>
    void SetUp(ModelProvider provider);
}

/// <summary>
/// The window a model is picked in, laid out as people know it from other AI
/// apps: the providers down the left, their models in the middle with a search
/// over them, and how hard the chosen one thinks on the right.
/// </summary>
/// <remarks>
/// A choice counts at once. The picker closes when nothing is left to choose: after
/// the effort, or after a model that has none. Nothing in the list moves while
/// somebody looks at it, neither for a new favourite nor for a list that arrives.
/// </remarks>
internal sealed class ModelPicker : Grid
{
    private const double Inset = 6;
    private const double RailWidth = 40 + 2 * Inset;
    private const double ListWidth = 332;
    private const double EffortWidth = 196;
    public const double FullWidth = RailWidth + ListWidth + EffortWidth + 4;
    public const double FullHeight = 412;
    /// <summary>The room its shadow takes around it.</summary>
    public static readonly Thickness Shade = new(24, 20, 24, 28);

    private static readonly ModelProvider[] Providers = [ModelProvider.ChatGpt, ModelProvider.Claude, ModelProvider.Gemini, ModelProvider.OwnServer];

    private readonly IModelMenu menu;
    private readonly Dictionary<string, RadioButton> rail = [];
    private readonly Border mark = new()
    {
        Width = 40, Height = 40, CornerRadius = new CornerRadius(Rounding.Control), Visibility = Visibility.Hidden,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly TranslateTransform markShift = new();
    private readonly Grid railView = new() { Margin = new Thickness(Inset) };
    private readonly TextBox search;
    private readonly StackPanel list = new() { Margin = new Thickness(Inset, 0, Inset, Inset) };
    private readonly ScrollViewer scroll;
    private readonly List<Line> lines = [];
    private readonly RadioButton off;
    private Button? more;
    private readonly DockPanel effortView = new() { Width = EffortWidth };
    private readonly Border effortEdge = new() { Width = 1 };
    private readonly TextBlock effortModel = Ui.Status("", Ui.Tertiary);
    private readonly StackPanel efforts = new() { Margin = new Thickness(Inset, 0, Inset, Inset) };
    private bool showing;
    private bool picked;
    private ModelProvider? page;

    private sealed record Line(ModelProvider Provider, CatalogModel Model, RadioButton Pick, ToggleButton Star, UIElement Tick);

    /// <summary>Nothing is left to choose, or somebody wants out.</summary>
    public event EventHandler? Done;

    public ModelPicker(IModelMenu menu, ModelProvider? start = null)
    {
        this.menu = menu;
        AutomationProperties.SetName(this, T("Choose model", "Modell wählen"));
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var columns = new Grid();
        foreach (var width in new[] { new GridLength(RailWidth), GridLength.Auto, new GridLength(ListWidth), GridLength.Auto, GridLength.Auto })
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        BuildRail();
        Put(columns, railView, 0);
        Put(columns, new Border { Width = 1 }.Brush(Border.BackgroundProperty, Brand.Divider), 1);

        var (field, box) = Ui.Field(T("Search models", "Modelle suchen"));
        search = box;
        AutomationProperties.SetName(search, T("Search models", "Modelle suchen"));
        field.Margin = new Thickness(Inset);
        off = Pick("Brand.PickLine", T("Off (default)", "Aus (Standard)"), () => Choose(null));
        off.Margin = new Thickness(Inset);
        var offTick = Tick();
        off.Content = Spread(Words(T("Off (default)", "Aus (Standard)")), offTick);
        offTick.Visibility = Visibility.Hidden;
        off.Checked += (_, _) => offTick.Visibility = Visibility.Visible;
        off.Unchecked += (_, _) => offTick.Visibility = Visibility.Hidden;
        scroll = Ui.Scroll(list);
        KeyboardNavigation.SetTabNavigation(list, KeyboardNavigationMode.Once);
        var middle = new DockPanel();
        Side(middle, field, Dock.Top);
        Side(middle, off, Dock.Bottom);
        Side(middle, new Border { Height = 1 }.Brush(Border.BackgroundProperty, Brand.Divider), Dock.Bottom);
        middle.Children.Add(scroll);
        Put(columns, middle, 2);

        Put(columns, effortEdge.Brush(Border.BackgroundProperty, Brand.Divider), 3);
        var head = new DockPanel { Margin = new Thickness(Inset + 10, Inset, Inset + 10, Inset), Height = 32 };
        var title = Ui.Status("Effort");
        title.Margin = new Thickness(0, 0, 8, 0);
        Side(head, title, Dock.Left);
        effortModel.TextAlignment = TextAlignment.Right;
        effortModel.TextWrapping = TextWrapping.NoWrap;
        effortModel.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(effortModel);
        Side(effortView, head, Dock.Top);
        KeyboardNavigation.SetTabNavigation(efforts, KeyboardNavigationMode.Once);
        effortView.Children.Add(efforts);
        Put(columns, effortView, 4);

        Children.Add(new GlassCard
        {
            Margin = Shade, Height = FullHeight, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            // Its lines are as round as every control, and it is rounder by what lies between.
            CornerRadius = new CornerRadius(Rounding.Control + Inset), BorderThickness = new Thickness(1), Child = columns,
        }.Brush(Border.BackgroundProperty, Brand.WindowSolid).Brush(Border.BorderBrushProperty, Brand.Divider).Brush(GlassCard.ShadowBrushProperty, Brand.WindowShadow));

        Turn(start ?? menu.Current?.Provider ?? (menu.Favourites.Count > 0 ? null : ModelProvider.ChatGpt));
        search.TextChanged += (_, _) => Fill();
        PreviewKeyDown += (_, args) => args.Handled = Press(args.Key, Keyboard.Modifiers);
        PreviewTextInput += OnText;
        // Only once laid out it is known where the mark belongs.
        Loaded += (_, _) =>
        {
            MoveMark(slide: false);
            lines.FirstOrDefault(line => line.Pick.IsChecked == true)?.Pick.BringIntoView();
        };
    }

    private static void Put(Grid grid, UIElement element, int column)
    {
        SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static void Side(DockPanel panel, UIElement element, Dock side)
    {
        DockPanel.SetDock(element, side);
        panel.Children.Add(element);
    }

    // MARK: the providers

    private static string Key(ModelProvider? provider) => provider?.ToString() ?? "";

    private void BuildRail()
    {
        mark.Brush(Border.BackgroundProperty, Brand.Selection).RenderTransform = markShift;
        railView.Children.Add(mark);
        var items = new DockPanel { LastChildFill = false };
        KeyboardNavigation.SetTabNavigation(items, KeyboardNavigationMode.Once);
        var star = Ui.Symbol("\uE735");
        star.Width = 20;
        Add(null, T("Favorites", "Favoriten"), star, Dock.Top);
        foreach (var provider in Providers)
            Add(provider, ProviderLogo.Name(provider), ProviderLogo.For(provider, 20), provider == ModelProvider.OwnServer ? Dock.Bottom : Dock.Top);
        railView.Children.Add(items);

        void Add(ModelProvider? provider, string name, FrameworkElement sign, Dock side)
        {
            var item = new RadioButton { GroupName = "", Content = sign, ToolTip = name, Margin = new Thickness(0, 0, 0, side == Dock.Top ? 4 : 0) };
            item.SetResourceReference(StyleProperty, "Brand.PickSign");
            AutomationProperties.SetName(item, name);
            item.Checked += (_, _) => { if (!showing) Turn(provider); };
            // During a search the page is still marked, and pressing it goes back there.
            item.Click += (_, _) => { if (search.Text.Length > 0) Turn(provider); };
            rail[Key(provider)] = item;
            Side(items, item, side);
        }
    }

    private void Turn(ModelProvider? provider)
    {
        page = provider;
        Silently(() => { foreach (var (key, item) in rail) item.IsChecked = key == Key(provider); });
        // Emptying the search fills the list itself.
        if (search.Text.Length > 0) search.Clear();
        else Fill();
        MoveMark(slide: true);
    }

    /// <summary>What marks the provider slides to the next one, as in every choice here.</summary>
    private void MoveMark(bool slide)
    {
        if (!railView.IsLoaded) return;
        var to = rail[Key(page)].TranslatePoint(default, railView).Y;
        mark.Visibility = search.Text.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        if (!slide || !SystemParameters.ClientAreaAnimation)
        {
            markShift.BeginAnimation(TranslateTransform.YProperty, null);
            markShift.Y = to;
            return;
        }
        markShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // MARK: the models

    private void Fill(bool all = false)
    {
        lines.Clear();
        list.Children.Clear();
        more = null;
        var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pinned = menu.Favourites;
        var hidden = false;
        IEnumerable<(ModelProvider Provider, CatalogModel Model)> Of(ModelProvider provider) => menu.Models(provider).Select(model => (provider, model));
        List<(ModelProvider Provider, CatalogModel Model)> found;
        if (words.Length > 0)
            found = [.. Providers.SelectMany(Of).Where(entry => words.All(word =>
                $"{ProviderLogo.Name(entry.Provider)} {entry.Model.Label} {entry.Model.Id}".Contains(word, StringComparison.CurrentCultureIgnoreCase)))];
        else if (page is not { } provider)
            found = [.. pinned.Select(pin => (pin.Provider, menu.Models(pin.Provider).FirstOrDefault(model => model.Id == pin.ModelId) ?? new CatalogModel(pin.ModelId, pin.ModelId)))];
        else
        {
            bool Pinned(CatalogModel model) => pinned.Contains(new FavouriteModel(provider, model.Id));
            var models = Of(provider).ToList();
            found = [.. models.Where(entry => all || !entry.Model.Older || Pinned(entry.Model) || IsCurrent(provider, entry.Model)).OrderBy(entry => Pinned(entry.Model) ? 0 : 1)];
            hidden = found.Count < models.Count;
        }
        foreach (var (provider, model) in found) Add(provider, model);
        if (hidden) AddMore();
        if (found.Count == 0) ShowNone(words.Length > 0);
        if (railView.IsLoaded) mark.Visibility = words.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        scroll.ScrollToTop();
        ShowState();
    }

    private void AddMore()
    {
        var words = T("Show more", "Mehr anzeigen");
        more = new Button { Content = Ui.Status(words) };
        more.SetResourceReference(StyleProperty, "Brand.PickMore");
        AutomationProperties.SetName(more, words);
        more.Click += (_, _) =>
        {
            var (before, at) = (lines.Select(line => line.Model.Id).ToHashSet(), scroll.VerticalOffset);
            Fill(all: true);
            scroll.UpdateLayout();
            scroll.ScrollToVerticalOffset(at);
            // The button that had the focus is gone, so the first new line takes it.
            lines.FirstOrDefault(line => !before.Contains(line.Model.Id))?.Pick.Focus();
        };
        list.Children.Add(more);
    }

    private void ShowNone(bool searched)
    {
        var hint = Ui.Status(searched ? T("No models found", "Kein Modell gefunden")
            : page is null ? T("Add models here with the star", "Modelle mit dem Stern hier anheften")
            : page == ModelProvider.OwnServer ? T("Models appear once you enter a server address", "Modelle erscheinen erst mit Server-Adresse")
            : T("Models appear once you set up access", "Modelle erscheinen erst mit Zugang"));
        hint.Margin = new Thickness(10, 10, 10, 12);
        list.Children.Add(hint);
        if (searched || page is not { } provider) return;
        var setUp = Ui.Button(T("Set up access", "Zugang einrichten"), () =>
        {
            Done?.Invoke(this, EventArgs.Empty);
            menu.SetUp(provider);
        });
        setUp.HorizontalAlignment = HorizontalAlignment.Left;
        setUp.Margin = new Thickness(10, 0, 0, 0);
        list.Children.Add(setUp);
    }

    private void Add(ModelProvider provider, CatalogModel model)
    {
        var number = lines.Count + 1;
        var logo = ProviderLogo.For(provider, 16);
        logo.Margin = new Thickness(0, 0, 10, 0);
        var name = Words(model.Label);
        name.MaxWidth = 172;
        if (model.Label != model.Id) name.ToolTip = model.Id;
        var tick = Tick();
        tick.Margin = new Thickness(8, 0, 0, 0);
        var words = new StackPanel { Orientation = Orientation.Horizontal };
        words.Children.Add(logo);
        words.Children.Add(name);
        words.Children.Add(tick);
        var pick = Pick("Brand.PickLine", model.Label, () => Choose(new ModelChoice(provider, model.Id, null)));
        pick.Content = words;

        var star = new ToggleButton
        {
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 54, 0),
            IsChecked = menu.Favourites.Contains(new FavouriteModel(provider, model.Id)),
        };
        star.SetResourceReference(StyleProperty, "Brand.PickStar");
        // One place to stop at in each line; the arrow to the right goes on to the star.
        KeyboardNavigation.SetIsTabStop(star, false);
        var line = new Grid { Background = Brushes.Transparent };
        void Show()
        {
            var on = star.IsChecked == true;
            star.Content = on ? "\uE735" : "\uE734";
            star.ToolTip = on ? T("Remove from favorites", "Favorit entfernen") : T("Add to favorites", "Als Favorit anheften");
            AutomationProperties.SetName(star, $"{model.Label}: {star.ToolTip}");
            star.Opacity = on || line.IsMouseOver || line.IsKeyboardFocusWithin ? 1 : 0;
            // The face of the whole line, also while the pointer is on its star.
            pick.Tag = line.IsMouseOver ? "over" : null;
        }
        void Toggle(object sender, RoutedEventArgs args)
        {
            menu.SetFavourite(new FavouriteModel(provider, model.Id), star.IsChecked == true);
            Show();
        }
        star.Checked += Toggle;
        star.Unchecked += Toggle;
        line.MouseEnter += (_, _) => Show();
        line.MouseLeave += (_, _) => Show();
        line.IsKeyboardFocusWithinChanged += (_, _) => Show();
        Show();
        line.Children.Add(pick);
        line.Children.Add(star);
        if (number <= 9)
        {
            var keys = Ui.Status(T("Ctrl", "Strg") + "+" + number, Ui.Tertiary);
            keys.FontSize = 11;
            line.Children.Add(new Border
            {
                Child = keys, Padding = new Thickness(5, 1, 5, 2), CornerRadius = new CornerRadius(5), IsHitTestVisible = false, Margin = new Thickness(0, 0, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            }.Brush(Border.BackgroundProperty, Brand.Inset));
            AutomationProperties.SetAcceleratorKey(pick, keys.Text);
        }
        list.Children.Add(line);
        lines.Add(new Line(provider, model, pick, star, tick));
    }

    private bool IsCurrent(ModelProvider provider, CatalogModel model) =>
        menu.Current is { } current && current.Provider == provider && current.ModelId == model.Id;

    // MARK: choosing

    private void Choose(ModelChoice? choice)
    {
        menu.Choose(choice);
        ShowState();
        if (choice is null || choice.Effort is not null || efforts.Children.Count == 0) Done?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ticks what is in force and offers the efforts of that model. No line moves for it.</summary>
    private void ShowState() => Silently(() =>
    {
        var current = menu.Current;
        off.IsChecked = menu.Off;
        foreach (var line in lines)
        {
            var on = IsCurrent(line.Provider, line.Model);
            line.Pick.IsChecked = on;
            line.Tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        var model = current is null ? null : menu.Models(current.Provider).FirstOrDefault(model => model.Id == current.ModelId);
        efforts.Children.Clear();
        effortView.Visibility = effortEdge.Visibility = model?.Efforts is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (current is null || model?.Efforts is not { Count: > 0 } offered) return;
        effortModel.Text = Short(current.Provider, model.Label);
        foreach (var effort in offered)
        {
            var usual = effort == model.DefaultEffort;
            var on = effort == (current.Effort ?? model.DefaultEffort);
            var pick = Pick("Brand.PickLine", $"Effort: {EffortName(effort)}" + (usual ? T(" (default)", " (Standard)") : ""), () => Choose(current with { Effort = effort }));
            pick.IsChecked = on;
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            if (usual)
            {
                var standard = Ui.Status(T("Default", "Standard"), Ui.Tertiary);
                standard.Margin = new Thickness(0, 0, 8, 0);
                right.Children.Add(standard);
            }
            var tick = Tick();
            tick.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            right.Children.Add(tick);
            pick.Content = Spread(Words(EffortName(effort)), right);
            efforts.Children.Add(pick);
        }
    });

    public static string EffortName(string effort) => effort switch
    {
        "minimal" => T("Minimal", "Minimal"),
        "low" => T("Low", "Niedrig"),
        "medium" => T("Medium", "Mittel"),
        "high" => T("High", "Hoch"),
        "xhigh" => T("Extra high", "Sehr hoch"),
        "max" => T("Max", "Maximal"),
        _ => effort,
    };

    /// <summary>Beside its logo a model need not say whose it is: "Opus 5.6" for "Claude Opus 5.6".</summary>
    private static string Short(ModelProvider provider, string label)
    {
        var name = ProviderLogo.Name(provider) + " ";
        return label.StartsWith(name, StringComparison.OrdinalIgnoreCase) && label.Length > name.Length ? label[name.Length..] : label;
    }

    // MARK: parts

    /// <summary>
    /// One of several, pressed or switched to by a screen reader, which checks
    /// it without a click. Pressing the one that is on already means "that one".
    /// </summary>
    private RadioButton Pick(string style, string name, Action choose)
    {
        var pick = new RadioButton { GroupName = Guid.NewGuid().ToString("N") };
        pick.SetResourceReference(StyleProperty, style);
        AutomationProperties.SetName(pick, name);
        pick.PreviewMouseLeftButtonDown += (_, _) => picked = false;
        pick.Checked += (_, _) =>
        {
            if (showing) return;
            picked = true;
            choose();
        };
        pick.Click += (_, _) =>
        {
            if (!picked) Done?.Invoke(this, EventArgs.Empty);
            picked = false;
        };
        return pick;
    }

    private void Silently(Action show)
    {
        var before = showing;
        showing = true;
        try { show(); }
        finally { showing = before; }
    }

    private static TextBlock Words(string text) => new TextBlock
    {
        Text = text, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    }.Brush(TextBlock.ForegroundProperty, Ui.Primary);

    private static TextBlock Tick()
    {
        var tick = Ui.Symbol("\uE73E").Brush(TextBlock.ForegroundProperty, Ui.Primary);
        (tick.FontSize, tick.Width, tick.VerticalAlignment) = (12, 14, VerticalAlignment.Center);
        return tick;
    }

    private static DockPanel Spread(UIElement left, UIElement right)
    {
        var line = new DockPanel();
        Side(line, right, Dock.Right);
        line.Children.Add(left);
        return line;
    }

    // MARK: keyboard

    /// <summary>Into the search, so that typing finds a model at once.</summary>
    public void Start() => search.Focus();

    /// <summary>A list that arrived while this is open: shown only where there was nothing to look at.</summary>
    public void Refresh()
    {
        if (lines.Count == 0 && search.Text.Length == 0) Fill();
    }

    /// <summary>Typing searches, wherever in the picker the keyboard is.</summary>
    private void OnText(object sender, TextCompositionEventArgs args)
    {
        if (search.IsKeyboardFocusWithin || args.Text.Length == 0 || char.IsControl(args.Text[0]) || args.Text == " ") return;
        search.Focus();
        search.AppendText(args.Text);
        search.CaretIndex = search.Text.Length;
        args.Handled = true;
    }

    /// <returns>Whether the key meant something here.</returns>
    internal bool Press(Key key, ModifierKeys modifiers)
    {
        if (modifiers == ModifierKeys.Control)
        {
            var number = key is >= System.Windows.Input.Key.D1 and <= System.Windows.Input.Key.D9 ? key - System.Windows.Input.Key.D1
                : key is >= System.Windows.Input.Key.NumPad1 and <= System.Windows.Input.Key.NumPad9 ? key - System.Windows.Input.Key.NumPad1 : -1;
            if (number < 0) return false;
            if (number < lines.Count) Click(lines[number].Pick);
            return true;
        }
        if (modifiers != ModifierKeys.None) return false;
        switch (key)
        {
            case System.Windows.Input.Key.Escape:
                Done?.Invoke(this, EventArgs.Empty);
                return true;
            case System.Windows.Input.Key.Up: return Step(-1);
            case System.Windows.Input.Key.Down: return Step(1);
            case System.Windows.Input.Key.Home: return Step(int.MinValue);
            case System.Windows.Input.Key.End: return Step(int.MaxValue);
            case System.Windows.Input.Key.Left: return Across(-1);
            case System.Windows.Input.Key.Right: return Across(1);
            case System.Windows.Input.Key.Enter:
                if (!search.IsKeyboardFocusWithin)
                {
                    if (Keyboard.FocusedElement is not ButtonBase button || !IsAncestorOf(button)) return false;
                    if (button is ToggleButton and not RadioButton) ((ToggleButton)button).IsChecked = ((ToggleButton)button).IsChecked != true;
                    else Click(button);
                }
                // What was looked for is the first line; with nothing looked for there is nothing to take.
                else if (search.Text.Length > 0 && lines.Count > 0) Click(lines[0].Pick);
                return true;
            default: return false;
        }
    }

    private ButtonBase[] Middle => [.. lines.Select(line => line.Pick), .. list.Children.OfType<Button>(), off];
    private ButtonBase[] Right => [.. efforts.Children.OfType<ButtonBase>()];
    private ButtonBase[] Left => [rail[""], .. Providers.Select(provider => rail[Key(provider)])];

    private static ButtonBase? Chosen(ButtonBase[] column) => column.FirstOrDefault(item => item is RadioButton { IsChecked: true }) ?? column.FirstOrDefault();

    /// <summary>Up or down within the column the keyboard is in; the search stands above the models.</summary>
    private bool Step(int by)
    {
        if (search.IsKeyboardFocusWithin) return by == 1 && Middle[0].Focus();
        if (lines.FirstOrDefault(line => line.Star.IsKeyboardFocused) is { } starred) starred.Pick.Focus();
        foreach (var column in new[] { Left, Middle, Right })
        {
            var at = Array.FindIndex(column, item => item.IsKeyboardFocused);
            if (at < 0) continue;
            if (by == -1 && at == 0 && !ReferenceEquals(column[0], rail[""]) && efforts.Children.IndexOf(column[0]) < 0) return search.Focus();
            var to = column[by switch { int.MinValue => 0, int.MaxValue => column.Length - 1, _ => Math.Clamp(at + by, 0, column.Length - 1) }];
            to.Focus();
            // A provider is only looked at, so its models come along.
            if (rail.ContainsValue((to as RadioButton)!)) ((RadioButton)to).IsChecked = true;
            return true;
        }
        return false;
    }

    /// <summary>From the providers over the models and their stars to the efforts, and back.</summary>
    private bool Across(int by)
    {
        if (search.IsKeyboardFocusWithin) return false;
        var line = lines.FirstOrDefault(line => line.Pick.IsKeyboardFocused || line.Star.IsKeyboardFocused);
        if (line is not null)
        {
            if (by > 0) (line.Star.IsKeyboardFocused ? Chosen(Right) : line.Star)?.Focus();
            else if (line.Star.IsKeyboardFocused) line.Pick.Focus();
            else rail[Key(page)].Focus();
        }
        else if (Middle.Any(item => item.IsKeyboardFocused)) (by > 0 ? Chosen(Right) : rail[Key(page)])?.Focus();
        else if (Left.Any(item => item.IsKeyboardFocused)) { if (by > 0) (Chosen([.. lines.Select(line => line.Pick)]) ?? Middle[0]).Focus(); }
        else if (Right.Any(item => item.IsKeyboardFocused)) { if (by < 0) (Chosen([.. lines.Select(line => line.Pick)]) ?? Middle[0]).Focus(); }
        else return false;
        return true;
    }

    /// <summary>A click without the mouse.</summary>
    private void Click(ButtonBase button)
    {
        picked = false;
        if (button is RadioButton { IsChecked: not true } pick) pick.IsChecked = true;
        else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        picked = false;
    }

    // MARK: on the screen

    /// <summary>
    /// Where the picker stands, its shadow aside: under the button and flush with
    /// it, above it when there is no room, and always whole within the screen.
    /// </summary>
    public static Point Position(Rect button, Size size, Rect screen, double gap = 6)
    {
        var below = button.Bottom + gap;
        var above = button.Top - gap - size.Height;
        var y = below + size.Height <= screen.Bottom ? below : above >= screen.Top ? above : screen.Bottom - size.Height;
        return new Point(Math.Max(screen.Left, Math.Min(button.Left, screen.Right - size.Width)), Math.Max(screen.Top, y));
    }

    /// <summary>Makes the popup that shows the picker at a button, and gives the focus back to the button when it closes.</summary>
    public static Popup At(FrameworkElement button, ModelPicker picker)
    {
        var popup = new Popup
        {
            Child = picker, PlacementTarget = button, Placement = PlacementMode.Custom, AllowsTransparency = true, StaysOpen = false,
            PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None,
        };
        // By its full width: without the efforts it ends sooner and stays where it is.
        popup.CustomPopupPlacementCallback = (_, _, _) =>
        {
            var scale = PresentationSource.FromVisual(button)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var corner = button.PointToScreen(default);
            var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)corner.X, (int)corner.Y)).WorkingArea;
            var at = Position(new Rect(corner, new Size(button.ActualWidth * scale.M11, button.ActualHeight * scale.M22)),
                new Size(FullWidth * scale.M11, FullHeight * scale.M22), new Rect(area.X, area.Y, area.Width, area.Height), 6 * scale.M22);
            return [new CustomPopupPlacement(new Point(at.X - corner.X - Shade.Left * scale.M11, at.Y - corner.Y - Shade.Top * scale.M22), PopupPrimaryAxis.None)];
        };
        picker.Done += (_, _) => popup.IsOpen = false;
        popup.Opened += (_, _) => picker.Start();
        popup.Closed += (_, _) => { if (Window.GetWindow(button)?.IsActive == true) button.Focus(); };
        return popup;
    }
}
