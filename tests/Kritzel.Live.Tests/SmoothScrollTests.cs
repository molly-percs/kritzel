using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Kritzel.App;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// A page from <see cref="Ui.Scroll"/> in a real window off the screen, turned
/// by wheel events the way Windows delivers them: a notch glides 48 pixels, a
/// touchpad moves it by the pixel, and an inner area at its end hands the
/// wheel to the page around it.
/// </summary>
public sealed class SmoothScrollTests
{
    [Fact]
    public void A_notch_glides_48_pixels_and_a_touchpad_moves_by_the_pixel()
    {
        OnWindowThread(() =>
        {
            var content = new Border { Height = 3000, Width = 200 };
            var page = Ui.Scroll(content);
            var window = new Window { Left = -9000, Top = -9000, Width = 240, Height = 300, ShowActivated = false, ShowInTaskbar = false, Content = page };
            window.Show();
            Pump(TimeSpan.FromMilliseconds(100));

            var clock = System.Diagnostics.Stopwatch.StartNew();
            Wheel(content, -120);
            Pump(TimeSpan.FromMilliseconds(30));
            // Under way, not there at once: a glide, not a jump. A loaded machine
            // can stall the pump long enough for the glide to land, so the check
            // only counts while the pump came back on time.
            if (SystemParameters.ClientAreaAnimation && clock.ElapsedMilliseconds < 80)
                Assert.InRange(page.VerticalOffset, 0, 47.5);
            PumpUntil(() => Math.Abs(page.VerticalOffset - 48) <= 0.5);
            Assert.Equal(48, page.VerticalOffset, 0.5);

            Wheel(content, -30);
            Pump(TimeSpan.FromMilliseconds(50));
            Assert.Equal(78, page.VerticalOffset, 0.5);
            window.Close();
        });
    }

    [Fact]
    public void An_inner_area_at_its_end_hands_the_wheel_to_the_page_around_it()
    {
        OnWindowThread(() =>
        {
            var inner = new Border { Height = 100, Width = 180 };
            var innerPage = Ui.Scroll(inner);
            innerPage.Height = 200;
            var stack = new StackPanel();
            stack.Children.Add(innerPage);
            stack.Children.Add(new Border { Height = 3000 });
            var page = Ui.Scroll(stack);
            var window = new Window { Left = -9000, Top = -9000, Width = 240, Height = 300, ShowActivated = false, ShowInTaskbar = false, Content = page };
            window.Show();
            Pump(TimeSpan.FromMilliseconds(100));

            Wheel(inner, -120);
            PumpUntil(() => Math.Abs(page.VerticalOffset - 48) <= 0.5);
            Assert.Equal(0, innerPage.VerticalOffset);
            Assert.Equal(48, page.VerticalOffset, 0.5);
            window.Close();
        });
    }

    private static void Wheel(UIElement over, int delta) =>
        over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });

    private static void Pump(TimeSpan time)
    {
        var until = DateTime.UtcNow + time;
        while (DateTime.UtcNow < until) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Waits for the glide to arrive rather than for a fixed time: the spring
    /// moves on render frames, and on a machine busy compiling the release those
    /// come late, which once left a correct glide 1.3 px short at 900 ms.
    /// </summary>
    private static void PumpUntil(Func<bool> arrived)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!arrived() && DateTime.UtcNow < until) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The scroll check did not finish.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
