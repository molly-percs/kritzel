using System.IO;
using System.Windows;

namespace Kritzel.App;

internal enum DockEventKind
{
    /// <summary>One step of the springs, drawn.</summary>
    Frame,
    /// <summary>Windows was asked to move the window.</summary>
    Window,
    /// <summary>New content was put on the bar.</summary>
    Content,
    Opened,
    Folded,
}

/// <summary>One thing the bar did and how it stood when it did it; see <see cref="SideDock.Traced"/>.</summary>
/// <param name="Bar">Where the glass is inside the window, as drawn.</param>
/// <param name="Native">The window as Windows was last asked to stand it, in the screen's own pixels.</param>
/// <param name="OnScreenFrame">Whether the last step was one of the screen's own frames rather than one on the idle clock.</param>
/// <param name="Took">For a frame, how long its own work took; for a move of the window, how long Windows took over it.</param>
/// <param name="Stepped">For a frame, how far in time the springs were stepped: the time since the screen's frame before, which is longer after a frame the window's thread was too busy for.</param>
internal readonly record struct DockEvent(
    DockEventKind Kind, TimeSpan At, bool Expanded, bool Hovered, bool PointerOver,
    double Width, double Height, double Reveal, double Slide, double ContentFade,
    Rect Bar, (int X, int Y, int Width, int Height) Native, bool GlassAtRest, bool OnScreenFrame, TimeSpan Took, TimeSpan Stepped)
{
    /// <summary>One line of the trace: plain numbers with a point, whatever the desk's language.</summary>
    public override string ToString() => FormattableString.Invariant(
        $"{Kind} {At.TotalMilliseconds:0.0} exp={Expanded} hov={Hovered} over={PointerOver} w={Width:0.00} h={Height:0.00} reveal={Reveal:0.000} slide={Slide:0.00} fade={ContentFade:0.00} ")
        + FormattableString.Invariant($"bar={Bar.Left:0.0}/{Bar.Top:0.0}/{Bar.Width:0.0}/{Bar.Height:0.0} native={Native.X}/{Native.Y}/{Native.Width}/{Native.Height} took={Took.TotalMilliseconds:0.00} step={Stepped.TotalMilliseconds:0.0} rest={GlassAtRest} screen={OnScreenFrame}");
}

/// <summary>
/// The file KRITZEL_DOCK_TRACE=1 has the bar write what it does into, one line
/// per event, in the temp folder: for looking at a flicker on the machine it
/// happens on. Never opened unless asked for.
/// </summary>
internal static class DockTraceFile
{
    private static readonly object Gate = new();
    private static StreamWriter? file;

    public static string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kritzel-dock-trace.log");

    public static void Write(DockEvent happened)
    {
        lock (Gate)
        {
            try
            {
                file ??= new StreamWriter(new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                file.WriteLine(happened.ToString());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A trace that cannot be written is not worth disturbing the bar for.
            }
        }
    }
}
