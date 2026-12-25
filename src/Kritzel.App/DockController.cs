using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kritzel.App.Guest;
using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Dock;
using Kritzel.Core.Processing;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.IO.Path;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>
/// Everything kritzel says while it works, put into the one bar at the screen
/// edge: whether to take notes when a call begins, the bars while it records,
/// whether to keep a meeting and under which name, a filling bar while it
/// transcribes, the check when it is done, and warnings. The answers go back to
/// the runtime, which is what acts on them — this only shows and asks.
/// </summary>
/// <remarks>
/// <para>
/// Every question is answered exactly once — by a button, by Esc or the close
/// button, or by its clock running out — and each has an answer of its own, so
/// a question nobody looked at still leaves the meeting in a decided state.
/// Which of several things the bar shows, and whose clock runs, is
/// <see cref="DockModel"/>'s decision.
/// </para>
/// <para>
/// A meeting's name comes from the Outlook calendar when there is an
/// appointment at that time, and it arrives a moment after the question does:
/// Outlook is asked in the background, and a question that waited for it would
/// appear seconds into the call it is about.
/// </para>
/// </remarks>
internal sealed class DockController : IDisposable
{
    /// <summary>What the controller does to the world, by default the runtime's own methods; a test passes its own.</summary>
    internal sealed record Actions(
        Func<bool, Task> AnswerAsk,
        Action<string, string?> Keep,
        Action<string> Discard,
        Func<DateTimeOffset, Task<CalendarEvent?>> MeetingAt,
        Func<DateTimeOffset, DateTimeOffset, Task<CalendarEvent?>> MeetingFor,
        Func<Task> Stop,
        Func<Task> TogglePause,
        Func<AppSettings> Settings,
        Action<string, string, NotificationKind> Notify,
        Action OpenRecordings,
        Action<DockEdge, double> SavePosition,
        Func<bool> CancelProcessing,
        Func<string, Task<bool>> Copy,
        Action StartRecording,
        Action OpenMain,
        Action OpenSettings,
        Action<string> DeleteFinished)
    {
        /// <summary>The kinds of meeting to choose from, asked for only while summaries are written by type.</summary>
        public Func<IReadOnlyList<MeetingType>> Types { get; init; } = () => [];
        /// <summary>The type the meeting in this folder probably is, by its title.</summary>
        public Func<string, string, MeetingType?> SuggestType { get; init; } = (_, _) => null;
        /// <summary>Writes down the type a person chose, before the meeting is kept.</summary>
        public Action<string, string> ChooseType { get; init; } = (_, _) => { };
    }

    private sealed class CallAsk(long id, RecordingAsk ask)
    {
        public long Id { get; } = id;
        public RecordingAsk Ask { get; } = ask;
        public CalendarEvent? Meeting { get; set; }
        public bool Settled { get; set; }
        public Words? View { get; set; }
    }

    private sealed class KeepAsk(long id, FinishedMeeting finished, Grid field, TextBox name, Task<CalendarEvent?> suggestion)
    {
        public long Id { get; } = id;
        public FinishedMeeting Finished { get; } = finished;
        public Grid Field { get; } = field;
        public TextBox Name { get; } = name;
        public Task<CalendarEvent?> Suggestion { get; } = suggestion;
        public CalendarEvent? Meeting { get; set; }
        /// <summary>Whatever the person typed stands, an emptied field included.</summary>
        public bool Typed { get; set; }
        /// <summary>The line with the type of the meeting, null while summaries are not written by type.</summary>
        public TypeLine? Type { get; set; }
        public bool Settled { get; set; }
        public Words? View { get; set; }
    }

    /// <summary>"Type: Weekly ▾" under the name of a meeting that just ended.</summary>
    private sealed class TypeLine(FrameworkElement row, Button button, TextBlock name)
    {
        public FrameworkElement Row { get; } = row;
        public Button Button { get; } = button;
        public TextBlock Name { get; } = name;
        /// <summary>What a person chose. Null as long as only the rules speak, which are asked again before the summary.</summary>
        public string? Chosen { get; set; }
        /// <summary>Counts the guesses, so that a slow one for an earlier name does not overwrite a later one.</summary>
        public int Guess { get; set; }
        public ContextMenu? Menu { get; set; }
    }

    /// <summary>A moment marked with the remember button, for as long as its panel is open.</summary>
    /// <param name="saved">The mark in the file; null when it could not be written.</param>
    private sealed class MarkAsk(long id, string directory, long atMs, Grid field, TextBox word, Task<MeetingMark?> saved)
    {
        public long Id { get; } = id;
        public string Directory { get; } = directory;
        public long AtMs { get; } = atMs;
        public Grid Field { get; } = field;
        public TextBox Word { get; } = word;
        public Task<MeetingMark?> Saved { get; } = saved;
        public bool Failed { get; set; }
    }

    /// <summary>The words of what is shown, kept to change them in place as names and times come in.</summary>
    private sealed record Words(FrameworkElement Root, TextBlock Heading, TextBlock Detail);

