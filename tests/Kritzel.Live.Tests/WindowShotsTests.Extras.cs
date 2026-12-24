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

    /// <summary>Everything a button or a tab says fits on it, and nothing runs out of the window.</summary>
    private static void Fits(List<string> failures, string name, FrameworkElement root)
    {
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
                        Mark(PrivateTalkFiles.Deferred, Localized.T("Private passages were cut from the transcript, but are still in the kept sound: The file is in use",
                            "Private Stellen sind aus dem Transkript entfernt, im behaltenen Ton aber noch zu hören: Die Datei wird verwendet"));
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
}
