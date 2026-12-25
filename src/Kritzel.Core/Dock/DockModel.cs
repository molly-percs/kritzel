namespace Kritzel.Core.Dock;

/// <summary>What the bar at the right edge of the screen is showing.</summary>
public enum DockMode
{
    Hidden,
    /// <summary>Nothing to say, and the person wants the quiet strip on the edge all the same: the way to start a recording or open kritzel.</summary>
    Idle,
    Recording,
    Paused,
    /// <summary>A moment of the running recording was just marked: its time and a field for a keyword.</summary>
    Marked,
    /// <summary>The recording waits for the visible guest: why it is paused, and the way on without the guest.</summary>
    GuestWait,
    /// <summary>"Keep this meeting?" after a recording ended.</summary>
    KeepQuestion,
    /// <summary>"Start notes?" when a call began.</summary>
    CallQuestion,
    Processing,
    Done,
    Notice,
}

public enum DockNoticeKind
{
    Warning,
    Error,
}

/// <summary>
/// The bar as it should look now. <see cref="Id"/> tells two questions of the
/// same kind apart: a new id is new content, the same id the same question.
/// </summary>
public readonly record struct DockView(DockMode Mode, long Id, bool Expanded)
{
    public bool Visible => Mode != DockMode.Hidden;

    public static DockView Hidden { get; } = new(DockMode.Hidden, 0, false);
}

/// <summary>A question whose time ran out: it takes the answer its kind takes when nobody gives one.</summary>
public readonly record struct DockTimeout(DockMode Mode, long Id);

/// <summary>How long each thing stays when nobody is at the bar.</summary>
public sealed record DockTimes(TimeSpan CallQuestion, TimeSpan KeepQuestion, TimeSpan Done, TimeSpan Notice, TimeSpan Announce)
{
    /// <summary>
    /// A call question for 4 s and the keep question for 7 s: both were found
    /// to stay far too long in real use, and each has an answer of its own when
    /// nobody gives one. The keep question was 12 s, and transcription waited
    /// for it, so it is cut to 60 % to get the transcript going sooner. The finished transcript stays open with its
    /// copy button for 8 s, because a check shown for 2.5 s was gone before
    /// people reached for the button. A notice long enough to read twice. A
    /// recording that started by itself announces itself for 3 s: long enough
    /// to see that it started, while the 7 s it had kept an open bar on the
    /// screen's edge for longer than people wanted it there.
    /// </summary>
    public static DockTimes Standard { get; } = new(
        TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(3));

    /// <summary>The panel of a marked moment: long enough to begin a keyword, short enough to be ignored.</summary>
    public TimeSpan Mark { get; init; } = TimeSpan.FromSeconds(6);
}

/// <summary>
/// Decides what the one bar at the screen edge shows when several things want
/// it at once, and for how long. It knows nothing of windows: events go in, a
/// <see cref="DockView"/> and the questions that ran out come back.
/// </summary>
/// <remarks>
/// <para>
/// A warning or an error comes first, over everything, a running recording
/// included: it is there for its few seconds and then the bar goes back to what
/// it showed. Then a recording, over which the panel of a moment just marked in it
/// opens for a few seconds; then the question whether to record a call,
/// which cannot wait — the call is starting — while the question whether to
/// keep the last meeting can; then that question; then processing; then the
/// green check. What is not shown waits underneath, its clock stopped, and
/// comes up when what covered it goes.
/// </para>
/// <para>
/// Only what is shown counts down, and only while nobody has the mouse or the
/// keyboard on the bar. A question or a notice nobody could see decides nothing
/// and says nothing; the green check is the one exception, because "done" said
/// a minute late is no longer news.
/// </para>
/// </remarks>
public sealed class DockModel
{
    private sealed class Clock(long id, TimeSpan total)
    {
        public long Id { get; } = id;
        public TimeSpan Total { get; } = total;
        public TimeSpan Left { get; set; } = total;
        public double Fraction => Total > TimeSpan.Zero ? Math.Clamp(Left / Total, 0, 1) : 0;
    }

    /// <summary>How long the check stays once the pointer has left it, at the least.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(1.5);

    private readonly DockTimes times;
    private readonly List<Clock> keeps = [];
    private readonly List<DockTimeout> ranOut = [];
    private Clock? call;
    private Clock? done;
    private Clock? notice;
    private Clock? mark;
    private TimeSpan announced;
    private bool recording;
    private bool paused;
    private bool waiting;
    private bool processing;
    private long nextId = 1;

