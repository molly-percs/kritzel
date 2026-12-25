using System.Collections.Concurrent;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Calendar;
using Kritzel.Core.Configuration;
using Kritzel.Core.Dock;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// The bar at the screen edge, built for real and driven through the same
/// methods the runtime's events reach: every question answered once, by the
/// answer its kind takes, and every state laid out with nothing cut off. With
/// KRITZEL_SHOTS naming a folder each state is also written there as a PNG,
/// which is how its look is judged.
/// </summary>
public sealed partial class SideDockTests
{
    /// <summary>A work area far off any screen: the bar is built, shown and laid out for real, and nobody sees it.</summary>
    private static readonly Rect OffScreen = new(-9000, -9000, 1200, 800);

    private static readonly DockTimes Quick = new(
        TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

    private sealed class World
    {
        public ConcurrentQueue<bool> Answers { get; } = new();
        public ConcurrentQueue<(string Directory, string? Title)> Kept { get; } = new();
        public ConcurrentQueue<string> Discarded { get; } = new();
        public AppSettings Settings { get; } = AppSettings.CreateDefault(Path.GetTempPath());
        public CalendarEvent? Meeting { get; set; }
        public int Opened { get; set; }
        public ConcurrentQueue<double> Positions { get; } = new();
        public ConcurrentQueue<DockEdge> Edges { get; } = new();
        public int Cancelled;
        public ConcurrentQueue<string> Copied { get; } = new();
        public int Started { get; set; }
        public int MainOpened { get; set; }
        public int SettingsOpened { get; set; }
        public ConcurrentQueue<string> Deleted { get; } = new();
        /// <summary>What opening kritzel does besides counting, for a test whose button opens a real window.</summary>
        public Action? OnOpenMain { get; set; }

        /// <summary>Most tests are about what the bar says, so they start without the quiet strip, as with the setting off.</summary>
        public World(bool alwaysVisible = false) => Settings.Dock.AlwaysVisible = alwaysVisible;

        public DockController.Actions Actions => new(
            record => { Answers.Enqueue(record); return Task.CompletedTask; },
            (directory, title) => Kept.Enqueue((directory, title)),
            directory => Discarded.Enqueue(directory),
            _ => Task.FromResult(Meeting),
            (_, _) => Task.FromResult(Meeting),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => Settings,
            (_, _, _) => { },
            () => Opened++,
            (edge, position) => { Edges.Enqueue(edge); Positions.Enqueue(position); },
            () => { Interlocked.Increment(ref Cancelled); return true; },
            text => { Copied.Enqueue(text); return Task.FromResult(true); },
            () => Started++,
            () => { MainOpened++; OnOpenMain?.Invoke(); },
            () => SettingsOpened++,
            directory => Deleted.Enqueue(directory));
    }

    [Fact]
    public void Switched_on_a_quiet_strip_stays_on_the_edge_and_opens_to_record_open_and_settings()
    {
        WindowThread.Run(() =>
        {
            var world = new World(alwaysVisible: true);
            world.Settings.Dock.VerticalPosition = 0.5;
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            Pump(dock);
            Assert.Equal(DockMode.Idle, controller.Shown.Mode);
            Assert.True(dock.IsVisible);
            Assert.False(dock.IsActive);
            Assert.True(dock.IsExcludedFromCapture);
            Assert.Equal(SideDock.IdleWidth, dock.Bar.Width, 0.5);
            Assert.Equal(SideDock.IdleHeight, dock.Bar.Height, 0.5);
            Assert.InRange(SideDock.IdleWidth, 10, 14);

            dock.HeldOverride = true;
            Until(() => controller.Shown.Expanded && !dock.Animating, dock);
            var buttons = Buttons(dock.Surface).ToArray();
            Assert.Equal(["Start recording", "Open kritzel"], buttons.Select(Name).ToArray());
            Assert.All(buttons, button => Assert.Equal(Name(button), button.ToolTip));
            Assert.True(dock.Bar.Height > SideDock.IdleHeight, "The two buttons stand one above the other.");
            Assert.True(dock.Bar.Width < 60, $"The open strip reaches {dock.Bar.Width:0} into the screen.");
            foreach (var button in buttons) button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal((1, 1), (world.Started, world.MainOpened));
            Assert.False(dock.IsActive);

            // It folds back quicker than it opened, and a recording takes over the full strip.
            dock.HeldOverride = false;
            Until(() => !controller.Shown.Expanded && Math.Abs(dock.Bar.Width - SideDock.IdleWidth) < 0.5, dock);
            // Waited for rather than timed: starting the level meters can hold
            // the window's thread for half a second, and the motion after such a
            // stall picks up where it was instead of jumping to its end.
            controller.StateChanged(Recording(paused: false));
            Until(() => Math.Abs(dock.Bar.Width - SideDock.CollapsedWidth) < 0.5, dock);
            controller.StateChanged(RecordingState.Ready);
            Until(() => Math.Abs(dock.Bar.Width - SideDock.IdleWidth) < 0.5, dock);
            Assert.Equal(DockMode.Idle, controller.Shown.Mode);

            // Still a handle to drag along the edge.
            var pointer = new Point(OffScreen.Right - 5, OffScreen.Top + 400);
            dock.PointerOverride = () => pointer;
            dock.Pressed(dock.Sign);
            pointer.Y -= 200;
            dock.PointerMoved();
            dock.Released(dock.Sign);
            Until(() => !world.Positions.IsEmpty, dock);
            Assert.Equal(0.25, Assert.Single(world.Positions), 3);

            // Switched off, it goes the way the bar went before there was a strip.
            world.Settings.Dock.AlwaysVisible = false;
            controller.SettingsChanged();
            Pump(dock);
            Assert.Equal(DockView.Hidden, controller.Shown);
            // The slide-out spring comes to rest in a little under a second.
            Until(() => !dock.IsVisible, dock);
            controller.Dispose();
        });
    }

    [Fact]
    public void The_finished_transcript_opens_by_itself_with_the_copy_button_and_stays_open_while_pointed_at()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen),
                Quick with { Done = TimeSpan.FromMilliseconds(500) });
            var dock = controller.Dock;
            controller.Processing(new ProcessingStatus(@"C:\meetings\c", "complete", "Fertig: c", false));
            controller.Notified("kritzel", "Fertig: c", NotificationKind.Information);
            Pump(dock);
            Assert.Equal(DockMode.Done, controller.Shown.Mode);
            Assert.True(controller.Shown.Expanded);
            Assert.True(dock.Bar.Width > SideDock.CollapsedWidth + 40, $"The open check is {dock.Bar.Width:0} wide.");
            // Finished transcript offers its action buttons plus a small protruding top-left overlay close badge.
            Assert.Equal(["Copy transcript", "Open recordings", "Discard", "Close"], Buttons(dock.Surface).Select(Name).ToArray());
            Assert.False(dock.Dismissable);
            Assert.True(dock.OverlayDismissable);
            Assert.False(dock.IsActive);

            // Pointed at, it outlasts its time; let go, it goes.
            dock.HeldOverride = true;
            Pump(dock, TimeSpan.FromMilliseconds(900));
            Assert.Equal(DockMode.Done, controller.Shown.Mode);
            dock.HeldOverride = false;
            Until(() => controller.Shown.Mode == DockMode.Hidden, dock);

            // Clicking the top-left overlay close badge dismisses the popup immediately without deleting the meeting.
            controller.Processing(new ProcessingStatus(@"C:\meetings\e", "complete", "Fertig: e", false));
            controller.Notified("kritzel", "Fertig: e", NotificationKind.Information);
            Pump(dock);
            Assert.Equal(DockMode.Done, controller.Shown.Mode);
            Assert.True(dock.OverlayCloseRect.Left < dock.Bar.Left && dock.OverlayCloseRect.Top < dock.Bar.Top);
            dock.OverlayCloseButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(dock);
            Assert.Equal(DockView.Hidden, controller.Shown);
            Assert.Empty(world.Deleted);

            // Discarded, the meeting goes to the Recycle Bin and the check with it.
            controller.Processing(new ProcessingStatus(@"C:\meetings\d", "complete", "Fertig: d", false));
            controller.Notified("kritzel", "Fertig: d", NotificationKind.Information);
            Pump(dock);
            var discard = Buttons(dock.Surface).Single(button => Name(button) == "Discard");
            Assert.Contains("Recycle Bin", (string)discard.ToolTip);
            discard.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Until(() => !world.Deleted.IsEmpty, dock);
            Assert.Equal(@"C:\meetings\d", Assert.Single(world.Deleted));
            Assert.Equal(DockView.Hidden, controller.Shown);
            controller.Dispose();
        });
    }

    [Fact]
    public void A_call_question_is_answered_once_whatever_is_pressed_after()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            controller.Asked(new RecordingAsk(DateTimeOffset.Now, "ms-teams.exe"));
            Pump(controller.Dock);
            Assert.Equal(DockMode.CallQuestion, controller.Shown.Mode);
            var buttons = Buttons(controller.Dock.Surface).Where(button => button.Content is string).ToArray();
            Assert.Equal(["Yes", "No"], buttons.Select(button => (string)button.Content).ToArray());

            buttons[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            buttons[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            controller.AskWithdrawn();
            Until(() => !world.Answers.IsEmpty);
            Pump(controller.Dock);

            Assert.Equal([true], world.Answers.ToArray());
            Assert.NotEqual(DockMode.CallQuestion, controller.Shown.Mode);
            controller.Dispose();
        });
    }

    [Fact]
    public void A_question_nobody_answers_takes_its_own_answer_and_a_withdrawn_one_takes_none()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            world.Settings.MeetingPrompts.StartIfUnanswered = false;
            var controller = new DockController(world.Actions, new SideDock(OffScreen), Quick);

            controller.Asked(new RecordingAsk(DateTimeOffset.Now, "zoom.exe"));
            controller.AskWithdrawn();
            Pump(controller.Dock, TimeSpan.FromMilliseconds(400));
            Assert.Empty(world.Answers);

            // The switch is read when the time runs out, not when the question came.
            controller.Asked(new RecordingAsk(DateTimeOffset.Now, "zoom.exe"));
            world.Settings.MeetingPrompts.StartIfUnanswered = true;
            Until(() => !world.Answers.IsEmpty, controller.Dock);
            Assert.Equal([true], world.Answers.ToArray());

            // A meeting nobody answers for is kept.
            controller.Finished(Finished("C:\\meetings\\a"));
            Until(() => !world.Kept.IsEmpty, controller.Dock);
            Assert.Equal("C:\\meetings\\a", Assert.Single(world.Kept).Directory);
            Assert.Equal(DockView.Hidden, controller.Shown);
            controller.Dispose();
        });
    }

    [Fact]
    public void A_meeting_takes_the_calendars_name_unless_another_was_given_and_closing_keeps_it()
    {
        WindowThread.Run(() =>
        {
            var world = new World { Meeting = new CalendarEvent("Team- und Projekt-Wochenplanung", DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now) };
            var controller = new DockController(world.Actions, new SideDock(OffScreen));

            controller.Finished(Finished("C:\\meetings\\named"));
            Pump(controller.Dock);
            var field = Visible<TextBox>(controller.Dock.Surface).Single();
            Assert.Equal("Team- und Projekt-Wochenplanung", field.Text);
            Labelled(controller.Dock, "Save").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Until(() => !world.Kept.IsEmpty);
            Assert.Equal(("C:\\meetings\\named", "Team- und Projekt-Wochenplanung"), Assert.Single(world.Kept));

            controller.Finished(Finished("C:\\meetings\\renamed"));
            Pump(controller.Dock);
            field = Visible<TextBox>(controller.Dock.Surface).Single();
            field.Text = "Mein eigener Name";
            Labelled(controller.Dock, "Save").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Until(() => world.Kept.Count == 2);
            Assert.Equal("Mein eigener Name", world.Kept.Last().Title);

            // The close button keeps; Discard is the one way to throw a meeting away.
            controller.Finished(Finished("C:\\meetings\\closed"));
            controller.Finished(Finished("C:\\meetings\\discarded"));
            Pump(controller.Dock);
            Close(controller.Dock).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(controller.Dock);
            Labelled(controller.Dock, "Discard").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Until(() => world.Kept.Count == 3 && !world.Discarded.IsEmpty);
            Assert.Equal("C:\\meetings\\closed", world.Kept.Last().Directory);
            Assert.Equal("C:\\meetings\\discarded", Assert.Single(world.Discarded));
            controller.Dispose();
        });
    }

    [Fact]
    public void The_line_under_the_buttons_runs_down_with_the_time()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen),
                Quick with { CallQuestion = TimeSpan.FromMilliseconds(900) });
            controller.Asked(new RecordingAsk(DateTimeOffset.Now, "ms-teams.exe"));
            var line = Countdown(controller.Dock);
            Assert.Equal(1, line.ScaleX);

            Pump(controller.Dock, TimeSpan.FromMilliseconds(450));

            Assert.InRange(line.ScaleX, 0.05, 0.8);
            Assert.Empty(world.Answers);
            controller.Dispose();
        });
    }

    [Fact]
    public void Quitting_takes_open_questions_away_without_answering_them()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen), Quick);
            controller.Asked(new RecordingAsk(DateTimeOffset.Now, "ms-teams.exe"));
            controller.Finished(Finished("C:\\meetings\\open"));
            controller.Dispose();
            var until = DateTime.UtcNow.AddMilliseconds(400);
            while (DateTime.UtcNow < until) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Empty(world.Answers);
            Assert.Empty(world.Kept);
        });
    }

    [Fact]
    public void News_goes_to_the_check_and_trouble_opens_the_bar()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            controller.Notified("kritzel", "Fertig: Wochenplanung", NotificationKind.Information);
            Pump(controller.Dock);
            Assert.Equal(DockMode.Done, controller.Shown.Mode);
            Assert.True(controller.Shown.Expanded);

            controller.Processing(new ProcessingStatus("C:\\meetings\\b", "transcribing", "Transkribiere…", true));
            Assert.Equal(DockMode.Processing, controller.Shown.Mode);
            controller.Notified("Ein Aufnahmegerät ist weg", "Die Aufnahme läuft mit dem Call-Ton allein weiter", NotificationKind.Warning);
            controller.Processing(new ProcessingStatus("C:\\meetings\\b", "complete", "Fertig: b", false));
            Pump(controller.Dock);
            Assert.Equal(DockMode.Notice, controller.Shown.Mode);
            Assert.True(controller.Shown.Expanded);

            Close(controller.Dock).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            controller.Notified("kritzel", "Fertig: b", NotificationKind.Information);
            Pump(controller.Dock);
            Assert.Equal(DockMode.Done, controller.Shown.Mode);
            // Open with the copy button for the transcript that was just finished.
            Assert.True(controller.Shown.Expanded);
            Assert.True(controller.Dock.Bar.Width > SideDock.CollapsedWidth);
            Assert.Single(Buttons(controller.Dock.Surface), button => Name(button) == "Copy transcript");
            controller.Dispose();
        });
    }

    [Fact]
    public void The_copy_button_puts_the_finished_sessions_transcript_md_on_the_clipboard()
    {
        var session = Directory.CreateTempSubdirectory("kritzel-copy-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(session, "transcript.md"), "# Wochenplanung\n\n**Anna** (00:01): Guten Morgen\n");
            File.WriteAllText(Path.Combine(session, "transcript.json"), "{\"segments\":[]}");
            File.WriteAllText(Path.Combine(session, "summary.md"), "# Zusammenfassung\n");
            WindowThread.Run(() =>
            {
                var world = new World();
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                // News that is not a finished transcript has nothing to copy.
                controller.Notified("kritzel", "Aufnahme gespeichert", NotificationKind.Information);
                Pump(controller.Dock);
                Assert.DoesNotContain(Buttons(controller.Dock.Surface), button => Name(button) == "Copy transcript");

                controller.Processing(new ProcessingStatus(session, "complete", "Fertig: Wochenplanung", false));
                controller.Notified("kritzel", "Fertig: Wochenplanung", NotificationKind.Information);
                Pump(controller.Dock);
                var copy = Buttons(controller.Dock.Surface).Single(button => Name(button) == "Copy transcript");
                copy.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Until(() => !world.Copied.IsEmpty, controller.Dock);
                Assert.Equal(File.ReadAllText(Path.Combine(session, "transcript.md")), Assert.Single(world.Copied));
                // For a moment the copy symbol is a check.
                Until(() => ((TextBlock)copy.Content).Text == "\uE73E", controller.Dock);
                Assert.Equal(Path.Combine(session, "transcript.md"), DockController.TranscriptFile(session));
                controller.Dispose();
            });
        }
        finally { Directory.Delete(session, true); }
    }

    /// <summary>
    /// While transcribing the bar folds to the quiet strip, even with the quiet
    /// strip switched off, and in place of the grip a thin bar fills along it in
    /// purple: upright on the side edges, lying on the bottom one. Only a
    /// pointer opens it, to a pill with a longer bar showing the same fill and
    /// a round cancel button after it, and nothing to read.
    /// </summary>
    [Fact]
    public void While_transcribing_the_quiet_strip_fills_and_opens_to_a_longer_bar_and_a_cancel_button()
    {
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            foreach (var edge in DockGeometry.Edges)
            {
                var world = new World(alwaysVisible: false);
                world.Settings.Dock.Edge = DockGeometry.Name(edge);
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                var upright = !DockGeometry.IsHorizontal(edge);
                controller.Processing(new ProcessingStatus(@"C:\meetings\a", "transcribing", "Transkribiere…", true, ProgressAt(0.4)));
                Pump(dock, TimeSpan.FromMilliseconds(600));
                Assert.True(controller.Shown.Visible);
                Assert.False(controller.Shown.Expanded);
                var (across, tall) = DockGeometry.FoldedSize(edge, quiet: true);
                Assert.Equal(across, dock.Bar.Width, 0.5);
                Assert.Equal(tall, dock.Bar.Height, 0.5);
                var folded = Assert.IsType<ProgressTrack>(dock.Sign);
                Assert.Equal(upright, folded.Upright);
                AssertFill(folded, 0.4, edge);
                // Along the strip and in its middle, clear of its rounded ends and its sides.
                var box = folded.TransformToVisual(dock.Surface).TransformBounds(new Rect(0, 0, folded.ActualWidth, folded.ActualHeight));
                var bar = dock.Bar;
                Assert.True(upright ? box.Height > box.Width : box.Width > box.Height, $"The folded bar {box} does not run along the strip on the {edge} edge.");
                var clear = upright ? new Rect(bar.Left + 3, bar.Top + 6, bar.Width - 6, bar.Height - 12) : new Rect(bar.Left + 6, bar.Top + 3, bar.Width - 12, bar.Height - 6);
                Assert.True(clear.Contains(box),
                    $"The folded bar {box} comes too close to the edge of the strip {bar} on the {edge} edge.");

                dock.HeldOverride = true;
                Until(() => controller.Shown.Expanded && !dock.Animating, dock);
                dock.UpdateLayout();
                var cancel = Assert.Single(Buttons(dock.Surface));
                Assert.Equal("Transkription abbrechen", Name(cancel));
                var open = Visible<ProgressTrack>(dock.Surface).Single(track => !ReferenceEquals(track, folded));
                Assert.Equal(upright, open.Upright);
                Assert.True((upright ? open.ActualHeight : open.ActualWidth) > (upright ? folded.ActualHeight : folded.ActualWidth));
                AssertFill(open, 0.4, edge);
                Assert.DoesNotContain(Visible<TextBlock>(dock.Surface), text => text.Text.Any(char.IsLetter));
                AssertPill(dock, edge, open, cancel);
                cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Until(() => world.Cancelled == 1, dock);

                // Pointer gone, it folds back to the strip, the window the same size throughout.
                dock.HeldOverride = false;
                Until(() => !controller.Shown.Expanded && Math.Abs(dock.Bar.Width - across) < 0.5 && Math.Abs(dock.Bar.Height - tall) < 0.5, dock);
                Assert.Equal(SideDock.Room.Width, dock.Surface.ActualWidth, 0.5);
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// The fill follows the work: it moves on smoothly when a chunk is done,
    /// never back, and is full when everything is.
    /// </summary>
    [Fact]
    public void The_fill_moves_on_with_the_work_never_back_and_is_full_when_done()
    {
        WindowThread.Run(() =>
        {
            var world = new World(alwaysVisible: false);
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            var now = TimeSpan.Zero;
            var progress = new ProcessingProgress(clock: () => now);
            progress.Begin(ProgressStep.Transcribing);
            progress.Plan(600);
            progress.Piece(0, 60);
            controller.Processing(new ProcessingStatus(@"C:\meetings\a", "transcribing", "Transkribiere…", true, progress));
            Pump(dock, TimeSpan.FromMilliseconds(300));
            Assert.Equal(0, controller.ProgressShown, 3);

            // Five chunks done at once: the fill does not jump there, it glides.
            now += TimeSpan.FromSeconds(30);
            progress.Finished(300);
            var seen = new List<double>();
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(2.5);
            while (DateTime.UtcNow < until)
            {
                dock.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                seen.Add(controller.ProgressShown);
            }
            for (var index = 1; index < seen.Count; index++) Assert.True(seen[index] >= seen[index - 1], "The fill went back.");
            Assert.Contains(seen, value => value > 0.05 && value < 0.4);
            Assert.Equal(0.425, seen[^1], 2);
            var track = Assert.IsType<ProgressTrack>(dock.Sign);
            AssertFill(track, 0.425, DockEdge.Right, 0.02);

            // Everything done: full.
            progress.Begin(ProgressStep.Summary);
            progress.Complete();
            Until(() => controller.ProgressShown > 0.999, dock);
            controller.Dispose();
        });
    }

    /// <summary>
    /// The transcription's bar at about a tenth, three fifths and nineteen
    /// twentieths, folded and pointed at, on every edge. With KRITZEL_SHOTS
    /// naming a folder the pictures are written there; in any case the fill
    /// must match the fraction and stay inside its track.
    /// </summary>
    [Fact]
    public void The_progress_bar_on_every_edge_in_pictures_when_asked()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            foreach (var edge in DockGeometry.Edges)
            foreach (var fraction in new[] { 0.10, 0.60, 0.95 })
            foreach (var hovered in new[] { false, true })
            {
                var world = new World(alwaysVisible: false);
                world.Settings.Dock.Edge = DockGeometry.Name(edge);
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                controller.Processing(new ProcessingStatus(@"C:\meetings\a", "transcribing", "Transkribiere…", true, ProgressAt(fraction)));
                dock.HeldOverride = hovered;
                Pump(dock);
                if (hovered) Until(() => controller.Shown.Expanded && !dock.Animating, dock);
                dock.Settle();
                dock.UpdateLayout();
                var tracks = Visible<ProgressTrack>(dock.Surface).ToArray();
                Assert.NotEmpty(tracks);
                foreach (var track in tracks) AssertFill(track, fraction, edge);
                if (!string.IsNullOrWhiteSpace(shots))
                    SaveOn(dock, Path.Combine(shots, $"dock-{edge.ToString().ToLowerInvariant()}-progress-{(int)Math.Round(fraction * 100):00}{(hovered ? "-hovered" : "")}.png"), edge, dark: false);
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// With meetings waiting behind the one being processed, the bar fills for
    /// the first and the open pill counts the rest under it as "+2", which
    /// goes when the last of them comes up. With KRITZEL_SHOTS naming a folder
    /// the pointed-at pill is written there on the right and the bottom edge.
    /// </summary>
    [Fact]
    public void The_progress_bar_is_the_first_in_the_queue_and_the_pill_counts_the_others()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            foreach (var edge in new[] { DockEdge.Right, DockEdge.Bottom })
            {
                var world = new World(alwaysVisible: false);
                world.Settings.Dock.Edge = DockGeometry.Name(edge);
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                var first = ProgressAt(0.4);
                controller.Processing(new ProcessingStatus(@"C:\meetings\a", "queued", "Wartet auf Verarbeitung", true));
                controller.Processing(new ProcessingStatus(@"C:\meetings\b", "queued", "Wartet auf Verarbeitung", true));
                controller.Processing(new ProcessingStatus(@"C:\meetings\c", "queued", "Wartet auf Verarbeitung", true));
                controller.Processing(new ProcessingStatus(@"C:\meetings\a", "transcribing", "Transkribiere…", true, first));
                Assert.Equal(2, controller.Waiting);
                Assert.Equal("+2 in Warteschlange", controller.WaitingText);

                dock.HeldOverride = true;
                Until(() => controller.Shown.Expanded && !dock.Animating, dock);
                dock.Settle();
                dock.UpdateLayout();
                var open = Visible<ProgressTrack>(dock.Surface).Single(track => !ReferenceEquals(track, dock.Sign));
                AssertFill(open, 0.4, edge);
                var badge = Assert.Single(Visible<TextBlock>(dock.Surface), text => text.Text.StartsWith('+'));
                Assert.Equal("+2", badge.Text);
                Assert.Equal("+2 in Warteschlange", badge.ToolTip);
                // Inside the pill, not spilling over its glass.
                var box = badge.TransformToVisual(dock.Surface).TransformBounds(new Rect(0, 0, badge.ActualWidth, badge.ActualHeight));
                var bar = dock.Bar;
                Assert.True(new Rect(bar.Left, bar.Top, bar.Width, bar.Height).Contains(box), $"The count {box} leaves the pill {bar} on the {edge} edge.");
                if (!string.IsNullOrWhiteSpace(shots))
                    SaveOn(dock, Path.Combine(shots, $"dock-{edge.ToString().ToLowerInvariant()}-progress-queue-hovered.png"), edge, dark: false);

                // The first is done: the bar is about the next, and one waits behind it.
                controller.Processing(new ProcessingStatus(@"C:\meetings\a", "complete", "Fertig: a", false));
                controller.Processing(new ProcessingStatus(@"C:\meetings\b", "transcribing", "Transkribiere…", true, ProgressAt(0.1)));
                Assert.Equal(1, controller.Waiting);
                Assert.Equal("+1 in Warteschlange", controller.WaitingText);
                controller.Processing(new ProcessingStatus(@"C:\meetings\b", "complete", "Fertig: b", false));
                controller.Processing(new ProcessingStatus(@"C:\meetings\c", "transcribing", "Transkribiere…", true, ProgressAt(0.1)));
                Assert.Equal(0, controller.Waiting);
                Assert.Null(controller.WaitingText);
                controller.Dispose();
            }
        });
    }

    /// <summary>A session's progress standing at <paramref name="fraction"/>, by the same steps the coordinator reports, on a clock that stands still.</summary>
    private static ProcessingProgress ProgressAt(double fraction)
    {
        var now = TimeSpan.Zero;
        var progress = new ProcessingProgress(clock: () => now);
        progress.Begin(ProgressStep.Transcribing);
        progress.Plan(1000);
        var transcribed = Math.Min(1, fraction / 0.85) * 1000;
        progress.Piece(0, transcribed);
        now += TimeSpan.FromSeconds(1);
        progress.Finished(transcribed);
        if (fraction > 0.90)
        {
            // Into the summary, by as long as it takes to creep to the fraction.
            var expected = TimeSpan.FromSeconds(100);
            progress.Begin(ProgressStep.Summary, expected);
            var inner = (fraction - 0.90) / 0.08;
            now += TimeSpan.FromSeconds(-expected.TotalSeconds / 2 * Math.Log(1 - inner / ProcessingProgress.StepCap));
        }
        Assert.Equal(fraction, progress.Fraction, 3);
        return progress;
    }

    /// <summary>The purple part is as long as the fraction says, starts at the bar's beginning, and stays inside the bar.</summary>
    private static void AssertFill(ProgressTrack track, double fraction, DockEdge edge, double tolerance = 0.01)
    {
        var length = track.Upright ? track.ActualHeight : track.ActualWidth;
        var filled = track.FilledRect;
        Assert.False(filled.IsEmpty);
        var along = track.Upright ? filled.Height : filled.Width;
        // A fill shorter than the bar is thick is drawn as a round dot of that size.
        var thickness = track.Upright ? track.ActualWidth : track.ActualHeight;
        var expected = Math.Max(fraction, thickness / length);
        Assert.InRange(along / length, expected - tolerance, expected + tolerance);
        Assert.True(new Rect(0, 0, track.ActualWidth, track.ActualHeight).Contains(filled), $"The fill {filled} leaves its bar on the {edge} edge.");
        // Upright it rises from the bottom; lying it grows from the left.
        Assert.Equal(track.Upright ? track.ActualHeight : filled.Width, track.Upright ? filled.Bottom : filled.Right, 0.01);
    }

    /// <summary>
    /// The recording is a pill: folded the meter alone, pointed at the same pill
    /// only longer, with the meter on top and round pause and stop buttons under
    /// it, and no name and no time. It grows along its edge, never into the
    /// screen; on the bottom edge it lies on its side.
    /// </summary>
    [Fact]
    public void The_recording_is_a_pill_that_grows_along_its_edge_to_the_meter_pause_and_stop()
    {
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            foreach (var edge in DockGeometry.Edges)
            {
                var world = new World { Meeting = new CalendarEvent("[intern] Website & Webshop: Stand-up Extended – Quartalsplanung", Today(9, 0), Today(10, 0)) };
                world.Settings.Dock.Edge = DockGeometry.Name(edge);
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                controller.StateChanged(Recording(paused: false));
                Pump(dock, TimeSpan.FromMilliseconds(600));
                var lying = DockGeometry.IsHorizontal(edge);
                var folded = dock.Bar;
                var (across, tall) = DockGeometry.FoldedSize(edge, quiet: false);
                Assert.Equal(across, folded.Width, 0.5);
                Assert.Equal(tall, folded.Height, 0.5);
                Assert.Equal(DockGeometry.StripThickness / 2, dock.CornerRadius, 0.01);

                dock.HeldOverride = true;
                Until(() => controller.Shown.Expanded && !dock.Animating, dock);
                dock.UpdateLayout();
                var open = dock.Bar;
                // As thick as folded, and longer along the edge.
                Assert.Equal(lying ? folded.Height : folded.Width, lying ? open.Height : open.Width, 0.5);
                Assert.True((lying ? open.Width : open.Height) > (lying ? folded.Width : folded.Height) + 30, $"The open pill on the {edge} edge is {open.Size}.");
                var buttons = Buttons(dock.Surface).ToArray();
                Assert.Equal(["Pause", "Stopp"], buttons.Select(Name).ToArray());
                Assert.DoesNotContain(Visible<TextBlock>(dock.Surface), text => text.Text.Any(char.IsLetterOrDigit));
                AssertPill(dock, edge, controller.WordBars, buttons);

                dock.HeldOverride = false;
                Until(() => !controller.Shown.Expanded && !dock.Animating, dock);
                Assert.Equal(folded, dock.Bar);
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// Only the recording of a call the bar detected wears the purple line; one
    /// started by hand has none, and neither has anything that is not a recording.
    /// </summary>
    [Fact]
    public void Only_a_recorded_call_has_the_purple_line()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            controller.StateChanged(Recording(paused: false));
            Pump(dock);
            Assert.Equal(DockController.CallPurple, dock.SurfaceOutline);
            controller.StateChanged(Recording(paused: true));
            Pump(dock);
            Assert.Equal(DockController.CallPurple, dock.SurfaceOutline);
            controller.StateChanged(RecordingState.Ready);
            controller.StateChanged(Recording(paused: false) with { Trigger = SessionTrigger.Manual });
            Pump(dock);
            Assert.Null(dock.SurfaceOutline);
            controller.StateChanged(RecordingState.Ready);
            controller.Processing(new ProcessingStatus(@"C:\meetings\a", "transcribing", "Transkribiere…", true));
            Pump(dock);
            Assert.Null(dock.SurfaceOutline);
            controller.Dispose();
        });
    }

    /// <summary>
    /// What is on top stands first along the pill and the buttons follow in
    /// order, each round and inside the glass, the last one in the pill's far end.
    /// </summary>
    private static void AssertPill(SideDock dock, DockEdge edge, FrameworkElement top, params Button[] buttons)
    {
        var lying = DockGeometry.IsHorizontal(edge);
        var bar = dock.Bar;
        Rect Box(FrameworkElement element) => element.TransformToVisual(dock.Surface).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var previous = Box(top);
        Assert.True(bar.Contains(previous), $"The pill's top {previous} is outside the glass {bar} on the {edge} edge.");
        // A meter on top keeps clear of the pill's sides, so its bars never look cut off by the glass.
        if (top is SoundBars)
            Assert.True(lying ? previous.Top - bar.Top >= 6 && bar.Bottom - previous.Bottom >= 6 : previous.Left - bar.Left >= 6 && bar.Right - previous.Right >= 6,
                $"The meter {previous} comes closer than 6 pixels to the sides of the glass {bar} on the {edge} edge.");
        foreach (var button in buttons)
        {
            var box = Box(button);
            Assert.Equal(box.Width, box.Height, 0.5);
            Assert.True(bar.Contains(box), $"{Name(button)} {box} is outside the glass {bar} on the {edge} edge.");
            Assert.True(lying ? box.Left >= previous.Right - 0.5 : box.Top >= previous.Bottom - 0.5, $"{Name(button)} {box} does not follow {previous} on the {edge} edge.");
            // Centred across the pill.
            Assert.Equal(lying ? bar.Top + bar.Height / 2 : bar.Left + bar.Width / 2, lying ? box.Top + box.Height / 2 : box.Left + box.Width / 2, 0.75);
            previous = box;
        }
        Assert.True(lying ? bar.Right - previous.Right < 6 : bar.Bottom - previous.Bottom < 6, $"The last button {previous} is not in the far end of the glass {bar} on the {edge} edge.");
    }

    /// <summary>
    /// A press on the bar and a move of four pixels or more drags it along the
    /// edge, and the new height is kept; a press that hardly moves is a click.
    /// The pointer is played by the test, and the press, moves and release go
    /// to the methods the window's mouse events call.
    /// </summary>
    [Fact]
    public void Dragging_moves_the_bar_along_the_edge_and_a_press_that_does_not_move_is_a_click()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            world.Settings.Dock.VerticalPosition = 0.5;
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            controller.Notified("kritzel", "Fertig", NotificationKind.Information);
            Pump(dock);
            Assert.Equal(OffScreen.Top + OffScreen.Height / 2, dock.Placement.Top + dock.Placement.Height / 2, 0.5);
            Assert.Equal(OffScreen.Right, dock.Placement.Right, 0.5);

            var pointer = new Point(OffScreen.Right - 10, OffScreen.Top + 400);
            dock.PointerOverride = () => pointer;
            var sign = dock.Sign!;
            dock.Pressed(sign);
            pointer.Y += 3;
            dock.PointerMoved();
            dock.Released(sign);
            Pump(dock);
            Assert.Equal(1, world.Opened);
            Assert.Empty(world.Positions);

            controller.Notified("kritzel", "Fertig", NotificationKind.Information);
            Pump(dock);
            sign = dock.Sign!;
            dock.Pressed(sign);
            pointer.Y -= 200;
            dock.PointerMoved();
            dock.Released(sign);
            Until(() => !world.Positions.IsEmpty, dock);
            Assert.Equal(1, world.Opened);
            Assert.Equal(0.25, Assert.Single(world.Positions), 3);
            Assert.Equal(OffScreen.Top + 200, dock.Placement.Top + dock.Placement.Height / 2, 0.5);
            Assert.Equal(OffScreen.Right, dock.Placement.Right, 0.5);

            // Past the top it stops at the top, the gap short of the corner and the gap off the edge.
            dock.Pressed(sign);
            pointer.Y -= 2000;
            dock.PointerMoved();
            dock.Released(sign);
            Until(() => world.Positions.Count == 2, dock);
            Assert.Equal(OffScreen.Top + DockGeometry.Gap, Screen(dock).Top, 0.5);
            Until(() => !dock.Animating, dock);
            Assert.True(Math.Abs(OffEdge(dock, DockEdge.Right) - DockGeometry.Gap) < 0.5, $"The glass {Screen(dock)} stands {OffEdge(dock, DockEdge.Right):0.0} off the right edge of {OffScreen}.");
            // And the window really stands where that puts it: flush on the edge, the glass inside it.
            var bounds = WindowBounds(dock);
            var scale = VisualTreeHelper.GetDpi(dock);
            Assert.Equal(dock.Placement.Top * scale.DpiScaleY, bounds.Top, 1.5);
            Assert.Equal((OffScreen.Top + DockGeometry.Gap - dock.Bar.Top) * scale.DpiScaleY, bounds.Top, 1.5);
            Assert.Equal(OffScreen.Right * scale.DpiScaleX, bounds.Right, 1.5);
            controller.Dispose();
        });
    }

    /// <summary>A bar docked to this edge from the start, as the settings file says, standing as a recording strip.</summary>
    private static (World World, DockController Controller, SideDock Dock) Docked(DockEdge edge, bool quiet = false, double position = 0.5)
    {
        var world = new World(alwaysVisible: quiet);
        world.Settings.Dock.Edge = DockGeometry.Name(edge);
        world.Settings.Dock.VerticalPosition = position;
        var controller = new DockController(world.Actions, new SideDock(OffScreen));
        var dock = controller.Dock;
        if (!quiet) controller.StateChanged(Recording(paused: false));
        Pump(dock, TimeSpan.FromMilliseconds(500));
        return (world, controller, dock);
    }

    /// <summary>Presses the bar in its middle and pulls it far enough from its edge to come off it; the pointer and button are the test's.</summary>
    private static void PullOff(SideDock dock, DockEdge edge, ref Point pointer, bool[] button)
    {
        pointer = Middle(dock);
        button[0] = true;
        dock.Pressed(dock.Sign);
        var inward = DockGeometry.Inward(edge);
        pointer = new Point(pointer.X + inward.X * 90, pointer.Y + inward.Y * 90);
        dock.PointerMoved();
    }

    private static Rect Screen(SideDock dock) => new(dock.Placement.Left + dock.Bar.Left, dock.Placement.Top + dock.Bar.Top, dock.Bar.Width, dock.Bar.Height);

    /// <summary>How far the glass stands off its edge of the work area, on the screen.</summary>
    private static double OffEdge(SideDock dock, DockEdge edge)
    {
        var glass = Screen(dock);
        return edge switch
        {
            DockEdge.Left => glass.Left - OffScreen.Left,
            DockEdge.Bottom => OffScreen.Bottom - glass.Bottom,
            _ => OffScreen.Right - glass.Right,
        };
    }

    /// <summary>
    /// The window flush on its edge and the glass in it floating the gap off
    /// that edge, every corner of it rounded: one radius serves all four, and
    /// it is the panel's, or as round as a strip thinner than twice that is thin.
    /// </summary>
    private static void AssertFloats(SideDock dock, DockEdge edge, string what, double roundest = DockSurface.Radius)
    {
        switch (edge)
        {
            case DockEdge.Left: Assert.Equal(OffScreen.Left, dock.Placement.Left, 0.5); break;
            case DockEdge.Right: Assert.Equal(OffScreen.Right, dock.Placement.Right, 0.5); break;
            default: Assert.Equal(OffScreen.Bottom, dock.Placement.Bottom, 0.5); break;
        }
        var off = OffEdge(dock, edge);
        Assert.True(Math.Abs(off - DockGeometry.Gap) < 0.5, $"The {what} stands {off:0.0} off its edge, not {DockGeometry.Gap}.");
        var thinner = Math.Min(dock.Bar.Width, dock.Bar.Height);
        Assert.True(dock.CornerRadius >= Math.Min(roundest, thinner / 2) - 0.01, $"The corners of the {what} are rounded by only {dock.CornerRadius:0.0}.");
    }

    [Fact]
    public void Pulling_the_bar_away_shows_the_whole_edges_and_a_drop_on_one_docks_it_there()
    {
        WindowThread.Run(() =>
        {
            // Where each drop goes, and the share along the edge it is dropped at.
            foreach (var (target, drop, share) in new[]
            {
                (DockEdge.Left, new Point(OffScreen.Left + 6, OffScreen.Top + 200), 0.25),
                (DockEdge.Bottom, new Point(OffScreen.Left + 900, OffScreen.Bottom - 8), 0.75),
                (DockEdge.Right, new Point(OffScreen.Right - 7, OffScreen.Top + 600), 0.75),
            })
            {
                var (world, controller, dock) = Docked(DockEdge.Right);
                var pointer = new Point();
                var button = new bool[1];
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => button[0];
                Assert.Null(dock.Zones);

                // Pulled inward off the right edge: the three whole edges appear.
                PullOff(dock, DockEdge.Right, ref pointer, button);
                Until(() => dock.Detached && dock.Zones is { Visible: true }, dock);
                Until(() => DockGeometry.Edges.All(edge => dock.Zones!.Strip(edge).Level > 0.95), dock);
                var zones = dock.Zones!;
                Assert.Equal(new Rect(OffScreen.Left, OffScreen.Top, DockGeometry.ZoneThickness, OffScreen.Height), zones.Strip(DockEdge.Left).Bounds);
                Assert.Equal(new Rect(OffScreen.Right - DockGeometry.ZoneThickness, OffScreen.Top, DockGeometry.ZoneThickness, OffScreen.Height), zones.Strip(DockEdge.Right).Bounds);
                Assert.Equal(new Rect(OffScreen.Left, OffScreen.Bottom - DockGeometry.ZoneThickness, OffScreen.Width, DockGeometry.ZoneThickness), zones.Strip(DockEdge.Bottom).Bounds);
                foreach (var edge in DockGeometry.Edges)
                {
                    var strip = zones.Strip(edge);
                    Assert.True(strip.IsExcludedFromCapture, $"The {edge} zone is in screen captures.");
                    Assert.False(strip.IsActive);
                    Assert.Equal(0, strip.Heat, 2);
                }
                Assert.False(dock.IsActive);
                Assert.True(dock.Detached && dock.Floating);
                Assert.Empty(world.Edges);

                // Carried over a zone, that one lights up and the others stay dim.
                pointer = drop;
                dock.PointerMoved();
                Until(() => zones.Strip(target).Heat > 0.95 && DockGeometry.Edges.Where(edge => edge != target).All(edge => zones.Strip(edge).Heat < 0.05), dock);
                Assert.Equal(target, zones.Hot);

                // The bar itself follows the pointer, off its edge and rounded all round.
                Until(() => Math.Abs(Screen(dock).Left + Screen(dock).Width / 2 - drop.X) < 1 && Math.Abs(Screen(dock).Top + Screen(dock).Height / 2 - drop.Y) < 1, dock);

                button[0] = false;
                dock.Released(null);
                Until(() => world.Edges.Count == 1, dock);
                Assert.Equal(target, Assert.Single(world.Edges));
                Assert.Equal(share, Assert.Single(world.Positions), 2);
                Until(() => !dock.Floating && !dock.Animating, dock);
                Until(() => !zones.Visible && !zones.Strip(DockEdge.Left).IsVisible && !zones.Strip(DockEdge.Bottom).IsVisible && !zones.Strip(DockEdge.Right).IsVisible, dock);

                // Docked: the folded strip the gap off its edge and round all round, upright or lying down.
                Assert.Equal(target, dock.Edge);
                var lying = target == DockEdge.Bottom;
                Assert.Equal(lying ? SideDock.CollapsedHeight : SideDock.CollapsedWidth, dock.Bar.Width, 0.5);
                Assert.Equal(lying ? SideDock.CollapsedWidth : SideDock.CollapsedHeight, dock.Bar.Height, 0.5);
                AssertFloats(dock, target, $"bar dropped on the {target} edge");
                var middle = lying ? dock.Placement.Left + dock.Placement.Width / 2 : dock.Placement.Top + dock.Placement.Height / 2;
                Assert.Equal(lying ? OffScreen.Left + share * OffScreen.Width : OffScreen.Top + share * OffScreen.Height, middle, 1.5);
                // Its meter lies the way the strip does.
                Assert.Equal(lying ? System.Windows.Controls.Orientation.Horizontal : System.Windows.Controls.Orientation.Vertical, controller.SignBars.Orientation);
                // And it is the window really standing there.
                var bounds = WindowBounds(dock);
                var scale = VisualTreeHelper.GetDpi(dock);
                Assert.Equal(dock.Placement.Left * scale.DpiScaleX, bounds.Left, 1.5);
                Assert.Equal(dock.Placement.Top * scale.DpiScaleY, bounds.Top, 1.5);
                Assert.False(dock.IsActive);
                Assert.True(dock.IsExcludedFromCapture);
                controller.Dispose();
            }
        });
    }

    [Fact]
    public void A_drop_that_misses_every_zone_snaps_to_the_nearest_edge()
    {
        WindowThread.Run(() =>
        {
            foreach (var (nearest, drop, share) in new[]
            {
                (DockEdge.Left, new Point(OffScreen.Left + 300, OffScreen.Top + 400), 0.5),
                (DockEdge.Bottom, new Point(OffScreen.Left + 400, OffScreen.Bottom - 120), 1.0 / 3),
                (DockEdge.Right, new Point(OffScreen.Right - 200, OffScreen.Top + 100), 0.125),
            })
            {
                var (world, controller, dock) = Docked(DockEdge.Right);
                var pointer = new Point();
                var button = new bool[1];
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => button[0];
                PullOff(dock, DockEdge.Right, ref pointer, button);
                Until(() => dock.Detached, dock);
                pointer = drop;
                dock.PointerMoved();
                Pump(dock, TimeSpan.FromMilliseconds(300));
                // Over no zone nothing is lit.
                Assert.Null(dock.Zones!.Hot);
                Assert.All(DockGeometry.Edges, edge => Assert.True(dock.Zones.Strip(edge).Heat < 0.05));
                button[0] = false;
                dock.Released(null);
                Until(() => world.Edges.Count == 1, dock);
                Assert.Equal(nearest, Assert.Single(world.Edges));
                Assert.Equal(share, Assert.Single(world.Positions), 2);
                Until(() => !dock.Floating, dock);
                Assert.Equal(nearest, dock.Edge);
                controller.Dispose();
            }
        });
    }

    [Fact]
    public void Esc_or_a_lost_capture_while_carried_puts_the_bar_back_and_saves_nothing()
    {
        WindowThread.Run(() =>
        {
            foreach (var viaEscape in new[] { true, false })
            {
                var (world, controller, dock) = Docked(DockEdge.Right, position: 0.4);
                var pointer = new Point();
                var button = new bool[1];
                var escape = false;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => button[0];
                dock.EscapeOverride = () => escape;
                var before = dock.Placement;
                PullOff(dock, DockEdge.Right, ref pointer, button);
                pointer = new Point(OffScreen.Left + 5, OffScreen.Top + 300);
                dock.PointerMoved();
                Until(() => dock.Detached && dock.Zones is { Visible: true } && dock.Placement.Left < OffScreen.Left + 100, dock);

                // The button is still down: nothing but the cancel can end this.
                if (viaEscape) escape = true;
                else ((Panel)dock.Surface).Children.OfType<Grid>().Last()
                    .RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.LostMouseCaptureEvent });
                Until(() => !dock.Detached, dock);
                escape = false;
                Until(() => !dock.Floating && dock.Zones is { Visible: false }, dock);
                Until(() => !dock.Zones!.Strip(DockEdge.Left).IsVisible, dock);

                Assert.Equal(DockEdge.Right, dock.Edge);
                Assert.Equal(before.Left, dock.Placement.Left, 0.5);
                Assert.Equal(before.Top, dock.Placement.Top, 0.5);
                Pump(dock, TimeSpan.FromMilliseconds(300));
                Assert.Empty(world.Edges);
                Assert.Empty(world.Positions);
                // The still-held button, and the release after it, do nothing more.
                pointer = new Point(OffScreen.Left + 9, OffScreen.Top + 100);
                dock.PointerMoved();
                button[0] = false;
                Assert.False(dock.Released(null));
                Pump(dock, TimeSpan.FromMilliseconds(200));
                Assert.Empty(world.Edges);
                Assert.Equal(before.Left, dock.Placement.Left, 0.5);
                controller.Dispose();
            }
        });
    }

    [Fact]
    public void A_drag_along_the_edge_still_slides_the_bar_on_every_edge_and_never_detaches_it()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            {
                var (world, controller, dock) = Docked(edge);
                var pointer = Middle(dock);
                dock.PointerOverride = () => pointer;
                dock.Pressed(dock.Sign);
                var along = DockGeometry.IsHorizontal(edge) ? new Point(-300, 0) : new Point(0, -200);
                pointer = new Point(pointer.X + along.X, pointer.Y + along.Y);
                dock.PointerMoved();
                dock.Released(dock.Sign);
                Until(() => !world.Positions.IsEmpty, dock);
                Assert.False(dock.Detached);
                Assert.Null(dock.Zones);
                Assert.Equal(edge, Assert.Single(world.Edges));
                Assert.Equal(DockGeometry.IsHorizontal(edge) ? 0.25 : 0.25, Assert.Single(world.Positions), 2);
                controller.Dispose();
            }
        });
    }

    [Fact]
    public void The_quiet_strips_buttons_run_record_first_and_open_inward_on_every_edge()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            {
                var (_, controller, dock) = Docked(edge, quiet: true);
                var (across, tall) = DockGeometry.FoldedSize(edge, quiet: true);
                Assert.Equal(across, dock.Bar.Width, 0.5);
                Assert.Equal(tall, dock.Bar.Height, 0.5);
                dock.HeldOverride = true;
                Until(() => controller.Shown.Expanded && !dock.Animating, dock);
                var buttons = Buttons(dock.Surface).ToArray();
                Assert.Equal(["Start recording", "Open kritzel"], buttons.Select(Name).ToArray());
                var first = buttons[0].TransformToVisual(dock.Surface).TransformBounds(new Rect(0, 0, buttons[0].ActualWidth, buttons[0].ActualHeight));
                var second = buttons[1].TransformToVisual(dock.Surface).TransformBounds(new Rect(0, 0, buttons[1].ActualWidth, buttons[1].ActualHeight));
                if (edge == DockEdge.Bottom)
                {
                    Assert.True(first.Right <= second.Left, "Record is on the left on the bottom edge.");
                    Assert.Equal(first.Top, second.Top, 1);
                }
                else
                {
                    Assert.True(first.Bottom <= second.Top, "Record is on top on a side edge.");
                    Assert.Equal(first.Left, second.Left, 1);
                }
                // Opened inward: still the gap off its own edge, grown the other way.
                AssertFloats(dock, edge, $"open quiet strip on the {edge} edge", SideDock.QuietOpenRadius);
                Assert.True((DockGeometry.IsHorizontal(edge) ? dock.Bar.Height : dock.Bar.Width) > 20);
                Assert.True(OffScreen.Contains(Screen(dock)), $"The open strip {Screen(dock)} runs off the area on the {edge} edge.");
                controller.Dispose();
            }
        });
    }

    [Fact]
    public void Pointing_away_folds_the_bar_back_on_every_edge()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            foreach (var quiet in new[] { true, false })
            {
                var (world, controller, dock) = Docked(edge, quiet);
                var away = new Point(OffScreen.Left + 400, OffScreen.Top + 300);
                var pointer = away;
                var down = false;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => down;
                var (across, tall) = DockGeometry.FoldedSize(edge, quiet);
                var what = $"{(quiet ? "quiet" : "recording")} strip on the {edge} edge";

                void Opens()
                {
                    pointer = Middle(dock);
                    Until(() => dock.Expanded, dock);
                }

                void Folds(string after)
                {
                    var left = DateTime.UtcNow;
                    Until(() => !dock.Expanded && !dock.Held, dock);
                    var took = DateTime.UtcNow - left;
                    Assert.True(took < TimeSpan.FromMilliseconds(300), $"The {what} took {took.TotalMilliseconds:0} ms to let go after {after}.");
                    Until(() => Math.Abs(dock.Bar.Width - across) < 0.5 && Math.Abs(dock.Bar.Height - tall) < 0.5, dock);
                }

                Opens();
                pointer = away;
                Folds("the pointer left");
                for (var visit = 0; visit < 2; visit++)
                {
                    Pump(dock, TimeSpan.FromMilliseconds(500));
                    Opens();
                    pointer = away;
                    Folds($"a teleport on visit {visit + 1}");
                }

                // Held with the button, then released elsewhere without a release reaching the bar.
                Opens();
                down = true;
                dock.Pressed(dock.Words);
                pointer = away;
                Pump(dock, TimeSpan.FromMilliseconds(200));
                Assert.True(dock.Expanded, $"The {what} folded under a held press.");
                down = false;
                Folds("a press released elsewhere");

                // The capture lost mid-press.
                Opens();
                down = true;
                dock.Pressed(dock.Words);
                pointer = away;
                ((Panel)dock.Surface).Children.OfType<Grid>().Last()
                    .RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.LostMouseCaptureEvent });
                Folds("the mouse capture was lost");
                down = false;

                // The pointer gone while carried is no reason for it to open afterwards: a drop leaves it folded.
                pointer = Middle(dock);
                down = true;
                dock.Pressed(dock.Sign ?? dock.Words);
                var inward = DockGeometry.Inward(edge);
                pointer = new Point(pointer.X + inward.X * 90, pointer.Y + inward.Y * 90);
                dock.PointerMoved();
                Until(() => dock.Detached, dock);
                down = false;
                dock.Released(null);
                Until(() => !dock.Floating, dock);
                // The drop may have docked it to another edge, whose folded strip has the other shape.
                (across, tall) = DockGeometry.FoldedSize(dock.Edge, quiet);
                pointer = away;
                Folds("a drop");
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// However the pointer leaves, the bar folds back within the close delay:
    /// the quiet strip with its grip line and the recording strip alike. The
    /// pointer and the mouse button are played by the test and never reach WPF,
    /// so every sequence here is also the case of a window that lost the pointer
    /// without a MouseLeave and a press whose release never came, which the bar
    /// has to notice by looking for itself.
    /// </summary>
    [Fact]
    public void Pointing_away_always_folds_the_bar_back_however_the_pointer_left()
    {
        WindowThread.Run(() =>
        {
            foreach (var quiet in new[] { true, false })
            {
                var world = new World(alwaysVisible: quiet);
                world.Settings.Dock.VerticalPosition = 0.5;
                Window? opened = null;
                world.OnOpenMain = () =>
                {
                    opened = new Window { Width = 300, Height = 200, Left = OffScreen.Left + 100, Top = OffScreen.Top + 100, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
                    opened.Show();
                };
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                if (!quiet) controller.StateChanged(Recording(paused: false));
                Pump(dock, TimeSpan.FromMilliseconds(400));
                var folded = quiet ? SideDock.IdleWidth : SideDock.CollapsedWidth;
                var away = new Point(OffScreen.Left + 50, OffScreen.Top + 50);
                var pointer = away;
                var down = false;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => down;
                var what = quiet ? "quiet strip" : "recording strip";

                void Opens()
                {
                    pointer = Middle(dock);
                    Until(() => dock.Expanded, dock);
                }

                void Folds(string after)
                {
                    var left = DateTime.UtcNow;
                    Until(() => !dock.Expanded && !dock.Held, dock);
                    var took = DateTime.UtcNow - left;
                    // The close delay is 60 ms; a frame or two of slack around it.
                    Assert.True(took < TimeSpan.FromMilliseconds(300), $"The {what} took {took.TotalMilliseconds:0} ms to let go after {after}.");
                    Until(() => Math.Abs(dock.Bar.Width - folded) < 0.5, dock);
                }

                Opens();
                pointer = away;
                Folds("the pointer left");

                // Teleported on and off, as the pointer reaches the screen's edge
                // with a flick or a test moves it, with the bar left alone long
                // enough between for the quiet strip's slow looks to take over.
                for (var visit = 0; visit < 3; visit++)
                {
                    Pump(dock, TimeSpan.FromMilliseconds(700));
                    var arrived = DateTime.UtcNow;
                    Opens();
                    var took = DateTime.UtcNow - arrived;
                    Assert.True(took < TimeSpan.FromMilliseconds(600), $"The {what} took {took.TotalMilliseconds:0} ms to open on visit {visit + 1}.");
                    pointer = away;
                    Folds($"a teleport off the glass on visit {visit + 1}");
                }

                // Pressed and moved off with the button held, the bar stays, as a
                // drag would; the button found up without a release folds it.
                Opens();
                down = true;
                dock.Pressed(dock.Words);
                pointer = away;
                Pump(dock, TimeSpan.FromMilliseconds(200));
                Assert.True(dock.Expanded, $"The {what} folded under a held press.");
                down = false;
                Folds("a press released elsewhere");

                // The capture taken away mid-press, the button still down as far
                // as Windows knows: a dialog, say, that took the mouse.
                Opens();
                down = true;
                dock.Pressed(dock.Words);
                pointer = away;
                ((Panel)dock.Surface).Children.OfType<Grid>().Last()
                    .RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = System.Windows.Input.Mouse.LostMouseCaptureEvent });
                Folds("the mouse capture was lost");
                down = false;

                // In and out faster than it opens or folds, ending outside.
                for (var flick = 0; flick < 12; flick++)
                {
                    pointer = flick % 2 == 0 ? Middle(dock) : away;
                    Pump(dock, TimeSpan.FromMilliseconds(flick % 3 == 0 ? 120 : 25));
                }
                pointer = away;
                Folds("quick hovers in and out");

                // A button that opens a window over everything else.
                if (quiet)
                {
                    Opens();
                    // Its buttons are there once the words have faded in.
                    Pump(dock, TimeSpan.FromMilliseconds(400));
                    Named(dock.Surface, "Open kritzel").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.NotNull(opened);
                    pointer = away;
                    Folds("a button opened a window");
                    opened!.Close();
                }

                // Pressed, dragged along the edge and let go off the glass.
                Opens();
                down = true;
                dock.Pressed(dock.Words);
                pointer.Y -= 100;
                dock.PointerMoved();
                pointer = away;
                down = false;
                dock.Released(null);
                Until(() => !world.Positions.IsEmpty, dock);
                Folds("a drag let go off the glass");
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// A hover in and out is one motion each way and nothing else: the glass
    /// only grows while it opens and only shrinks while it folds, by no more in
    /// a frame than its spring can cover in that time; Windows is not asked to
    /// move or resize the window, which is what made the strip blink at the end
    /// of every fold; the content is not rebuilt; and a bar that has folded
    /// stays folded while the pointer stays away.
    /// </summary>
    [Fact]
    public void A_hover_opens_and_folds_the_glass_in_one_motion_each_and_leaves_the_window_alone()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            foreach (var quiet in new[] { true, false })
            {
                var (_, controller, dock) = Docked(edge, quiet);
                var what = $"{(quiet ? "quiet" : "recording")} strip on the {edge} edge";
                var away = new Point(OffScreen.Left + 400, OffScreen.Top + 300);
                var pointer = away;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => false;
                var (across, tall) = DockGeometry.FoldedSize(edge, quiet);
                var native = WindowBounds(dock);
                for (var visit = 0; visit < 2; visit++)
                {
                    var events = new List<DockEvent>();
                    dock.Traced = events.Add;
                    pointer = Middle(dock);
                    Until(() => dock.Expanded, dock);
                    Pump(dock, TimeSpan.FromMilliseconds(600));
                    var open = dock.Bar;
                    pointer = away;
                    Until(() => !dock.Expanded, dock);
                    // Long enough for the fold to come to rest and for a bar that would open again to do it.
                    Pump(dock, TimeSpan.FromMilliseconds(900));
                    dock.Traced = null;

                    Assert.DoesNotContain(events, happened => happened.Kind == DockEventKind.Content);
                    Assert.DoesNotContain(events, happened => happened.Kind == DockEventKind.Window);
                    Assert.Equal(native, WindowBounds(dock));
                    Assert.Single(events, happened => happened.Kind == DockEventKind.Opened);
                    Assert.Single(events, happened => happened.Kind == DockEventKind.Folded);
                    var opened = events.FindIndex(happened => happened.Kind == DockEventKind.Opened);
                    var folded = events.FindIndex(happened => happened.Kind == DockEventKind.Folded);
                    Assert.True(opened < folded, $"The {what} folded before it opened.");
                    Assert.True(events[^1].At - events[folded].At > TimeSpan.FromMilliseconds(500), "The trace ends too soon after the fold to show the bar stayed folded.");

                    OneMotion(events.Take(folded), DockEventKind.Opened, new Size(across, tall), open.Size, DockMotion.OpenResponse, $"the {what} opening");
                    OneMotion(events.Skip(folded), DockEventKind.Folded, open.Size, new Size(across, tall), DockMotion.FoldResponse, $"the {what} folding");
                    // The gap off the screen's edge on every frame, wherever the glass is on its way: it grows inward from there.
                    Assert.All(events.Where(happened => happened.Kind == DockEventKind.Frame), frame =>
                    {
                        var off = edge switch
                        {
                            DockEdge.Left => frame.Bar.Left,
                            DockEdge.Bottom => dock.Surface.ActualHeight - frame.Bar.Bottom,
                            _ => dock.Surface.ActualWidth - frame.Bar.Right,
                        };
                        Assert.True(Math.Abs(off - DockGeometry.Gap) < 0.01, $"The {what} stood {off:0.00} off its edge at {frame.At.TotalMilliseconds:0} ms.");
                    });
                }
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// The frames from the event of <paramref name="kind"/> on take the glass
    /// from one size to the other without ever turning back, without a step
    /// larger than the spring's fastest for the time the frame stands for, and
    /// leave it exactly at the size it was headed to.
    /// </summary>
    private static void OneMotion(IEnumerable<DockEvent> events, DockEventKind kind, Size from, Size to, double response, string what)
    {
        var after = events.SkipWhile(happened => happened.Kind != kind).ToArray();
        var began = after[0];
        var frames = after.Where(happened => happened.Kind == DockEventKind.Frame).ToArray();
        Assert.NotEmpty(frames);
        // A critically damped spring from rest is at its fastest 1/ω in, at ω/e of the way per second.
        var omega = 2 * Math.PI / response;
        var previous = (began.At, Width: from.Width, Height: from.Height);
        foreach (var frame in frames)
        {
            // The frame stands for the time the springs were stepped by, which after a stalled frame is two of the screen's; the motion is held to the spring, the stall is the machine's.
            var seconds = frame.Stepped.TotalSeconds + 0.001;
            foreach (var (name, was, now, start, end) in new[] { ("width", previous.Width, frame.Width, from.Width, to.Width), ("height", previous.Height, frame.Height, from.Height, to.Height) })
            {
                var way = Math.Sign(end - start);
                var moved = (now - was) * way;
                Assert.True(moved > -0.01, $"The {name} of {what} turned back from {was:0.00} to {now:0.00} at {frame.At.TotalMilliseconds:0} ms.");
                var most = Math.Abs(end - start) * omega / Math.E * seconds + 0.5;
                Assert.True(moved <= most, $"The {name} of {what} jumped from {was:0.00} to {now:0.00} in {(frame.At - previous.At).TotalMilliseconds:0} ms at {frame.At.TotalMilliseconds:0} ms; its spring covers {most:0.00} at most.");
            }
            previous = (frame.At, frame.Width, frame.Height);
        }
        Assert.Equal(to.Width, frames[^1].Width, 0.01);
        Assert.Equal(to.Height, frames[^1].Height, 0.01);
    }

    /// <summary>
    /// At the very end of its edge the glass has room to grow one way only. It
    /// must grow away from the end under a pointer resting on its outermost
    /// row, and not step aside from under it: stepped aside, it lost the
    /// pointer, stepped back, found it again, and so on for as long as the
    /// pointer rested there.
    /// </summary>
    [Fact]
    public void A_bar_at_the_end_of_its_edge_opens_under_the_pointer_and_stays_open()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            foreach (var quiet in new[] { true, false })
            foreach (var end in new[] { 0.0, 1.0 })
            {
                var (_, controller, dock) = Docked(edge, quiet, position: end);
                var what = $"{(quiet ? "quiet" : "recording")} strip at {end:0} of the {edge} edge";
                var away = new Point(OffScreen.Left + 400, OffScreen.Top + 300);
                var pointer = away;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => false;
                var strip = Screen(dock);
                Assert.True(OffScreen.Contains(strip), $"The {what} stands at {strip}, off the work area.");
                var size = WindowBounds(dock);
                var events = new List<DockEvent>();
                dock.Traced = events.Add;
                // One pixel in from the end of the edge, in the middle across the strip.
                var lying = DockGeometry.IsHorizontal(edge);
                pointer = lying
                    ? new Point(end == 0 ? strip.Left + 1 : strip.Right - 1, strip.Top + strip.Height / 2)
                    : new Point(strip.Left + strip.Width / 2, end == 0 ? strip.Top + 1 : strip.Bottom - 1);
                Until(() => dock.Expanded, dock);
                Pump(dock, TimeSpan.FromMilliseconds(900));
                Assert.True(dock.Expanded, $"The {what} folded under a resting pointer.");
                Assert.Single(events, happened => happened.Kind == DockEventKind.Opened);
                Assert.DoesNotContain(events, happened => happened.Kind == DockEventKind.Folded);
                var open = Screen(dock);
                Assert.True(OffScreen.Contains(open), $"The open {what} stands at {open}, off the work area.");
                Assert.True(open.Contains(pointer), $"The open {what} at {open} is not under the pointer at {pointer}.");

                pointer = away;
                Until(() => !dock.Expanded, dock);
                Pump(dock, TimeSpan.FromMilliseconds(900));
                dock.Traced = null;
                Assert.Single(events, happened => happened.Kind == DockEventKind.Opened);
                Assert.Single(events, happened => happened.Kind == DockEventKind.Folded);
                Assert.Equal(strip, Screen(dock));
                // The glass moved inside the window; the window itself was neither moved nor resized.
                Assert.Equal(size, WindowBounds(dock));
                Assert.DoesNotContain(events, happened => happened.Kind == DockEventKind.Window);
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// People find a bar on the screen's edge by pushing the pointer against
    /// the edge, where it rests in the gap beside the glass and not on it. The
    /// gap at the glass's height counts as the bar for the hover, so the quiet
    /// strip opens there and stays open; it does not take clicks, which go
    /// through it to the window behind as everywhere around the glass.
    /// </summary>
    [Fact]
    public void A_pointer_pushed_against_the_edge_beside_the_strip_opens_it_and_clicks_there_pass_through()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            {
                var (_, controller, dock) = Docked(edge, quiet: true);
                var what = $"quiet strip on the {edge} edge";
                var away = new Point(OffScreen.Left + 400, OffScreen.Top + 300);
                var pointer = away;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => false;
                var strip = Screen(dock);
                // On the last pixel of the screen's edge, in the middle of the strip along it.
                var atEdge = edge switch
                {
                    DockEdge.Left => new Point(OffScreen.Left, strip.Top + strip.Height / 2),
                    DockEdge.Bottom => new Point(strip.Left + strip.Width / 2, OffScreen.Bottom - 1),
                    _ => new Point(OffScreen.Right - 1, strip.Top + strip.Height / 2),
                };
                Assert.False(strip.Contains(atEdge), $"The point {atEdge} is on the glass of the {what} {strip}, not in the gap.");

                // Nothing in the window answers a click there, so Windows hands it to the window behind.
                var inWindow = new Point(atEdge.X - dock.Placement.Left, atEdge.Y - dock.Placement.Top);
                var onGlass = new Point(strip.Left + strip.Width / 2 - dock.Placement.Left, strip.Top + strip.Height / 2 - dock.Placement.Top);
                Assert.Null(VisualTreeHelper.HitTest(dock.Surface, inWindow));
                Assert.NotNull(VisualTreeHelper.HitTest(dock.Surface, onGlass));

                pointer = atEdge;
                Until(() => dock.Expanded, dock);
                Pump(dock, TimeSpan.FromMilliseconds(900));
                Assert.True(dock.Expanded, $"The {what} folded under a pointer resting in the gap beside it.");
                Assert.Null(VisualTreeHelper.HitTest(dock.Surface, new Point(atEdge.X - dock.Placement.Left, atEdge.Y - dock.Placement.Top)));

                // A pointer in the gap beyond the end of the glass is not at the bar.
                pointer = away;
                Until(() => !dock.Expanded, dock);
                Pump(dock, TimeSpan.FromMilliseconds(500));
                var folded = Screen(dock);
                pointer = DockGeometry.IsHorizontal(edge) ? new Point(folded.Left - 20, atEdge.Y) : new Point(atEdge.X, folded.Top - 20);
                Pump(dock, TimeSpan.FromMilliseconds(700));
                Assert.False(dock.Expanded, $"The {what} opened for a pointer in the gap beyond its end.");
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// The window is larger than the glass, and the see-through room around the
    /// glass must not take the pointer from what is behind it: Windows finds the
    /// bar's window under a point on the glass, and under a point in the room
    /// beside it the window behind, which a click there goes to.
    /// </summary>
    /// <remarks>
    /// It has to be on a real screen: for a window off every screen Windows
    /// answers by the window's rectangle alone, and a test there finds the bar
    /// everywhere in it. So it puts a white square on the real screen's edge
    /// and the bar over it, each edge folded and open, for some seconds, and
    /// runs only with KRITZEL_ONSCREEN_HIT=1, like the other tests that use the
    /// real screen.
    /// </remarks>
    [Fact]
    public void The_see_through_room_around_the_glass_lets_the_pointer_through()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_ONSCREEN_HIT") != "1") return;
        WindowThread.Run(() =>
        {
            var area = SystemParameters.WorkArea;
            foreach (var edge in DockGeometry.Edges)
            foreach (var open in new[] { false, true })
            {
                // Behind where the bar stands in the middle of the edge, larger than its window.
                var backdrop = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                    Background = Brushes.White, Width = 360, Height = 360, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = edge switch { DockEdge.Left => area.Left, DockEdge.Bottom => area.Left + area.Width / 2 - 180, _ => area.Right - 360 },
                    Top = edge == DockEdge.Bottom ? area.Bottom - 360 : area.Top + area.Height / 2 - 180,
                };
                backdrop.Show();
                var world = new World();
                world.Settings.Dock.Edge = DockGeometry.Name(edge);
                world.Settings.Dock.VerticalPosition = 0.5;
                world.Settings.Dock.HideFromScreenShare = false;
                var controller = new DockController(world.Actions, new SideDock());
                var dock = controller.Dock;
                controller.StateChanged(Recording(paused: false));
                Pump(dock, TimeSpan.FromMilliseconds(500));
                dock.HeldOverride = open;
                Until(() => dock.Expanded == open && !dock.Animating, dock);
                Pump(dock, TimeSpan.FromMilliseconds(100));
                var what = $"{(open ? "open" : "folded")} bar on the {edge} edge";
                var handle = new System.Windows.Interop.WindowInteropHelper(dock).Handle;
                var window = WindowBounds(dock);
                var scale = (window.Right - window.Left) / dock.Surface.ActualWidth;
                NativePoint At(double x, double y) => new() { X = window.Left + (int)Math.Round(x * scale), Y = window.Top + (int)Math.Round(y * scale) };
                var bar = dock.Bar;
                var onGlass = GetAncestor(WindowFromPoint(At(bar.Left + bar.Width / 2, bar.Top + bar.Height / 2)), 2);
                // Beside the glass on its inner side, where the window has room and nothing is drawn.
                var room = edge switch
                {
                    DockEdge.Left => At(bar.Right + 12, bar.Top + bar.Height / 2),
                    DockEdge.Bottom => At(bar.Left + bar.Width / 2, bar.Top - 12),
                    _ => At(bar.Left - 12, bar.Top + bar.Height / 2),
                };
                var inWindow = room.X >= window.Left && room.X < window.Right && room.Y >= window.Top && room.Y < window.Bottom;
                var behind = GetAncestor(WindowFromPoint(room), 2);
                // In the gap between the glass and the screen's edge, which the hover counts as the bar's and a click does not.
                var gap = edge switch
                {
                    DockEdge.Left => At(bar.Left / 2, bar.Top + bar.Height / 2),
                    DockEdge.Bottom => At(bar.Left + bar.Width / 2, (bar.Bottom + dock.Surface.ActualHeight) / 2),
                    _ => At((bar.Right + dock.Surface.ActualWidth) / 2, bar.Top + bar.Height / 2),
                };
                var behindGap = GetAncestor(WindowFromPoint(gap), 2);
                controller.Dispose();
                var backdropHandle = new System.Windows.Interop.WindowInteropHelper(backdrop).Handle;
                backdrop.Close();
                Assert.True(onGlass == handle, $"On the glass of the {what} Windows did not find the bar.");
                Assert.True(inWindow, $"The point beside the {what} is outside its window.");
                Assert.True(behind == backdropHandle, $"Beside the {what} Windows found {(behind == handle ? "the bar" : "another window")}, not the one behind it.");
                Assert.True(behindGap == backdropHandle, $"In the gap at the edge beside the {what} Windows found {(behindGap == handle ? "the bar" : "another window")}, not the one behind it.");
            }
        });
    }

    /// <summary>
    /// Without animations the bar opens and folds in a single frame each, with
    /// no size in between, and still without moving or resizing its window.
    /// </summary>
    [Fact]
    public void Without_animations_a_hover_opens_and_folds_in_one_step()
    {
        WindowThread.Run(() =>
        {
            foreach (var edge in DockGeometry.Edges)
            {
                var (_, controller, dock) = Docked(edge);
                dock.ReducedMotionOverride = true;
                var away = new Point(OffScreen.Left + 400, OffScreen.Top + 300);
                var pointer = away;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => false;
                var (across, tall) = DockGeometry.FoldedSize(edge, quiet: false);
                var events = new List<DockEvent>();
                dock.Traced = events.Add;
                pointer = Middle(dock);
                Until(() => dock.Expanded, dock);
                Pump(dock, TimeSpan.FromMilliseconds(300));
                var open = dock.Bar.Size;
                pointer = away;
                Until(() => !dock.Expanded, dock);
                Pump(dock, TimeSpan.FromMilliseconds(600));
                dock.Traced = null;
                Assert.DoesNotContain(events, happened => happened.Kind == DockEventKind.Window);
                Assert.Single(events, happened => happened.Kind == DockEventKind.Opened);
                Assert.Single(events, happened => happened.Kind == DockEventKind.Folded);
                Assert.All(events.Where(happened => happened.Kind == DockEventKind.Frame), frame =>
                {
                    var folded = Math.Abs(frame.Width - across) < 0.01 && Math.Abs(frame.Height - tall) < 0.01;
                    var opened = Math.Abs(frame.Width - open.Width) < 0.01 && Math.Abs(frame.Height - open.Height) < 0.01;
                    Assert.True(folded || opened, $"The bar on the {edge} edge stood at {frame.Width:0.0}x{frame.Height:0.0} between folded and open.");
                });
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// A click on one of the quiet strip's or the recording's buttons ends the
    /// visit: the bar folds at once under the pointer and opens again only for a
    /// pointer that has left the glass and come back.
    /// </summary>
    [Fact]
    public void A_click_on_a_button_folds_the_bar_until_the_pointer_has_left_and_come_back()
    {
        WindowThread.Run(() =>
        {
            foreach (var quiet in new[] { true, false })
            {
                var world = new World(alwaysVisible: quiet);
                world.Settings.Dock.VerticalPosition = 0.5;
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                if (!quiet) controller.StateChanged(Recording(paused: false));
                Pump(dock, TimeSpan.FromMilliseconds(400));
                var away = new Point(OffScreen.Left + 50, OffScreen.Top + 50);
                var pointer = away;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => false;
                var what = quiet ? "quiet strip" : "recording strip";

                for (var round = 0; round < 2; round++)
                {
                    pointer = Middle(dock);
                    Until(() => dock.Expanded && !dock.Animating, dock);
                    var button = Named(dock.Surface, quiet ? "Start recording" : "Pause");
                    // The pointer stays where the click was, on the open glass.
                    pointer = Middle(dock);
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.False(dock.Expanded, $"The {what} stayed open under its click.");
                    Assert.True(dock.Disarmed);
                    Pump(dock, TimeSpan.FromMilliseconds(800));
                    Assert.False(dock.Expanded, $"The {what} opened again under a pointer that had not left.");
                    Assert.False(dock.Held);

                    pointer = away;
                    Until(() => !dock.Disarmed, dock);
                }
                Assert.Equal(quiet ? 2 : 0, world.Started);
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// The last line of defence: a bar whose frames have gone wrong and believe
    /// the pointer is still there, and a press whose release never came, are
    /// folded by the watchdog once the pointer has been off the glass for half a
    /// second, by the wall clock.
    /// </summary>
    [Fact]
    public void The_watchdog_folds_a_bar_held_open_by_stale_state()
    {
        WindowThread.Run(() =>
        {
            foreach (var quiet in new[] { true, false })
            {
                var world = new World(alwaysVisible: quiet);
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                var dock = controller.Dock;
                if (!quiet) controller.StateChanged(Recording(paused: false));
                Pump(dock, TimeSpan.FromMilliseconds(400));
                var away = new Point(OffScreen.Left + 50, OffScreen.Top + 50);
                var pointer = away;
                dock.PointerOverride = () => pointer;
                dock.ButtonOverride = () => false;
                pointer = Middle(dock);
                Until(() => dock.Expanded, dock);

                // The frames stop seeing the pointer, as a fault in them would,
                // with the bar sure it is pointed at and pressed.
                dock.PointerTrackingSuspended = true;
                var visit = (PointerVisit)GetField(dock, "visit");
                Assert.True(visit.Over && visit.Hovered);
                SetField(dock, "pressed", true);
                pointer = away;
                var left = DateTime.UtcNow;
                Pump(dock, TimeSpan.FromMilliseconds(350));
                Assert.True(dock.Expanded, "The stale state was not stale: something other than the watchdog folded the bar.");
                Until(() => !dock.Expanded && !dock.Held, dock);
                var took = DateTime.UtcNow - left;
                Assert.InRange(took, SideDock.WatchdogAfter, TimeSpan.FromMilliseconds(1000));
                Assert.False((bool)GetField(dock, "pressed"));
                Assert.False(visit.Hovered);
                dock.PointerTrackingSuspended = false;
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// The keyboard holds the bar open only where it is typed into, a question;
    /// the quiet strip and the recording whose button kept the focus fold all the same.
    /// </summary>
    [Fact]
    public void Keyboard_focus_holds_a_question_open_but_never_the_quiet_strip_or_the_recording()
    {
        WindowThread.Run(() =>
        {
            var world = new World(alwaysVisible: true);
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            dock.PointerOverride = () => new Point(OffScreen.Left + 50, OffScreen.Top + 50);
            dock.KeyboardOverride = () => true;
            Pump(dock, TimeSpan.FromMilliseconds(400));
            Assert.Equal(DockMode.Idle, controller.Shown.Mode);
            Assert.False(dock.Held);
            Assert.False(controller.Shown.Expanded);

            controller.StateChanged(Recording(paused: false));
            Pump(dock, TimeSpan.FromMilliseconds(400));
            Assert.False(dock.Held);
            Assert.False(controller.Shown.Expanded);

            controller.StateChanged(RecordingState.Ready);
            controller.Finished(Finished(@"C:\x"));
            Pump(dock);
            Assert.Equal(DockMode.KeepQuestion, controller.Shown.Mode);
            Assert.True(dock.Held);
            controller.Dispose();
        });
    }

    /// <summary>
    /// A recording that started by itself opens to say so for three seconds and
    /// folds when they are up, with the pointer nowhere near it; a click on one
    /// of its buttons folds it before.
    /// </summary>
    [Fact]
    public void An_announced_recording_folds_after_three_seconds_or_at_a_click()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            world.Settings.MeetingPrompts.AskBeforeRecording = false;
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            dock.PointerOverride = () => new Point(OffScreen.Left + 50, OffScreen.Top + 50);
            dock.ButtonOverride = () => false;
            var started = DateTime.UtcNow;
            controller.StateChanged(Recording(paused: false));
            Assert.True(controller.Shown.Expanded);
            Until(() => !controller.Shown.Expanded, dock);
            var took = DateTime.UtcNow - started;
            // The countdown runs on frames, and a machine busy building the
            // release stretches them: 4.3 s was measured there for the 3 s.
            Assert.InRange(took, TimeSpan.FromSeconds(2.7), TimeSpan.FromSeconds(6));
            Until(() => !dock.Expanded, dock);

            controller.StateChanged(RecordingState.Ready);
            controller.StateChanged(Recording(paused: false));
            Assert.True(controller.Shown.Expanded);
            Until(() => dock.Expanded && !dock.Animating, dock);
            Named(dock.Surface, "Pause").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(dock, TimeSpan.FromMilliseconds(100));
            Assert.False(controller.Shown.Expanded);
            Assert.False(dock.Expanded);
            controller.Dispose();
        });
    }

    /// <summary>
    /// The real pointer, moved by Windows itself, on the real strip at the real
    /// screen's edge: three visits, each opening and folding the strip. Only with
    /// KRITZEL_REAL_POINTER=1, because it moves the mouse of whoever is at the
    /// desk for a few seconds; it only moves it and never clicks.
    /// </summary>
    [Fact]
    public void The_real_pointer_opens_and_folds_the_quiet_strip_every_time_when_asked()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_REAL_POINTER") != "1") return;
        WindowThread.Run(() =>
        {
            var world = new World(alwaysVisible: true);
            world.Settings.Dock.VerticalPosition = 0.5;
            world.Settings.Dock.HideFromScreenShare = false;
            var controller = new DockController(world.Actions, new SideDock());
            var dock = controller.Dock;
            GetCursorPos(out var before);
            // What the bar did, to say in a failure where it stopped.
            var events = new ConcurrentQueue<DockEvent>();
            dock.Traced = events.Enqueue;
            void Wait(Func<bool> condition, string step)
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!condition() && DateTime.UtcNow < deadline) dock.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                if (condition()) return;
                GetCursorPos(out var cursor);
                var window = WindowBounds(dock);
                Assert.Fail($"{step} did not happen in time. Pointer at {cursor.X},{cursor.Y}; window {window.Left},{window.Top},{window.Right},{window.Bottom}; glass in it {dock.Bar}; "
                    + $"expanded {dock.Expanded}, animating {dock.Animating}. Last events:{Environment.NewLine}{string.Join(Environment.NewLine, events.TakeLast(12))}");
            }
            try
            {
                Pump(dock, TimeSpan.FromMilliseconds(800));
                for (var visit = 0; visit < 3; visit++)
                {
                    // The glass on the screen, in Windows' pixels: the window is larger than it.
                    var window = WindowBounds(dock);
                    var scale = (window.Right - window.Left) / dock.Surface.ActualWidth;
                    var glass = dock.Bar;
                    // Teleported, never moved across: three pixels in from the
                    // screen's edge, half way down the strip.
                    var arrived = DateTime.UtcNow;
                    SetCursorPos(window.Left + (int)(glass.Right * scale) - 3, window.Top + (int)((glass.Top + glass.Height / 2) * scale));
                    Wait(() => dock.Expanded, $"Opening on visit {visit + 1}");
                    var took = DateTime.UtcNow - arrived;
                    Assert.True(took < TimeSpan.FromMilliseconds(600), $"The strip took {took.TotalMilliseconds:0} ms to open on visit {visit + 1}.");
                    Pump(dock, TimeSpan.FromMilliseconds(300));
                    SetCursorPos(window.Left + (int)(dock.Bar.Left * scale) - 300, window.Top + (int)((dock.Bar.Top + dock.Bar.Height / 2) * scale));
                    var left = DateTime.UtcNow;
                    Wait(() => !dock.Expanded, $"Folding on visit {visit + 1}");
                    took = DateTime.UtcNow - left;
                    Assert.True(took < TimeSpan.FromMilliseconds(300), $"The strip took {took.TotalMilliseconds:0} ms to fold on visit {visit + 1}.");
                    Wait(() => Math.Abs(dock.Bar.Width - SideDock.IdleWidth) < 0.5, $"Coming to rest folded on visit {visit + 1}");
                    Pump(dock, TimeSpan.FromSeconds(1.5));
                }
            }
            finally
            {
                dock.Traced = null;
                SetCursorPos(before.X, before.Y);
                controller.Dispose();
            }
        });
    }

    /// <summary>
    /// What the screen itself shows of the glass through a few hovers, sampled
    /// as fast as the screen can be read, beside what the bar's own frames say
    /// it drew: the way to see a frame Windows composed between a move of the
    /// window and the picture that belongs to it. Only with KRITZEL_DOCK_PROBE
    /// naming a folder; it puts a white square and the bar on the real screen's
    /// edge for some seconds. The pointer is played and the real one is left alone.
    /// </summary>
    [Fact]
    public void The_glass_as_the_screen_shows_it_through_a_hover_when_asked()
    {
        var folder = Environment.GetEnvironmentVariable("KRITZEL_DOCK_PROBE");
        if (string.IsNullOrWhiteSpace(folder)) return;
        var held = Environment.GetEnvironmentVariable("KRITZEL_DOCK_PROBE_HOLD") == "1";
        WindowThread.Run(() =>
        {
            foreach (var quiet in new[] { true, false })
            {
                var area = SystemParameters.WorkArea;
                const double place = 0.3;
                var backdrop = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                    Background = Brushes.White, Width = 320, Height = 400, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = area.Right - 320, Top = area.Top + area.Height * place - 200,
                };
                backdrop.Show();
                var world = new World(alwaysVisible: quiet);
                world.Settings.Dock.VerticalPosition = place;
                world.Settings.Dock.HideFromScreenShare = false;
                var controller = new DockController(world.Actions, new SideDock());
                var dock = controller.Dock;
                var lines = new ConcurrentQueue<string>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (!quiet) controller.StateChanged(Recording(paused: false));
                    Pump(dock, TimeSpan.FromMilliseconds(1200));
                    var dpi = VisualTreeHelper.GetDpi(dock);
                    // The piece of screen the glass can be in, open or folded, with a margin of white around it.
                    var across = (int)((quiet ? 110 : 260) * dpi.DpiScaleX);
                    var tall = (int)((quiet ? 170 : 110) * dpi.DpiScaleY);
                    var right = (int)Math.Round(area.Right * dpi.DpiScaleX);
                    var middle = (int)Math.Round((area.Top + area.Height * place) * dpi.DpiScaleY);
                    var region = new System.Drawing.Rectangle(right - across, middle - tall / 2, across, tall);

                    string Look(string tag)
                    {
                        using var photo = new System.Drawing.Bitmap(region.Width, region.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                        var before = clock.Elapsed.TotalMilliseconds;
                        using (var graphics = System.Drawing.Graphics.FromImage(photo))
                            graphics.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size);
                        var after = clock.Elapsed.TotalMilliseconds;
                        var bits = photo.LockBits(new System.Drawing.Rectangle(0, 0, region.Width, region.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                        var pixels = new int[region.Width * region.Height];
                        System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
                        photo.UnlockBits(bits);
                        int left = int.MaxValue, top = int.MaxValue, rightmost = -1, bottom = -1, dark = 0;
                        long sum = 0;
                        for (var y = 0; y < region.Height; y++)
                        for (var x = 0; x < region.Width; x++)
                        {
                            var pixel = pixels[y * region.Width + x];
                            var light = ((pixel >> 16) & 0xFF) + ((pixel >> 8) & 0xFF) + (pixel & 0xFF);
                            if (light >= 720) continue;
                            dark++;
                            sum += 765 - light;
                            if (x < left) left = x;
                            if (x > rightmost) rightmost = x;
                            if (y < top) top = y;
                            if (y > bottom) bottom = y;
                        }
                        // Where the glass is, measured from the screen's edge and the strip's middle, and how dark it is in all.
                        return FormattableString.Invariant($"{tag} {before:0.0} {after:0.0} ") + (dark == 0
                            ? "nothing"
                            : $"gap={region.Width - 1 - rightmost} wide={rightmost - left + 1} top={top - region.Height / 2} bottom={bottom - region.Height / 2} dark={dark} ink={sum / Math.Max(1, dark)}");
                    }

                    dock.Traced = happened =>
                    {
                        // On the probe's clock, which the looks at the screen are timed by too.
                        lines.Enqueue((happened with { At = clock.Elapsed }).ToString());
                        // Held, the window's thread waits two compositions after every move of the window before it
                        // draws again: what the screen shows then is what a composition landing in that gap shows.
                        if (held && happened.Kind == DockEventKind.Window)
                        {
                            DwmFlush();
                            DwmFlush();
                            lines.Enqueue(Look("Held"));
                        }
                    };
                    var stop = false;
                    var camera = new Thread(() =>
                    {
                        while (!Volatile.Read(ref stop)) lines.Enqueue(Look("Seen"));
                    }) { IsBackground = true };
                    var blind = Environment.GetEnvironmentVariable("KRITZEL_DOCK_PROBE_BLIND") == "1";
                    if (!held && !blind) camera.Start();

                    // What the meter costs with the window as it stands: the bars redrawn thirty times a second
                    // for some seconds, as through a meeting of people talking, and the processor's time for it.
                    if (!quiet && !held)
                    {
                        var random = new Random(1);
                        var meter = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
                        meter.Tick += (_, _) => controller.SignBars.Show(random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble());
                        using var process = System.Diagnostics.Process.GetCurrentProcess();
                        foreach (var moving in new[] { false, true })
                        {
                            var before = process.TotalProcessorTime;
                            var since = clock.Elapsed;
                            if (moving) meter.Start();
                            Rest(TimeSpan.FromSeconds(4));
                            meter.Stop();
                            process.Refresh();
                            var bounds = WindowBounds(dock);
                            lines.Enqueue($"Meter {(moving ? "moving" : "still")}: {(process.TotalProcessorTime - before).TotalMilliseconds / (clock.Elapsed - since).TotalMilliseconds:P2} of one processor, "
                                + $"window {bounds.Right - bounds.Left}x{bounds.Bottom - bounds.Top} px");
                        }
                    }

                    var away = new Point(area.Left + 200, area.Top + 200);
                    var pointer = away;
                    dock.PointerOverride = () => pointer;
                    dock.ButtonOverride = () => false;
                    for (var visit = 0; visit < 6; visit++)
                    {
                        lines.Enqueue($"Visit {clock.Elapsed.TotalMilliseconds:0.0} in");
                        pointer = Middle(dock);
                        Until(() => dock.Expanded, dock);
                        Pump(dock, TimeSpan.FromMilliseconds(700));
                        lines.Enqueue($"Visit {clock.Elapsed.TotalMilliseconds:0.0} out");
                        pointer = away;
                        Until(() => !dock.Expanded, dock);
                        Pump(dock, TimeSpan.FromMilliseconds(1100));
                    }
                    Volatile.Write(ref stop, true);
                    if (!held && !blind) camera.Join();
                }
                finally
                {
                    dock.Traced = null;
                    controller.Dispose();
                    backdrop.Close();
                }
                Directory.CreateDirectory(folder);
                File.WriteAllLines(Path.Combine(folder, $"probe-{(quiet ? "quiet" : "recording")}{(held ? "-held" : "")}.txt"), lines);
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    /// <summary>Lets the window's thread run for a while without spinning it, so the processor's time over the wait is the bar's own.</summary>
    private static void Rest(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(time, DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void SetField(SideDock dock, string name, object value) =>
        typeof(SideDock).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(dock, value);

    private static object GetField(SideDock dock, string name) =>
        typeof(SideDock).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dock)!;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    /// <summary>The middle of the glass as it stands now, on the screen.</summary>
    private static Point Middle(SideDock dock) =>
        new(dock.Placement.Left + dock.Bar.Left + dock.Bar.Width / 2, dock.Placement.Top + dock.Bar.Top + dock.Bar.Height / 2);

    private static Button Named(DependencyObject root, string name) => Buttons(root).Single(button => Name(button) == name);

    private static string Name(Button button) => System.Windows.Automation.AutomationProperties.GetName(button);

    [Fact]
    public void The_bar_is_hidden_from_screen_capture_unless_switched_off()
    {
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            controller.Notified("kritzel", "Fertig", NotificationKind.Information);
            Pump(controller.Dock);
            Assert.True(controller.Dock.IsExcludedFromCapture);
            controller.Dock.HideFromCapture = false;
            Assert.False(controller.Dock.IsExcludedFromCapture);
            controller.Dispose();
        });
    }

    /// <summary>
    /// Every state the bar has, in German, laid out by WPF itself and checked for
    /// buttons and words cut off by the glass. The bar is navy in both Windows
    /// themes by design, so it is pictured over a light and a dark desktop
    /// rather than in two themes.
    /// </summary>
    [Fact]
    public void Every_state_lays_out_with_room_for_its_words()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            foreach (var (name, setUp, pose) in States())
            {
                var world = new World(alwaysVisible: name.StartsWith("idle"))
                {
                    Meeting = name == "call-question" ? new CalendarEvent("[intern] Website & Webshop: Stand-up Extended – Quartalsplanung aller Standorte", Today(15, 30), Today(16, 0))
                        : name == "keep-question" ? new CalendarEvent("Team- und Projekt-Wochenplanung", Today(9, 0), Today(10, 0))
                        : null,
                };
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                setUp(controller);
                Pump(controller.Dock);
                pose?.Invoke(controller);
                controller.Dock.Settle();
                Check(failures, name, controller);
                if (!string.IsNullOrWhiteSpace(shots))
                    foreach (var dark in new[] { false, true })
                        Save(controller.Dock, Path.Combine(shots, $"dock-{name}-{(dark ? "dark" : "light")}.png"), dark);
                controller.Dispose();
            }
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// The states that tell most about the layout, on each edge, and the drop
    /// zones with a bar over one of them. With KRITZEL_SHOTS naming a folder they
    /// are written there as PNGs; nothing is asserted about their look, but each
    /// state must still lay out without a button or word outside the glass.
    /// </summary>
    [Fact]
    public void The_bar_on_every_edge_and_the_drop_zones_in_pictures_when_asked()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            var wanted = new[] { "idle", "idle-hovered", "recording-quiet", "recording-speaking", "recording-loud", "recording-hovered", "paused", "processing", "processing-hovered", "keep-question", "done", "warning" };
            foreach (var edge in DockGeometry.Edges)
            foreach (var (name, setUp, pose) in States().Where(state => wanted.Contains(state.Name)))
            {
                var world = new World(alwaysVisible: name.StartsWith("idle"));
                world.Settings.Dock.Edge = DockGeometry.Name(edge);
                var controller = new DockController(world.Actions, new SideDock(OffScreen));
                setUp(controller);
                Pump(controller.Dock);
                pose?.Invoke(controller);
                controller.Dock.Settle();
                var dock = controller.Dock;
                var bar = dock.Bar;
                var root = dock.Surface;
                var label = $"{name} on the {edge} edge";
                if (!controller.Shown.Visible) failures.Add($"{label}: the bar is not shown.");
                var off = OffEdge(dock, edge);
                if (Math.Abs(off - DockGeometry.Gap) > 0.5) failures.Add($"{label}: the glass stands {off:0.0} off the screen edge, not {DockGeometry.Gap}.");
                var flush = edge switch
                {
                    DockEdge.Left => Math.Abs(dock.Placement.Left - OffScreen.Left) < 0.5,
                    DockEdge.Bottom => Math.Abs(dock.Placement.Bottom - OffScreen.Bottom) < 0.5,
                    _ => Math.Abs(dock.Placement.Right - OffScreen.Right) < 0.5,
                };
                if (!flush) failures.Add($"{label}: the window is not flush with the screen edge.");
                // Every folded and open state is cleanly rounded, with the quiet strip as a full capsule.
                var roundest = name.StartsWith("idle") ? SideDock.QuietOpenRadius : DockSurface.Radius;
                if (dock.CornerRadius < Math.Min(roundest, Math.Min(bar.Width, bar.Height) / 2) - 0.01)
                    failures.Add($"{label}: the corners are rounded by only {dock.CornerRadius:0.0}.");
                if (Math.Abs(root.ActualWidth - SideDock.Room.Width) > 0.5 || root.ActualHeight < bar.Height - 0.5)
                    failures.Add($"{label}: the window is {root.ActualWidth:0}x{root.ActualHeight:0} around a bar of {bar.Width:0}x{bar.Height:0}.");
                if (!OffScreen.Contains(Screen(dock))) failures.Add($"{label}: the glass {Screen(dock)} runs off the work area.");
                var inner = new Rect(bar.Left + 2, bar.Top + 2, bar.Width - 4, bar.Height - 4);
                var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
                foreach (var element in Visible<FrameworkElement>(root).Where(element => element is Button or TextBlock { Text.Length: > 0 }))
                {
                    var box = element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                    if (IsOverlayClose(element, dock))
                    {
                        if (!bounds.Contains(box)) failures.Add($"{label}: overlay close {box} runs outside window {bounds}.");
                        continue;
                    }
                    if (!inner.Contains(box)) failures.Add($"{label}: {Words(element as Control ?? new Control())} {element.GetType().Name} {box} is outside the glass {inner}.");
                }
                // The folded meter keeps clear of both long sides of the strip on every edge.
                if (!controller.Shown.Expanded && dock.Sign is SoundBars meter)
                {
                    var box = meter.TransformToVisual(root).TransformBounds(new Rect(0, 0, meter.ActualWidth, meter.ActualHeight));
                    var clear = DockGeometry.IsHorizontal(edge) ? Math.Min(box.Top - bar.Top, bar.Bottom - box.Bottom) : Math.Min(box.Left - bar.Left, bar.Right - box.Right);
                    if (clear < 6) failures.Add($"{label}: the meter {box} is only {clear:0.#} pixels from the side of the glass {bar}.");
                }
                if (!string.IsNullOrWhiteSpace(shots)) SaveOn(dock, Path.Combine(shots, $"dock-{edge.ToString().ToLowerInvariant()}-{name}.png"), edge, dark: false);
                controller.Dispose();
            }

            if (string.IsNullOrWhiteSpace(shots)) return;
            // The zones, the bar carried over the left one.
            var (_, carried, bar2) = Docked(DockEdge.Right);
            var pointer = new Point();
            var button = new bool[1];
            bar2.PointerOverride = () => pointer;
            bar2.ButtonOverride = () => button[0];
            PullOff(bar2, DockEdge.Right, ref pointer, button);
            pointer = new Point(OffScreen.Left + 14, OffScreen.Top + 260);
            bar2.PointerMoved();
            Pump(bar2, TimeSpan.FromMilliseconds(700));
            SaveZones(bar2, Path.Combine(shots, "dock-zones.png"));
            button[0] = false;
            bar2.Released(null);
            carried.Dispose();
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>The bar as <see cref="Save"/> draws it, for any edge: a piece of desktop around it, the glass on the side its edge is.</summary>
    private static void SaveOn(SideDock dock, string path, DockEdge edge, bool dark)
    {
        const double scale = 2;
        const double around = 40;
        var (drawn, glass) = GlassPicture(dock, scale, edge);
        var area = new Rect(0, 0, glass.Width + 2 * around + (edge == DockEdge.Bottom ? 120 : 0), glass.Height + 2 * around);
        var at = edge switch
        {
            DockEdge.Left => new Point(0, around),
            DockEdge.Bottom => new Point((area.Width - glass.Width) / 2, area.Height - glass.Height),
            _ => new Point(area.Width - glass.Width, around),
        };
        DrawDesktop(drawn, area, at, glass, dark, scale, path);
    }

    /// <summary>
    /// The glass and the gap between it and its screen edge, cut out of the
    /// picture of its window, which is mostly see-through room around it: the
    /// picture's edge stands for the screen's, so the gap shows as it does there.
    /// </summary>
    private static (BitmapSource Picture, Size Size) GlassPicture(SideDock dock, double scale, DockEdge edge)
    {
        var root = dock.Surface;
        var whole = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        whole.Render(root);
        var glass = dock.Bar;
        var withGap = edge switch
        {
            DockEdge.Left => new Rect(0, glass.Top, glass.Right, glass.Height),
            DockEdge.Bottom => new Rect(glass.Left, glass.Top, glass.Width, root.ActualHeight - glass.Top),
            _ => new Rect(glass.Left, glass.Top, root.ActualWidth - glass.Left, glass.Height),
        };
        if (dock.OverlayDismissable) withGap.Union(dock.OverlayCloseRect);
        var bar = Rect.Intersect(withGap, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        var cut = new Int32Rect((int)Math.Round(bar.Left * scale), (int)Math.Round(bar.Top * scale), (int)Math.Round(bar.Width * scale), (int)Math.Round(bar.Height * scale));
        return (new CroppedBitmap(whole, cut), bar.Size);
    }

    private static void DrawDesktop(BitmapSource drawn, Rect area, Point at, Size root, bool dark, double scale, string path)
    {
        var composed = new DrawingVisual();
        using (var context = composed.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(dark ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Colors.White), null, area);
            var ink = new SolidColorBrush(dark ? Color.FromRgb(0x5A, 0x5E, 0x6A) : Color.FromRgb(0xB4, 0xB8, 0xC2));
            for (var y = 14.0; y < area.Height; y += 18)
                context.DrawRectangle(ink, null, new Rect(12, y, area.Width * (0.55 + 0.4 * Math.Abs(Math.Sin(y))), 6));
            context.DrawImage(drawn, new Rect(at.X, at.Y, root.Width, root.Height));
        }
        var flat = new RenderTargetBitmap((int)Math.Ceiling(area.Width * scale), (int)Math.Ceiling(area.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        flat.Render(composed);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(flat));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>The three zones over a stand-in desktop, as the bar's frames have them, and the glass where it is carried.</summary>
    private static void SaveZones(SideDock dock, string path)
    {
        const double scale = 0.6;
        var desktop = new Rect(0, 0, OffScreen.Width, OffScreen.Height);
        var composed = new DrawingVisual();
        using (var context = composed.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, desktop);
            var ink = new SolidColorBrush(Color.FromRgb(0xB4, 0xB8, 0xC2));
            for (var y = 30.0; y < desktop.Height; y += 22)
                context.DrawRectangle(ink, null, new Rect(120, y, desktop.Width * (0.35 + 0.3 * Math.Abs(Math.Sin(y))), 8));
            foreach (var edge in DockGeometry.Edges)
            {
                var strip = dock.Zones!.Strip(edge);
                var content = (FrameworkElement)strip.Content;
                var picture = new RenderTargetBitmap((int)Math.Ceiling(strip.Width * 2), (int)Math.Ceiling(strip.Height * 2), 192, 192, PixelFormats.Pbgra32);
                picture.Render(content);
                context.PushOpacity(strip.Level);
                context.DrawImage(picture, new Rect(strip.Left - OffScreen.Left, strip.Top - OffScreen.Top, strip.Width, strip.Height));
                context.Pop();
            }
            var root = dock.Surface;
            var glass = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * 2), (int)Math.Ceiling(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            glass.Render(root);
            context.DrawImage(glass, new Rect(dock.Placement.Left - OffScreen.Left, dock.Placement.Top - OffScreen.Top, root.ActualWidth, root.ActualHeight));
        }
        var flat = new RenderTargetBitmap((int)Math.Ceiling(desktop.Width * scale), (int)Math.Ceiling(desktop.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        flat.Render(composed);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(flat));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>
    /// The bar carries white words over whatever the desktop shows. The glass is
    /// see-through on purpose (70 % navy, one tone folded and open), and that is
    /// a trade: the white words read at 4.5:1 or better over any desktop, a
    /// white page included, and the one-pixel dark shadow only sharpens each
    /// letter's edge. All the bar's words are the white one; the paler secondary
    /// grey of the windows does not read on glass this light and is not used on it.
    /// </summary>
    [Fact]
    public void The_white_words_on_the_light_glass_read_over_any_desktop()
    {
        var white = Brand.For(dark: true, glass: true).Text;
        var glass = DockSurface.Glass;
        Assert.Equal((Brand.Navy.R, Brand.Navy.G, Brand.Navy.B), (glass.R, glass.G, glass.B));
        foreach (var desktop in new[] { Colors.White, Color.FromRgb(0xE3, 0xE6, 0xEE), Colors.Black, Color.FromRgb(0xC8, 0xCC, 0xD6), Color.FromRgb(0x80, 0x80, 0x80), Color.FromRgb(0x1C, 0x1C, 0x1E) })
        {
            var ratio = Brand.Contrast(white, Brand.Over(glass, desktop));
            Assert.True(ratio >= 4.5, $"#{glass.R:X2}{glass.G:X2}{glass.B:X2} over #{desktop.R:X2}{desktop.G:X2}{desktop.B:X2}: {ratio:0.00}:1");
        }
        Assert.InRange(DockSurface.GlassOpacity, 0.65, 0.75);
        Assert.Equal(1, SideDock.TextShadow.ShadowDepth);
    }

    /// <summary>
    /// Frame by frame at 60 Hz, there and back: no button of the quiet strip is
    /// ever cut by the glass while it can be seen. Folding, the glass ran over
    /// buttons that were still half there and sliced them off, which looked
    /// like a glitch. With KRITZEL_SHOTS the frames are written as a film strip.
    /// </summary>
    [Fact]
    public void The_quiet_strips_glass_never_cuts_a_button_that_can_still_be_seen()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        WindowThread.Run(() =>
        {
            var failures = new List<string>();
            foreach (var edge in DockGeometry.Edges)
            {
                var (_, controller, dock) = Docked(edge, quiet: true);
                foreach (var open in new[] { true, false })
                {
                    var film = new List<BitmapSource>();
                    dock.Expand(open);
                    for (var frame = 0; frame < 24; frame++)
                    {
                        dock.Advance(1 / 60.0);
                        if (dock.Words.Opacity > 0.02)
                            foreach (var button in Buttons(dock.Words))
                            {
                                var box = button.TransformToVisual(dock.Surface).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                                var glass = dock.Bar;
                                glass.Inflate(0.1, 0.1);
                                if (!glass.Contains(box)) failures.Add($"{edge} {(open ? "opening" : "folding")} frame {frame}: '{Name(button)}' {box} is cut by the glass {dock.Bar} at {dock.Words.Opacity:P0}.");
                            }
                        if (string.IsNullOrWhiteSpace(shots)) continue;
                        var picture = new RenderTargetBitmap((int)Math.Ceiling(dock.Surface.ActualWidth * 2), (int)Math.Ceiling(dock.Surface.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
                        picture.Render(dock.Surface);
                        film.Add(picture);
                    }
                    if (film.Count == 0) continue;
                    Directory.CreateDirectory(Path.Combine(shots!, "film"));
                    for (var frame = 0; frame < film.Count; frame++)
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(film[frame]));
                        using var file = File.Create(Path.Combine(shots!, "film", $"{edge}-{(open ? "open" : "fold")}-{frame:00}.png"));
                        encoder.Save(file);
                    }
                }
                controller.Dispose();
            }
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        });
    }

    /// <summary>
    /// What one hover costs: how many frames the opening and the folding take,
    /// how long our own work per frame is, and how long it takes to rasterise
    /// the whole see-through window once — which a layered window does on every
    /// frame it moves. Only with KRITZEL_FRAME_COST naming a file to append to.
    /// </summary>
    [Fact]
    public void Frame_cost_of_a_hover_when_asked()
    {
        var report = Environment.GetEnvironmentVariable("KRITZEL_FRAME_COST");
        if (string.IsNullOrWhiteSpace(report)) return;
        WindowThread.Run(() =>
        {
            var world = new World();
            var controller = new DockController(world.Actions, new SideDock(OffScreen));
            var dock = controller.Dock;
            controller.StateChanged(Recording(paused: false));
            Pump(dock, TimeSpan.FromMilliseconds(600));
            var lines = new List<string>();
            foreach (var open in new[] { true, false, true, false })
            {
                dock.FrameCount = 0;
                dock.FrameTime = TimeSpan.Zero;
                var started = DateTime.UtcNow;
                dock.HeldOverride = open;
                Until(() => dock.FrameCount > 0 && !dock.Animating, dock);
                var took = DateTime.UtcNow - started;
                var root = dock.Surface;
                var raster = System.Diagnostics.Stopwatch.StartNew();
                const int repeats = 40;
                for (var index = 0; index < repeats; index++)
                {
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                }
                lines.Add($"{(open ? "open" : "fold")}: {dock.FrameCount} frames in {took.TotalMilliseconds:0} ms, "
                    + $"own work {dock.FrameTime.TotalMilliseconds / Math.Max(1, dock.FrameCount):0.000} ms/frame, "
                    + $"window {root.ActualWidth:0}x{root.ActualHeight:0} = {root.ActualWidth * root.ActualHeight:0} px, "
                    + $"rasterising it {raster.Elapsed.TotalMilliseconds / repeats:0.000} ms");
            }
            File.AppendAllLines(report, [$"-- {DateTime.Now:O}", .. lines]);
            controller.Dispose();
        });
    }

    /// <summary>
    /// Whether Windows really leaves the bar out of a capture of the screen —
    /// asked of the screen itself, because a see-through layered window is the
    /// case the display-affinity documentation is least sure about. Only with
    /// KRITZEL_CAPTURE_TEST=1: it puts a green square and the bar on the screen
    /// for a few seconds and photographs them the way screen sharing would.
    /// </summary>
    [Fact]
    public void Screen_capture_sees_through_the_bar_when_it_is_hidden_from_sharing()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_CAPTURE_TEST") != "1") return;
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        WindowThread.Run(() =>
        {
            var area = SystemParameters.WorkArea;
            // Behind the bar a plain green square, so that what a capture finds
            // there is known and nothing private on the desktop is photographed.
            var backdrop = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Background = Brushes.Lime, Width = 420, Height = 420, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = area.Right - 420, Top = area.Top + (area.Height - 420) / 2,
            };
            backdrop.Show();
            try
            {
                foreach (var hide in new[] { true, false })
                {
                    var world = new World();
                    world.Settings.Dock.HideFromScreenShare = hide;
                    var controller = new DockController(world.Actions, new SideDock());
                    controller.Notified("Ein Aufnahmegerät ist weg", "Die Aufnahme läuft mit dem Call-Ton allein weiter", NotificationKind.Warning);
                    Pump(controller.Dock, TimeSpan.FromSeconds(1.5));
                    Assert.Equal(hide, controller.Dock.IsExcludedFromCapture);
                    using var photo = Photograph(controller.Dock, out var bar);
                    if (!string.IsNullOrWhiteSpace(shots))
                    {
                        Directory.CreateDirectory(shots);
                        photo.Save(Path.Combine(shots, $"capture-{(hide ? "hidden" : "shown")}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    // Inside the glass, away from its edge: green means the capture saw through the bar.
                    var green = 0;
                    var total = 0;
                    for (var y = bar.Top + 6; y < bar.Bottom - 6; y += 3)
                    for (var x = bar.Left + 10; x < bar.Right - 4; x += 3)
                    {
                        var pixel = photo.GetPixel(x, y);
                        total++;
                        if (pixel.G > 200 && pixel.R < 90 && pixel.B < 90) green++;
                    }
                    var share = green / (double)total;
                    if (hide) Assert.True(share > 0.98, $"Hidden from capture, the bar still showed in {1 - share:P0} of its area.");
                    else Assert.True(share < 0.05, $"Not hidden, the bar was missing from {share:P0} of its area.");
                    controller.Dispose();
                }
            }
            finally { backdrop.Close(); }
        });
    }

    /// <summary>
    /// The bar on the real screen, at the real work area's right edge: where it
    /// lands, and how it looks as DWM composes it. Only with KRITZEL_ONSCREEN_SHOTS
    /// naming a folder; it shows a question, then the bars, then slides out,
    /// over a white square that keeps the desktop out of the pictures.
    /// </summary>
    [Fact]
    public void The_bar_photographed_on_screen_when_asked()
    {
        var folder = Environment.GetEnvironmentVariable("KRITZEL_ONSCREEN_SHOTS");
        if (string.IsNullOrWhiteSpace(folder)) return;
        WindowThread.Run(() =>
        {
            using var german = Localized.Use(InterfaceLanguage.German);
            var area = SystemParameters.WorkArea;
            var backdrop = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Background = Brushes.White, Width = 420, Height = 460, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = area.Right - 420, Top = area.Top + (area.Height - 460) / 2,
                Content = new TextBlock { Text = string.Join(" ", Enumerable.Repeat("Ein Absatz Text auf dem Desktop hinter der Leiste.", 40)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), Foreground = Brushes.DimGray },
            };
            backdrop.Show();
            try
            {
                var world = new World { Meeting = new CalendarEvent("Team- und Projekt-Wochenplanung", Today(9, 0), Today(10, 0)) };
                world.Settings.Dock.HideFromScreenShare = false;
                var controller = new DockController(world.Actions, new SideDock());
                var dock = controller.Dock;
                controller.Asked(new RecordingAsk(DateTimeOffset.Now, "ms-teams.exe"));
                Pump(dock, TimeSpan.FromSeconds(1.2));
                using (var photo = Photograph(dock, out _)) photo.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, "onscreen-dock-question.png"), System.Drawing.Imaging.ImageFormat.Png);

                // The window stands on the work area's right edge, its middle at the work area's middle.
                var dpi = VisualTreeHelper.GetDpi(dock);
                var bounds = WindowBounds(dock);
                Assert.InRange(bounds.Right, area.Right * dpi.DpiScaleX - 1.5, area.Right * dpi.DpiScaleX + 1.5);
                Assert.InRange((bounds.Top + bounds.Bottom) / 2.0, (area.Top + area.Height / 2) * dpi.DpiScaleY - 2, (area.Top + area.Height / 2) * dpi.DpiScaleY + 2);

                controller.AskWithdrawn();
                controller.StateChanged(Recording(paused: false));
                Pump(dock, TimeSpan.FromSeconds(1.2));
                using (var photo = Photograph(dock, out _)) photo.Save(Path.Combine(folder, "onscreen-dock-recording.png"), System.Drawing.Imaging.ImageFormat.Png);

                controller.StateChanged(RecordingState.Ready);
                Pump(dock, TimeSpan.FromSeconds(1.2));
                Assert.False(dock.IsVisible);
                controller.Dispose();
            }
            finally { backdrop.Close(); }
        });
    }

    /// <summary>The dock's window as the screen shows it, and where the glass is in that picture, in its pixels.</summary>
    private static System.Drawing.Bitmap Photograph(SideDock dock, out System.Drawing.Rectangle bar)
    {
        var bounds = WindowBounds(dock);
        var photo = new System.Drawing.Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        using (var graphics = System.Drawing.Graphics.FromImage(photo))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, photo.Size);
        var root = dock.Surface;
        var scaleX = photo.Width / root.ActualWidth;
        var scaleY = photo.Height / root.ActualHeight;
        var glass = dock.Bar;
        bar = System.Drawing.Rectangle.FromLTRB((int)(glass.Left * scaleX), (int)(glass.Top * scaleY), Math.Min(photo.Width, (int)(glass.Right * scaleX)), (int)(glass.Bottom * scaleY));
        return photo;
    }

    private static NativeRect WindowBounds(Window window)
    {
        // Windows' own rectangle, not the one DWM reports: for a window far off
        // every screen DWM gave it in unscaled pixels, half of what it is at 200 %.
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        GetWindowRect(handle, out var bounds);
        return bounds;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    /// <summary>Each state: how it comes about, and how the bars stand in its picture — set after the live meter has had its frames.</summary>
    private static IEnumerable<(string Name, Action<DockController> SetUp, Action<DockController>? Pose)> States()
    {
        yield return ("idle", _ => { }, null);
        yield return ("idle-hovered", controller => controller.Dock.HeldOverride = true, null);
        // At the work area's top and bottom too, where the taller open strip
        // meets the edge of the area instead of growing about its middle.
        foreach (var (end, position) in new[] { ("top", 0.0), ("bottom", 1.0) })
            yield return ($"idle-hovered-{end}", controller =>
            {
                controller.Dock.Position = position;
                controller.Dock.HeldOverride = true;
            }, null);
        yield return ("call-question", controller => controller.Asked(new RecordingAsk(DateTimeOffset.Now, "ms-teams.exe")), null);
        yield return ("call-question-no-calendar", controller => controller.Asked(new RecordingAsk(DateTimeOffset.Now, "zoom.exe")), null);
        foreach (var (level, heights) in new[]
        {
            ("silent", new double[] { 0, 0, 0, 0, 0 }),
            ("quiet", new[] { 0.18, 0.3, 0.26, 0.2, 0.12 }),
            ("speaking", new[] { 0.45, 0.8, 0.62, 0.9, 0.5 }),
            ("loud", new[] { 0.7, 1.0, 0.85, 0.95, 0.72 }),
        })
            yield return ($"recording-{level}", controller => controller.StateChanged(Recording(paused: false)), controller => controller.SignBars.Show(heights));
        yield return ("recording-hovered", controller =>
        {
            controller.StateChanged(Recording(paused: false));
            controller.Dock.HeldOverride = true;
        }, controller => controller.WordBars.Show(0.45, 0.8, 0.62, 0.9, 0.5));
        // Paused bars stand still, so they can be set before the frames run.
        yield return ("paused", controller =>
        {
            controller.StateChanged(Recording(paused: false));
            controller.SignBars.Show(0.3, 0.55, 0.42, 0.6, 0.35);
            controller.StateChanged(Recording(paused: true));
        }, null);
        yield return ("paused-hovered", controller =>
        {
            controller.StateChanged(Recording(paused: false));
            controller.WordBars.Show(0.3, 0.55, 0.42, 0.6, 0.35);
            controller.StateChanged(Recording(paused: true));
            controller.Dock.HeldOverride = true;
        }, null);
        yield return ("keep-question", controller => controller.Finished(new FinishedMeeting(@"C:x", Today(9, 2), Today(9, 30), "ms-teams.exe")), null);
        yield return ("processing", controller => controller.Processing(new ProcessingStatus(@"C:x", "transcribing", "Transkribiere…", true, ProgressAt(0.6))), null);
        yield return ("processing-hovered", controller =>
        {
            controller.Processing(new ProcessingStatus(@"C:x", "transcribing", "Transkribiere…", true, ProgressAt(0.6)));
            controller.Dock.HeldOverride = true;
        }, null);
        yield return ("done", controller =>
        {
            controller.Processing(new ProcessingStatus(@"C:x", "complete", "Fertig: Team- und Projekt-Wochenplanung", false));
            controller.Notified("kritzel", "Fertig: Team- und Projekt-Wochenplanung", NotificationKind.Information);
        }, null);
        yield return ("done-hovered", controller =>
        {
            controller.Processing(new ProcessingStatus(@"C:x", "complete", "Fertig: Team- und Projekt-Wochenplanung", false));
            controller.Notified("kritzel", "Fertig: Team- und Projekt-Wochenplanung", NotificationKind.Information);
            controller.Dock.HeldOverride = true;
        }, null);
        yield return ("done-without-transcript", controller => controller.Notified("kritzel", "Aufnahme gespeichert", NotificationKind.Information), null);
        yield return ("warning", controller => controller.Notified("Ein Aufnahmegerät ist weg",
            "Die Aufnahme läuft mit dem Call-Ton allein weiter", NotificationKind.Warning), null);
        yield return ("error", controller => controller.Notified("Verarbeitung fehlgeschlagen",
            "AssemblyAI ist gerade nicht erreichbar und kritzel versucht es wieder, sobald das Netz zurück ist", NotificationKind.Error), null);
    }

    private static RecordingState Recording(bool paused) =>
        new(true, paused, DateTimeOffset.Now.AddMinutes(-12).AddSeconds(-34), "C:\\x", SessionTrigger.MicrophoneActivity, "ms-teams.exe");

    private static FinishedMeeting Finished(string directory) =>
        new(directory, DateTimeOffset.Now.AddMinutes(-28), DateTimeOffset.Now, "ms-teams.exe");

    private static DateTimeOffset Today(int hour, int minute) => new(DateTime.Today.AddHours(hour).AddMinutes(minute));

    private static void Check(List<string> failures, string name, DockController controller)
    {
        var dock = controller.Dock;
        var bar = dock.Bar;
        var root = dock.Surface;
        if (!controller.Shown.Visible) failures.Add($"{name}: the bar is not shown.");
        if (Math.Abs(root.ActualWidth - bar.Right - DockGeometry.Gap) > 0.5) failures.Add($"{name}: the bar does not float the gap off the screen edge.");
        // The window is the same in every state, so none has to resize it to get there.
        if (Math.Abs(root.ActualWidth - SideDock.Room.Width) > 0.5 || root.ActualHeight < bar.Height - 0.5)
            failures.Add($"{name}: the window is {root.ActualWidth:0}x{root.ActualHeight:0} around a bar of {bar.Width:0}x{bar.Height:0}.");
        if (!OffScreen.Contains(Screen(dock))) failures.Add($"{name}: the glass {Screen(dock)} runs off the work area.");
        var words = dock.Words;
        var opened = controller.Shown.Expanded && words.ActualWidth > 0 && words.Opacity > 0;
        if (opened)
        {
            // As wide as the words, no wider, and never past the limit: no empty glass.
            var wanted = Math.Clamp(Math.Ceiling(words.DesiredSize.Width), SideDock.CollapsedWidth, SideDock.MaxOpenWidth);
            if (Math.Abs(bar.Width - wanted) > 0.5) failures.Add($"{name}: the bar is {bar.Width:0} wide for words {wanted:0} wide.");
            if (bar.Width > SideDock.MaxOpenWidth + 0.5) failures.Add($"{name}: the open bar is {bar.Width:0} wide.");
        }
        if (!opened)
        {
            // A strip on the edge: 30 to 34 wide, 56 to 64 tall; the quiet one 10 to 14 wide.
            var quiet = controller.Shown.Mode is DockMode.Idle or DockMode.Processing;
            if (quiet ? bar.Width is < 10 or > 14 : bar.Width is < 30 or > 34) failures.Add($"{name}: the folded strip is {bar.Width:0} wide.");
            if (quiet ? Math.Abs(bar.Height - SideDock.IdleHeight) > 0.5 : bar.Height is < 56 or > 64 || Math.Abs(bar.Height - SideDock.CollapsedHeight) > 0.5)
                failures.Add($"{name}: the folded strip is {bar.Height:0} tall.");
            if (dock.Sign is { } sign)
            {
                var box = sign.TransformToVisual(root).TransformBounds(new Rect(0, 0, sign.ActualWidth, sign.ActualHeight));
                // Clear of the rounded end by a pixel and of the screen's edge.
                var inner = new Rect(bar.Left + 1, bar.Top + 1, bar.Width - 2, bar.Height - 2);
                if (!inner.Contains(box)) failures.Add($"{name}: the folded sign {box} does not fit the strip {inner}.");
                // In the strip's middle, the meter included.
                if (Math.Abs((box.Left + box.Right) / 2 - (bar.Left + bar.Right) / 2) > 1 || Math.Abs((box.Top + box.Bottom) / 2 - (bar.Top + bar.Bottom) / 2) > 1)
                    failures.Add($"{name}: the folded sign {box} is not in the middle of the strip {bar}.");
                if (sign is SoundBars bars && (bars.Orientation != Orientation.Vertical || box.Height <= box.Width))
                    failures.Add($"{name}: the folded meter is not stacked top to bottom.");
                // Even at their longest the bars keep clear of the glass's sides:
                // bars that reach its edge look cut off by it.
                if (sign is SoundBars && (box.Left - bar.Left < 6 || bar.Right - box.Right < 6))
                    failures.Add($"{name}: the folded meter {box} comes closer than 6 pixels to the sides of the strip {bar}.");
            }
            return;
        }
        if (name.StartsWith("idle-hovered"))
        {
            // Two buttons one above the other: a button's width into the screen,
            // and all of it on the work area.
            if (bar.Width >= 50) failures.Add($"{name}: the open quiet strip reaches {bar.Width:0} into the screen.");
            var placed = Screen(dock);
            if (placed.Top < OffScreen.Top - 0.5 || placed.Bottom > OffScreen.Bottom + 0.5)
                failures.Add($"{name}: the open quiet strip {placed} runs off the work area {OffScreen}.");
        }
        // The recording and the ring open to a pill as thick as the strip that only grows longer.
        var pill = controller.Shown.Mode is DockMode.Recording or DockMode.Paused or DockMode.Processing;
        if (pill)
        {
            if (Math.Abs(bar.Width - DockGeometry.StripThickness) > 0.5) failures.Add($"{name}: the open pill is {bar.Width:0} wide, not the strip's {DockGeometry.StripThickness:0}.");
            if (bar.Height <= SideDock.CollapsedHeight - 0.5) failures.Add($"{name}: the open pill is only {bar.Height:0} tall.");
        }
        var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        foreach (var control in Visible<Control>(root).Where(control => control is Button or TextBox))
        {
            control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var wanted = control.DesiredSize.Width - control.Margin.Left - control.Margin.Right;
            if (control is Button && control.ActualWidth < wanted - 0.5) failures.Add($"{name}: '{Words(control)}' is clipped ({control.ActualWidth:0} < {wanted:0}).");
            if (ReferenceEquals(control, dock.OverlayCloseButton))
            {
                if (Rounding.GetRadius(control) != new CornerRadius(SideDock.OverlayCloseSize / 2))
                    failures.Add($"{name}: overlay close has corners of {Rounding.GetRadius(control)}.");
                var box = control.TransformToVisual(root).TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
                if (!bounds.Contains(box)) failures.Add($"{name}: overlay close {box} runs outside window {bounds}.");
                continue;
            }
            // Moderately rounded, neither pill-ended nor square; on the pill as round as its ends.
            var cornerClose = control is Button closing && Name(closing) is ("Close" or "Schließen");
            var corners = new CornerRadius(cornerClose ? SideDock.CloseSize / 2 : pill ? SideDock.PillButton / 2 : SideDock.DockButtonRadius);
            if (control is Button && Rounding.GetRadius(control) != corners)
                failures.Add($"{name}: '{Words(control)}' has corners of {Rounding.GetRadius(control)}.");
            Inside(failures, name, Words(control), control, root, bar, pill);
        }
        foreach (var text in Visible<TextBlock>(root).Where(text => text.Text.Length > 0))
        {
            if (IsOverlayClose(text, dock)) continue;
            Inside(failures, name, text.Text, text, root, bar, pill);
            // A heading or line cut off in the middle of its last visible line has been clipped, not trimmed.
            text.Measure(new Size(text.ActualWidth, double.PositiveInfinity));
            if (text.TextTrimming == TextTrimming.None && text.DesiredSize.Height - text.Margin.Top - text.Margin.Bottom > text.ActualHeight + 0.5)
                failures.Add($"{name}: '{text.Text}' is cut off.");
        }
    }

    private static bool IsOverlayClose(DependencyObject element, SideDock dock)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, dock.OverlayCloseButton)) return true;
        return false;
    }

    /// <param name="pill">Whether the glass is the pill, whose round buttons fill it to within three pixels.</param>
    private static void Inside(List<string> failures, string name, string what, FrameworkElement element, FrameworkElement root, Rect bar, bool pill = false)
    {
        var box = element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var inner = pill ? new Rect(bar.Left + 2, bar.Top + 2, bar.Width - 4, bar.Height - 4) : new Rect(bar.Left + 4, bar.Top + 4, bar.Width - 8, bar.Height - 8);
        if (!inner.Contains(box)) failures.Add($"{name}: '{what}' runs out of the bar ({box} not in {inner}).");
    }

    private static string Words(Control control) => control switch
    {
        ContentControl { Content: string words } => words,
        TextBox box => $"field '{box.Text}'",
        _ => control.GetType().Name,
    };

    private static Button Labelled(SideDock dock, string label) =>
        Buttons(dock.Surface).Single(button => button.Content as string == label && button.IsVisible);

    private static Button Close(SideDock dock) =>
        Buttons(dock.Surface).Single(button => button.Content is TextBlock && button.IsVisible);

    private static ScaleTransform Countdown(SideDock dock) =>
        (ScaleTransform)((Border)typeof(SideDock).GetField("countdown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(dock)!).Child.RenderTransform;

    /// <summary>Lets the bar run its frames for a while, so clocks count and springs move as they do on screen.</summary>
    private static void Pump(SideDock dock, TimeSpan? time = null)
    {
        var until = DateTime.UtcNow + (time ?? TimeSpan.FromMilliseconds(250));
        while (DateTime.UtcNow < until) dock.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        dock.UpdateLayout();
    }

    private static void Until(Func<bool> condition, SideDock? dock = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            (dock?.Dispatcher ?? Dispatcher.CurrentDispatcher).Invoke(() => { }, DispatcherPriority.Background);
        Assert.True(condition(), "It did not happen in time.");
    }

    private static IEnumerable<Button> Buttons(DependencyObject root) => Visible<Button>(root);

    private static IEnumerable<T> Visible<T>(DependencyObject root) where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { IsVisible: false } or UIElement { Opacity: 0 }) continue;
            if (child is T match && match.ActualWidth > 0) yield return match;
            foreach (var nested in Visible<T>(child)) yield return nested;
        }
    }

    /// <summary>
    /// The bar and its shadow over a stand-in for the desktop: a page of grey
    /// lines on white, or on near-black, so the glass shows what it lets through.
    /// </summary>
    private static void Save(SideDock dock, string path, bool dark) =>
        // The picture is of the glass with a piece of desktop around it, the bar standing on its right edge as on the screen.
        SaveOn(dock, path, DockEdge.Right, dark);
}
