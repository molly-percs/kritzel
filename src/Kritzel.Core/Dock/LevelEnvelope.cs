namespace Kritzel.Core.Dock;

/// <summary>
/// Turns the raw peak of a sound device into bar heights, five unless asked for
/// another count, that read as a voice: they jump up with a syllable, sink back
/// over a quarter of a second, and each bar moves a little on its own, so they
/// never rise and fall in lock-step like one bar drawn several times.
/// </summary>
/// <remarks>
/// The peak is taken in decibels, because speech spans a factor of a hundred in
/// amplitude and a linear meter shows only the loudest of it. Below the floor
/// the bars rest at zero, which the bar element draws as dots: silence, said
/// as silence rather than as a meter stuck at its bottom.
/// </remarks>
public sealed class LevelEnvelope
{
    /// <summary>How many bars an envelope has unless it is made with another count.</summary>
    public const int BarCount = 5;

    /// <summary>Quieter than this is the room, not somebody talking.</summary>
    public const double FloorDecibels = -50;
    /// <summary>Louder than this fills the bars; a raised voice does not need more.</summary>
    public const double CeilingDecibels = -10;
    /// <summary>A level below this is drawn as silence.</summary>
    public const double SilenceLevel = 0.06;

    private static readonly TimeSpan Attack = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan Release = TimeSpan.FromMilliseconds(250);

    // Each bar's share of the level and its own two slow wobbles, with
    // frequencies that share no common beat, so no pattern repeats in view.
    // These are the five bars the meter was first drawn with. An envelope of
    // another count reads its bars off these five curves at evenly spread
    // points, so the middle still stands tallest, the ends stay lower, and
    // neighbours keep their own speeds and phases.
    private static readonly double[] BaseShape = [0.62, 0.86, 1.0, 0.8, 0.66];
    private static readonly double[] BaseFirstHertz = [2.3, 3.1, 1.7, 2.9, 3.7];
    private static readonly double[] BaseSecondHertz = [5.3, 4.1, 6.1, 4.7, 5.9];
    private static readonly double[] BasePhase = [0.0, 1.9, 4.1, 0.7, 2.8];

    private readonly double[] shape;
    private readonly double[] firstHertz;
    private readonly double[] secondHertz;
    private readonly double[] phase;
    private readonly double[] bars;
    private double seconds;

    public LevelEnvelope(int count = BarCount)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), count, "A meter needs at least one bar.");
        bars = new double[count];
        shape = Spread(BaseShape, count);
        firstHertz = Spread(BaseFirstHertz, count);
        secondHertz = Spread(BaseSecondHertz, count);
        phase = Spread(BasePhase, count);
    }

    /// <summary>How many bars this envelope moves.</summary>
    public int Count => bars.Length;

    /// <summary>The smoothed level, 0 to 1.</summary>
    public double Level { get; private set; }

    public bool IsSilent => Level < SilenceLevel;

    /// <summary>The bars' heights, 0 (a dot) to 1 (full height), left to right.</summary>
    public IReadOnlyList<double> Bars => bars;

    /// <summary>A linear peak (0 to 1) in decibels mapped onto 0 to 1 between the floor and the ceiling.</summary>
    public static double Loudness(double peak)
    {
        if (peak <= 0) return 0;
        var decibels = 20 * Math.Log10(peak);
        return Math.Clamp((decibels - FloorDecibels) / (CeilingDecibels - FloorDecibels), 0, 1);
    }

    /// <summary>Takes in the newest peak, <paramref name="elapsed"/> after the last one.</summary>
    public void Step(double peak, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero) return;
        seconds += elapsed.TotalSeconds;
        var loudness = Loudness(peak);
        var time = loudness > Level ? Attack : Release;
        Level += (loudness - Level) * (1 - Math.Exp(-elapsed.TotalSeconds / time.TotalSeconds));
        if (Level < 0.001) Level = 0;

        for (var index = 0; index < bars.Length; index++)
        {
            if (IsSilent)
            {
                bars[index] = 0;
                continue;
            }
            var wobble = 0.6 * Math.Sin(2 * Math.PI * firstHertz[index] * seconds + phase[index])
                         + 0.4 * Math.Sin(2 * Math.PI * secondHertz[index] * seconds + 2 * phase[index]);
            // From the floor up the bars follow the level; the wobble moves each
            // one by up to a quarter of its height around that.
            bars[index] = Math.Clamp(Level * shape[index] * (0.8 + 0.25 * wobble), 0.04, 1);
        }
    }

    /// <summary>Back to silence at once, for a recording that starts or resumes.</summary>
    public void Reset()
    {
        Level = 0;
        Array.Clear(bars);
    }

    /// <summary>
    /// The values of <paramref name="source"/> read at <paramref name="count"/>
    /// evenly spaced points from its first to its last, in a straight line
    /// between neighbours. With as many points as values it gives the values
    /// themselves, so a meter of the usual five bars moves exactly as before.
    /// </summary>
    public static double[] Spread(IReadOnlyList<double> source, int count)
    {
        var result = new double[Math.Max(0, count)];
        if (source.Count == 0) return result;
        for (var index = 0; index < result.Length; index++)
        {
            var at = result.Length == 1 ? (source.Count - 1) / 2.0 : index * (source.Count - 1) / (double)(result.Length - 1);
            var below = (int)Math.Floor(at);
            var above = Math.Min(below + 1, source.Count - 1);
            result[index] = source[below] + (source[above] - source[below]) * (at - below);
        }
        return result;
    }
}