    public DockModel(DockTimes? times = null) => this.times = times ?? DockTimes.Standard;

    /// <summary>Somebody has the mouse over the bar or is typing in it: it opens, and its clock stands still.</summary>
    public bool Held { get; set; }

    /// <summary>
    /// Whether the bar stays on the edge as a quiet strip when it has nothing to
    /// say, instead of going away (the setting dock.always_visible).
    /// </summary>
    public bool AlwaysVisible { get; set; }

    public DockNoticeKind NoticeKind { get; private set; }

    /// <summary>The bar as it should look now.</summary>
    public DockView View
    {
        get
        {
            var mode = Mode;
            var id = mode switch
            {
                DockMode.KeepQuestion => keeps[0].Id,
                DockMode.CallQuestion => call!.Id,
                DockMode.Done => done!.Id,
                DockMode.Notice => notice!.Id,
                DockMode.Marked => mark!.Id,
                _ => 0,
            };
            // Questions, notices and the finished transcript are words and open
            // by themselves, the last so that its copy button is right there
            // without searching; the rest is a sign that opens to words when
            // somebody points at it.
            var expanded = mode switch
            {
                DockMode.Hidden => false,
                DockMode.KeepQuestion or DockMode.CallQuestion or DockMode.Notice or DockMode.Done or DockMode.Marked => true,
                DockMode.Recording or DockMode.GuestWait => Held || announced > TimeSpan.Zero,
                // The quiet strip, a pause and the progress bar open for a pointer at
                // them and for nothing else: nothing of their own keeps them open.
                DockMode.Idle or DockMode.Paused or DockMode.Processing => Held,
                _ => false,
            };
            return new DockView(mode, id, expanded);
        }
    }

    /// <summary>How much of the shown question's or notice's time is left, from 1 down to 0; 1 when nothing counts down.</summary>
    public double TimeLeft => Mode switch
    {
        DockMode.KeepQuestion => keeps[0].Fraction,
        DockMode.CallQuestion => call!.Fraction,
        DockMode.Notice => notice!.Fraction,
        DockMode.Marked => mark!.Fraction,
        _ => 1,
    };

    private DockMode Mode =>
        notice is not null ? DockMode.Notice
        : recording ? (waiting ? DockMode.GuestWait : paused ? DockMode.Paused : mark is not null ? DockMode.Marked : DockMode.Recording)
        : call is not null ? DockMode.CallQuestion
        : keeps.Count > 0 ? DockMode.KeepQuestion
        : processing ? DockMode.Processing
        : done is not null ? DockMode.Done
        : AlwaysVisible ? DockMode.Idle
        : DockMode.Hidden;

    /// <summary>A call began and asks whether to record it. A question still open before it is replaced.</summary>
    public long AskCall()
    {
        call = new Clock(nextId++, times.CallQuestion);
        return call.Id;
    }

    /// <summary>The call question was answered or withdrawn. False when it was no longer open.</summary>
    public bool EndCall(long id)
    {
        if (call?.Id != id) return false;
        call = null;
        return true;
    }

    /// <summary>A recording ended and asks whether to keep it. Several wait their turn, oldest first.</summary>
    public long AskKeep()
    {
        var clock = new Clock(nextId++, times.KeepQuestion);
        keeps.Add(clock);
        return clock.Id;
    }

    public bool EndKeep(long id) => keeps.RemoveAll(clock => clock.Id == id) > 0;

    /// <param name="waitsForGuest">The pause is the visible guest's, not the person's.</param>
    public void SetRecording(bool isRecording, bool isPaused, bool waitsForGuest = false)
    {
        var waits = isRecording && isPaused && waitsForGuest;
        // What was announced is over either way: the start of the recording, or the wait.
        if (!isRecording || waits != waiting) announced = TimeSpan.Zero;
        waiting = waits;
        if (!isRecording || isPaused) mark = null;
        recording = isRecording;
        paused = isRecording && isPaused;
    }

    /// <summary>
    /// A recording that started without asking says so: the bar opens with its
    /// name and buttons for a few seconds before it folds to the bars.
    /// </summary>
    public void Announce() => announced = times.Announce;

