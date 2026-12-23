using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Kritzel.Core.Sessions;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Several meetings chosen at once in the recordings window, the right-click
/// menu on them, renaming one and deleting many, on fake sessions in a
/// temporary recordings folder.
/// </summary>
public sealed class RecordingsSelectionTests
{
    [Fact]
    public void Several_meetings_chosen_show_how_many_and_offer_only_what_applies_to_all() => OnSta(() =>
    {
        WithWindow((window, root) =>
        {
            var finishable = Item(Path.Combine(root, "a"), "Weekly") with { Summary = ProcessingStep.Failed };
            var done = Item(Path.Combine(root, "b"), "Retro");
            var rows = Show(window, (finishable, null), (done, null));
            var grid = Field<DataGrid>(window, "grid");
            grid.SelectAll();
            Pump(window, Invoke(window, "ShowSelectedAsync"));

            Assert.Equal("2 Meetings ausgewählt", Field<TextBlock>(window, "title").Text);
            Assert.Contains("Weekly", Field<TextBlock>(window, "processingStatus").Text);
            Assert.Equal(Visibility.Collapsed, Field<Grid>(window, "transcriptPanel").Visibility);
            Assert.False(Field<Button>(window, "retranscribe").IsEnabled);
            Assert.False(Field<Button>(window, "listen").IsEnabled);
            Assert.False(Field<Button>(window, "folder").IsEnabled);
            Assert.True(Field<Button>(window, "finish").IsEnabled); // One of them failed its summary.
            Assert.True(Field<Button>(window, "delete").IsEnabled);

            grid.SelectedItem = rows[1];
            Pump(window, Invoke(window, "ShowSelectedAsync"));
            Assert.Equal("Retro", Field<TextBlock>(window, "title").Text);
            Assert.Equal(Visibility.Visible, Field<Grid>(window, "transcriptPanel").Visibility);
            Assert.True(Field<Button>(window, "folder").IsEnabled);
            Assert.True(Field<Button>(window, "listen").IsEnabled);
        });
    });

    [Fact]
    public void The_menu_offers_per_meeting_actions_for_one_and_deleting_for_several() => OnSta(() =>
    {
        WithWindow((window, root) =>
        {
            var one = Path.Combine(root, "one");
            Directory.CreateDirectory(one);
            File.WriteAllText(Path.Combine(one, "transcript.md"), "# Weekly\n");
            var busy = Item(Path.Combine(root, "busy"), "Läuft") with { Transcript = ProcessingStep.Pending };
            var rows = Show(window, (Item(one, "Weekly"), null), (busy, new(busy.Directory, "transcribing", "Transkribiert", true)),
                (Item(Path.Combine(root, "two"), "Retro"), null));
            var grid = Field<DataGrid>(window, "grid");

            grid.SelectedItem = rows[0];
            var single = Items(window.BuildContextMenu());
            Assert.True(single["Titel bearbeiten…"]);
            Assert.True(single["Transkript kopieren"]);
            Assert.False(single["Zusammenfassung kopieren"]); // There is none yet.
            Assert.True(single["Anhören"]);
            Assert.True(single["Im Ordner anzeigen"]);
            Assert.True(single["Neues Transkript"]);
            Assert.True(single["Löschen"]);

            grid.SelectedItems.Add(rows[2]);
            var several = Items(window.BuildContextMenu());
            Assert.False(several["Titel bearbeiten…"]);
            Assert.False(several["Transkript kopieren"]);
            Assert.False(several["Anhören"]);
            Assert.False(several["Im Ordner anzeigen"]);
            Assert.False(several["Neues Transkript"]);
            Assert.True(several["Löschen"]);

            grid.SelectedItem = rows[1];
            var working = Items(window.BuildContextMenu());
            Assert.False(working["Titel bearbeiten…"]);
            Assert.False(working["Löschen"]);
            Assert.False(working["Neues Transkript"]);
        });
    });

