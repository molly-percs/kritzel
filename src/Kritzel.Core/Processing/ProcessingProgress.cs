using System.Diagnostics;

namespace Kritzel.Core.Processing;

/// <summary>The parts of processing one session, in the order they run.</summary>
public enum ProgressStep
{
    Transcribing,
    Speakers,
    PrivateTalk,
    Summary,
    Finishing,
}

/// <summary>
/// How far one session's processing has come, from 0 to 1, for the bar that
/// fills while kritzel transcribes. The engine reports what it really finished —
/// seconds of audio, a chunk at a time — and the steps after it say when they
/// begin; between those milestones the fraction creeps on by the time the work
/// is expected to take, so the bar moves continuously rather than in steps.
/// </summary>
/// <remarks>
/// <para>
/// Transcription is most of the wait, so it has 85 % of the bar; naming the
/// speakers, the summary and the export after it share the rest. A session
/// that is already transcribed and only needs its summary leaves transcription
/// out, and the other steps share the whole bar, so a summary alone does not
/// start at 85 %. Looking for private talk takes its 5 % from transcription, and
/// only in a pass that does it.
/// </para>
/// <para>
/// The fraction never goes backwards: a pass that the live transcription
/// preempted starts its file over, and a bar that shrank would read as lost
/// work. It never reaches 1 by creeping either — only <see cref="Complete"/>
/// says done — and inside a chunk it creeps to at most
/// <see cref="PieceCap"/> of that chunk, so the next real milestone is always
/// ahead of it.
/// </para>
/// <para>
/// Safe to call from the worker that reports and the window thread that reads.
/// </para>
/// </remarks>
public sealed class ProcessingProgress
{
    /// <summary>The share of a chunk the bar may creep through before that chunk is reported finished.</summary>
    public const double PieceCap = 0.9;

    /// <summary>The share of a step with nothing to count the bar may creep through before the step ends.</summary>
    public const double StepCap = 0.95;

    /// <summary>Below this until <see cref="Complete"/>: a bar that showed 100 % while work went on would be a lie.</summary>
    public const double MostBeforeDone = 0.995;

    /// <summary>
    /// How fast the creep approaches its cap: after the expected time it has
    /// gone about 86 % of the way, so a guess that was right leaves the bar
    /// nearly at the milestone when the milestone comes.
    /// </summary>
    private const double Pace = 2;

    private static readonly IReadOnlyDictionary<ProgressStep, double> Weights = new Dictionary<ProgressStep, double>
    {
        [ProgressStep.Transcribing] = 85,
        [ProgressStep.Speakers] = 5,
        [ProgressStep.PrivateTalk] = 5,
        [ProgressStep.Summary] = 8,
        [ProgressStep.Finishing] = 2,
    };

    /// <summary>What each step without a count of its own is expected to take, until somebody says better.</summary>
    private static readonly IReadOnlyDictionary<ProgressStep, TimeSpan> Typical = new Dictionary<ProgressStep, TimeSpan>
    {
        [ProgressStep.Transcribing] = TimeSpan.FromMinutes(2),
        [ProgressStep.Speakers] = TimeSpan.FromSeconds(15),
        [ProgressStep.PrivateTalk] = TimeSpan.FromSeconds(10),
        [ProgressStep.Summary] = TimeSpan.FromSeconds(30),
        [ProgressStep.Finishing] = TimeSpan.FromSeconds(3),
    };

    private readonly Func<TimeSpan> clock;
    private readonly Lock gate = new();
    private readonly Dictionary<ProgressStep, (double From, double To)> bands = [];
    private ProgressStep step;
    private bool begun;
    private TimeSpan stepStarted;
    private TimeSpan expected;
    private double total;
    private double secondsPerUnitGuess = 1;
    private double done;
    private double piece;
    private TimeSpan pieceStarted;
    private TimeSpan? unitsStarted;
    private TimeSpan lastMilestone;
    private double floor;
    private bool complete;

    /// <param name="transcribes">Whether this pass transcribes; when not, the later steps share the whole bar.</param>
    /// <param name="clock">Where the time comes from; a test passes its own, kritzel a stopwatch.</param>
    /// <param name="privateTalk">Whether this pass looks for private talk.</param>
    public ProcessingProgress(bool transcribes = true, Func<TimeSpan>? clock = null, bool privateTalk = false)
    {
        if (clock is null)
        {
            var watch = Stopwatch.StartNew();
            clock = () => watch.Elapsed;
        }
        this.clock = clock;
        var steps = Weights.Keys.Where(item => item switch
        {
            ProgressStep.Transcribing => transcribes,
            ProgressStep.PrivateTalk => privateTalk,
            _ => true,
        }).ToArray();
        double Weight(ProgressStep item) => Weights[item] - (privateTalk && item == ProgressStep.Transcribing ? Weights[ProgressStep.PrivateTalk] : 0);
        var sum = steps.Sum(Weight);
        var from = 0.0;
        foreach (var item in steps)
        {
            var to = from + Weight(item) / sum;
            bands[item] = (from, to);
            from = to;
        }
        step = steps[0];
        stepStarted = clock();
        expected = Typical[step];
    }