    /// <summary>
    /// The recording stopped for the guest, and the bar opens to say so. Losing the
    /// guest comes unasked, in the middle of a call, and gets a warning's time, as
    /// does a guest in the lobby, which only a person can let in.
    /// </summary>
    public void AnnounceWait(bool lost)
    {
        if (waiting) announced = lost ? times.Notice : times.Announce;
    }

    /// <summary>Whether a recording is still announcing itself, and so open whether or not anybody points at it.</summary>
    public bool Announcing => recording && (!paused || waiting) && announced > TimeSpan.Zero;

    /// <summary>
    /// Ends the announcement early: somebody clicked one of its buttons, so they
    /// have seen it, and the bar should fold now rather than when its time runs out.
    /// </summary>
    public void EndAnnounce() => announced = TimeSpan.Zero;

    /// <summary>A moment of the recording was marked, and may be given a keyword. One before it is done with.</summary>
    public long AskMark()
    {
        mark = new Clock(nextId++, times.Mark);
        return mark.Id;
    }

    /// <summary>Somebody is typing the keyword: the time for it starts again.</summary>
    public void TouchMark()
    {
        if (mark is not null) mark.Left = mark.Total;
    }

    public bool EndMark(long id)
    {
        if (mark?.Id != id) return false;
        mark = null;
        return true;
    }

    public void SetProcessing(bool busy) => processing = busy;

    /// <summary>Something finished: the green check, its time started afresh.</summary>
    public long ShowDone()
    {
        done = new Clock(nextId++, times.Done);
        return done.Id;
    }

    /// <summary>A warning or an error, in place of any earlier one.</summary>
    public long ShowNotice(DockNoticeKind kind)
    {
        NoticeKind = kind;
        notice = new Clock(nextId++, times.Notice);
        return notice.Id;
    }

    /// <summary>Takes the check or the notice away before its time. False when it was not there.</summary>
    public bool Dismiss(long id)
    {
        if (done?.Id == id) { done = null; return true; }
        if (notice?.Id == id) { notice = null; return true; }
        return false;
    }

    /// <summary>
    /// Lets <paramref name="elapsed"/> pass. Returns the questions whose time ran
    /// out, already taken off the bar; the caller gives each its default answer.
    /// The list is reused by the next call.
    /// </summary>
    public IReadOnlyList<DockTimeout> Advance(TimeSpan elapsed)
    {
        ranOut.Clear();
        if (elapsed <= TimeSpan.Zero) return ranOut;
        var mode = Mode;
        // A check somebody is pointing at — to copy the transcript, say — waits
        // for them and stays a moment after the pointer leaves, so it does not
        // vanish under a mouse that slipped off it by a pixel.
        if (done is not null && mode == DockMode.Done && Held && done.Left < Linger) done.Left = Linger;
        if (done is not null && !(mode == DockMode.Done && Held))
        {
            done.Left -= elapsed;
            if (done.Left <= TimeSpan.Zero) done = null;
        }
        // Not held open by a pointer or the keyboard: after the click the pointer
        // still rests on the bar, and the panel would stand in the call for good.
        if (mode == DockMode.Marked)
        {
            mark!.Left -= elapsed;
            if (mark.Left <= TimeSpan.Zero)
            {
                ranOut.Add(new DockTimeout(DockMode.Marked, mark.Id));
                mark = null;
            }
            return ranOut;
        }
        if (Held) return ranOut;
        switch (mode)
        {
            case DockMode.Recording or DockMode.GuestWait when announced > TimeSpan.Zero:
                announced -= elapsed;
                if (announced < TimeSpan.Zero) announced = TimeSpan.Zero;
                break;
            case DockMode.KeepQuestion:
                var keep = keeps[0];
                keep.Left -= elapsed;
                if (keep.Left <= TimeSpan.Zero)
                {
                    keeps.RemoveAt(0);
                    ranOut.Add(new DockTimeout(DockMode.KeepQuestion, keep.Id));
                }
                break;
            case DockMode.CallQuestion:
                call!.Left -= elapsed;
                if (call.Left <= TimeSpan.Zero)
                {
                    ranOut.Add(new DockTimeout(DockMode.CallQuestion, call.Id));
                    call = null;
                }
                break;
            case DockMode.Notice:
                notice!.Left -= elapsed;
                if (notice.Left <= TimeSpan.Zero) notice = null;
                break;
        }
        return ranOut;
    }
}
