using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

#pragma warning disable WPF0001 // The same native Fluent ThemeMode API as the app.

namespace Kritzel.Live.Tests;

/// <summary>
/// The brand on real windows: every window built for real, in light and dark,
/// laid out by WPF and checked for clipped buttons and the brand's colours. With
/// KRITZEL_SHOTS naming a folder each is also written there as a PNG, which is
/// how the look is judged — over a flat colour standing in for the blurred
/// desktop, since a bitmap of the window cannot capture the acrylic behind it.
/// </summary>
public sealed class WindowShotsTests
{
    private static readonly Point OffScreen = new(-12000, -12000);

    [Fact]
    public void Every_text_colour_reads_at_4_5_to_1_on_every_surface_it_sits_on()
    {
        var failures = new List<string>();
        foreach (var dark in new[] { false, true })
        foreach (var glass in new[] { true, false })
        {
            var palette = Brand.For(dark, glass);
            // Through glass the window is only as light or dark as what is behind
            // it: the extremes are acrylic over a black or a white desktop.
            var behind = !glass ? new[] { Brand.Backdrop(dark) }
                : dark ? new[] { Colors.Black, Color.FromRgb(0x56, 0x5A, 0x6E), Brand.Backdrop(dark) }
                : new[] { Colors.White, Color.FromRgb(0xC4, 0xC9, 0xD6), Brand.Backdrop(dark) };
            foreach (var backdrop in behind)
            {
                var window = Brand.Over(palette.WindowBackground, backdrop);
                var card = Brand.Over(palette.Surface, window);
                var surfaces = new (string Name, Color Color)[]
                {
                    ("window", window),
                    ("card", card),
                    ("card hovered", Brand.Over(palette.SurfaceHover, window)),
                    ("choice card", Brand.Over(palette.Inset, card)),
                    ("choice card hovered", Brand.Over(palette.InsetHover, card)),
                };
                var words = new (string Name, Color Color)[]
                {
                    ("text", palette.Text), ("secondary", palette.TextSecondary), ("tertiary", palette.TextTertiary),
                    ("link", palette.AccentText), ("good", palette.Good), ("caution", palette.Caution), ("critical", palette.Critical),
                };
                foreach (var surface in surfaces)
                foreach (var word in words)
                    Check(failures, $"{(dark ? "dark" : "light")}{(glass ? " glass" : "")} over #{backdrop.R:X2}{backdrop.G:X2}{backdrop.B:X2}: {word.Name} on {surface.Name}", word.Color, surface.Color);
                // Buttons and fields carry plain words and their grey hints; a chosen
                // card or a selected row only plain words.
                foreach (var (surface, color, count) in new[]
                {
                    ("button or field on window", Brand.Over(palette.ControlFill, window), 3),
                    ("button or field on card", Brand.Over(palette.ControlFill, card), 3),
                    ("button hovered on card", Brand.Over(palette.ControlFillHover, card), 3),
                    ("chosen card", Brand.Over(palette.AccentWash, card), 2),
                    ("selected row", Brand.Over(palette.Selection, card), 2),
                })
                foreach (var word in words.Take(count))
                    Check(failures, $"{(dark ? "dark" : "light")}{(glass ? " glass" : "")} over #{backdrop.R:X2}{backdrop.G:X2}{backdrop.B:X2}: {word.Name} on {surface}", word.Color, color);
            }
            foreach (var face in new[] { palette.Accent, palette.AccentHover, palette.AccentPressed })
                Check(failures, $"{(dark ? "dark" : "light")}: words on the magenta button", palette.OnAccent, face);
        }
        Check(failures, "white on Magenta", Colors.White, Brand.Magenta);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static void Check(List<string> failures, string pair, Color text, Color background)
    {
        var ratio = Brand.Contrast(text, background);
        if (ratio < 4.5) failures.Add($"{pair}: {ratio:0.00}:1");
    }

    /// <summary>
    /// The Fluent theme's controls wear the brand, not the Windows accent colour:
    /// its accent button, text field and selection read the brushes BrandTheme
    /// put in their place, and the brand's own switch and tab are magenta where
    /// they are on. Checked by the colour of the pixels WPF actually draws.
    /// </summary>
    [Fact]
    public void Stock_and_brand_controls_draw_in_brand_colours_in_both_themes()
    {
        OnWindowThread(() =>
        {
            foreach (var dark in new[] { false, true })
            {
                var accent = Ui.Button("Anlegen", () => { }, accent: true);
                var fluentAccent = new Button { Content = "Fluent", Width = 120, Height = 32 };
                fluentAccent.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
                var toggle = Ui.Switch("An");
                toggle.IsChecked = true;
                var field = new TextBox { Text = "Wort", Width = 160 };
                var tabs = new TabControl { Height = 80, Width = 300 };
                tabs.Items.Add(new TabItem { Header = "Allgemein", Content = "x" });
                tabs.Items.Add(new TabItem { Header = "Ablage", Content = "y" });
                var panel = new StackPanel();
                var host = new Border { Padding = new Thickness(20), Child = panel };
                foreach (var element in new FrameworkElement[] { accent, fluentAccent, toggle, field, tabs })
                {
                    element.HorizontalAlignment = HorizontalAlignment.Left;
                    element.Margin = new Thickness(0, 0, 0, 12);
                    panel.Children.Add(element);
                }
                var window = Themed(new Window { Width = 400, Height = 360, Content = host }, dark);
                window.Show();
                Settle(window);

                var drawn = Render(host);
                Assert.Equal(Brand.Magenta, Pixel(drawn, host, accent, 6, accent.ActualHeight / 2));
                Assert.Equal(Brand.Magenta, Pixel(drawn, host, fluentAccent, 6, fluentAccent.ActualHeight / 2));
                Assert.Equal(Brand.Magenta, Pixel(drawn, host, toggle, 5, toggle.ActualHeight / 2));
                var selected = (TabItem)tabs.Items[0];
                Assert.Equal(Brand.Magenta, Pixel(drawn, host, selected, selected.ActualWidth / 2, selected.ActualHeight - 1.5));
                Assert.Equal(Brand.Magenta, Assert.IsType<SolidColorBrush>(window.FindResource("AccentFillColorDefaultBrush")).Color);
                var words = Assert.IsType<SolidColorBrush>(field.Foreground).Color;
                Assert.Equal(dark ? Colors.White : Brand.Navy, words);
                window.Close();
            }
        });
    }

    [Fact]
    public void A_glass_window_asks_for_acrylic_and_an_opaque_one_for_none()
    {
        OnWindowThread(() =>
        {
            foreach (var glass in new[] { true, false })
            {
                var window = new Window { Width = 200, Height = 120, ShowInTaskbar = false, ThemeMode = ThemeMode.Dark, WindowStartupLocation = WindowStartupLocation.Manual, Left = OffScreen.X, Top = OffScreen.Y };
                BrandTheme.Apply(window.Resources, dark: true, glass);
                Glass.Apply(window);
                window.Show();
                Settle(window);
                Assert.Equal(glass ? 3 : 1, Glass.CurrentBackdrop(window));
                var background = Assert.IsType<SolidColorBrush>(window.Background).Color;
                Assert.Equal(glass, background.A < 255);
                window.Close();
            }
        });
    }

    [Fact]
    public void Every_window_lays_out_in_both_themes_with_nothing_clipped()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        OnWindowThread(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            WithRuntime(runtime =>
            {
                foreach (var dark in new[] { false, true })
                {
                    var theme = dark ? "dark" : "light";
                    var windows = new List<(string Name, Window Window, Action? Before)>
                    {
                        ("gallery", Gallery(), null),
                        ("status", new StatusWindow(runtime), null),
                        ("about", new AboutWindow(), null),
                        ("recordings", new RecordingsWindow(runtime), null),
                        ("setup", new SetupWindow(runtime), null),
                    };
                    var settings = new SettingsWindow(runtime);
                    for (var tab = 0; tab < 3; tab++)
                    {
                        var index = tab;
                        windows.Add(($"settings-{tab + 1}", settings, () => settings.ShowTab(index)));
                    }
                    if (settings.Title != "kritzel - Settings") failures.Add($"The settings window is titled '{settings.Title}'.");
                    foreach (var (name, window, before) in windows)
                    {
                        // "kritzel - Name" everywhere, the main window alone just "kritzel".
                        if (name != "gallery" && window.Title != "kritzel" && !window.Title.StartsWith("kritzel - ", StringComparison.Ordinal))
                            failures.Add($"{name}: the title '{window.Title}' is not 'kritzel - Name'.");
                        Themed(window, dark);
                        if (!window.IsVisible) window.Show();
                        before?.Invoke();
                        Settle(window);
                        if (window is RecordingsWindow recordings) ShowSomeRecordings(recordings);
                        Settle(window);

                        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                        // Importing is offered once, in the Recordings window, by a
                        // button that says what it imports and why.
                        if (window is StatusWindow && Visible<TextBlock>(root).Any(text => text.Text.Contains("import", StringComparison.OrdinalIgnoreCase)))
                            failures.Add($"{name} {theme}: the start page still offers an import.");
                        // The first run asks only what a new installation has to
                        // decide: nothing folded away, no cloud providers to weigh.
                        if (window is SetupWindow && (Visible<Expander>(root).Any() || Visible<RadioButton>(root).Any(card => card.Tag is "assemblyai")))
                            failures.Add($"{name} {theme}: the first run shows the advanced part or the cloud providers.");
                        if (name == "settings-1" && Visible<Expander>(root).Any(expander => expander.IsExpanded))
                            failures.Add($"{name} {theme}: the advanced part of General starts open.");
                        if (window is RecordingsWindow && !Visible<Button>(root).Any(button => Words(button) == "Audiodatei importieren…" && button.ToolTip is string { Length: > 0 }))
                            failures.Add($"{name} {theme}: no 'Audiodatei importieren…' button with a tooltip.");
                        if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"{name}-{theme}.png"), Brand.Backdrop(dark));
                        if (Assert.IsType<SolidColorBrush>(window.Background).Color != Brand.For(dark, glass: true).WindowBackground)
                            failures.Add($"{name} {theme}: the window is not wearing the brand's glass background.");
                        // Buttons and tabs say one line each; narrower than that line, they cut it.
                        foreach (var control in Visible<Control>(root).Where(control => control is Button or TabItem))
                        {
                            control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            var wanted = control.DesiredSize.Width - control.Margin.Left - control.Margin.Right;
                            if (control.ActualWidth < wanted - 0.5)
                                failures.Add($"{name} {theme}: '{Words(control)}' is clipped ({control.ActualWidth:0} < {wanted:0}).");
                            var right = control.TranslatePoint(new Point(control.ActualWidth, 0), root).X;
                            if (right > root.ActualWidth + 0.5) failures.Add($"{name} {theme}: '{Words(control)}' runs out of the window.");
                        }
                    }
                    foreach (var window in windows.Select(entry => entry.Window).Distinct())
                    {
                        if (window is StatusWindow status) status.AllowClose();
                        window.Close();
                    }
                }
            });
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// The General, Notes and Storage tabs at their full length, General with its
    /// advanced part open, at the settings window's width, with Claude writing the
    /// notes: the window shots above show only what fits before the first scroll,
    /// and the conservative test config hides the Claude model and thinking depth.
    /// </summary>
    [Fact]
    public void The_settings_tabs_lay_out_in_full_with_no_dropdown_cut()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        OnWindowThread(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            WithRuntime(runtime =>
            {
                runtime.Update(settings =>
                {
                    settings.Summary.Backend = "claude-cli";
                    settings.AutoRecord.StartDelaySeconds = 4;
                    // Cloud and this computer both on, so the providers under the
                    // cloud switch are drawn and measured too.
                    settings.Transcription.Engine = "auto";
                    // Sounds on, so the switches for each tone under it are drawn
                    // and measured too.
                    settings.Dock.Sounds = true;
                });
                foreach (var dark in new[] { false, true })
                {
                    var theme = dark ? "dark" : "light";
                    var general = new SetupForm(runtime, FormScope.General);
                    var notes = new SetupForm(runtime, FormScope.Notes);
                    var storage = new StorageSettings(runtime);
                    // Measured opened: what is folded away has to lay out as well
                    // as what shows.
                    var advanced = general.View.Children.OfType<Expander>().Single();
                    if (advanced.IsExpanded) failures.Add($"{theme}: the advanced part of General starts open.");
                    advanced.IsExpanded = true;
                    foreach (var (name, view) in new (string, FrameworkElement)[] { ("general", general.View), ("notes", notes.View), ("storage", storage.View) })
                    {
                        // The settings window's width less its tab margins and a scroll bar.
                        // A canvas lets it run to its full height, which a window
                        // could not: Windows keeps a window within the screen.
                        var host = new Border { Width = 860 - 24 - 18, Child = view };
                        var window = Themed(new Window { Width = 860, Height = 600, Content = new Canvas { Children = { host } } }, dark);
                        window.Show();
                        Settle(window);
                        // The expander slides its content in; the picture is of where it comes to rest.
                        var rest = DateTime.UtcNow.AddSeconds(1);
                        while (DateTime.UtcNow < rest) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        Settle(window);
                        if (!string.IsNullOrWhiteSpace(shots)) Save(host, Path.Combine(shots, $"settings-{name}-full-{theme}.png"), Brand.Backdrop(dark), scale: 1);
                        foreach (var control in Visible<Control>(host).Where(control => control is ComboBox or Button))
                        {
                            var right = control.TranslatePoint(new Point(control.ActualWidth, 0), host).X;
                            if (right > host.ActualWidth + 0.5) failures.Add($"{name} {theme}: '{Words(control)}' runs out of the tab.");
                            if (control is ComboBox { SelectedItem: SettingMenuItem item } combo)
                            {
                                var words = new TextBlock { Text = item.Label, FontSize = combo.FontSize, FontFamily = combo.FontFamily };
                                words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                                // About 40 pixels go to the padding and the arrow.
                                if (words.DesiredSize.Width + 40 > combo.ActualWidth + 0.5)
                                    failures.Add($"{name} {theme}: '{item.Label}' is cut in its dropdown ({combo.ActualWidth:0}).");
                            }
                        }
                        window.Content = null;
                        window.Close();
                    }
                    general.Detach();
                    notes.Detach();
                    storage.Detach();
                }
            });
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// The one picture a bitmap of the window cannot give: the acrylic itself.
    /// Only with KRITZEL_ONSCREEN_SHOTS naming a folder, because it puts the
    /// gallery on the screen for a few seconds, in each mode, and photographs
    /// that part of the screen as DWM composed it.
    /// </summary>
    [Fact]
    public void The_glass_photographed_on_screen_when_asked()
    {
        var folder = Environment.GetEnvironmentVariable("KRITZEL_ONSCREEN_SHOTS");
        if (string.IsNullOrWhiteSpace(folder)) return;
        OnWindowThread(() =>
        {
            foreach (var dark in new[] { false, true })
            {
                var window = Gallery();
                window.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
                BrandTheme.Apply(window.Resources, dark, glass: true);
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = SystemParameters.WorkArea.Left + 80;
                window.Top = SystemParameters.WorkArea.Top + 40;
                window.Height = Math.Min(900, SystemParameters.WorkArea.Height - 80);
                window.Topmost = true;
                window.Show();
                window.Activate();
                var until = DateTime.UtcNow.AddSeconds(2.5);
                while (DateTime.UtcNow < until) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                DwmGetWindowAttribute(handle, 9, out var bounds, System.Runtime.InteropServices.Marshal.SizeOf<NativeRect>());
                using (var photo = new System.Drawing.Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(photo))
                        graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, photo.Size);
                    Directory.CreateDirectory(folder);
                    photo.Save(Path.Combine(folder, $"onscreen-{(dark ? "dark" : "light")}.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                window.Close();
            }
        });
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out NativeRect value, int size);

    /// <summary>A window of every piece Ui offers, in the arrangement the real windows use them.</summary>
    private static Window Gallery()
    {
        var view = new StackPanel { Margin = new Thickness(Ui.Gutter, 20, Ui.Gutter, 8) };
        var autoRecord = Ui.Switch("Meetings automatisch aufnehmen");
        autoRecord.IsChecked = true;
        var keep = Ui.Switch("Ton behalten");
        var (nameField, _) = Ui.Field("Meetingname (optional)", 240);
        view.Children.Add(Ui.Section("Aufnahme", Ui.Box(
            Ui.Row(autoRecord, Ui.Title("Meetings automatisch aufnehmen"), Ui.Detail("kritzel startet, sobald Teams, Zoom oder Webex das Mikrofon nutzen")),
            Ui.Row(keep, Ui.Title("Ton nach dem Transkribieren behalten"), Ui.Detail("Die Aufnahme bleibt zum Nachhören gespeichert")),
            Ui.Row(Ui.Symbol("\uE8B7"), Ui.Title("Aufnahmeordner"), Ui.Detail(@"C:\Users\Beispiel\Documents\kritzel"), Ui.Button("Ändern…", () => { })),
            Ui.Row(null, Ui.Title("Name"), null, nameField))));
        var cloudCard = Ui.Card("cloud", "AssemblyAI", "Schnell und genau, braucht einen Schlüssel.", Ui.Status("Schlüssel gespeichert", Ui.Good));
        cloudCard.IsChecked = true;
        var localCard = Ui.Card("local", "Parakeet", "Läuft auf diesem Rechner, nichts verlässt ihn.", Ui.Status("Modell fehlt", Ui.Caution));
        var otherCard = Ui.Card("other", "Whisper", "Langsamer, versteht mehr Sprachen.", Ui.Status("Download fehlgeschlagen", Ui.Critical));
        var cardsBlock = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        cardsBlock.Children.Add(Ui.Cards(cloudCard, localCard, otherCard));
        view.Children.Add(Ui.Section("Transkription", Ui.Box(cardsBlock)));
        var tabs = new TabControl { Height = 120 };
        tabs.Items.Add(new TabItem { Header = "Transkript", Content = Ui.Detail("Hier steht das Transkript") });
        tabs.Items.Add(new TabItem { Header = "Sprecher", Content = Ui.Detail("Sprecher") });
        tabs.Items.Add(new TabItem { Header = "Zusammenfassung", Content = Ui.Detail("Zusammenfassung") });
        view.Children.Add(Ui.Section("Reiter", tabs));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Button("Aufnahme starten", () => { }, accent: true));
        var pause = Ui.Button("Pause", () => { });
        pause.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(pause);
        var disabled = Ui.Button("Fertigstellen", () => { });
        disabled.IsEnabled = false;
        disabled.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(disabled);
        var link = Ui.Link("Schlüssel holen", "https://example.com");
        link.Margin = new Thickness(16, 0, 0, 0);
        buttons.Children.Add(link);
        view.Children.Add(buttons);
        var window = new Window { Title = "kritzel Galerie", Width = 760, Height = 900, Content = Ui.Scroll(view) };
        Glass.Apply(window);
        return window;
    }

    /// <summary>
    /// The recordings window with two meetings chosen, which shows how many in
    /// place of a transcript, and its right-click menu, in both themes.
    /// </summary>
    [Fact]
    public void The_recordings_window_with_two_meetings_chosen_and_its_menu_lay_out()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        OnWindowThread(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            WithRuntime(runtime =>
            {
                foreach (var dark in new[] { false, true })
                {
                    var theme = dark ? "dark" : "light";
                    var window = new RecordingsWindow(runtime);
                    Themed(window, dark);
                    window.Show();
                    Settle(window);
                    ShowSomeRecordings(window);
                    var grid = Field<DataGrid>(window, "grid");
                    grid.SelectedItems.Add(grid.Items[1]);
                    Settle(window);
                    var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                    if (Field<TextBlock>(window, "title").Text != "2 Meetings ausgewählt")
                        failures.Add($"{theme}: the detail says '{Field<TextBlock>(window, "title").Text}'.");
                    if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"recordings-two-{theme}.png"), Brand.Backdrop(dark));

                    void ShootMenu(string name)
                    {
                        var menu = window.BuildContextMenu();
                        // Hung on the list as the window does it, so the menu takes the window's theme.
                        menu.PlacementTarget = grid;
                        grid.ContextMenu = menu;
                        menu.IsOpen = true;
                        // The menu slides and fades in; a picture taken sooner shows it half there.
                        var shown = DateTime.UtcNow.AddSeconds(1.5);
                        while (DateTime.UtcNow < shown) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        Settle(window);
                        if (menu.ActualWidth < 120) failures.Add($"{name} {theme}: the menu is {menu.ActualWidth:0} wide.");
                        // The popup's own root, so the menu's shadow and rounded edge are in the picture whole.
                        var popup = (FrameworkElement)PresentationSource.FromVisual(menu)!.RootVisual;
                        if (!string.IsNullOrWhiteSpace(shots)) Save(popup, Path.Combine(shots, $"{name}-{theme}.png"), Brand.Backdrop(dark), scale: 2);
                        menu.IsOpen = false;
                        Settle(window);
                        grid.ContextMenu = null;
                    }
                    ShootMenu("recordings-menu-two");
                    // Setting the item already first in the selection would leave the second chosen.
                    grid.UnselectAll();
                    grid.SelectedItem = grid.Items[0];
                    Settle(window);
                    ShootMenu("recordings-menu-one");
                    window.Close();
                    Settle(window);
                }
            });
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// A summary in the layout the default prompt asks for, as the recordings
    /// window's preview draws it: bold lines where headings were, the topics
    /// and next steps as bullets. With KRITZEL_SHOTS naming a folder it is also
    /// written there in both themes.
    /// </summary>
    [Fact]
    public void A_summary_in_the_default_layout_reads_as_paragraphs_and_bullets()
    {
        const string summary = """
            **Gartenfest Planung | 04.05.2026**

            **Kernbotschaft:** Das Fest findet am 20.06. statt, der Ausweichtermin bei Regen ist noch nicht bestätigt

            **Wesentliche Themen & Entscheidungen**

            - **Zelt/Bühne:** Das große Zelt ist beschlossen; bei Absage des Verleihs wurde die Turnhalle als Ersatz genannt
            - **Musik/Technik:** Verzicht auf die zweite Band erwartet, nicht offiziell beschlossen

            **Nächste Schritte**

            - Angebot für das Zelt einholen – Verantwortliche(r) offen – 08.05., möglichst vormittags
            - Turnhalle für den 20.06. anfragen – Anna Schmidt – Frist offen
            """;
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        OnWindowThread(() =>
        {
            foreach (var dark in new[] { false, true })
            {
                var preview = new MarkdownPreview();
                preview.ShowMarkdown(summary);
                var blocks = preview.Document.Blocks.ToArray();
                // Title, core message, two bold lines and two lists, nothing lost or merged.
                Assert.Equal(6, blocks.Length);
                Assert.Equal(2, blocks.OfType<System.Windows.Documents.List>().Count());
                Assert.Equal("Gartenfest Planung | 04.05.2026", new System.Windows.Documents.TextRange(blocks[0].ContentStart, blocks[0].ContentEnd).Text);
                var window = Themed(new Window { Title = "kritzel", Width = 560, Height = 420, Content = preview }, dark);
                window.Show();
                Settle(window);
                if (!string.IsNullOrWhiteSpace(shots))
                    Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), Path.Combine(shots, $"summary-default-{(dark ? "dark" : "light")}.png"), Brand.Backdrop(dark));
                window.Close();
                Settle(window);
            }
        });
    }

    /// <summary>A few rows in the list and the first one open, as the window is after a week of meetings.</summary>
    /// <summary>
    /// Three meetings in the processing queue, as the status window and the
    /// recordings window show them: the first with its title and percentage,
    /// the two behind it counted and named in order. With KRITZEL_SHOTS naming a
    /// folder both are written there as status-queue and recordings-queue.
    /// </summary>
    [Fact]
    public void The_status_and_recordings_windows_show_a_queue_of_three()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        OnWindowThread(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            WithRuntime(runtime =>
            {
                foreach (var dark in new[] { false, true })
                {
                    var theme = dark ? "dark" : "light";
                    var folder = Path.Combine(Path.GetTempPath(), "kritzel-shots-missing");
                    var progress = RecordingQueueTests.ProgressAt(0.42);
                    var active = new QueuedSession(Path.Combine(folder, "a"), "Team- und Projekt-Wochenstart");
                    var status = new ProcessingStatus(active.Directory, "transcribing", "Transkribiere…", true, progress, 0);
                    var queue = new ProcessingQueue(active, status,
                        [new(Path.Combine(folder, "b"), "[intern] Falcon & Friends: Stand-up"), new(Path.Combine(folder, "c"), "Aufnahme von Hand")]);

                    var window = new StatusWindow(runtime) { Queue = () => queue };
                    Themed(window, dark);
                    window.Show();
                    Settle(window);
                    window.ShowProcessing(status);
                    // A meeting joining the queue changes the list, not the line of the one being processed.
                    window.ShowProcessing(new ProcessingStatus(queue.Waiting[1].Directory, "queued", "Wartet auf Verarbeitung", true));
                    Settle(window);
                    var title = StatusField<TextBlock>(window, "processingTitle");
                    var line = StatusField<TextBlock>(window, "processingLine");
                    var header = StatusField<TextBlock>(window, "waitingHeader");
                    var list = StatusField<StackPanel>(window, "waitingList").Children.OfType<TextBlock>()
                        .Select(text => string.Concat(text.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text))).ToList();
                    if (title.Text != "Team- und Projekt-Wochenstart" || title.Visibility != Visibility.Visible)
                        failures.Add($"status {theme}: the title over the line is '{title.Text}' ({title.Visibility}).");
                    if (line.Text != "Transkribiere… 42 %") failures.Add($"status {theme}: the line says '{line.Text}'.");
                    if (header.Text != "Warteschlange: 2 Meetings" || !header.IsVisible) failures.Add($"status {theme}: the queue heading says '{header.Text}'.");
                    if (!list.SequenceEqual(["1   [intern] Falcon & Friends: Stand-up", "2   Aufnahme von Hand"]))
                        failures.Add($"status {theme}: the waiting list reads '{string.Join(" | ", list)}'.");
                    var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                    if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"status-queue-{theme}.png"), Brand.Backdrop(dark));
                    window.AllowClose();
                    window.Close();

                    var recordings = new RecordingsWindow(runtime);
                    Themed(recordings, dark);
                    recordings.Show();
                    Settle(recordings);
                    var rowType = typeof(RecordingsWindow).GetNestedType("Row", BindingFlags.NonPublic)!;
                    var now = DateTimeOffset.Now;
                    SessionListItem Waiting(QueuedSession session, double hoursAgo) => Item(session.Title, now.AddHours(-hoursAgo)) with
                    {
                        Directory = session.Directory, Transcript = ProcessingStep.Pending, SpeakerNames = ProcessingStep.Pending,
                        Summary = ProcessingStep.Pending, Engine = null,
                    };
                    var rows = new[]
                    {
                        Activator.CreateInstance(rowType, Waiting(queue.Waiting[1], 0.2), new ProcessingStatus(queue.Waiting[1].Directory, "queued", "Wartet auf Verarbeitung", true, null, 2))!,
                        Activator.CreateInstance(rowType, Waiting(queue.Waiting[0], 1), new ProcessingStatus(queue.Waiting[0].Directory, "queued", "Wartet auf Verarbeitung", true, null, 1))!,
                        Activator.CreateInstance(rowType, Waiting(active, 2), status)!,
                        Activator.CreateInstance(rowType, Item("Projektstatus Q4", now.AddDays(-1)), null)!,
                    };
                    var grid = Field<DataGrid>(recordings, "grid");
                    grid.ItemsSource = rows;
                    Field<FrameworkElement>(recordings, "empty").Visibility = Visibility.Collapsed;
                    Field<FrameworkElement>(recordings, "detail").Visibility = Visibility.Visible;
                    grid.SelectedItem = rows[2];
                    var settle = DateTime.UtcNow.AddSeconds(2);
                    while (DateTime.UtcNow < settle) recordings.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Settle(recordings);
                    var cells = rows.Select(row => (string)rowType.GetProperty("TranscriptText")!.GetValue(row)!).ToList();
                    if (!cells.SequenceEqual(["in Warteschlange (2)", "in Warteschlange (1)", "transkribiert… 42 %", "fertig (parakeet)"]))
                        failures.Add($"recordings {theme}: the transcript column reads '{string.Join(" | ", cells)}'.");
                    if (Field<TextBlock>(recordings, "processingStatus").Text != "Transkribiere… 42 %")
                        failures.Add($"recordings {theme}: the line over the transcript says '{Field<TextBlock>(recordings, "processingStatus").Text}'.");
                    var recordingsRoot = (FrameworkElement)VisualTreeHelper.GetChild(recordings, 0);
                    if (!string.IsNullOrWhiteSpace(shots)) Save(recordingsRoot, Path.Combine(shots, $"recordings-queue-{theme}.png"), Brand.Backdrop(dark));
                    recordings.Close();
                    Settle(recordings);
                }
            });
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static T StatusField<T>(StatusWindow window, string name) =>
        (T)typeof(StatusWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static void ShowSomeRecordings(RecordingsWindow window)
    {
        var rowType = typeof(RecordingsWindow).GetNestedType("Row", BindingFlags.NonPublic)!;
        var now = DateTimeOffset.Now;
        var rows = new[]
        {
            Activator.CreateInstance(rowType, Item("Team- und Projekt-Wochenstart", now.AddHours(-2)), null)!,
            Activator.CreateInstance(rowType, Item("[intern] Falcon & Friends: Stand-up", now.AddDays(-1)), null)!,
            Activator.CreateInstance(rowType, Item("Aufnahme von Hand", now.AddDays(-3)), null)!,
        };
        var grid = Field<DataGrid>(window, "grid");
        grid.ItemsSource = rows;
        Field<FrameworkElement>(window, "empty").Visibility = Visibility.Collapsed;
        Field<FrameworkElement>(window, "detail").Visibility = Visibility.Visible;
        grid.SelectedItem = rows[0];
        var settle = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < settle) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private static T Field<T>(RecordingsWindow window, string name) =>
        (T)typeof(RecordingsWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static SessionListItem Item(string title, DateTimeOffset when) => new(
        Path.Combine(Path.GetTempPath(), "kritzel-shots-missing", Guid.NewGuid().ToString("N")), title, when,
        1, "manual", "parakeet", ProcessingStep.Done, ProcessingStep.Done, ProcessingStep.Done, 0, true);

    private static Window Themed(Window window, bool dark)
    {
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = OffScreen.X;
        window.Top = OffScreen.Y;
        window.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        BrandTheme.Apply(window.Resources, dark, glass: true);
        // The app's windows make themselves glass; a bare test window is made so here.
        if (window.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue) Glass.Apply(window);
        return window;
    }

    private static void WithRuntime(Action<KritzelRuntime> body)
    {
        var root = Path.Combine(Path.GetTempPath(), "kritzel-shots-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var settings = AppSettings.CreateConservative(root);
        settings.RecordingsDirectory = Path.Combine(root, "recordings");
        File.WriteAllText(Path.Combine(root, "config.json"), System.Text.Json.JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
        var store = new AppSettingsStore(Path.Combine(root, "config.json"), root);
        var runtime = (KritzelRuntime)typeof(KritzelRuntime).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([store, store.Load(), root]);
        // The model dropdowns would otherwise ask Anthropic, OpenAI or Ollama for
        // their lists with whatever keys this computer holds.
        runtime.ModelCatalog.Offline = true;
        try { body(runtime); }
        finally
        {
            runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    private static IEnumerable<T> Visible<T>(DependencyObject root) where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { IsVisible: false }) continue;
            if (child is T match && match.ActualWidth > 0) yield return match;
            foreach (var nested in Visible<T>(child)) yield return nested;
        }
    }

    private static string Words(Control control) => control switch
    {
        ContentControl { Content: string words } => words,
        HeaderedContentControl { Header: string header } => header,
        _ => control.GetType().Name,
    };

    /// <summary>
    /// The panel as drawn, from its own top left: a bitmap of an element is drawn
    /// with the element's offset in its parent, so the panel's parent must have
    /// it at the origin — the window's content is.
    /// </summary>
    private static RenderTargetBitmap Render(FrameworkElement panel)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        return bitmap;
    }

    private static Color Pixel(RenderTargetBitmap drawn, FrameworkElement panel, FrameworkElement element, double x, double y)
    {
        var at = element.TranslatePoint(new Point(x, y), panel);
        var pixel = new byte[4];
        drawn.CopyPixels(new Int32Rect((int)at.X, (int)at.Y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    private static void Settle(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <param name="scale">
    /// 1.5 shows a window as at 150 % scaling; a whole tab at that size is a
    /// bitmap the renderer gives up on and takes the test host down with it.
    /// </param>
    private static void Save(FrameworkElement root, string path, Color backdrop, double scale = 1.5)
    {
        var width = (int)Math.Ceiling(root.ActualWidth * scale);
        var height = (int)Math.Ceiling(root.ActualHeight * scale);
        var drawn = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        drawn.Render(root);
        var composed = new DrawingVisual();
        using (var context = composed.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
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

    private static void OnWindowThread(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception exception) { failure = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "The window check did not finish.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
