using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

#pragma warning disable WPF0001 // The same native Fluent ThemeMode API as the app.

namespace Kritzel.Live.Tests;

/// <summary>The model picker: provider switching, search, favourites, effort levels, keyboard and offscreen shots.</summary>
public sealed class ModelPickerTests
{
    private sealed class FakeMenu : IModelMenu
    {
        public Dictionary<ModelProvider, IReadOnlyList<CatalogModel>> Lists { get; } = new()
        {
            [ModelProvider.ChatGpt] =
            [
                new("gpt-5.4", "GPT-5.4", ["low", "medium", "high", "xhigh"], "medium"),
                new("gpt-5.4-mini", "GPT-5.4 Mini", ["low", "medium", "high"], "medium"),
                new("gpt-4.1", "GPT-4.1", Older: true),
            ],
            [ModelProvider.Claude] =
            [
                new("claude-opus-5-6", "Claude Opus 5.6", ["low", "medium", "high", "xhigh", "max"], "medium"),
                new("claude-sonnet-5-6", "Claude Sonnet 5.6", ["low", "medium", "high"], "medium"),
                new("claude-haiku-5-5", "Claude Haiku 5.5"),
                new("claude-sonnet-4-5", "Claude Sonnet 4.5", Older: true),
            ],
            [ModelProvider.Gemini] =
            [
                new("gemini-4-neon", "Gemini 4 Neon", ["low", "medium", "high", "xhigh"], "high"),
                new("gemini-4-flash", "Gemini 4 Flash"),
            ],
            [ModelProvider.OwnServer] = [],
        };

        public ModelChoice? Current { get; set; }
        public bool Off => Current is null;
        public List<FavouriteModel> Pins { get; } = [];
        public IReadOnlyList<FavouriteModel> Favourites => Pins;
        public ModelProvider? RequestedSetup { get; private set; }

        public IReadOnlyList<CatalogModel> Models(ModelProvider provider) =>
            Lists.TryGetValue(provider, out var models) ? models : [];

        public void Choose(ModelChoice? choice)
        {
            if (choice is null)
            {
                Current = null;
                return;
            }
            var model = Models(choice.Provider).FirstOrDefault(item => item.Id == choice.ModelId);
            Current = choice with { Effort = model is null ? choice.Effort : ModelChoices.Effort(model, choice.Effort) };
        }

        public void SetFavourite(FavouriteModel model, bool on)
        {
            if (!on) Pins.Remove(model);
            else if (!Pins.Contains(model)) Pins.Add(model);
        }

        public void SetUp(ModelProvider provider) => RequestedSetup = provider;
    }

    [Fact]
    public void Choosing_a_model_with_efforts_stays_open_until_effort_is_chosen_and_one_without_closes_at_once() => OnPicker(new FakeMenu(), ModelProvider.Claude, (menu, picker, done) =>
    {
        // Model with efforts: selects model, shows effort column with Default marked, stays open.
        PickByName(picker, "Claude Opus 5.6").IsChecked = true;
        Settle(picker);
        Assert.Equal(new ModelChoice(ModelProvider.Claude, "claude-opus-5-6", "medium"), menu.Current);
        Assert.Equal(0, done());
        Assert.Contains(Visible<TextBlock>(picker), block => block.Text == "Standard");
        Assert.Contains(Visible<RadioButton>(picker), item => AutomationProperties.GetName(item) == "Effort: Hoch");

        // Picking an effort updates the choice and closes the picker.
        PickByName(picker, "Effort: Hoch").IsChecked = true;
        Settle(picker);
        Assert.Equal(new ModelChoice(ModelProvider.Claude, "claude-opus-5-6", "high"), menu.Current);
        Assert.Equal(1, done());

        // Model without efforts hides the effort column and closes immediately.
        PickByName(picker, "Claude Haiku 5.5").IsChecked = true;
        Settle(picker);
        Assert.Equal(new ModelChoice(ModelProvider.Claude, "claude-haiku-5-5", null), menu.Current);
        Assert.Equal(2, done());
        Assert.DoesNotContain(Visible<TextBlock>(picker), block => block.Text == "Effort");
    });

