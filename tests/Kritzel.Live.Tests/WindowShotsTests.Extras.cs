using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>What the recordings window and the settings show of the extra functions, with real session folders behind them.</summary>
public sealed partial class WindowShotsTests
{
    /// <summary>Runs the window's own reload to its end, which reads the session folders.</summary>
    private static void Reload(RecordingsWindow window)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        var task = (Task)typeof(RecordingsWindow).GetMethod("ReloadAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
        while (!task.IsCompleted) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        task.GetAwaiter().GetResult();
        // The first reload may still be under way from the window's opening.
        while (Field<bool>(window, "loading")) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Settle(window);
    }

    private static async Task<string> MeetingAsync(string recordings, string title, IReadOnlyList<TranscriptSegment> segments, string summary, int day = 1)
    {
        var started = new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.FromHours(1));
        var directory = Path.Combine(recordings, $"2026.12.{day:00}-0900 {title}");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "meta.json"),
            System.Text.Json.JsonSerializer.Serialize(new { started, ended = started.AddMinutes(28), duration_seconds = 1680, title, trigger = "manual" }));
        await TranscriptWriter.WriteAsync(directory, title, new TranscriptDocument("local", "parakeet", started, segments));
        await File.WriteAllTextAsync(Path.Combine(directory, "summary.md"), summary);
        await File.WriteAllTextAsync(Path.Combine(directory, "speakers.off"), "disabled");
        await File.WriteAllTextAsync(Path.Combine(directory, "processing.json"), """{"hook_ran":true}""");
        return directory;
    }

    private static readonly TranscriptSegment[] Talk =
    [
        new(133_000, 139_000, "Der neue Webshop geht am 12. Januar online, wenn die Texte bis dahin stehen.", "them-1"),
        new(140_000, 148_000, "Die Texte liefern wir bis Freitag, das Budget bleibt bei 40.000 Euro.", "me"),
        new(149_000, 152_000, "Dann schicke ich heute noch den Zeitplan.", "them-2"),
    ];

    private const string Note = "**1. Dezember 2026**\n**Webshop**\n\n**Kernbotschaft:** Der Webshop geht am 12. Januar online, die Texte kommen bis Freitag.\n\n**Themen & Entscheidungen**\n- **Budget:** bleibt bei 40.000 Euro (beschlossen)\n";

    private static string In(InterfaceLanguage language, bool dark) => $"{(language == InterfaceLanguage.German ? "de" : "en")}-{(dark ? "dark" : "light")}";

    /// <summary>The buttons at the end of rows, by the column they stand in.</summary>
    private static ILookup<(DependencyObject Scope, string Column), Button> ButtonColumns(FrameworkElement root) =>
        Visible<Button>(root).Where(button => button.Parent is Grid grid && grid.ColumnDefinitions.Count > Grid.GetColumn(button) && grid.ColumnDefinitions[Grid.GetColumn(button)].SharedSizeGroup is not null)
            .ToLookup(button =>
            {
                DependencyObject scope = button;
                while (!Grid.GetIsSharedSizeScope((UIElement)scope)) scope = VisualTreeHelper.GetParent(scope);
                return (scope, ((Grid)button.Parent).ColumnDefinitions[Grid.GetColumn(button)].SharedSizeGroup);
            });

    /// <summary>Everything a button or a tab says fits on it, nothing runs out of the window, and buttons one under another are of one width.</summary>
    private static void Fits(List<string> failures, string name, FrameworkElement root)
    {
        foreach (var column in ButtonColumns(root))
        {
            var places = column.Select(button => (Left: Math.Round(button.TranslatePoint(default, root).X, 1), Right: Math.Round(button.TranslatePoint(new Point(button.ActualWidth, 0), root).X, 1))).Distinct().ToArray();
            if (places.Length > 1) failures.Add($"{name}: the buttons {string.Join(", ", column.Select(Words))} stand at {string.Join(", ", places)}.");
        }
        foreach (var control in Visible<Control>(root).Where(control => control is Button or TabItem or ComboBox))
        {
            if (control is not ComboBox)
            {
                control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (control.ActualWidth < control.DesiredSize.Width - control.Margin.Left - control.Margin.Right - 0.5) failures.Add($"{name}: '{Words(control)}' is clipped.");
            }
            if (control.TranslatePoint(new Point(control.ActualWidth, 0), root).X > root.ActualWidth + 0.5) failures.Add($"{name}: '{Words(control)}' runs out of the window.");
        }
    }

    private static void InEveryLook(Action<InterfaceLanguage, bool> body)
    {
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        {
            using var spoken = Localized.Use(language);
            foreach (var dark in new[] { false, true }) body(language, dark);
        }
    }

    [Fact]
    public void The_type_stands_over_the_summary_while_that_is_switched_on()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        WindowThread.Run(() => WithRuntime(runtime =>
        {
            var meeting = MeetingAsync(runtime.Settings.RecordingsDirectory, "Webshop", Talk, Note).GetAwaiter().GetResult();
            new MeetingTypeChoice(MeetingTypes.Client, ByUser: true).Write(meeting);
            InEveryLook((language, dark) =>
            {
                foreach (var on in new[] { false, true })
                {
                    runtime.Update(settings =>
                    {
                        settings.Summary.Enabled = true;
                        settings.Summary.Backend = "ollama";
                        settings.Summary.MeetingTypes = on;
                    });
                    var window = new RecordingsWindow(runtime);
                    Themed(window, dark);
                    window.Show();
                    Reload(window);
                    Field<TabControl>(window, "tabs").SelectedIndex = 2;
                    Settle(window);
                    var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                    var combo = Field<ComboBox>(window, "types");
                    Assert.Equal(on, combo.IsVisible);
                    if (on)
                    {
                        Assert.Equal(MeetingTypes.Client, ((ComboBoxItem)combo.SelectedItem).Tag);
                        Fits(failures, In(language, dark), root);
                        if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"recordings-type-{In(language, dark)}.png"), Brand.Backdrop(dark), scale: 1);
                    }
                    window.Close();
                }
            });
        }));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>A meeting whose private talk was really cut, so that it can be brought back.</summary>
    private static async Task CutAsync(KritzelRuntime runtime, string directory, IReadOnlyList<TranscriptSegment> segments, IReadOnlyList<PrivatePassage> passages)
    {
        using var store = new RemovedTalkStore(Path.Combine(runtime.DataDirectory, "removed"), TimeProvider.System);
        var service = new PrivateTalkService(() => null, (_, _, _) => throw new InvalidOperationException(), store, () => runtime.Settings, TimeProvider.System);
        await service.CutAsync(new PrivateTalkWork(directory, "Webshop", (transcript, token) => TranscriptWriter.WriteAsync(directory, "Webshop", transcript, null, token), (_, _) => Task.CompletedTask, () => { }),
            new TranscriptDocument("local", "parakeet", DateTimeOffset.Now, segments), passages, CancellationToken.None);
    }

    [Fact]
    public void The_line_about_private_talk_says_how_it_stands_and_offers_what_can_be_done()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        TranscriptSegment[] all =
        [
            new(0, 9_000, "Na, wie war dein Wochenende in den Bergen, hat das Wetter gehalten?", "them"),
            new(9_000, 20_000, "Herrlich, wir waren mit den Kindern auf der Hütte.", "me"),
            .. Talk,
            new(400_000, 406_000, "Sag mal_wie geht es eigentlich deinem Rücken?", "them"),
            new(410_000, 415_000, "Zurück zum Webshop, wer testet?", "me"),
            new(600_000, 606_000, "Schönen Urlaub euch und grüß deine Frau!", "them"),
        ];
        WindowThread.Run(() => WithRuntime(runtime =>
        {
            foreach (var state in new[] { "removed", "asked", "open", "sound", "nothing", "never" })
            {
                if (state is "removed" or "never")
                {
                    runtime.Update(settings =>
                    {
                        settings.Summary.Enabled = true;
                        settings.Summary.Backend = "ollama";
                        settings.PrivateTalk.Enabled = state != "never";
                        settings.PrivateTalk.Backend = "summary";
                    });
                    // A change of the settings looks through the folder, which must not find a meeting half made and queue it.
                    Thread.Sleep(500);
                }
                foreach (var folder in Directory.GetDirectories(runtime.Settings.RecordingsDirectory)) Directory.Delete(folder, true);
                // Away from this thread, which would otherwise wait for itself once a window has been open on it.
                var meeting = Task.Run(() => MeetingAsync(runtime.Settings.RecordingsDirectory, "Webshop", all, Note)).GetAwaiter().GetResult();
                void Mark(string name, string text) => File.WriteAllText(Path.Combine(meeting, name), text);
                if (state is "asked" or "open")
                {
                    File.Delete(Path.Combine(meeting, "summary.md"));
                    File.Delete(Path.Combine(meeting, "speakers.off"));
                }
                InEveryLook((language, dark) =>
                {
                    switch (state)
                    {
                        case "removed" or "sound" when !File.Exists(Path.Combine(meeting, PrivateTalkFiles.Record)):
                            Task.Run(() => CutAsync(runtime, meeting, all, [new(1, 2, 0, 20_000), new(6, 6, 400_000, 406_000), new(8, 8, 600_000, 606_000)])).GetAwaiter().GetResult();
                            Mark("summary.md", Note);
                            break;
                        case "asked": PrivateTalkFiles.WriteQuestion(meeting, new PrivateTalkQuestion(0.52, "", [new(1, 2, 0, 20_000)])); break;
                        case "open": Mark(PrivateTalkFiles.Deferred, Localized.T("Claude could not be reached: no connection", "Claude ist nicht erreichbar: keine Verbindung")); break;
                        case "nothing": PrivateTalkFiles.Write(meeting, new PrivateTalkRecord(DateTimeOffset.Now, [], [])); break;
                    }
                    if (state == "sound")
                    {
                        PrivateTalkFiles.Write(meeting, PrivateTalkFiles.Read(meeting)! with { Pending = new([1, 2, 3], OnlySound: true) });
                        Mark(PrivateTalkFiles.Deferred, Localized.T("Filtered in transcript but still present in audio: The file is in use",
                            "Im Transkript entfernt jedoch noch im Audio enthalten: Die Datei wird verwendet"));
                    }
                    var window = new RecordingsWindow(runtime);
                    Themed(window, dark);
                    window.Show();
                    Reload(window);
                    var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                    var name = $"{state}-{In(language, dark)}";
                    Fits(failures, name, root);

                    bool Offered(string button) => Field<Button>(window, button) is { IsVisible: true, IsEnabled: true };
                    var line = Field<WrapPanel>(window, "privateLine");
                    Assert.Equal(state != "never", line.IsVisible);
                    Assert.Equal(PrivateTalkStatus.Read(meeting)?.Text ?? "", Field<TextBlock>(window, "privateText").Text);
                    Assert.Equal(state is "removed" or "sound", Offered("bringBack"));
                    Assert.Equal(state == "asked", Offered("removePrivate"));
                    Assert.Equal(state == "asked", Offered("keepPrivate"));
                    Assert.Equal(state == "open", Offered("useAsItIs"));
                    Assert.Equal(state is "open" or "sound", Offered("finish"));
                    var cut = window.BuildContextMenu().Items.OfType<MenuItem>().FirstOrDefault(item => item.Header is "Remove private talk" or "Privates entfernen");
                    Assert.Equal(state != "never", cut is not null);
                    Assert.False(cut?.IsEnabled ?? false);
                    if (state is "asked" or "open")
                    {
                        var row = Field<DataGrid>(window, "grid").Items[0]!;
                        Assert.Equal(Localized.T("waiting", "wartet"), row.GetType().GetProperty("SummaryText")!.GetValue(row));
                    }

                    if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"recordings-private-{name}.png"), Brand.Backdrop(dark), scale: 1);
                    if (state == "removed")
                    {
                        var menu = window.BuildBringBackMenu(meeting);
                        Assert.Equal(["0:00   Na, wie war dein Wochenende in…", "6:40   Sag mal_wie geht es eigentlich deinem…", "10:00   Schönen Urlaub euch und grüß deine…", Localized.T("All", "Alle")],
                            menu.Items.OfType<MenuItem>().Select(item => ((TextBlock)item.Header).Text));
                        if (!string.IsNullOrWhiteSpace(shots))
                        {
                            // Hung on the button, so that it takes the window's theme, and pictured once it has faded in.
                            var button = Field<Button>(window, "bringBack");
                            menu.PlacementTarget = button;
                            button.ContextMenu = menu;
                            menu.IsOpen = true;
                            var shown = DateTime.UtcNow.AddSeconds(1.5);
                            while (DateTime.UtcNow < shown) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                            Save((FrameworkElement)PresentationSource.FromVisual(menu)!.RootVisual, Path.Combine(shots, $"recordings-private-menu-{In(language, dark)}.png"), Brand.Backdrop(dark), scale: 1.5);
                            menu.IsOpen = false;
                        }
                    }
                    window.Close();
                });
            }

            // An older meeting, with the switch on now.
            using var english = Localized.Use(InterfaceLanguage.English);
            runtime.Update(settings => settings.PrivateTalk.Enabled = true);
            var older = new RecordingsWindow(runtime);
            Themed(older, dark: false);
            older.Show();
            Reload(older);
            Assert.True(older.BuildContextMenu().Items.OfType<MenuItem>().Single(item => item.Header is "Remove private talk").IsEnabled);
            older.Close();
        }));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void The_text_of_the_last_call_goes_with_its_private_talk_and_that_of_a_running_one_stays()
    {
        WindowThread.Run(() => WithRuntime(runtime =>
        {
            var window = new StatusWindow(runtime);
            object Lines() => typeof(StatusWindow).GetField("liveLines", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var append = typeof(StatusWindow).GetMethod("AppendLive", BindingFlags.Instance | BindingFlags.NonPublic)!;
            append.Invoke(window, [new Kritzel.App.Speech.LiveLine(TimeSpan.FromSeconds(1), "me", "Wie war dein Wochenende?")]);
            window.LiveTextRemoved(recording: true);
            Assert.NotEmpty((System.Collections.IEnumerable)Lines());
            window.LiveTextRemoved(recording: false);
            Assert.Empty((System.Collections.IEnumerable)Lines());
            window.Close();
        }));
    }

    [Fact]
    public void The_switches_for_the_extra_functions_lay_out_in_both_languages()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        WindowThread.Run(() => WithRuntime(runtime =>
        {
            foreach (var service in new[] { "none", "ollama", "claude-cli" })
            {
                runtime.Update(settings =>
                {
                    settings.UserName = "Sam Example";
                    settings.Summary.Enabled = service != "none";
                    settings.Summary.Backend = service;
                    settings.Summary.MeetingTypes = settings.Dock.RememberButton = settings.PrivateTalk.Enabled = service != "none";
                    settings.PrivateTalk.Backend = "summary";
                });
                InEveryLook((language, dark) =>
                {
                    foreach (var page in new[] { SettingsPage.General, SettingsPage.Notes })
                    {
                        var form = new SettingsForm(runtime, page);
                        var host = new Border { Width = 860 - 24 - 18, Child = form.View };
                        var window = Themed(new Window { Width = 860, Height = 600, Content = new Canvas { Children = { host } } }, dark);
                        window.Show();
                        Settle(window);
                        Fits(failures, $"{page} {service} {In(language, dark)}", host);
                        if (!string.IsNullOrWhiteSpace(shots))
                            Save(host, Path.Combine(shots, $"settings-{page.ToString().ToLowerInvariant()}-{service}-{In(language, dark)}.png"), Brand.Backdrop(dark), scale: 1);
                        window.Content = null;
                        window.Close();
                        form.Detach();
                    }
                });
            }
        }));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>From a word written over in the transcript to every transcript, and back to this place alone.</summary>
    [Fact]
    public void A_word_changed_in_the_transcript_is_learned_and_can_be_kept_to_its_place()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        WindowThread.Run(() =>
        {
            if (Spelling.IsWord("Haus") is null) return;
            foreach (var language in new[] { InterfaceLanguage.German, InterfaceLanguage.English })
            {
                using var spoken = Localized.Use(language);
                foreach (var dark in new[] { false, true })
                    WithRuntime(runtime =>
                    {
                        var recordings = runtime.Settings.RecordingsDirectory;
                        Directory.CreateDirectory(recordings);
                        TranscriptSegment[] talk = [new(0, 4000, "Krützel schreibt mit und Krützel läuft lokal.", "me"), new(5000, 9000, "Dann nehmen wir Krützel und Cloud Code.", "them")];
                        var directory = Task.Run(() => MeetingAsync(recordings, "Webshop", talk, "Gut", day: 2)).GetAwaiter().GetResult();
                        var other = Task.Run(() => MeetingAsync(recordings, "Retro", talk[..1], "Gut")).GetAwaiter().GetResult();
                        var window = (RecordingsWindow)Themed(new RecordingsWindow(runtime), dark);
                        window.Show();
                        Reload(window);
                        var view = Field<TranscriptView>(window, "transcript");
                        var notice = Field<LearnedNotice>(window, "notice");
                        Assert.False(notice.IsVisible);
                        string Shown() => new System.Windows.Documents.TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text;
                        // Asked for again and again while it is being written.
                        string Stored(string folder)
                        {
                            try
                            {
                                using var reader = new StreamReader(new FileStream(Path.Combine(folder, "transcript.md"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                                return reader.ReadToEnd();
                            }
                            catch (IOException) { return ""; }
                        }
                        void Change(string from, string to)
                        {
                            view.Selection.Select(CorrectionTests.Find(view, from), CorrectionTests.End(view, from));
                            CorrectionTests.Type(view, to);
                            // From the message loop, as a key comes, or what follows would not find back to this thread.
                            window.Dispatcher.InvokeAsync(() => System.Windows.Documents.EditingCommands.EnterParagraphBreak.Execute(null, view));
                            Settle(window);
                        }
                        void Press()
                        {
                            window.Dispatcher.InvokeAsync(() => Visible<Button>(notice).Single().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
                            Settle(window);
                        }

                        // No word at all: learned at once, for all of this call and none of the others.
                        Change("Krützel", "kritzel");
                        Until(window, () => notice.IsVisible);
                        Assert.Contains(Visible<TextBlock>(notice), text => text.Text.Contains("Krützel = kritzel", StringComparison.Ordinal));
                        Until(window, () => !Shown().Contains("Krützel", StringComparison.Ordinal));
                        Assert.Equal("kritzel", runtime.Settings.Transcription.Corrections["Krützel"]);
                        Assert.Contains("Krützel schreibt mit und Krützel", Stored(other));
                        Picture(window, "edit-1-learned");

                        // Only here: the word typed stays, all the others are as they were.
                        Press();
                        Until(window, () => Shown().Contains("wir Krützel", StringComparison.Ordinal));
                        Assert.Contains("kritzel schreibt mit und Krützel", Stored(directory));
                        Assert.Empty(runtime.Settings.Transcription.Corrections);
                        Assert.False(notice.IsVisible);

                        // A word there is: changed here, and asked about.
                        Change("Cloud", "Claude");
                        Until(window, () => notice.IsVisible);
                        Assert.Contains("Claude Code", Stored(directory));
                        Assert.Empty(runtime.Settings.Transcription.Corrections);
                        Picture(window, "edit-2-asked");
                        Press();
                        Until(window, () => runtime.Settings.Transcription.Corrections.GetValueOrDefault("Cloud") == "Claude");

                        // Another word is a matter of the sentence, and switched off nothing is learned at all.
                        Change("lokal", "daheim");
                        Until(window, () => Stored(directory).Contains("daheim", StringComparison.Ordinal));
                        runtime.Update(settings => settings.Transcription.LearnCorrections = false);
                        Change("wir Krützel", "wir kritzel");
                        Until(window, () => Stored(directory).Contains("wir kritzel", StringComparison.Ordinal));
                        Settle(window);
                        Assert.Single(runtime.Settings.Transcription.Corrections);
                        Assert.False(notice.IsVisible);
                        window.Close();

                        void Picture(Window shown, string name)
                        {
                            Settle(shown);
                            var root = (FrameworkElement)VisualTreeHelper.GetChild(shown, 0);
                            Fits(failures, $"{name} {In(language, dark)}", root);
                            if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"{name}-{In(language, dark)}.png"), Brand.Backdrop(dark));
                        }
                    });
            }
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static void Until(Window window, Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!done() && DateTime.UtcNow < until) window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.True(done());
    }

    /// <summary>From the word selected in a transcript to the corrected one, and the list of what was learned.</summary>
    [Fact]
    public void A_word_is_corrected_from_the_transcript_and_kept_in_the_list()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        WindowThread.Run(() =>
        {
            foreach (var language in new[] { InterfaceLanguage.German, InterfaceLanguage.English })
            {
                using var spoken = Localized.Use(language);
                foreach (var dark in new[] { false, true })
                    WithRuntime(runtime =>
                    {
                        var recordings = runtime.Settings.RecordingsDirectory;
                        Directory.CreateDirectory(recordings);
                        TranscriptSegment[] talk = [new(0, 4000, "Krützel schreibt mit und Krützel läuft lokal.", "me"), new(5000, 9000, "Dann nehmen wir Krützel.", "them")];
                        // Off this thread, which the windows before made one that waits for itself.
                        var directory = Task.Run(() => MeetingAsync(recordings, "Webshop", talk, "Gut", day: 2)).GetAwaiter().GetResult();
                        Task.Run(() => MeetingAsync(recordings, "Retro", talk[..1], "Gut")).GetAwaiter().GetResult();
                        var window = (RecordingsWindow)Themed(new RecordingsWindow(runtime), dark);
                        window.Show();
                        Reload(window);
                        var correct = Field<Button>(window, "correct");
                        Assert.False(correct.IsEnabled);
                        var preview = Field<MarkdownPreview>(window, "transcript");
                        var start = preview.Document.ContentStart;
                        while (start.GetTextInRun(System.Windows.Documents.LogicalDirection.Forward).IndexOf("Krützel", StringComparison.Ordinal) < 0)
                            start = start.GetNextContextPosition(System.Windows.Documents.LogicalDirection.Forward)!;
                        start = start.GetPositionAtOffset(start.GetTextInRun(System.Windows.Documents.LogicalDirection.Forward).IndexOf("Krützel", StringComparison.Ordinal))!;
                        preview.Selection.Select(start, start.GetPositionAtOffset("Krützel ".Length)!);
                        Assert.True(correct.IsEnabled);
                        Picture(window, "correct-1-selected");

                        var word = Kritzel.Core.Processing.Corrections.Chosen(preview.Selection.Text);
                        var dialog = (WordDialog)Themed(new WordDialog(null, new WordChange(word, word), entry => _ = Task.Run(() => runtime.CorrectAsync(directory, entry.Heard, entry.Meant)), fromTranscript: true), dark);
                        dialog.Show();
                        var boxes = Visible<TextBox>(dialog).ToArray();
                        var save = Visible<Button>(dialog).Single(button => Words(button) is "Speichern" or "Save"); // A text field has a button of its own.
                        Assert.Equal("Krützel", boxes[0].Text);
                        Assert.False(save.IsEnabled);
                        Assert.Equal("Krützel", boxes[1].Text);
                        boxes[0].Text = "kritzel";
                        Assert.True(save.IsEnabled);
                        Picture(dialog, "correct-2-dialog");
                        save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Assert.False(dialog.IsVisible);
                        Until(window, () => new System.Windows.Documents.TextRange(preview.Document.ContentStart, preview.Document.ContentEnd).Text.Contains("nehmen wir kritzel", StringComparison.Ordinal));
                        Assert.DoesNotContain("Krützel", File.ReadAllText(Path.Combine(directory, "transcript.md")));
                        Picture(window, "correct-3-done");

                        Until(window, () => runtime.Settings.Transcription.Corrections.Count == 1);
                        runtime.SetWord(null, new WordChange("Cloud Code", "Claude Code"));
                        runtime.SetWord(null, new WordChange("", " Horváth "));
                        var list = Themed(new DictionaryWindow(runtime, null), dark);
                        list.Show();
                        Picture(list, "correct-4-list");

                        // An entry from the past is changed: a word alone gets its misspelling.
                        var edit = (WordDialog)Themed(new WordDialog(null, new WordChange("", "Horváth"), entry => runtime.SetWord(new WordChange("", "Horváth"), entry)), dark);
                        edit.Show();
                        Picture(edit, "correct-5-word");
                        var toggle = Visible<System.Windows.Controls.CheckBox>(edit).Single();
                        toggle.IsChecked = true;
                        toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Settle(edit);
                        save = Visible<Button>(edit).Single(button => Words(button) is "Speichern" or "Save");
                        Assert.False(save.IsEnabled);
                        Visible<TextBox>(edit).Last().Text = "Horwart";
                        Assert.True(save.IsEnabled);
                        Picture(edit, "correct-6-misspelling");
                        save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Assert.Empty(runtime.Settings.Transcription.Words);
                        Assert.Equal("Horváth", runtime.Settings.Transcription.Corrections["Horwart"]);

                        Until(list, () => Visible<Button>(list).Count(button => Words(button) is "Entfernen" or "Remove") == 3);
                        var remove = Visible<Button>(list).First(button => Words(button) is "Entfernen" or "Remove");
                        remove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Assert.Equal(2, runtime.Settings.Transcription.Corrections.Count);
                        Until(list, () => Visible<Button>(list).Count(button => Words(button) is "Entfernen" or "Remove") == 2);

                        // Many of them are searched.
                        foreach (var name in new[] { "Tarabela", "Voltaeris", "Lindqvist", "Siemens", "Kubernetes", "Offenburg", "Marburg" }) runtime.SetWord(null, new WordChange("", name));
                        var search = Field<TextBox>(list, "search");
                        Until(list, () => search.IsVisible);
                        search.Text = "tarab";
                        Until(list, () => Visible<Button>(list).Count(button => Words(button) is "Entfernen" or "Remove") == 1);
                        Picture(list, "correct-7-search");
                        list.Close();
                        window.Close();

                        void Picture(Window shown, string name)
                        {
                            Settle(shown);
                            var root = (FrameworkElement)VisualTreeHelper.GetChild(shown, 0);
                            Fits(failures, $"{name} {In(language, dark)}", root);
                            if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"{name}-{In(language, dark)}.png"), Brand.Backdrop(dark));
                        }
                    });
            }
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
