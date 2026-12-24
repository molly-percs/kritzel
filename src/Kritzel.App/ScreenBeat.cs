using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Kritzel.App;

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