    [Fact]
    public void Favourites_show_hint_when_empty_pin_with_star_and_sort_to_the_top()
    {
        var menu = new FakeMenu();
        OnPicker(menu, null, (_, picker, _) =>
        {
            // Empty favourites page explains in one sentence how to pin.
            Assert.Contains(Visible<TextBlock>(picker), block => block.Text == "Modelle mit dem Stern hier anheften");

            // Switch to Claude and star Claude Haiku 5.5.
            PickByName(picker, "Claude").IsChecked = true;
            Settle(picker);
            var star = Visible<ToggleButton>(picker).Single(item => AutomationProperties.GetName(item).StartsWith("Claude Haiku 5.5:", StringComparison.Ordinal));
            star.IsChecked = true;
            Settle(picker);
            Assert.Contains(new FavouriteModel(ModelProvider.Claude, "claude-haiku-5-5"), menu.Favourites);

            // Favourites page now lists the pinned model.
            PickByName(picker, "Favoriten").IsChecked = true;
            Settle(picker);
            Assert.Contains(Visible<RadioButton>(picker), item => AutomationProperties.GetName(item) == "Claude Haiku 5.5");

            // Returning to Claude puts the pinned model first.
            PickByName(picker, "Claude").IsChecked = true;
            Settle(picker);
            var shown = Visible<RadioButton>(picker)
                .Select(AutomationProperties.GetName)
                .Where(name => name.StartsWith("Claude ", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal("Claude Haiku 5.5", shown[0]);
        });
    }

    [Fact]
    public void Search_filters_across_providers_and_show_more_reveals_older_models() => OnPicker(new FakeMenu(), ModelProvider.Claude, (menu, picker, done) =>
    {
        // Older model is hidden until "Mehr anzeigen" is pressed.
        Assert.DoesNotContain(Visible<RadioButton>(picker), item => AutomationProperties.GetName(item) == "Claude Sonnet 4.5");
        Visible<Button>(picker).Single(button => AutomationProperties.GetName(button) == "Mehr anzeigen")
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Settle(picker);
        Assert.Contains(Visible<RadioButton>(picker), item => AutomationProperties.GetName(item) == "Claude Sonnet 4.5");

        // Search finds Gemini across providers.
        var search = Visible<TextBox>(picker).Single();
        search.Text = "neon";
        Settle(picker);
        Assert.Contains(Visible<RadioButton>(picker), item => AutomationProperties.GetName(item) == "Gemini 4 Neon");
        Assert.DoesNotContain(Visible<RadioButton>(picker), item => AutomationProperties.GetName(item) == "Claude Opus 5.6");

        // Unknown query shows empty search hint.
        search.Text = "does-not-exist";
        Settle(picker);
        Assert.Contains(Visible<TextBlock>(picker), block => block.Text == "Kein Modell gefunden");

        // Empty provider offers "Zugang einrichten".
        search.Text = "";
        PickByName(picker, "Eigener Server").IsChecked = true;
        Settle(picker);
        Assert.Contains(Visible<TextBlock>(picker), block => block.Text == "Modelle erscheinen erst mit Server-Adresse");
        Visible<Button>(picker).Single(button => button.Content as string == "Zugang einrichten")
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(ModelProvider.OwnServer, menu.RequestedSetup);
        Assert.Equal(1, done());
    });

    [Fact]
    public void Keyboard_shortcuts_and_escape_work() => OnPicker(new FakeMenu(), ModelProvider.Claude, (menu, picker, done) =>
    {
        // Ctrl+2 selects the second model on the page (Claude Sonnet 5.6).
        Assert.True(picker.Press(Key.D2, ModifierKeys.Control));
        Settle(picker);
        Assert.Equal("claude-sonnet-5-6", menu.Current?.ModelId);

        // Escape closes the picker.
        Assert.True(picker.Press(Key.Escape, ModifierKeys.None));
        Assert.Equal(1, done());
    });

    [Fact]
    public void Position_keeps_the_popup_within_the_screen()
    {
        var screen = new Rect(0, 0, 1920, 1040);
        var size = new Size(ModelPicker.FullWidth, ModelPicker.FullHeight);

        // Plenty of room below: opens below and flush left.
        var below = ModelPicker.Position(new Rect(100, 100, 200, 36), size, screen);
        Assert.Equal(new Point(100, 142), below);

        // Near bottom right: flips above and clamps left into screen.
        var corner = ModelPicker.Position(new Rect(1700, 960, 200, 36), size, screen);
        Assert.True(corner.X + size.Width <= screen.Right);
        Assert.True(corner.Y + size.Height <= screen.Bottom);
        Assert.True(corner.Y < 960);
    }

    /// <summary>
    /// Renders light/dark, DE/EN screenshots of the picker and summary settings offscreen
    /// plus a contact sheet when KRITZEL_SHOTS is set.
    /// </summary>
    [Fact]
    public void Model_picker_and_summary_settings_screenshots_lay_out_offscreen()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var saved = new List<(string Label, string File)>();
        WindowThread.Run(() =>
        {
            foreach (var language in new[] { InterfaceLanguage.German, InterfaceLanguage.English })
            {
                using var scope = Localized.Use(language);
                var lang = language == InterfaceLanguage.German ? "de" : "en";
                foreach (var dark in new[] { false, true })
                {
                    var theme = dark ? "dark" : "light";

                    // 1. Picker open on Claude with favourites pinned and Effort visible.
                    var menu = new FakeMenu { Current = new ModelChoice(ModelProvider.Claude, "claude-opus-5-6", "high") };
                    menu.SetFavourite(new FavouriteModel(ModelProvider.Claude, "claude-opus-5-6"), true);
                    menu.SetFavourite(new FavouriteModel(ModelProvider.Claude, "claude-sonnet-5-6"), true);
                    CapturePicker(menu, ModelProvider.Claude, dark, shots, $"picker-claude-{lang}-{theme}.png", $"Picker Claude ({lang}/{theme})", saved);

                    // 2. Empty favourites page (DE & EN, light & dark).
                    CapturePicker(new FakeMenu(), null, dark, shots, $"picker-favorites-empty-{lang}-{theme}.png", $"Empty Favorites ({lang}/{theme})", saved);

                    // 3. Settings Summary tab with chosen model + effort + access segments.
                    WindowShotsTests.WithRuntime(runtime =>
                    {
                        runtime.Update(settings =>
                        {
                            settings.UserName = "Test";
                            settings.Summary.Enabled = true;
                            settings.Summary.Backend = "claude-cli";
                            settings.Summary.Model = "claude-opus-5-6";
                            settings.Summary.Effort = "high";
                        });
                        var form = new SettingsForm(runtime, SettingsPage.Notes);
                        var host = new Border { Width = 860 - 24 - 18, Child = form.View };
                        var window = OffscreenWindow(new Canvas { Children = { host } }, 860, 720, dark);
                        window.Show();
                        SettleWindow(window);
                        Assert.Contains(Visible<Button>(host), button => AutomationProperties.GetName(button) == Localized.T("Model", "Modell"));
                        if (!string.IsNullOrWhiteSpace(shots))
                        {
                            var file = Path.Combine(shots, $"settings-summary-{lang}-{theme}.png");
                            SaveElement(host, file, Brand.Backdrop(dark), scale: 1);
                            saved.Add(($"Settings ({lang}/{theme})", file));
                        }
                        window.Content = null;
                        window.Close();
                        form.Detach();
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(shots) && saved.Count > 0)
                BuildContactSheet(saved, Path.Combine(shots, "contact-sheet-162.png"));
        });
    }

    private static void CapturePicker(FakeMenu menu, ModelProvider? page, bool dark, string? shots, string fileName, string label, List<(string Label, string File)> saved)
    {
        var picker = new ModelPicker(menu, page);
        var host = new Border { Child = picker, Padding = new Thickness(0) };
        var window = OffscreenWindow(host, ModelPicker.FullWidth + 80, ModelPicker.FullHeight + 80, dark);
        window.Show();
        SettleWindow(window);
        Assert.True(picker.ActualWidth > 0 && picker.ActualHeight > 0);
        if (!string.IsNullOrWhiteSpace(shots))
        {
            var file = Path.Combine(shots, fileName);
            SaveElement(picker, file, Brand.Backdrop(dark), scale: 1.5);
            saved.Add((label, file));
        }
        window.Close();
    }

    private static void OnPicker(FakeMenu menu, ModelProvider? start, Action<FakeMenu, ModelPicker, Func<int>> test) => WindowThread.Run(() =>
    {
        using var german = Localized.Use(InterfaceLanguage.German);
        var done = 0;
        var picker = new ModelPicker(menu, start);
        picker.Done += (_, _) => done++;
        var window = OffscreenWindow(picker, ModelPicker.FullWidth + 80, ModelPicker.FullHeight + 80, dark: false);
        window.Show();
        SettleWindow(window);
        try { test(menu, picker, () => done); }
        finally { window.Close(); }
    });

    private static Window OffscreenWindow(object content, double width, double height, bool dark)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            Content = content,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000,
            Top = -12000,
            ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light,
        };
        BrandTheme.Apply(window.Resources, dark, glass: true);
        Glass.Apply(window);
        return window;
    }

    private static RadioButton PickByName(DependencyObject root, string name) =>
        Visible<RadioButton>(root).Single(item => AutomationProperties.GetName(item) == name);

    private static void Settle(FrameworkElement element)
    {
        for (var round = 0; round < 3; round++)
            element.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        element.UpdateLayout();
    }

    private static void SettleWindow(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<T> Visible<T>(DependencyObject root) where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { IsVisible: false }) continue;
            if (child is T match) yield return match;
            foreach (var nested in Visible<T>(child)) yield return nested;
        }
    }

