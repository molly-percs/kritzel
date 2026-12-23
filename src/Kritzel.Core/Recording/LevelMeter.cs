namespace Kritzel.Core.Recording;

/// <summary>How loud a track was, summed up over the whole recording so far.</summary>
/// <param name="Peak">The loudest sample, 0 to 1.</param>
/// <param name="Rms">The root mean square over every sample written.</param>
/// <param name="ActiveSeconds">How long the track carried sound above the speech floor, in 100 ms steps.</param>
/// <param name="Seconds">How much audio was measured, silence included.</param>
/// <param name="LastActive100ns">The QPC time of the last sound above the floor, or 0 when there was none.</param>
public sealed record TrackLevels(double Peak, double Rms, double ActiveSeconds, double Seconds, long LastActive100ns)
{
    public static TrackLevels Silent { get; } = new(0, 0, 0, 0, 0);
}

/// <summary>
/// Measures a mono track while it is written, so the choice of which call track
/// to transcribe needs no second pass over hundreds of megabytes at the end of
/// a meeting.
/// </summary>
/// <remarks>
/// Sound is counted in windows of 100 ms whose RMS is above <see cref="SpeechFloor"/>.
/// A whole track's RMS alone would let one loud chime outweigh an hour of quiet
/// speech; counting windows says how long someone could be heard. Calls and
/// reads can come from different threads, so every member takes the lock.
/// </remarks>
public sealed class LevelMeter
{
    /// <summary>
    /// About −50 dBFS: far below any voice a loopback carries, far above the
    /// exact zeros a silent loopback delivers and the dither some apps add.
    /// </summary>
    public const double SpeechFloor = 0.003;

    private readonly Lock gate = new();
    private readonly int windowSamples;
    private readonly double sampleRate;
    private double peak;
    private double sumOfSquares;
    private long samples;
    private double windowSquares;
    private int windowFilled;
    private long activeWindows;
    private long lastActive100ns;

    public LevelMeter(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        this.sampleRate = sampleRate;
        windowSamples = Math.Max(1, sampleRate / 10);
    }

    /// <param name="at100ns">The QPC time of the first sample, kept for the last window that had sound.</param>
    public void Add(ReadOnlySpan<float> mono, long at100ns)
    {
        lock (gate)
        {
            for (var index = 0; index < mono.Length; index++)
            {
                double value = mono[index];
                var magnitude = Math.Abs(value);
                if (magnitude > peak && !double.IsNaN(magnitude) && !double.IsInfinity(magnitude)) peak = magnitude;
                var square = double.IsFinite(value) ? value * value : 0;
                sumOfSquares += square;
                windowSquares += square;
                if (++windowFilled < windowSamples) continue;
                if (Math.Sqrt(windowSquares / windowFilled) > SpeechFloor)
                {
                    activeWindows++;
                    lastActive100ns = at100ns + (long)(index * 10_000_000.0 / sampleRate);
                }
                windowSquares = 0;
                windowFilled = 0;
            }
            samples += mono.Length;
        }
    }

    /// <summary>Silence that was written without samples to look at, so the measured length stays the track's length.</summary>
    public void AddSilence(long count)
    {
        if (count <= 0) return;
        lock (gate) samples += count;
    }

    public TrackLevels Snapshot()
    {
        lock (gate)
        {
            return new TrackLevels(
                Math.Round(peak, 5),
                samples == 0 ? 0 : Math.Round(Math.Sqrt(sumOfSquares / samples), 6),
                activeWindows / 10.0,
                Math.Round(samples / sampleRate, 1),
                lastActive100ns);
        }
    }
}