    /// <summary>
    /// A queue of three in the list: the first counts up its percentage as the
    /// work goes on, without the list being loaded again, and the two behind it
    /// say their place.
    /// </summary>
    [Fact]
    public void A_queue_of_three_shows_the_moving_percentage_and_each_place() => OnSta(() =>
    {
        WithWindow((window, root) =>
        {
            var now = TimeSpan.Zero;
            var progress = new ProcessingProgress(clock: () => now);
            progress.Begin(ProgressStep.Transcribing);
            progress.Plan(1000);
            progress.Finished(200);
            SessionListItem Pending(string name, string title) => Item(Path.Combine(root, name), title) with
                { Transcript = ProcessingStep.Pending, Summary = ProcessingStep.Pending, SpeakerNames = ProcessingStep.Pending };
            var active = Pending("a", "Weekly");
            var second = Pending("b", "Retro");
            var third = Pending("c", "Planung");
            var rows = Show(window,
                (active, new(active.Directory, "transcribing", "Transkribiere…", true, progress, QueuePlace: 0)),
                (second, new(second.Directory, "queued", "Wartet auf Verarbeitung", true, QueuePlace: 1)),
                (third, new(third.Directory, "queued", "Wartet auf Verarbeitung", true, QueuePlace: 2)),
                (Item(Path.Combine(root, "d"), "Gestern"), null));
            var grid = Field<DataGrid>(window, "grid");
            grid.SelectedItem = rows[0];
            Pump(window, Invoke(window, "ShowSelectedAsync"));

            Assert.Equal("transkribiert… 17 %", Text(rows[0], "TranscriptText"));
            Assert.Equal("Transkribiere… 17 %", Field<TextBlock>(window, "processingStatus").Text);
            Assert.Equal("in Warteschlange (1)", Text(rows[1], "TranscriptText"));
            Assert.Equal("in Warteschlange (2)", Text(rows[2], "TranscriptText"));
            Assert.Equal("fertig (parakeet)", Text(rows[3], "TranscriptText"));

            var changed = new List<string>();
            ((System.ComponentModel.INotifyPropertyChanged)rows[0]).PropertyChanged += (_, args) => changed.Add(args.PropertyName!);
            ((System.ComponentModel.INotifyPropertyChanged)rows[1]).PropertyChanged += (_, args) => changed.Add("waiting " + args.PropertyName);
            now += TimeSpan.FromSeconds(1);
            progress.Finished(500);
            window.TickProgress();
            Assert.Contains("TranscriptText", changed);
            // Only the meeting being processed is read again: the others stand still.
            Assert.DoesNotContain(changed, name => name.StartsWith("waiting", StringComparison.Ordinal));
            Assert.Equal("transkribiert… 42 %", Text(rows[0], "TranscriptText"));
            Assert.Equal("Transkribiere… 42 %", Field<TextBlock>(window, "processingStatus").Text);

            grid.SelectedItem = rows[2];
            Pump(window, Invoke(window, "ShowSelectedAsync"));
            Assert.Equal("In Warteschlange (2)", Field<TextBlock>(window, "processingStatus").Text);
            Assert.False(Field<Button>(window, "delete").IsEnabled);
        });
    });

    private static string Text(object row, string property) => (string)row.GetType().GetProperty(property)!.GetValue(row)!;

    [Fact]
    public void Deleting_several_asks_once_and_leaves_the_busy_one() => OnSta(() =>
    {
        WithWindow((window, root) =>
        {
            var busy = Item(Path.Combine(root, "busy"), "Läuft") with { Transcript = ProcessingStep.Pending };
            var rows = Show(window, (Item(Path.Combine(root, "a"), "A"), null), (busy, new(busy.Directory, "transcribing", "Transkribiert", true)),
                (Item(Path.Combine(root, "b"), "B"), null), (Item(Path.Combine(root, "c"), "C"), null));
            var deleted = new List<string>();
            var questions = new List<string>();
            window.DeleteSession = deleted.Add;
            var answer = false;
            window.Confirm = (message, _) => { questions.Add(message); return answer; };
            Field<DataGrid>(window, "grid").SelectAll();

            window.DeleteSelected();
            Assert.Empty(deleted); // Cancelled.

            answer = true;
            window.DeleteSelected();
            Assert.Equal(2, questions.Count);
            Assert.Contains("3 Meetings in den Papierkorb verschieben?", questions[1]);
            Assert.Contains("1 Meeting wird gerade aufgenommen oder verarbeitet und bleibt.", questions[1]);
            Assert.Equal([Path.Combine(root, "a"), Path.Combine(root, "b"), Path.Combine(root, "c")], deleted);
        });
    });

    [Fact]
    public void The_bottom_delete_button_and_the_delete_key_take_the_same_way() => OnSta(() =>
    {
        WithWindow((window, root) =>
        {
            Show(window, (Item(Path.Combine(root, "a"), "A"), null), (Item(Path.Combine(root, "b"), "B"), null));
            var deleted = new List<string>();
            var asked = 0;
            window.DeleteSession = deleted.Add;
            window.Confirm = (_, _) => { asked++; return true; };
            Field<DataGrid>(window, "grid").SelectAll();
            Field<Button>(window, "delete").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(1, asked);
            Assert.Equal(2, deleted.Count);
        });
    });

