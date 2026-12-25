using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Localization;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>The language is the whole process's: no test may run beside the one that changes it.</summary>
[CollectionDefinition("Language", DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>The title bar the windows draw themselves, and the two settings that change every window at once.</summary>
[Collection("Language")]
public sealed class WindowFrameTests
{
    private const int HitTest = 0x84, Client = 1, Caption = 2, Maximize = 9, Top = 12;

    [Fact]
    public void The_title_bar_is_the_windows_own_surface_and_still_works_as_one()
    {
        WindowThread.Run(() => WindowShotsTests.WithRuntime(runtime =>
        {
            foreach (var window in new Window[] { new SettingsWindow(runtime), new AboutWindow(runtime) })
            {
                var sizable = window.ResizeMode == ResizeMode.CanResize;
                var handle = Show(window);

                // Nothing above the surface: no strip of Windows' own.
                GetWindowRect(handle, out var all);
                var origin = new Corner();
                ClientToScreen(handle, ref origin);
                Assert.Equal(all.Top, origin.Y);
                Assert.True(origin.X > all.Left, "The side borders are Windows' own.");
                Assert.Equal(0, GetWindowLong(handle, -16) & 0x80000);

                nint At(double x, double y)
                {
                    var point = window.PointToScreen(new Point(x, y));
                    return SendMessage(handle, HitTest, 0, (nint)(((int)point.Y << 16) | ((int)point.X & 0xFFFF)));
                }
                nint On(string button)
                {
                    var middle = Part(window, button).TranslatePoint(new Point(23, 16), window);
                    return At(middle.X, middle.Y);
                }
                Assert.Equal(Caption, At(100, 20));
                Assert.Equal(sizable ? Top : Caption, At(100, 2));
                Assert.Equal(Client, At(100, WindowFrame.Height + 10));
                Assert.Equal(Client, On("Close"));
                Assert.Equal(sizable, Part(window, "Maximize").IsVisible);
                Assert.Equal(sizable, Part(window, "Minimize").IsVisible);
                if (sizable) Assert.Equal(Maximize, On("Maximize"));

                var closed = false;
                window.Closed += (_, _) => closed = true;
                SendMessage(handle, 0x112, 0xF060 /* the close command of Windows' menu and the taskbar */, 0);
                Assert.True(closed);
            }
        }));
    }

    [Fact]
    public void A_maximized_window_begins_where_the_screen_does()
    {
        WindowThread.Run(() => WindowShotsTests.WithRuntime(runtime =>
        {
            var window = new SettingsWindow(runtime) { MaxHeight = double.PositiveInfinity };
            var handle = Show(window);
            // Hidden by the compositor, or it would fill the screen for a moment.
            var cloak = 1;
            DwmSetWindowAttribute(handle, 13, ref cloak, sizeof(int));
            window.WindowState = WindowState.Maximized;
            Settle(window);
            var screen = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            var origin = new Corner();
            ClientToScreen(handle, ref origin);
            Assert.Equal((screen.Left, screen.Top), (origin.X, origin.Y));
            window.Close();
        }));
    }

    [Fact]
    public void Choosing_the_language_changes_the_open_window_at_once()
    {
        WindowThread.Run(() =>
        {
            WindowShotsTests.WithRuntime(runtime =>
            {
                var before = Localized.Current;
                try
                {
                    Localized.Current = InterfaceLanguage.English;
                    var settings = new SettingsWindow(runtime);
                    var setup = new SetupWindow(runtime);
                    var status = new StatusWindow(runtime);
                    foreach (var window in new Window[] { settings, setup, status }) Show(window);
                    Assert.Contains("App language", Words(settings));
                    Assert.Contains("Settings…", Words(status));
                    Assert.Equal(1, Descendants<RadioButton>(settings).Count(segment => segment is { Tag: "en", IsChecked: true }));

                    // The first window anybody sees offers it too.
                    Click(setup, "de");
                    foreach (var window in new Window[] { settings, setup, status }) Settle(window);
                    Assert.Equal("de", runtime.Settings.InterfaceLanguage);
                    Assert.Contains("App-Sprache", Words(settings));
                    Assert.Contains("Einstellungen…", Words(status));
                    Assert.Equal("kritzel - Einrichtung", setup.Title);
                    Assert.Equal(1, Descendants<RadioButton>(settings).Count(segment => segment is { Tag: "de", IsChecked: true }));

                    Click(settings, "en");
                    foreach (var window in new Window[] { settings, setup, status }) Settle(window);
                    Assert.Contains("App language", Words(settings));

                    Click(settings, "dark");
                    Assert.Equal("dark", runtime.Settings.Appearance);
                    status.AllowClose();
                    foreach (var window in new Window[] { settings, setup, status }) window.Close();
                }
                finally { Localized.Current = before; }
            });
        });
    }

    [Fact]
    public void Another_theme_leaves_the_page_where_it_was()
    {
        WindowThread.Run(() => WindowShotsTests.WithRuntime(runtime =>
        {
            var window = new SettingsWindow(runtime);
            Show(window);
            var page = Descendants<ScrollViewer>(window).First(area => area.ScrollableHeight > 0);
            page.ScrollToVerticalOffset(300);
            Settle(window);
            foreach (var dark in new[] { true, false })
            {
                BrandTheme.KeepPlaces([window], () =>
                {
#pragma warning disable WPF0001
                    window.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
                    BrandTheme.Apply(window.Resources, dark, glass: true);
                });
                Settle(window);
                Assert.Equal(300, Descendants<ScrollViewer>(window).First(area => area.ScrollableHeight > 0).VerticalOffset, 1.0);
            }
            window.Close();
        }));
    }

    [Fact]
    public void The_small_window_has_the_corners_of_its_cards()
    {
        WindowThread.Run(() => WindowShotsTests.WithRuntime(runtime =>
        {
            var window = new StatusWindow(runtime);
            Show(window);
            var cards = Descendants<GlassCard>(window).ToArray();
            var (sheet, hero, last) = (cards[0], cards[1], cards[^1]);
            Assert.Equal(4, cards.Length);
            // Nothing is cut at the edge, which has to hold the whole shadow.
            Assert.True(sheet.Margin.Left >= 24 && sheet.Margin.Bottom >= 24);

            // Corners run side by side: the outer radius is the inner one plus what lies between.
            static double Radius(DependencyObject part) => part is GlassCard card ? card.CornerRadius.TopLeft : Rounding.GetRadius(part).TopLeft;
            void Parallel(FrameworkElement outer, FrameworkElement inner, bool left = true, bool right = true, bool top = false, bool bottom = false)
            {
                var at = inner.TransformToAncestor(outer).TransformBounds(new Rect(inner.RenderSize));
                var wanted = Radius(outer) - Radius(inner);
                Assert.True(wanted > 0);
                if (left) Assert.Equal(wanted, at.Left, 0.01);
                if (right) Assert.Equal(wanted, outer.ActualWidth - at.Right, 0.01);
                if (top) Assert.Equal(wanted, at.Top, 0.01);
                if (bottom) Assert.Equal(wanted, outer.ActualHeight - at.Bottom, 0.01);
            }
            foreach (var card in cards[1..]) Parallel(sheet, card, bottom: card == last);
            for (var index = 2; index < cards.Length; index++)
                Assert.Equal(Radius(sheet) - Radius(last), cards[index].TranslatePoint(default, sheet).Y - cards[index - 1].TranslatePoint(new Point(0, cards[index - 1].ActualHeight), sheet).Y, 0.01);
            Parallel(hero, Descendants<Button>(hero).Single(button => button.IsVisible), bottom: true);
            var rows = Descendants<Button>(last).ToArray();
            Assert.Equal(4, rows.Length);
            foreach (var row in rows) Parallel(last, row, top: row == rows[0], bottom: row == rows[^1]);

            // A card's shadow has faded out where the window ends.
            foreach (var card in cards[1..]) Assert.True(card.ShadowReach + GlassCard.ShadowOffset < Radius(sheet) - Radius(card));

            // The button in the corner keeps clear of the curve.
            var close = Part(window, "Close");
            var corner = close.TranslatePoint(new Point(close.ActualWidth, 0), sheet);
            var (round, small) = (Radius(sheet), Radius(close));
            var reach = (new Point(corner.X - small, corner.Y + small) - new Point(sheet.ActualWidth - round, round)).Length + small;
            Assert.True(round - reach >= 7, $"{round - reach}");
            window.AllowClose();
            window.Close();
        }));
    }

    /// <summary>Only with KRITZEL_SHOTS naming a folder: the windows as Windows composes them, borders and all, behind everything else on the screen.</summary>
    [Fact]
    public void The_frame_photographed_when_asked()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_SHOTS") is not { Length: > 0 } folder) return;
        System.IO.Directory.CreateDirectory(folder);
        WindowThread.Run(() => WindowShotsTests.WithRuntime(runtime =>
        {
            foreach (var dark in new[] { false, true })
                foreach (var (name, window) in new (string, Window)[] { ("status", new StatusWindow(runtime)), ("settings", new SettingsWindow(runtime)), ("setup", new SetupWindow(runtime)), ("about", new AboutWindow(runtime)) })
                {
                    window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/kritzel;component/Assets/kritzel.ico"));
                    var handle = Show(window, dark, new Point(100, 60));
                    if (name == "settings") Descendants<ScrollViewer>(window).First(area => area.ScrollableHeight > 0).ScrollToEnd();
                    var until = DateTime.UtcNow.AddSeconds(1);
                    while (DateTime.UtcNow < until) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    GetWindowRect(handle, out var all);
                    using var photo = new System.Drawing.Bitmap(all.Right - all.Left, all.Bottom - all.Top);
                    using (var graphics = System.Drawing.Graphics.FromImage(photo))
                    {
                        var target = graphics.GetHdc();
                        PrintWindow(handle, target, 2);
                        graphics.ReleaseHdc(target);
                    }
                    photo.Save(System.IO.Path.Combine(folder, $"frame-{name}-{(dark ? "dark" : "light")}.png"));
                    if (window is StatusWindow status) status.AllowClose();
                    window.Close();
                }
        }));
    }

    private static nint Show(Window window, bool dark = false, Point? at = null)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top) = at is { } place ? (place.X, place.Y) : (-12000, -12000);
#pragma warning disable WPF0001
        window.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        BrandTheme.Apply(window.Resources, dark, glass: true);
        var handle = new WindowInteropHelper(window).EnsureHandle();
        window.Show();
        SetWindowPos(handle, 1, 0, 0, 0, 0, 0x13 /* to the back, unmoved and inactive */);
        Settle(window);
        return handle;
    }

    private static void Settle(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static FrameworkElement Part(Window window, string name) => Assert.IsAssignableFrom<FrameworkElement>(window.Template.FindName(name, window));

    private static void Click(Window window, string choice) =>
        Descendants<RadioButton>(window).Single(segment => segment.Tag is string tag && tag == choice).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static string[] Words(Window window) => Descendants<TextBlock>(window).Select(text => text.Text).ToArray();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Corner { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Box box);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Corner point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint word, nint data);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint target, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