    private static void SaveElement(FrameworkElement root, string path, Color backdrop, double scale)
    {
        var area = new Rect(0, 0, root.ActualWidth + root.Margin.Left + root.Margin.Right, root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
        var width = (int)Math.Ceiling(area.Width * scale);
        var height = (int)Math.Ceiling(area.Height * scale);
        var drawn = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        drawn.Render(root);
        var composed = new DrawingVisual();
        using (var context = composed.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(backdrop), null, area);
            context.DrawImage(drawn, area);
        }
        var flat = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        flat.Render(composed);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(flat));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void BuildContactSheet(IReadOnlyList<(string Label, string File)> items, string outputPath)
    {
        const int columns = 2;
        const int tileWidth = 760;
        const int tileHeight = 520;
        const int labelHeight = 28;
        const int pad = 16;
        var rows = (items.Count + columns - 1) / columns;
        var totalWidth = columns * tileWidth + (columns + 1) * pad;
        var totalHeight = rows * (tileHeight + labelHeight) + (rows + 1) * pad;

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x2B)), null, new Rect(0, 0, totalWidth, totalHeight));
            var typeface = new Typeface("Segoe UI");
            for (var index = 0; index < items.Count; index++)
            {
                var col = index % columns;
                var row = index / columns;
                var x = pad + col * (tileWidth + pad);
                var y = pad + row * (tileHeight + labelHeight + pad);

                var text = new FormattedText(items[index].Label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, 14, Brushes.White, 1.0);
                context.DrawText(text, new Point(x, y + 4));

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(items[index].File, UriKind.Absolute);
                image.EndInit();
                image.Freeze();

                var scale = Math.Min(tileWidth / image.Width, tileHeight / image.Height);
                var drawWidth = image.Width * scale;
                var drawHeight = image.Height * scale;
                context.DrawImage(image, new Rect(x + (tileWidth - drawWidth) / 2, y + labelHeight + (tileHeight - drawHeight) / 2, drawWidth, drawHeight));
            }
        }
        var sheet = new RenderTargetBitmap(totalWidth, totalHeight, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(sheet));
        using var file = File.Create(outputPath);
        encoder.Save(file);
    }
}