    [Fact]
    public void Renaming_a_meeting_retitles_its_folder_meta_transcript_and_summary_and_keeps_it_chosen() => OnSta(() =>
    {
        WithWindow((window, root) =>
        {
            var runtime = Field<KritzelRuntime>(window, "runtime");
            var recordings = runtime.Settings.RecordingsDirectory;
            var store = new SessionStore(recordings, processId: 42);
            var started = new DateTimeOffset(2026, 11, 9, 9, 1, 0, TimeSpan.Zero);
            var session = store.Start(started, null, SessionTrigger.Manual, null);
            store.Complete(session, started.AddMinutes(30), "manual", 0, 0);
            var old = Path.GetFileName(session.Directory);
            File.WriteAllText(Path.Combine(session.Directory, "transcript.md"), $"# {old}\n\nengine: parakeet (v3)\n\n**[0:00] Anna:** Hallo\n");
            File.WriteAllText(Path.Combine(session.Directory, "summary.md"), $"# {old}\n## Kernaussage\nHallo.\n");
            Pump(window, Invoke(window, "ReloadAsync"));
            Assert.Equal(session.Directory, Field<DataGrid>(window, "grid").SelectedItems.Cast<object>().Select(DirectoryOf).Single());

            window.AskTitle = _ => "Team-Wochenstart";
            window.RenameSelected();
            Pump(window, Invoke(window, "ReloadAsync"));

            var renamed = Path.Combine(recordings, old + " Team-Wochenstart");
            Assert.False(System.IO.Directory.Exists(session.Directory));
            Assert.StartsWith("# Team-Wochenstart\n\nengine:", File.ReadAllText(Path.Combine(renamed, "transcript.md")));
            Assert.StartsWith("# Team-Wochenstart\n## Kernaussage", File.ReadAllText(Path.Combine(renamed, "summary.md")));
            Assert.Contains("\"Team-Wochenstart\"", File.ReadAllText(Path.Combine(renamed, "meta.json")));
            Assert.Equal(renamed, Field<DataGrid>(window, "grid").SelectedItems.Cast<object>().Select(DirectoryOf).Single());
            Assert.Equal("Team-Wochenstart", Field<TextBlock>(window, "title").Text);
        });
    });

    private static Dictionary<string, bool> Items(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().ToDictionary(item => (string)item.Header, item => item.IsEnabled);

    private static string DirectoryOf(object row) =>
        ((SessionListItem)row.GetType().GetProperty("Item")!.GetValue(row)!).Directory;

    private static SessionListItem Item(string directory, string title) => new(directory, title, DateTimeOffset.UtcNow,
        600, "manual", "parakeet", ProcessingStep.Done, ProcessingStep.Done, ProcessingStep.Done, 0, true);

    private static object[] Show(RecordingsWindow window, params (SessionListItem Item, ProcessingStatus? Status)[] items)
    {
        var rowType = typeof(RecordingsWindow).GetNestedType("Row", BindingFlags.NonPublic)!;
        var rows = items.Select(entry => Activator.CreateInstance(rowType, entry.Item, entry.Status)!).ToArray();
        Field<DataGrid>(window, "grid").ItemsSource = rows;
        return rows;
    }

    private static Task Invoke(RecordingsWindow window, string method) =>
        (Task)typeof(RecordingsWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;

    /// <summary>Runs the dispatcher until the task is done, so its awaits come back to this thread as in the app.</summary>
    private static void Pump(RecordingsWindow window, Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
        // And what the task queued after itself, such as a reload asked for meanwhile.
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static T Field<T>(RecordingsWindow window, string name) =>
        (T)typeof(RecordingsWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static void WithWindow(Action<RecordingsWindow, string> test)
    {
        using var german = Localized.Use(InterfaceLanguage.German);
        var root = Path.Combine(Path.GetTempPath(), "kritzel-selection-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        var settings = AppSettings.CreateConservative(root);
        settings.RecordingsDirectory = Path.Combine(root, "recordings");
        System.IO.Directory.CreateDirectory(settings.RecordingsDirectory);
        File.WriteAllText(Path.Combine(root, "config.json"), System.Text.Json.JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
        var store = new AppSettingsStore(Path.Combine(root, "config.json"), root);
        var runtime = (KritzelRuntime)typeof(KritzelRuntime).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([store, store.Load(), root]);
        try
        {
            var window = new RecordingsWindow(runtime);
            // A test never shows a message box or moves anything to the Recycle Bin.
            window.Confirm = (_, _) => throw new InvalidOperationException("Unexpected question.");
            window.DeleteSession = _ => throw new InvalidOperationException("Unexpected delete.");
            try { test(window, root); }
            finally { window.Close(); }
        }
        finally
        {
            runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
            try { System.IO.Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    private static void OnSta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { test(); }
            catch (Exception exception) { error = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The recordings selection test did not finish.");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