    private readonly KritzelRuntime? runtime;
    private readonly Actions actions;
    private readonly Dispatcher dispatcher;
    private readonly DockModel model;
    private readonly AudioLevels levels = new();
    // On the folded strip the bars stand one above the other in its middle,
    // each a short line growing both ways from the middle, the way a level meter
    // on its side would; on the bottom edge they stand side by side.
    // Seven thin bars close together read as one meter rather than five
    // separate strokes. At their longest they stay 7 pixels clear of the
    // 32-pixel glass on both sides, because bars that touched its edge looked
    // as if they were cut off by it, and the row of 35.5 pixels leaves about 12
    // of the 60-pixel strip's rounded ends free.
    private readonly SoundBars signBars = new()
    {
        Orientation = Orientation.Vertical, Count = 7, BarWidth = 2.5, Gap = 3, TallestBar = 18,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    // The open pill's meter has the same seven bars, finer: 19.5 pixels across
    // the 32-pixel pill leaves more than 6 pixels of glass on either side.
    private readonly SoundBars wordBars = new() { Count = 7, BarWidth = 1.5, Gap = 1.5, TallestBar = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<long, KeepAsk> keeps = [];
    private readonly HashSet<string> busy = new(StringComparer.OrdinalIgnoreCase);
    private CallAsk? call;
    private MarkAsk? mark;
    /// <summary>One write to marks.jsonl at a time: a keyword and the next mark can come in the same moment.</summary>
    private readonly Lock marksFile = new();
    /// <summary>Whether the recording's pill has the remember button now, to build it again when the switch is flipped during a call.</summary>
    private bool remembers;
    private readonly GuestCoordinator? guest;
    /// <summary>The words of the guest's button as built, or null while the pill has none.</summary>
    private string? guestButton;
    private GuestHold guestHold;
    private RecordingState state = RecordingState.Ready;
    private string doneMessage = "";
    /// <summary>The session whose transcript was finished last, until the check that says so comes.</summary>
    private string? finishedSession;
    /// <summary>The session the check on the bar is about, whose transcript its copy button copies.</summary>
    private string? doneSession;
    private (string Title, string Message) notice = ("", "");
    private DockView shown = DockView.Hidden;
    private bool disposed;
    /// <summary>The language of the words on the bar, to write them again when it changes.</summary>
    private string spoken = Code;
    /// <summary>How far the session being worked on has come, read at every frame; null while nothing is being worked on.</summary>
    private ProcessingProgress? progress;
    private string? progressSession;
    /// <summary>
    /// The fill as drawn. The fraction underneath creeps on its own and jumps
    /// at each finished chunk; the spring turns the jumps into one continuous
    /// motion, critically damped like everything else on the bar, so the fill
    /// never overshoots a milestone and comes back.
    /// </summary>
    private Spring fill = new(0, ProgressResponse) { Tolerance = 0.0005 };
    private const double ProgressResponse = 0.9;
    /// <summary>The bar on the folded strip and the one along the open pill: both show, so a hover does not change what was read.</summary>
    private ProgressTrack? foldedTrack;
    private ProgressTrack? openTrack;

    public DockController(KritzelRuntime runtime, GuestCoordinator? guest = null) : this(ActionsFor(runtime), new SideDock(), guest: guest)
    {
        this.runtime = runtime;
        state = runtime.State;
        model.SetRecording(state.IsRecording, state.IsPaused, state.Pause == PauseReason.Guest);
        runtime.RecordingAsked += OnRecordingAsked;
        runtime.RecordingAskWithdrawn += OnAskWithdrawn;
        runtime.StateChanged += OnStateChanged;
        runtime.MeetingFinished += OnMeetingFinished;
        runtime.ProcessingStatusChanged += OnProcessingStatus;
        runtime.NotificationRequested += OnNotification;
        runtime.TeamsCaptionsHintRequested += OnCaptionsHint;
        runtime.SettingsChanged += OnSettingsChanged;
        Render();
    }

    internal DockController(Actions actions, SideDock dock, DockTimes? times = null, GuestCoordinator? guest = null)
    {
        this.actions = actions;
        this.guest = guest;
        if (guest is not null) guest.Changed += OnGuestChanged;
        Dock = dock;
        dispatcher = dock.Dispatcher;
        model = new DockModel(times) { AlwaysVisible = actions.Settings().Dock.AlwaysVisible };
        Dock.HideFromCapture = actions.Settings().Dock.HideFromScreenShare;
        Dock.Edge = DockGeometry.Parse(actions.Settings().Dock.Edge);
        Dock.Position = actions.Settings().Dock.VerticalPosition;
        Dock.EdgeChanged += (_, _) => Render(rebuild: true);
        Dock.Tick += OnTick;
        Dock.Dismissed += (_, _) => Dismiss();
        Dock.Primary += (_, _) => Primary();
        Dock.SignClicked += (_, _) => { if (shown.Mode == DockMode.Done) OpenRecordings(); };
        // A click on the recording's buttons means its announcement was seen;
        // folded by the click, the bar should not be held open by it after.
        Dock.FoldedOnClick += (_, _) =>
        {
            model.EndAnnounce();
            model.Held = Holding;
            Render();
        };
        // Written off the window's thread: saving the settings writes a file.
        Dock.Moved += (edge, position) => _ = Task.Run(() =>
        {
            try { actions.SavePosition(edge, position); }
            catch (Exception exception) when (exception is ConfigUnreadableException or IOException or UnauthorizedAccessException)
            {
                // The bar stays where it was put for now; a config that cannot be
                // written is said elsewhere, and a lost height is not worth a warning.
            }
        });
        // With the quiet strip switched on there is something to show from the start.
        Render();
    }

    /// <summary>The bar itself: for the tests, which look at it.</summary>
    internal SideDock Dock { get; }

    internal DockView Shown => shown;

    /// <summary>The menu of types, open or closed again; null while none was asked for.</summary>
    internal ContextMenu? TypeMenu => keeps.GetValueOrDefault(shown.Id)?.Type?.Menu;

    internal SoundBars SignBars => signBars;

    internal SoundBars WordBars => wordBars;

    private static Actions ActionsFor(KritzelRuntime runtime) => new(
        runtime.AnswerRecordingAskAsync,
        runtime.KeepMeeting,
        runtime.DiscardMeeting,
        runtime.MeetingAtAsync,
        runtime.MeetingForAsync,
        runtime.StopManualAsync,
        runtime.TogglePauseAsync,
        () => runtime.Settings,
        runtime.Notify,
        App.ShowRecordings,
        (edge, position) => runtime.Update(settings =>
        {
            settings.Dock.Edge = DockGeometry.Name(edge);
            settings.Dock.VerticalPosition = position;
        }),
        runtime.CancelTranscription,
        CopyToClipboardAsync,
        App.StartRecording,
        App.ShowMain,
        () => App.ShowSettings(0),
        // A finished meeting goes the way a deleted one goes in the recordings
        // window: to the Recycle Bin, from where it can still be got back.
        runtime.DeleteSession)
    {
        Types = runtime.MeetingTypes,
        SuggestType = runtime.SuggestMeetingType,
        ChooseType = runtime.ChooseMeetingType,
    };

    private void OnRecordingAsked(object? sender, RecordingAsk ask) => dispatcher.InvokeAsync(() => Asked(ask));
    private void OnAskWithdrawn(object? sender, EventArgs e) => dispatcher.InvokeAsync(AskWithdrawn);
    private void OnStateChanged(object? sender, RecordingState next) => dispatcher.InvokeAsync(() => StateChanged(next));
    private void OnMeetingFinished(object? sender, FinishedMeeting finished) => dispatcher.InvokeAsync(() => Finished(finished));
    private void OnProcessingStatus(object? sender, ProcessingStatus status) => dispatcher.InvokeAsync(() => Processing(status));
    /// <summary>
    /// A Teams recording has run without live captions: the one-time hint that
    /// switching them on puts the names in the transcript, as a warning notice
    /// that goes by itself like the others. Raised off the window thread.
    /// </summary>
    private void OnCaptionsHint(object? sender, string text) =>
        dispatcher.InvokeAsync(() => Notified(T("Teams captions", "Teams-Untertitel"), text, NotificationKind.Warning));

    private void OnNotification(object? sender, (string Title, string Message, NotificationKind Kind) note) =>
        dispatcher.InvokeAsync(() => Notified(note.Title, note.Message, note.Kind));
    private void OnSettingsChanged(object? sender, EventArgs e) =>
        dispatcher.InvokeAsync(SettingsChanged);

    internal void SettingsChanged()
    {
        if (disposed) return;
        var settings = actions.Settings().Dock;
        Dock.HideFromCapture = settings.HideFromScreenShare;
        Dock.Edge = DockGeometry.Parse(settings.Edge);
        Dock.Position = settings.VerticalPosition;
        model.AlwaysVisible = settings.AlwaysVisible;
        var translated = spoken != Code;
        spoken = Code;
        if (translated) Dock.Say();
        Render(rebuild: translated || (shown.Mode == DockMode.Recording && remembers != settings.RememberButton) || GuestButtonChanged);
    }

    // MARK: the visible guest

    /// <summary>What the guest's button says, or null while there is none: switched off, or nothing to bring a guest into.</summary>
    private string? GuestButton => guest is { IsOffered: true } offered ? offered.ButtonText : null;

    private bool GuestButtonChanged => shown.Mode is DockMode.Recording or DockMode.Paused or DockMode.GuestWait && guestButton != GuestButton;

    /// <summary>The guest came, went, or its window did.</summary>
    private void OnGuestChanged(object? sender, EventArgs e)
    {
        if (disposed) return;
        // The wait's end is told by the recording itself, a moment later.
        var hold = guest!.Hold;
        var other = hold != GuestHold.None && hold != guestHold;
        guestHold = hold;
        if (other) model.AnnounceWait(hold is GuestHold.Lost or GuestHold.Lobby);
        Render(rebuild: (other && shown.Mode == DockMode.GuestWait) || GuestButtonChanged);
    }

    /// <summary>A call began: "Start notes?", Yes or No, for 4 seconds.</summary>
    internal void Asked(RecordingAsk ask)
    {
        if (disposed) return;
        SettleCall(answer: null);
        call = new CallAsk(model.AskCall(), ask);
        Render();
        _ = NameCallAsync(call);
    }

    private async Task NameCallAsync(CallAsk asked)
    {
        var meeting = await actions.MeetingAt(asked.Ask.At);
        if (meeting is null) return;
        await dispatcher.InvokeAsync(() =>
        {
            if (asked.Settled) return;
            asked.Meeting = meeting;
            if (asked.View is { } view) DescribeCall(asked, view);
        });
    }

    /// <summary>The call ended before anybody answered: the question goes, unanswered.</summary>
    internal void AskWithdrawn()
    {
        SettleCall(answer: null);
    }

    /// <param name="answer">Record or not; null takes the question away without an answer.</param>
    private void SettleCall(bool? answer)
    {
        if (call is not { Settled: false } asked) return;
        asked.Settled = true;
        model.EndCall(asked.Id);
        call = null;
        Render();
        if (answer is { } record) Answer(record);
    }

    private void Answer(bool record) => _ = Task.Run(async () =>
    {
        try { await actions.AnswerAsk(record); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            actions.Notify(T("Start failed", "Start fehlgeschlagen"), exception.Message, NotificationKind.Error);
        }
    });

    internal void StateChanged(RecordingState next)
    {
        if (disposed) return;
        var started = next.IsRecording && !state.IsRecording;
        var stopped = !next.IsRecording && state.IsRecording;
        if (!next.IsRecording || next.IsPaused) SettleMark();
        var waits = next.Pause == PauseReason.Guest && state.Pause != PauseReason.Guest;
        state = next;
        model.SetRecording(next.IsRecording, next.IsPaused, next.Pause == PauseReason.Guest);
        if (waits) model.AnnounceWait(guest?.Hold is GuestHold.Lost or GuestHold.Lobby);
        if (started)
        {
            signBars.Reset();
            wordBars.Reset();
            // With asking switched off a recording starts by itself, and says so:
            // a recorder nobody noticed starting is the one people stop trusting.
            if (next.Trigger == SessionTrigger.MicrophoneActivity && !actions.Settings().MeetingPrompts.AskBeforeRecording) model.Announce();
            Sounds.PlayIfWanted(actions.Settings().Dock, Sounds.Tone.Start);
        }
        else if (stopped) Sounds.PlayIfWanted(actions.Settings().Dock, Sounds.Tone.Stop);
        Render();
    }

    // MARK: remembered moments

    /// <summary>
    /// The remember button: the moment is saved at once, whatever becomes of the
    /// panel, which only offers to give it a word or to take it back.
    /// </summary>
    internal void Remember()
    {
        if (disposed || state is not { IsRecording: true, IsPaused: false, StartedAt: { } started, SessionDirectory: { } directory }) return;
        SettleMark();
        // Clicked, the bar has been seen; it should not open again when the panel goes.
        model.EndAnnounce();
        var at = Math.Max(0, (long)(DateTimeOffset.Now - started).TotalMilliseconds);
        var (field, word) = SmallField(T("Keyword (optional)", "Stichwort (optional)"));
        var asked = new MarkAsk(model.AskMark(), directory, at, field, word, Task.Run(() => SaveMark(directory, at)));
        word.GotKeyboardFocus += (_, _) => model.TouchMark();
        word.PreviewKeyDown += (_, _) => model.TouchMark();
        // Dictation and pasting type without keys.
        word.TextChanged += (_, _) => model.TouchMark();
        mark = asked;
        Render();
        _ = SayIfLostAsync(asked);
    }

    private MeetingMark? SaveMark(string directory, long atMs)
    {
        try { lock (marksFile) return MeetingMarks.Add(directory, atMs); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task SayIfLostAsync(MarkAsk asked)
    {
        if (await asked.Saved is not null) return;
        await dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            asked.Failed = true;
            if (mark == asked) Render(rebuild: true);
            else MarkLost();
        });
    }

    private void MarkLost() => actions.Notify(MarkNotSaved, T("Recording continues", "Aufnahme läuft weiter"), NotificationKind.Warning);

    private static string MarkNotSaved => T("Bookmark not saved", "Markierung nicht gespeichert");

    /// <summary>Puts the panel away: with the keyword typed so far, or with the mark taken back.</summary>
    private void SettleMark(bool undo = false)
    {
        if (mark is not { } asked) return;
        mark = null;
        model.EndMark(asked.Id);
        Render();
        var word = asked.Word.Text.Trim();
        if (!undo && word.Length == 0) return;
        _ = Task.Run(async () =>
        {
            // One that was never saved has been said already.
            if (await asked.Saved is not { } saved) return;
            try
            {
                lock (marksFile)
                    if (undo) MeetingMarks.Remove(asked.Directory, saved.Id);
                    else MeetingMarks.SetKeyword(asked.Directory, saved.Id, word);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { MarkLost(); }
        });
    }

    /// <summary>A field in the bar's small scale: twelve-pixel words in a field 26 tall.</summary>
    /// <remarks>
    /// A fixed width: measured freely, the field grew with every letter and
    /// lost its hint on the first one, and the open bar followed it, so the
    /// panel twitched while somebody typed. As wide as the open bar allows.
    /// </remarks>
    private static (Grid Field, TextBox Box) SmallField(string placeholder)
    {
        var (field, box) = Ui.Field(placeholder);
        field.Margin = new Thickness(0, 8, 0, 0);
        field.Width = SideDock.MaxOpenWidth - PanelInset;
        box.FontSize = 12;
        box.MinHeight = 26;
        box.Padding = new Thickness(8, 3, 8, 4);
        if (field.Children[1] is TextBlock hint)
        {
            hint.FontSize = 12;
            hint.Margin = new Thickness(9, 0, 9, 0);
        }
        return (field, box);
    }

    /// <summary>A recording ended: "Keep this meeting?", with a name to give it, for 7 seconds.</summary>
    internal void Finished(FinishedMeeting finished)
    {
        if (disposed) return;
        var (field, name) = SmallField(T("Meeting name (optional)", "Meetingname (optional)"));
        var suggestion = actions.MeetingFor(finished.StartedAt, finished.EndedAt);
        var keep = new KeepAsk(model.AskKeep(), finished, field, name, suggestion);
        // Only a field nobody touched takes the calendar's word for it.
        name.TextChanged += (_, _) => { if (name.IsKeyboardFocusWithin) keep.Typed = true; };
        if (actions.Settings().Summary is { IsOn: true, MeetingTypes: true })
        {
            keep.Type = TypeRow(keep);
            name.TextChanged += (_, _) => _ = SuggestTypeAsync(keep, TimeSpan.FromMilliseconds(300));
            _ = SuggestTypeAsync(keep, TimeSpan.Zero);
        }
        keeps[keep.Id] = keep;
        Render();
        _ = SuggestNameAsync(keep);
    }

    private async Task SuggestNameAsync(KeepAsk keep)
    {
        var meeting = await keep.Suggestion;
        if (meeting is null) return;
        await dispatcher.InvokeAsync(() =>
        {
            if (keep.Settled) return;
            keep.Meeting = meeting;
            if (!keep.Typed && keep.Name.Text.Length == 0) keep.Name.Text = meeting.Subject.Trim();
            if (keep.View is { } view) view.Detail.Text = Recorded(keep);
        });
    }

    /// <summary>
    /// Fills in the type the title speaks for. The question is on the bar long
    /// before: earlier meetings may have to be read for it, on a slow disk too.
    /// </summary>
    private async Task SuggestTypeAsync(KeepAsk keep, TimeSpan after)
    {
        if (keep.Type is not { Chosen: null } line) return;
        var guess = ++line.Guess;
        // While somebody types, only the name they stop at is looked up.
        if (after > TimeSpan.Zero) await Task.Delay(after);
        if (guess != line.Guess || keep.Settled) return;
        var title = keep.Name.Text;
        var type = await Task.Run(() => actions.SuggestType(keep.Finished.Directory, title));
        if (type is not null && guess == line.Guess && line.Chosen is null) SayType(line, type.Name);
    }

    private static void SayType(TypeLine line, string name)
    {
        line.Name.Text = name;
        System.Windows.Automation.AutomationProperties.SetName(line.Button, T("Type", "Typ") + ": " + name);
    }

    private TypeLine TypeRow(KeepAsk keep)
    {
        var label = Line(T("Type", "Typ"));
        label.TextWrapping = TextWrapping.NoWrap;
        label.Margin = new Thickness(0, 0, 8, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var arrow = Glyph("\uE70D", Brand.Text, 8);
        arrow.Margin = new Thickness(6, 1, 0, 0);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        var words = new DockPanel();
        DockPanel.SetDock(arrow, System.Windows.Controls.Dock.Right);
        words.Children.Add(arrow);
        words.Children.Add(name);
        var button = Small("", () => _ = OpenTypesAsync(keep));
        button.Content = words;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        // As wide as the name above it, where a type of one's own may have a long name.
        var row = new Grid { Width = SideDock.MaxOpenWidth - PanelInset, Margin = new Thickness(0, 8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(label);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        var line = new TypeLine(row, button, name);
        SayType(line, T("Standard", "Standard"));
        return line;
    }

    private async Task OpenTypesAsync(KeepAsk keep)
    {
        if (keep.Type is not { } line) return;
        var types = await Task.Run(actions.Types);
        if (keep.Settled || types.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = line.Button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var type in types)
        {
            // As a text block, because the name of somebody's file may have an underscore in it.
            var item = new MenuItem { Header = new TextBlock { Text = type.Name }, IsChecked = type.Name == line.Name.Text };
            item.Click += (_, _) =>
            {
                line.Chosen = type.Id;
                SayType(line, type.Name);
            };
            menu.Items.Add(item);
        }
        line.Menu = menu;
        menu.IsOpen = true;
    }

    private void Keep(KeepAsk keep)
    {
        if (!Settle(keep)) return;
        var entered = keep.Name.Text.Trim();
        var own = keep.Typed;
        var type = keep.Type?.Chosen;
        _ = Task.Run(async () =>
        {
            // Before the folder takes the new name, and long before the summary.
            if (type is not null) actions.ChooseType(keep.Finished.Directory, type);
            var title = own || entered.Length > 0 ? entered : (await keep.Suggestion)?.Subject;
            actions.Keep(keep.Finished.Directory, title);
        });
    }

    private void Discard(KeepAsk keep)
    {
        if (!Settle(keep)) return;
        _ = Task.Run(() => actions.Discard(keep.Finished.Directory));
    }

    private bool Settle(KeepAsk keep)
    {
        if (keep.Settled) return false;
        keep.Settled = true;
        if (keep.Type?.Menu is { } menu) menu.IsOpen = false;
        model.EndKeep(keep.Id);
        keeps.Remove(keep.Id);
        Render();
        return true;
    }

    internal void Processing(ProcessingStatus status)
    {
        if (disposed || status.SessionDirectory is not { } directory) return;
        if (status.IsBusy) busy.Add(directory);
        else busy.Remove(directory);
        if (status.IsBusy && status.Progress is { } next && !ReferenceEquals(next, progress))
        {
            // Another session's bar starts where that session stands, not
            // where the last one ended: the fill is about this meeting.
            progress = next;
            progressSession = directory;
            fill.Snap(next.Fraction);
        }
        else if (!status.IsBusy && string.Equals(directory, progressSession, StringComparison.OrdinalIgnoreCase))
        {
            progress = null;
            progressSession = null;
        }
        // The check that follows a finished transcript offers to copy it.
        if (status.Stage == "complete") finishedSession = directory;
        model.SetProcessing(busy.Count > 0);
        ShowWaiting();
        Render();
    }

    /// <summary>
    /// How many meetings wait behind the one whose bar fills: every busy session
    /// but that one. The bar is always about the first in the queue, so the
    /// others are only counted.
    /// </summary>
    internal int Waiting => Math.Max(0, busy.Count - 1);

    /// <summary>"+2 in Warteschlange", or null with nothing waiting: the badge's full words, for its tooltip and screen readers.</summary>
    internal string? WaitingText => Waiting > 0 ? T($"+{Waiting} queued", $"+{Waiting} in Warteschlange") : null;

    /// <summary>The count under the open pill's bar; only "+2" fits the pill's 32 pixels, and the tooltip says the rest.</summary>
    private TextBlock? waitingBadge;

    private void ShowWaiting()
    {
        if (waitingBadge is null) return;
        waitingBadge.Text = Waiting > 0 ? $"+{Waiting}" : "";
        waitingBadge.Visibility = Waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
        waitingBadge.ToolTip = WaitingText;
        System.Windows.Automation.AutomationProperties.SetName(waitingBadge, WaitingText ?? "");
    }

    /// <summary>
    /// What used to be a balloon by the clock: news goes to the green check,
    /// warnings and errors open the bar for long enough to read them.
    /// </summary>
    internal void Notified(string title, string message, NotificationKind kind)
    {
        if (disposed) return;
        if (kind == NotificationKind.Information)
        {
            doneMessage = string.IsNullOrWhiteSpace(message) ? title : message;
            // Only news that a transcript was finished — which the runtime says
            // right after the status — has a transcript to copy.
            doneSession = finishedSession;
            finishedSession = null;
            model.ShowDone();
        }
        else
        {
            notice = (title, message);
            model.ShowNotice(kind == NotificationKind.Error ? DockNoticeKind.Error : DockNoticeKind.Warning);
        }
        Render();
    }

    /// <summary>Somebody choosing from the type menu is not on the bar with the pointer, and still busy with its question.</summary>
    private bool Holding => Dock.Held || keeps.Values.Any(keep => keep.Type?.Menu is { IsOpen: true });

    private void OnTick(TimeSpan elapsed)
    {
        model.Held = Holding;
        var ranOut = model.Advance(elapsed);
        foreach (var timeout in ranOut.Count == 0 ? Array.Empty<DockTimeout>() : ranOut.ToArray())
        {
            if (timeout.Mode == DockMode.CallQuestion && call?.Id == timeout.Id)
            {
                // Read when the time runs out, not when the question came: a
                // switch flipped in the meantime is the one that counts. The
                // model has already taken it off the bar.
                var asked = call;
                asked.Settled = true;
                call = null;
                Answer(actions.Settings().MeetingPrompts.StartIfUnanswered);
            }
            else if (timeout.Mode == DockMode.Marked && mark?.Id == timeout.Id) SettleMark();
            else if (timeout.Mode == DockMode.KeepQuestion && keeps.TryGetValue(timeout.Id, out var keep))
                Keep(keep);
        }
        if (shown.Mode == DockMode.Processing) FeedProgress(elapsed);
        if (shown.Mode == DockMode.Recording)
        {
            var peak = levels.Peak;
            signBars.Feed(peak, elapsed);
            wordBars.Feed(peak, elapsed);
        }
        Render();
    }

    /// <summary>Puts the model's view on the bar: new content when what is shown changed, then size, place and the time line.</summary>
    /// <param name="rebuild">Build what is shown again though it is the same: the bar docked to another edge, which lays everything out the other way round.</param>
    private void Render(bool rebuild = false)
    {
        if (disposed) return;
        var view = model.View;
        var changed = view.Mode != shown.Mode || view.Id != shown.Id;
        if (changed || rebuild)
        {
            shown = view;
            if (changed && view.Mode == DockMode.Done) Sounds.PlayIfWanted(actions.Settings().Dock, Sounds.Tone.Done);
            Rebuild();
        }
        shown = view;
        // Only a pointer may hold these open, and the watchdog folds them once
        // it has gone; an announced recording is open by itself until its time is up.
        Dock.HoverOnly = view.Mode is DockMode.Idle or DockMode.Paused or DockMode.Processing
            || (view.Mode is DockMode.Recording or DockMode.GuestWait && !model.Announcing);
        Dock.Expand(view.Expanded);
        Dock.Present(view.Visible);
        Dock.Countdown = view.Mode is DockMode.CallQuestion or DockMode.KeepQuestion or DockMode.Marked ? model.TimeLeft : null;
        // The meters are read only while there are bars moving with them, and
        // through the few seconds of a mark's panel: starting them can hold the
        // window's thread for half a second.
        if (view.Mode is DockMode.Recording or DockMode.Marked) levels.Start();
        else levels.Stop();
    }

    /// <summary>
    /// On the 48-pixel quiet strip the bar leaves 9 pixels at each rounded end,
    /// as long as it can be without touching them; 4 pixels across the 12-pixel
    /// strip are enough for the purple to read through the quiet glass and
    /// leave 4 pixels of glass on either side.
    /// </summary>
    private const double FoldedTrackLength = 30;
    private const double FoldedTrackThickness = 4;
    /// <summary>Along the open pill the bar is longer, so a step of a few per cent is a visible movement.</summary>
    private const double OpenTrackLength = 44;
    private const double OpenTrackThickness = 4;

    /// <summary>The fill follows the fraction a frame at a time, on both bars.</summary>
    private void FeedProgress(TimeSpan elapsed)
    {
        fill.Target = Math.Max(fill.Target, progress?.Fraction ?? 0);
        // A spring settling onto a higher target never dips below where it
        // was, but the guard keeps the bar from shrinking by a rounding step.
        var before = fill.Value;
        fill.Step(elapsed.TotalSeconds);
        var value = Math.Max(before, fill.Value);
        if (foldedTrack is not null) foldedTrack.Value = value;
        if (openTrack is not null) openTrack.Value = value;
    }

    /// <summary>The fill as drawn now, from 0 to 1.</summary>
    internal double ProgressShown => fill.Value;

    private void Rebuild()
    {
        var edge = Dock.Edge;
        foldedTrack = openTrack = null;
        waitingBadge = null;
        signBars.Orientation = DockGeometry.BarsStackVertically(edge) ? Orientation.Vertical : Orientation.Horizontal;
        if (call is { } asked) asked.View = null;
        foreach (var keep in keeps.Values) keep.View = null;
        SideDock.Detach(signBars);
        SideDock.Detach(wordBars);
        UIElement? sign = null;
        UIElement? open = null;
        Words? words = null;
        switch (shown.Mode)
        {
            case DockMode.CallQuestion when call is { } question:
                sign = Dot(Brand.Accent, 6);
                words = Panel(Dot(Brand.Accent, 8), "", null, true,
                    Line(T("Start recording?", "Aufnahme starten?")),
                    Buttons(Small(T("Yes", "Ja"), () => SettleCall(true), accent: true), Small(T("No", "Nein"), () => SettleCall(false))));
                question.View = words;
                DescribeCall(question, words);
                break;
            case DockMode.KeepQuestion when keeps.TryGetValue(shown.Id, out var keep):
                sign = Dot(Brand.Accent, 6);
                SideDock.Detach(keep.Field);
                UIElement[] below = keep.Type is { } line ? [line.Row] : [];
                foreach (var row in below) SideDock.Detach((FrameworkElement)row);
                words = Panel(Dot(Brand.Accent, 8), T("Save meeting?", "Meeting speichern?"), Recorded(keep), true,
                    [keep.Field, .. below,
                    Buttons(Small(T("Save", "Speichern"), () => Keep(keep), accent: true), Small(T("Discard", "Verwerfen"), () => Discard(keep)))]);
                keep.View = words;
                break;
            case DockMode.Recording or DockMode.Paused:
                var paused = shown.Mode == DockMode.Paused;
                signBars.Paused = wordBars.Paused = paused;
                sign = signBars;
                // Pointed at, the pill only grows longer: the meter on top and
                // the two things to do under it. The meeting's name and the
                // time were read by nobody while a call ran and made the bar
                // reach a hand's width into the screen.
                remembers = !paused && actions.Settings().Dock.RememberButton;
                var pause = IconButton(paused ? "" : "", paused ? T("Resume", "Fortsetzen") : T("Pause", "Pause"), () => _ = Task.Run(actions.TogglePause));
                var stop = IconButton("", T("Stop", "Stopp"), () => _ = Task.Run(actions.Stop), accent: true);
                List<Button> round = [pause];
                if (remembers) round.Add(IconButton("", T("Bookmark moment", "Stelle merken"), Remember));
                guestButton = GuestButton;
                if (guestButton is not null) round.Add(IconButton(GuestGlyph, guestButton, () => guest!.BringIn()));
                // Stop stays last, where people know it to be.
                round.Add(stop);
                open = Pill(wordBars, [.. round]);
                break;
            case DockMode.GuestWait:
                signBars.Paused = true;
                sign = signBars;
                guestButton = GuestButton;
                var guestRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                if (guestButton is not null) guestRow.Children.Add(IconButton(GuestGlyph, guestButton, () => guest!.BringIn()));
                guestRow.Children.Add(IconButton("", T("Stop", "Stopp"), () => _ = Task.Run(actions.Stop), accent: true));
                if (guestRow.Children.Count > 1) ((FrameworkElement)guestRow.Children[1]).Margin = new Thickness(6, 0, 0, 0);
                words = Panel(Glyph("", Brand.Paused, 13), GuestCoordinator.Describe(guest?.Hold ?? GuestHold.Waiting) ?? GuestCoordinator.Describe(GuestHold.Waiting)!, null, false,
                    Buttons(Small(GuestCoordinator.WithoutGuestText, () => guest?.RecordWithoutGuest())), guestRow);
                break;
            case DockMode.Marked when mark is { } marked:
                sign = Glyph("", Brand.Text, 13);
                SideDock.Detach(marked.Field);
                var at = MeetingMarks.Time(marked.AtMs);
                words = marked.Failed
                    ? Panel(Glyph("", Brand.Paused, 13), MarkNotSaved, null, true)
                    : Panel(Glyph("", Brand.Text, 13), T($"Bookmarked ({at})", $"Gemerkt ({at})"), null, true,
                        marked.Field, Buttons(Small(T("Undo", "Rückgängig"), () => SettleMark(undo: true))));
                break;
            case DockMode.Processing:
                // Folded it is the quiet strip, and in place of its grip a thin
                // bar fills along it: how long the transcription has left can be
                // judged at a glance, without pointing at anything. Pointed at,
                // it opens to the pill with a longer bar and the one thing to do
                // about the work, cancel it.
                var upright = !DockGeometry.IsHorizontal(Dock.Edge);
                foldedTrack = new ProgressTrack(FoldedTrackLength, FoldedTrackThickness, upright) { Value = fill.Value };
                openTrack = new ProgressTrack(OpenTrackLength, OpenTrackThickness, upright) { Value = fill.Value };
                sign = foldedTrack;
                // Under the bar, the meetings waiting behind this one as a
                // small "+2": the bar is about the first in the queue, and the
                // count says it is not the only one. In the bar's white rather
                // than its purple, which on the navy glass was too dark to read
                // at ten pixels.
                waitingBadge = new TextBlock
                {
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Effect = SideDock.TextShadow,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = upright ? new Thickness(0, 6, 0, 0) : new Thickness(6, 0, 0, 0),
                }.Brush(TextBlock.ForegroundProperty, Brand.Text);
                ShowWaiting();
                var meter = new StackPanel { Orientation = upright ? Orientation.Vertical : Orientation.Horizontal };
                meter.Children.Add(openTrack);
                meter.Children.Add(waitingBadge);
                open = Pill(meter, IconButton("", T("Cancel transcription", "Transkription abbrechen"), CancelProcessing));
                break;
            case DockMode.Done:
                // Open by itself, the copy button in plain view beside what was
                // finished: the folded check with a button under it was gone
                // before people had found the button.
                sign = new Check(13);
                // No close button: after a transcript was saved an X read as
                // "throw it away" to some and as "close" to others. The bar
                // folds by itself, and throwing the meeting away is a button
                // that says so.
                words = Panel(new Check(14), doneMessage, null, false, DoneButtons());
                break;
            case DockMode.Idle:
                sign = Grip();
                open = IdleRow(
                    IconButton("", T("Start recording", "Aufnahme starten"), actions.StartRecording, accent: true),
                    WithFeather(IconButton("", T("Open kritzel", "kritzel öffnen"), actions.OpenMain)));
                break;
            case DockMode.Notice:
                var error = model.NoticeKind == DockNoticeKind.Error;
                sign = Glyph(error ? "" : "", error ? Brand.Accent : Brand.Paused, 10);
                words = Panel(Glyph(error ? "" : "", error ? Brand.Accent : Brand.Paused, 13), notice.Title, notice.Message, true);
                words.Detail.MaxHeight = 15 * 4;
                break;
        }
        // Every sign sits in the strip's middle.
        if (sign is FrameworkElement centred)
        {
            centred.HorizontalAlignment = HorizontalAlignment.Center;
            centred.VerticalAlignment = VerticalAlignment.Center;
        }
        // A question's close button is its Esc, and a notice's puts it away;
        // the finished transcript gets a small protruding overlay close badge at top-left.
        Dock.Dismissable = shown.Mode is DockMode.CallQuestion or DockMode.KeepQuestion or DockMode.Notice or DockMode.Marked;
        Dock.OverlayDismissable = shown.Mode == DockMode.Done;
        Dock.KeyboardOnClick = shown.Mode is DockMode.CallQuestion or DockMode.KeepQuestion or DockMode.Notice or DockMode.Marked;
        // The quiet strip's, the recording's and the progress pill's buttons end the
        // visit: the bar folds under the click and waits for the pointer to leave.
        Dock.FoldOnClick = shown.Mode is DockMode.Idle or DockMode.Recording or DockMode.Paused or DockMode.GuestWait or DockMode.Processing;
        Dock.SignIsButton = shown.Mode == DockMode.Done;
        // A bar on its way out keeps its width, shape and line: the quiet strip
        // should slide away as the thin strip it was, without first growing to
        // the full one. Processing folds to the quiet strip too, whether or not
        // the quiet strip is switched on: there has to be something to point at.
        if (shown.Mode != DockMode.Hidden)
        {
            Dock.Quiet = shown.Mode is DockMode.Idle or DockMode.Processing;
            Dock.Pill = shown.Mode is DockMode.Recording or DockMode.Paused or DockMode.Processing;
            Dock.Outline = CallOutline();
        }
        Dock.SetContent(sign, open ?? words?.Root);
    }

    /// <summary>
    /// The line round the pill while a call is being recorded: a recording
    /// kritzel started for a call it detected is the one people may not have started themselves and should see at a
    /// glance. A recording started by hand has no line, nor has anything else.
    /// </summary>
    /// <remarks>
    /// Plum is dark on the navy glass, so the line is drawn in it lifted a third
    /// of the way toward white, which reads as the same purple and stands out.
    /// </remarks>
    private Color? CallOutline() =>
        shown.Mode is DockMode.Recording or DockMode.Paused or DockMode.GuestWait && state.Trigger == SessionTrigger.MicrophoneActivity ? CallPurple : null;

    /// <summary>A person with a plus.</summary>
    private const string GuestGlyph = "";

    internal static readonly Color CallPurple = Color.FromRgb(
        (byte)(Brand.Plum.R + (255 - Brand.Plum.R) / 3),
        (byte)(Brand.Plum.G + (255 - Brand.Plum.G) / 3),
        (byte)(Brand.Plum.B + (255 - Brand.Plum.B) / 3));

    /// <summary>
    /// The recording's and the progress bar's open pill: a pill as thick as the folded
    /// strip that grows only along the edge, with what shows what is going on
    /// at its top and its round buttons one under the other below it; on the
    /// bottom edge the same pill lies on its side, read from left to right.
    /// </summary>
    /// <remarks>
    /// The buttons are as round as the pill's ends and stand where those ends
    /// are, the last one in the end's own circle, so the pill and its buttons
    /// read as one shape.
    /// </remarks>
    private StackPanel Pill(FrameworkElement top, params Button[] buttons)
    {
        const double button = SideDock.PillButton;
        var thickness = DockGeometry.StripThickness;
        var inset = (thickness - button) / 2;
        var lying = DockGeometry.IsHorizontal(Dock.Edge);
        var pill = new StackPanel { Orientation = lying ? Orientation.Horizontal : Orientation.Vertical };
        if (lying) pill.Height = thickness;
        else pill.Width = thickness;
        top.HorizontalAlignment = HorizontalAlignment.Center;
        top.VerticalAlignment = VerticalAlignment.Center;
        // As far from the top end as the last button is from the bottom one, and a little more for the meter's own height.
        top.Margin = lying ? new Thickness(thickness / 2 - 4, 0, 0, 0) : new Thickness(0, thickness / 2 - 4, 0, 0);
        pill.Children.Add(top);
        for (var index = 0; index < buttons.Length; index++)
        {
            var round = buttons[index];
            round.Width = round.Height = button;
            round.MinWidth = round.MinHeight = 0;
            round.HorizontalAlignment = HorizontalAlignment.Center;
            round.VerticalAlignment = VerticalAlignment.Center;
            Rounding.SetRadius(round, new CornerRadius(button / 2));
            var before = index == 0 ? 8 : 4;
            var after = index == buttons.Length - 1 ? inset : 0;
            round.Margin = lying ? new Thickness(before, 0, after, 0) : new Thickness(0, before, 0, after);
            pill.Children.Add(round);
        }
        return pill;
    }

    /// <summary>
    /// Margins written for the right edge, where the screen is on the right and
    /// the room on the left, turned round for the left edge; the bottom edge,
    /// whose long side is horizontal too, keeps them.
    /// </summary>
    private Thickness TowardTheEdge(Thickness onTheRight) =>
        Dock.Edge == DockEdge.Left ? new Thickness(onTheRight.Right, onTheRight.Top, onTheRight.Left, onTheRight.Bottom) : onTheRight;

    /// <summary>
    /// Under what was finished, the button that copies the transcript, first and
    /// in the accent because it is the one thing people did next with it, and
    /// one that opens the recordings. A click elsewhere on the panel opens them too.
    /// Last, the one that throws the meeting away, for a recording nobody wanted.
    /// </summary>
    private StackPanel DoneButtons()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        if (doneSession is { } session)
        {
            var copy = IconButton("", T("Copy transcript", "Transkript kopieren"), () => { }, accent: true);
            copy.Click += (_, _) => _ = CopyTranscriptAsync(session, (TextBlock)copy.Content);
            row.Children.Add(copy);
        }
        var recordings = IconButton("", T("Open recordings", "Aufnahmen öffnen"), OpenRecordings);
        row.Children.Add(recordings);
        if (doneSession is { } finished)
        {
            var discard = IconButton("", T("Discard", "Verwerfen"), () => DiscardFinished(finished));
            discard.ToolTip = T("Moves this meeting to the Recycle Bin",
                "Verschiebt das Meeting in den Papierkorb");
            row.Children.Add(discard);
        }
        for (var index = 1; index < row.Children.Count; index++) ((FrameworkElement)row.Children[index]).Margin = new Thickness(6, 0, 0, 0);
        return row;
    }

    /// <summary>
    /// Throws the finished meeting away into the Recycle Bin and puts the check
    /// away with it. What cannot be thrown away is kept, and the bar says so.
    /// </summary>
    private void DiscardFinished(string session)
    {
        model.Dismiss(shown.Id);
        Render();
        _ = Task.Run(() =>
        {
            try { actions.DeleteFinished(session); }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                actions.Notify(T("Discard failed", "Verwerfen fehlgeschlagen"), exception.Message, NotificationKind.Warning);
            }
        });
    }

    /// <summary>
    /// The quiet strip's only mark, a short pale line in its middle: enough to
    /// show that the strip is a handle, too little to draw the eye.
    /// </summary>
    private Border Grip() => new()
    {
        Width = Dock.Edge == DockEdge.Bottom ? 18 : 3,
        Height = Dock.Edge == DockEdge.Bottom ? 3 : 18,
        CornerRadius = new CornerRadius(1.5),
        Background = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
    };

    /// <summary>
    /// The quiet strip opened: its two buttons, record and open kritzel, one above
    /// the other, so it reaches only a button's width into the screen. Settings
    /// are one click further, inside kritzel; three buttons side by side took a
    /// hand's width of whatever was under the edge.
    /// </summary>
    private StackPanel IdleRow(Button record, Button home)
    {
        // Record first on every edge: the top button where they stand one above
        // the other, the left one on the bottom edge, where they lie in a row.
        var stacked = DockGeometry.ButtonsStackVertically(Dock.Edge);
        var line = new StackPanel
        {
            Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal,
            // The same 6 px on every side, so both buttons sit in the middle of the glass.
            Margin = new Thickness(SideDock.QuietMargin),
        };
        foreach (var button in DockGeometry.InButtonOrder(Dock.Edge, record, home))
        {
            button.Width = 30;
            button.HorizontalAlignment = HorizontalAlignment.Center;
            button.VerticalAlignment = VerticalAlignment.Center;
            if (line.Children.Count > 0) button.Margin = stacked ? new Thickness(0, 4, 0, 0) : new Thickness(4, 0, 0, 0);
            line.Children.Add(button);
        }
        return line;
    }

    /// <summary>The file the copy button copies: the transcript as people read it, with names and times, not its data.</summary>
    internal static string TranscriptFile(string session) => Path.Combine(session, "transcript.md");

    private async Task CopyTranscriptAsync(string session, TextBlock glyph)
    {
        string text;
        // Read on the window's thread, where the clipboard must be written: a
        // transcript is a few hundred kilobytes at most.
        try { text = File.ReadAllText(TranscriptFile(session)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            actions.Notify(T("Copy failed", "Kopieren fehlgeschlagen"), exception.Message, NotificationKind.Warning);
            return;
        }
        if (!await actions.Copy(text))
        {
            actions.Notify(T("Copy failed", "Kopieren fehlgeschlagen"),
                T("Clipboard is busy", "Zwischenablage ist belegt"), NotificationKind.Warning);
            return;
        }
        // A moment's check where the copy symbol was: copied, nothing else to say.
        var symbol = glyph.Text;
        glyph.Text = "";
        // A dispatcher timer, so the symbol comes back on the window's thread
        // however the click arrived.
        var back = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (sender, _) =>
        {
            ((DispatcherTimer)sender!).Stop();
            glyph.Text = symbol;
        }, dispatcher);
        back.Start();
    }

    /// <summary>
    /// Puts text on the clipboard, from the window's thread as the clipboard
    /// wants, and tries again for half a second while another program holds it
    /// open — which clipboard managers and remote desktops do for a moment.
    /// </summary>
    internal static async Task<bool> CopyToClipboardAsync(string text)
    {
        const int cannotOpen = unchecked((int)0x800401D0);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException exception) when (exception.HResult == cannotOpen && attempt < 10)
            {
                await Task.Delay(50);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return false;
            }
        }
    }

    private void CancelProcessing() => _ = Task.Run(() =>
    {
        // Cancelled, the session says so itself, and the progress bar goes when the
        // queue has nothing else to do.
        actions.CancelProcessing();
    });

    private void Primary()
    {
        switch (shown.Mode)
        {
            case DockMode.CallQuestion: SettleCall(true); break;
            case DockMode.KeepQuestion when keeps.TryGetValue(shown.Id, out var keep): Keep(keep); break;
            case DockMode.Marked: SettleMark(); break;
        }
    }

    /// <summary>Esc or the close button: no for a call, keep for a meeting, gone for the rest.</summary>
    private void Dismiss()
    {
        switch (shown.Mode)
        {
            case DockMode.CallQuestion: SettleCall(false); break;
            // Closed unanswered, the meeting is kept: a transcript nobody wanted
            // is deleted in a click, one thrown away is gone.
            case DockMode.KeepQuestion when keeps.TryGetValue(shown.Id, out var keep): Keep(keep); break;
            // The mark is set, and a word typed for it was meant.
            case DockMode.Marked: SettleMark(); break;
            case DockMode.Done or DockMode.Notice:
                model.Dismiss(shown.Id);
                Render();
                break;
        }
    }

    private void OpenRecordings()
    {
        model.Dismiss(shown.Id);
        Render();
        actions.OpenRecordings();
    }

    private void DescribeCall(CallAsk asked, Words view)
    {
        var app = AppName(asked.Ask.ProcessFamily);
        if (asked.Meeting is { } meeting)
        {
            view.Heading.Text = meeting.Subject.Trim();
            view.Detail.Text = $"{Span(meeting)} · {app}";
            view.Detail.Visibility = Visibility.Visible;
        }
        else
        {
            view.Heading.Text = T($"Call in {app}", $"Call in {app}");
            view.Detail.Visibility = Visibility.Collapsed;
        }
    }

    private static string Recorded(KeepAsk keep)
    {
        var minutes = Math.Max(1, (int)Math.Round((keep.Finished.EndedAt - keep.Finished.StartedAt).TotalMinutes));
        var recorded = T($"{minutes} min", $"{minutes} Min.");
        return keep.Meeting is { } meeting ? $"{recorded} · {Span(meeting)}" : recorded;
    }

    private static string Span(CalendarEvent meeting) =>
        $"{meeting.Start.LocalDateTime:HH:mm}–{meeting.End.LocalDateTime:HH:mm}";

    /// <summary>The call app by the name people call it, not by its process.</summary>
    internal static string AppName(string? processFamily)
    {
        var name = Path.GetFileNameWithoutExtension(processFamily ?? "");
        return name.ToLowerInvariant() switch
        {
            "" => T("a call app", "einer Call-App"),
            "ms-teams" or "teams" => "Teams",
            "zoom" => "Zoom",
            "msedge" => "Edge",
            "chrome" => "Chrome",
            "firefox" => "Firefox",
            "webexhost" or "ciscocollabhost" => "Webex",
            _ => name,
        };
    }

    /// <summary>
    /// The open bar's words: a sign in a column of its own, a heading of at most
    /// two lines, a line of detail, and whatever goes under them.
    /// </summary>
    /// <remarks>
    /// Small on purpose: twelve-pixel words, eleven for the detail, buttons 24
    /// pixels tall, in a bar 220 wide. It speaks while somebody is in a call and
    /// should take no more of the screen than a notification would.
    /// </remarks>
    /// <summary>What the panel takes beside its words: margins 12 and 10, the sign 16 and its gap 8.</summary>
    private const double PanelInset = 46;

    private Words Panel(UIElement icon, string heading, string? detail, bool roomForClose, params UIElement[] below)
    {
        var title = new TextBlock
        {
            Text = heading,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 33,
            Effect = SideDock.TextShadow,
            // Clear of the close button that stands over the top right corner.
            Margin = new Thickness(0, 0, roomForClose ? 18 : 0, 0),
        }.Brush(TextBlock.ForegroundProperty, Brand.Text);
        var line = new TextBlock
        {
            Text = detail ?? "",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 30,
            Effect = SideDock.TextShadow,
            Margin = new Thickness(0, 1, 0, 0),
            Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible,
        }.Brush(TextBlock.ForegroundProperty, Brand.Text);
        var words = new StackPanel();
        words.Children.Add(title);
        words.Children.Add(line);
        foreach (var item in below)
        {
            if (item is FrameworkElement element && element.Margin == default) element.Margin = new Thickness(0, 8, 0, 0);
            words.Children.Add(item);
        }
        var mark = new Border { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top, Child = icon };
        if (icon is FrameworkElement shape)
        {
            shape.HorizontalAlignment = HorizontalAlignment.Center;
            shape.VerticalAlignment = VerticalAlignment.Center;
        }
        var grid = new Grid { Margin = TowardTheEdge(new Thickness(12, SideDock.PanelMargin, SideDock.PanelMargin, SideDock.PanelMargin)) };
               grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(mark);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return new Words(grid, title, line);
    }

    private static TextBlock Line(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0),
        Effect = SideDock.TextShadow,
    }.Brush(TextBlock.ForegroundProperty, Brand.Text);

    /// <summary>
    /// The answers side by side, each as wide as the widest: "Ja" beside "Nein"
    /// was a smaller target than the one it is the default to.
    /// </summary>
    private static Grid Buttons(params Button[] buttons)
    {
        var row = new Grid { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetIsSharedSizeScope(row, true);
        foreach (var button in buttons)
        {
            if (row.Children.Count > 0) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Answer" });
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(button, row.ColumnDefinitions.Count - 1);
            row.Children.Add(button);
        }
        return row;
    }

    private static Button Small(string text, Action onClick, bool accent = false) => Rounded(Ui.Button(text, onClick, accent, small: true));

    /// <summary>
    /// The bar's own corners on a small button: the round-ended small style is
    /// right for the settings' buttons and looked odd on the bar's, which are
    /// given the moderate rounding here and nowhere else.
    /// </summary>
    private static Button Rounded(Button button)
    {
        Rounding.SetRadius(button, new CornerRadius(SideDock.DockButtonRadius));
        return button;
    }

    /// <summary>
    /// A button that is only its symbol — pause, play, stop are read at a glance
    /// in the narrow bar, where words took room the bar does not have. The name
    /// stays for screen readers and as the tooltip.
    /// </summary>
    private static Button IconButton(string glyph, string name, Action onClick, bool accent = false)
    {
        var button = Rounded(Ui.Button("", onClick, accent, small: true));
        button.Content = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Width = 32;
        button.Padding = new Thickness(0);
        button.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>
    /// kritzel's own feather on the button that opens kritzel: a house could
    /// lead anywhere. Lucide's drawing, the one the app's icon is made of.
    /// </summary>
    private static Button WithFeather(Button button)
    {
        var feather = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M12.67 19a2 2 0 0 0 1.416-.588l6.154-6.172a6 6 0 0 0-8.49-8.49L5.586 9.914A2 2 0 0 0 5 11.328V18a1 1 0 0 0 1 1z M16 8 2 22 M17.5 15H9"),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        feather.SetResourceReference(Shape.StrokeProperty, Brand.Text);
        button.Content = new Viewbox { Width = 14, Height = 14, Child = new Canvas { Width = 24, Height = 24, Children = { feather } } };
        return button;
    }

    private static Ellipse Dot(string brush, double size)
    {
        var dot = new Ellipse { Width = size, Height = size };
        dot.SetResourceReference(Shape.FillProperty, brush);
        return dot;
    }

    private static TextBlock Glyph(string glyph, string brush, double size) => new TextBlock
    {
        Text = glyph,
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = size,
    }.Brush(TextBlock.ForegroundProperty, brush);

    public void Dispose()
    {
        if (disposed) return;
        if (runtime is { } current)
        {
            current.RecordingAsked -= OnRecordingAsked;
            current.RecordingAskWithdrawn -= OnAskWithdrawn;
            current.StateChanged -= OnStateChanged;
            current.MeetingFinished -= OnMeetingFinished;
            current.ProcessingStatusChanged -= OnProcessingStatus;
            current.NotificationRequested -= OnNotification;
            current.TeamsCaptionsHintRequested -= OnCaptionsHint;
            current.SettingsChanged -= OnSettingsChanged;
        }
        if (guest is not null) guest.Changed -= OnGuestChanged;
        // Withdrawn rather than answered: a meeting whose question was still
        // open when kritzel quit is kept, and processed at the next launch.
        if (call is { } asked) asked.Settled = true;
        foreach (var keep in keeps.Values) keep.Settled = true;
        SettleMark();
        disposed = true;
        levels.Dispose();
        Dock.Close();
    }
}

/// <summary>
/// A thin rounded bar that fills with the house purple as processing goes on:
/// a pale track for the whole way, the purple for the part done. Upright it
/// fills from the bottom, like a level rising; lying, from left to right, the
/// way it is read.
/// </summary>
/// <remarks>
/// The track is white at a quarter, which on the navy glass reads as a quiet
/// grey groove; the fill is the purple of the call's outline, so the two
/// places the bar uses the house colour look like one colour. A fill shorter
/// than the bar is thick is drawn as a dot of that size rather than a sliver,
/// so the first per cent is already visible.
/// </remarks>
internal sealed class ProgressTrack : FrameworkElement
{
    private static readonly SolidColorBrush Groove = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush Filled = Frozen(DockController.CallPurple);

    /// <summary>A change smaller than this many pixels is not drawn: the see-through window costs a redraw for every one.</summary>
    private const double Step = 0.2;

    private readonly double length;
    private readonly double thickness;
    private double value;
    private double drawn = -1;

    public ProgressTrack(double length, double thickness, bool upright)
    {
        this.length = length;
        this.thickness = thickness;
        Upright = upright;
        Width = upright ? thickness : length;
        Height = upright ? length : thickness;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public bool Upright { get; }

    /// <summary>From 0 to 1.</summary>
    public double Value
    {
        get => value;
        set
        {
            this.value = Math.Clamp(value, 0, 1);
            if (Math.Abs(this.value * length - drawn) >= Step || (this.value >= 1 && drawn < length)) InvalidateVisual();
        }
    }

    /// <summary>The purple part as drawn now, in the element's own pixels.</summary>
    internal Rect FilledRect
    {
        get
        {
            if (value <= 0) return Rect.Empty;
            var along = Math.Max(thickness, value * length);
            return Upright ? new Rect(0, length - along, thickness, along) : new Rect(0, 0, along, thickness);
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        drawn = value * length;
        var radius = thickness / 2;
        context.DrawRoundedRectangle(Groove, null, new Rect(0, 0, Width, Height), radius, radius);
        if (FilledRect is { IsEmpty: false } part) context.DrawRoundedRectangle(Filled, null, part, radius, radius);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>The green check of a finished transcript: a disc with a white tick.</summary>
internal sealed class Check : FrameworkElement
{
    private static readonly SolidColorBrush Disc = Frozen(Brand.Green);
    private static readonly Pen Tick = TickPen();

    public Check(double size)
    {
        Width = size;
        Height = size;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext context)
    {
        var size = Width;
        context.DrawEllipse(Disc, null, new Point(size / 2, size / 2), size / 2, size / 2);
        var tick = new StreamGeometry();
        using (var figure = tick.Open())
        {
            figure.BeginFigure(new Point(size * 0.29, size * 0.52), false, false);
            figure.LineTo(new Point(size * 0.44, size * 0.66), true, true);
            figure.LineTo(new Point(size * 0.72, size * 0.36), true, true);
        }
        tick.Freeze();
        var pen = new Pen(Tick.Brush, Math.Max(1.6, size / 11)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        context.DrawGeometry(null, pen, tick);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen TickPen()
    {
        var pen = new Pen(Frozen(Colors.White), 2);
        pen.Freeze();
        return pen;
    }
}