    /// <summary>Whether everything is done and the bar full.</summary>
    public bool IsComplete
    {
        get { lock (gate) return complete; }
    }

    /// <summary>
    /// What one second of audio took to transcribe so far, measured over the
    /// chunks finished; null before the first. Kept by the caller to make the
    /// next session's first chunk a better guess.
    /// </summary>
    public double? MeasuredSecondsPerUnit
    {
        get
        {
            lock (gate) return MeasuredSecondsPerUnitLocked;
        }
    }

    /// <summary>
    /// A step begins. A step earlier than the present one is ignored, so a
    /// report that arrives late cannot pull the bar back.
    /// </summary>
    /// <param name="expectedDuration">What the step is expected to take when it has nothing to count; the typical time when null.</param>
    public void Begin(ProgressStep next, TimeSpan? expectedDuration = null)
    {
        lock (gate)
        {
            if (complete || !bands.ContainsKey(next)) return;
            if (begun && next < step) return;
            if (next != step || !begun)
            {
                step = next;
                stepStarted = clock();
            }
            begun = true;
            expected = expectedDuration is { } given && given > TimeSpan.Zero ? given : Typical[next];
        }
    }

    /// <summary>
    /// How much there is to transcribe, in units the engine counts — seconds of
    /// audio — and what one unit is guessed to take before any was measured.
    /// </summary>
    public void Plan(double totalUnits, double secondsPerUnit = 1)
    {
        lock (gate)
        {
            if (totalUnits <= 0) return;
            total = totalUnits;
            if (secondsPerUnit > 0) secondsPerUnitGuess = secondsPerUnit;
        }
    }

    /// <summary>
    /// The engine starts on a piece of <paramref name="units"/> after
    /// <paramref name="doneUnits"/> are finished. A piece behind what is
    /// already done — a file started over — changes nothing.
    /// </summary>
    public void Piece(double doneUnits, double units)
    {
        lock (gate)
        {
            if (total <= 0 || units <= 0 || doneUnits + 0.001 < done) return;
            var now = clock();
            unitsStarted ??= now;
            done = Math.Min(total, doneUnits);
            piece = units;
            pieceStarted = now;
        }
    }

    /// <summary>The engine finished everything up to <paramref name="doneUnits"/>.</summary>
    public void Finished(double doneUnits)
    {
        lock (gate)
        {
            if (total <= 0 || doneUnits <= done) return;
            var now = clock();
            unitsStarted ??= now;
            done = Math.Min(total, doneUnits);
            piece = 0;
            lastMilestone = now;
        }
    }

    /// <summary>All done: the bar is full from here on.</summary>
    public void Complete()
    {
        lock (gate) complete = true;
    }

    /// <summary>The fraction now, from 0 to 1, never less than it was the last time it was read.</summary>
    public double Fraction
    {
        get
        {
            lock (gate)
            {
                if (complete) return floor = 1;
                var (from, to) = bands[step];
                var now = clock();
                var inner = step == ProgressStep.Transcribing && total > 0 ? Counted(now) : Creep(now - stepStarted, expected, StepCap);
                var value = Math.Min(MostBeforeDone, from + (to - from) * Math.Clamp(inner, 0, 1));
                return floor = Math.Max(floor, value);
            }
        }
    }

    /// <summary>Transcription with its units counted: the real milestone, and the creep through the piece under way.</summary>
    private double Counted(TimeSpan now)
    {
        var reached = done / total;
        if (piece <= 0) return reached;
        // The time a unit takes, measured over what is finished, or the guess
        // before anything is; the piece is expected to take as many.
        var perUnit = MeasuredSecondsPerUnitLocked ?? secondsPerUnitGuess;
        var pieceTime = TimeSpan.FromSeconds(Math.Max(1, perUnit * piece));
        var share = Math.Min(piece, total - done) / total;
        return reached + share * Creep(now - pieceStarted, pieceTime, PieceCap);
    }

    private double? MeasuredSecondsPerUnitLocked =>
        unitsStarted is { } started && done > 0 && lastMilestone > started ? (lastMilestone - started).TotalSeconds / done : null;

    /// <summary>From 0 toward <paramref name="cap"/>, never reaching it, most of the way there after <paramref name="expectedTime"/>.</summary>
    private static double Creep(TimeSpan elapsed, TimeSpan expectedTime, double cap)
    {
        if (elapsed <= TimeSpan.Zero) return 0;
        var seconds = Math.Max(0.5, expectedTime.TotalSeconds);
        return cap * (1 - Math.Exp(-Pace * elapsed.TotalSeconds / seconds));
    }
}
