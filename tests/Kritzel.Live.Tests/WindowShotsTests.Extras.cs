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
