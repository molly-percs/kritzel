using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kritzel.App;
using Kritzel.App.Guest;
using Kritzel.Core.Captions;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Kritzel.Core.Recording;
using Microsoft.Web.WebView2.Core;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Looks at the process before any test of this class opens a page: everything
/// around the guest has run by then, and nothing of WebView2 may be loaded.
/// </summary>
public sealed class BeforeAnyPage
{
    public IReadOnlyList<string> Loaded { get; private set; } = [];
    public bool FolderMade { get; private set; }

    public BeforeAnyPage() => GuestStage.Run(stage =>
    {
        WindowShotsTests.WithRuntime(runtime =>
        {
            new SettingsForm(runtime, SettingsPage.General).Detach();
        });
        stage.Coordinator.BringIn("no link in here");
        GuestStage.Wait(0.5);
        FolderMade = Directory.Exists(GuestProfile.Folder(stage.Data));
        Loaded =
        [
            .. AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name ?? ""),
            .. Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(module => module.ModuleName),
        ];
    });
}

/// <summary>
/// The guest's window with a real browser and pages that imitate the platforms.
/// Every request is answered here and the browser can resolve no name, so no
/// test can reach a real meeting.
/// </summary>
public sealed class GuestWindowTests(BeforeAnyPage before) : IClassFixture<BeforeAnyPage>
{
    private const string ZoomLink = "https://zoom.us/j/12345678901?pwd=made-up";
    private const string ZoomCall = "https://app.zoom.us/wc/12345678901/join";
    private const string MeetLink = "https://meet.google.com/abc-defg-hij";
    private const string TeamsLink = "https://teams.microsoft.com/meet/1234567890123?p=made-up";

    [Fact]
    public void Nothing_of_WebView2_is_loaded_before_a_page_is_opened()
    {
        Assert.NotEmpty(before.Loaded);
        Assert.DoesNotContain(before.Loaded, name => name.Contains("WebView2", StringComparison.OrdinalIgnoreCase));
        Assert.False(before.FolderMade);
    }

    [Fact]
    public void Zoom_goes_from_outside_to_joined_to_unknown_and_back_and_is_gone_with_its_page()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages();
            stage.Coordinator.BringIn("Join Zoom Meeting: " + ZoomLink);
            var window = stage.Window!;
            Assert.True(window.IsRevealed);
            Assert.True(GuestStage.Until(() => pages.Asked.Contains(ZoomLink), 30), "The page was not opened.");
            // The page tries its desktop app by itself, as Zoom does. That is stopped and is no failed page.
            Assert.True(GuestStage.Until(() => window.Noted.Contains("Desktop app", StringComparison.Ordinal), 10), window.Noted);
            Assert.Equal("\"zoom start\"", pages.Script("document.title"));

            pages.Script($"location.href = '{ZoomCall}'");
            Assert.True(GuestStage.Until(() => pages.Script("document.title") == "\"zoom call\"", 10));
            // A "Leave" button that is there and hidden is no sign, wherever it is.
            GuestStage.Wait(5);
            Assert.Equal(GuestState.Outside, window.State);
            Assert.Equal(["pause"], stage.Recording.Asked);

            pages.Script("show(true)");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Joined, 6), window.Said);
            Assert.StartsWith("In call |", window.Said, StringComparison.Ordinal);
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 2, 2));

            // The sign goes for a moment, then for good.
            pages.Script("show(false)");
            GuestStage.Wait(5);
            Assert.Equal(GuestState.Joined, window.State);
            Assert.True(GuestStage.Until(() => window.State == GuestState.Unknown, 10), window.Said);
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 3, 2));
            Assert.Equal(GuestHold.Lost, stage.Coordinator.Hold);

            pages.Script("show(true)");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Joined, 6));
            pages.Script("location.href = 'https://app.zoom.us/wc/leave'");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Gone, 3), window.Said);
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 5, 2));
            Assert.Equal(["pause", "resume", "pause", "resume", "pause"], stage.Recording.Asked);
        });
    }

    [Fact]
    public void In_Teams_the_guest_joins_by_itself_and_never_twice()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages();
            stage.Settings.Guest.Name = "Notes (for Deniz)";
            stage.Coordinator.BringIn(TeamsLink);
            var window = stage.Window!;
            Assert.True(GuestStage.Until(() => window.Said.StartsWith("Waiting in lobby", StringComparison.Ordinal), 40), window.Said);
            // The bar asks for the admission; no window comes up for it.
            Assert.Equal((GuestHold.Lobby, false), (stage.Coordinator.Hold, window.IsRevealed));
            // The browser and the processes it started are the ones left out of the call's sound.
            var processes = RenderSessions.ProcessTable();
            var guests = processes.Keys.Where(id => RenderSessions.IsOwnWebView(id, processes, Environment.ProcessId, _ => null)).ToList();
            Assert.True(guests.Count > 1, $"{guests.Count} processes were taken for the guest's.");
            Assert.All(processes.Where(entry => entry.Value.Parent == Environment.ProcessId && entry.Value.Name == "msedgewebview2.exe"), entry => Assert.Contains(entry.Key, guests));
            // Without sound, under a name Teams accepts, with a drawing for a camera, and with no real one.
            Assert.Equal("\"Notes for Deniz|silent|1\"", pages.Script("joined"));
            Assert.Equal("\"video\"", pages.Script("camera"));
            Assert.Equal("\"NotAllowedError\"", pages.Script("microphone"));
            Assert.Equal(GuestState.Outside, window.State);
            Assert.Equal(["pause"], stage.Recording.Asked);

            int Pictures() => int.TryParse(pages.Script("window.pictures"), out var count) ? count : 0;
            Assert.True(GuestStage.Until(() => Pictures() >= 3, 15), $"{Pictures()} pictures in the lobby.");
            pages.Script("letIn()");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Joined, 5), window.Said);
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 2, 2));
            Assert.Equal((GuestHold.None, false), (stage.Coordinator.Hold, window.IsRevealed));
            // The sign is still seen while the window is out of sight, and the others still get the logo.
            GuestStage.Wait(2);
            var pictures = Pictures();
            GuestStage.Wait(10);
            Assert.True(Pictures() - pictures >= 5, $"{Pictures() - pictures} pictures in ten seconds.");
            Assert.Equal(GuestState.Joined, window.State);

            // Out of sight it is hidden from the page too, and the others' cameras are off after one press.
            Assert.Equal("\"hidden\"", pages.Script("document.visibilityState"));
            Assert.Equal(("1", "1"), (pages.Script("menus"), pages.Script("switched")));
            stage.Coordinator.BringIn();
            Assert.True(window.IsRevealed);
            Assert.True(GuestStage.Until(() => pages.Script("document.visibilityState") == "\"visible\"", 5), "The page stayed hidden.");
            // Minimized by the person it is as quiet as before.
            window.WindowState = WindowState.Minimized;
            Assert.True(GuestStage.Until(() => pages.Script("document.visibilityState") == "\"hidden\"", 5), "The page went on drawing.");

            pages.Script("end()");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Gone, 5), window.Said);
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 3, 2));
            // Whoever took the guest out does not get it back, not even when the page begins anew.
            pages.Script("location.reload()");
            GuestStage.Wait(5);
            Assert.Equal("\"start\"", pages.Script("document.title"));
            Assert.Equal(GuestState.Gone, window.State);
        });
    }

    [Fact]
    public void A_Teams_page_that_leads_nowhere_or_crashes_comes_up_for_the_person()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages { Teams = "<title>sign in</title>" };
            GuestWindow? window = null;
            using var coordinator = new GuestCoordinator(stage.Recording, () => stage.Settings, stage.Data);
            coordinator.BeforeShow = shown =>
            {
                GuestStageSet.OutOfSight(window = shown);
                shown.StuckAfter = TimeSpan.FromSeconds(20);
            };
            coordinator.BringIn(TeamsLink);
            Assert.True(GuestStage.Until(() => pages.Script("document.title") == "\"sign in\"", 15));
            Assert.False(window!.IsRevealed);
            Assert.True(GuestStage.Until(() => window.IsRevealed, 25), window.Said);
            Assert.StartsWith("Join blocked", window.Said, StringComparison.Ordinal);
            Assert.Equal(GuestHold.Waiting, coordinator.Hold);
            window.Close();

            pages.Teams = null;
            coordinator.BringIn(TeamsLink);
            Assert.True(GuestStage.Until(() => coordinator.Hold == GuestHold.Lobby, 40), window.Said);
            Assert.False(window.IsRevealed);
            Process.GetProcessById(pages.BrowserProcess).Kill();
            Assert.True(GuestStage.Until(() => window.IsRevealed, 10), window.Said);
        });
    }

    [Fact]
    public void Who_speaks_in_Teams_ends_up_with_a_name_in_the_transcript()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages();
            var session = Directory.CreateDirectory(Path.Combine(stage.Data, "session")).FullName;
            var started = DateTimeOffset.Now;
            stage.Recording.Session = new GuestSession(session, started, true);
            long Now() => (long)(DateTimeOffset.Now - started).TotalMilliseconds;
            TranscriptSegment Spoken(string who, double seconds)
            {
                pages.Script($"speak({who})");
                var from = Now();
                GuestStage.Wait(seconds);
                var segment = new TranscriptSegment(from, Now(), "Worte", "them");
                pages.Script("speak()");
                GuestStage.Wait(1);
                return segment;
            }

            stage.Coordinator.BringIn(TeamsLink);
            var window = stage.Window!;
            Assert.True(GuestStage.Until(() => window.Said.StartsWith("Waiting in lobby", StringComparison.Ordinal), 40), window.Said);
            pages.Script("roster()");
            pages.Script("letIn()");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Joined, 5), window.Said);
            // While the recording is paused nobody is written down.
            Spoken("201", 1.5);
            Assert.False(File.Exists(Path.Combine(session, SpeakingLog.FileName)) && SpeakingLog.Read(session).Count > 0);
            stage.Recording.Session = stage.Recording.Session with { IsPaused = false };

            // Anna is on the list of participants. Ben is not, and only his frame tells who he is.
            var said = new[] { Spoken("201", 3), Spoken("305", 7), Spoken("201", 3), Spoken("201, 305", 3) };
            stage.Recording.End();
            Assert.True(GuestStage.Until(() => !window.IsVisible, 5));

            var naming = TeamsCaptionNaming.Apply(session, new TranscriptDocument("local", "test", started, said), new Dictionary<string, string>(), stage.Settings);
            Assert.Equal(["Anna Beispiel", "Ben Muster", "Anna Beispiel", "them"],
                naming.Transcript.Segments.Select(segment => naming.Names.GetValueOrDefault(segment.Speaker!, segment.Speaker!)));
            Assert.Contains("\"learned_from_frames\":1", File.ReadAllText(Path.Combine(session, SpeakingLog.DiagnosticFileName)), StringComparison.Ordinal);
            Assert.DoesNotContain("Anna", File.ReadAllText(Path.Combine(session, SpeakingLog.DiagnosticFileName)), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void In_Meet_only_the_person_says_so_and_a_new_address_a_reload_or_a_crash_ends_it()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages();
            stage.Coordinator.BringIn(MeetLink);
            var window = stage.Window!;
            Assert.True(GuestStage.Until(() => pages.Script("document.title") == "\"meet call\"", 30));
            // The page shows a "Leave" button in plain sight. It has never been checked there, so it means nothing.
            GuestStage.Wait(5);
            Assert.Equal(GuestState.Outside, window.State);
            Assert.Contains("Manual confirmation required for Google Meet", window.Said, StringComparison.Ordinal);

            void SayJoined()
            {
                Assert.Equal("Confirm bot joined", window.AnswerButton.Content);
                Press(window.AnswerButton);
                Assert.Equal(GuestState.Joined, window.State);
                Assert.Equal("Confirm bot left", window.AnswerButton.Content);
            }

            SayJoined();
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 2, 2));
            // Whatever follows the ? and the # is the page's own business.
            pages.Script("history.replaceState(null, '', location.pathname + '?a=1#b')");
            // So is a try to start the desktop app.
            pages.Script("location.href = 'someapp:/meet/1'");
            GuestStage.Wait(12);
            Assert.Equal(GuestState.Joined, window.State);

            pages.Script("history.pushState(null, '', '/left')");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Gone, 3), window.Said);
            SayJoined();
            pages.Script("location.reload()");
            Assert.True(GuestStage.Until(() => window.State == GuestState.Gone, 5), window.Said);
            GuestStage.Wait(1);
            SayJoined();
            Press(window.AnswerButton);
            Assert.Equal(GuestState.Gone, window.State);
            SayJoined();
            Process.GetProcessById(pages.BrowserProcess).Kill();
            Assert.True(GuestStage.Until(() => window.State == GuestState.Unknown, 10), window.Said);
            Assert.False(window.AnswerButton.IsEnabled);
            Assert.True(GuestStage.Until(() => stage.Recording.Asked[^1] == "pause", 2));
        });
    }

    [Fact]
    public void The_page_gets_no_microphone_no_sound_and_nowhere_else_to_go()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages();
            stage.Coordinator.BringIn(ZoomLink);
            var window = stage.Window!;
            Assert.True(GuestStage.Until(() => pages.Script("document.title") == "\"zoom start\"", 30));
            // The page tries its desktop app a moment after it opened; what it does next must not run into that.
            Assert.True(GuestStage.Until(() => window.Noted.Contains("Desktop app", StringComparison.Ordinal), 10), window.Noted);
            Assert.True(pages.Muted);
            pages.Unmute();
            Assert.True(GuestStage.Until(() => pages.Muted, 5), "The guest could be unmuted.");

            pages.Script("navigator.mediaDevices.getUserMedia({ audio: true }).then(() => window.mic = 'granted', refused => window.mic = refused.name)");
            pages.Script("Notification.requestPermission().then(answer => window.notes = answer)");
            Assert.True(GuestStage.Until(() => pages.Script("window.mic") != "null" && pages.Script("window.notes") != "null", 10));
            Assert.NotEqual("\"granted\"", pages.Script("window.mic"));
            Assert.Equal("\"denied\"", pages.Script("window.notes"));

            // A server of its own hears whether a refused address is asked at all.
            var elsewhere = new TcpListener(IPAddress.Loopback, 0);
            elsewhere.Start();
            pages.Script($"location.href = 'http://127.0.0.1:{((IPEndPoint)elsewhere.LocalEndpoint).Port}/signin'");
            Assert.True(GuestStage.Until(() => window.Noted.Contains("127.0.0.1", StringComparison.Ordinal), 5), window.Noted);
            pages.Script("window.heard = []; addEventListener('message', message => heard.push(message.origin))");
            foreach (var host in new[] { "frame.example.com", "www.google.com" })
                pages.Script($"document.body.append(Object.assign(document.createElement('iframe'), {{ src: 'https://{host}/' }}))");
            pages.Script("window.open('https://window.example.com/')");
            Assert.True(GuestStage.Until(() => pages.Script("heard.length") != "0", 10), "The frame that is allowed did not load.");
            GuestStage.Wait(1);
            Assert.Equal("[\"https://www.google.com\"]", pages.Script("heard"));
            Assert.Equal("\"zoom start\"", pages.Script("document.title"));
            Assert.DoesNotContain(pages.Asked, address => address.Contains("window.example.com", StringComparison.Ordinal));
            // The browser may knock in advance, but it must not ask for anything.
            while (elsewhere.Pending())
            {
                using var knock = elsewhere.AcceptTcpClient();
                Assert.Equal(0, knock.Available);
            }
            elsewhere.Stop();
            Assert.Equal("\"en-US\"", pages.Script("navigator.language"));

            // What the page left behind goes with the window.
            var profile = Assert.Single(Directory.GetDirectories(GuestProfile.Folder(stage.Data)));
            window.Close();
            Assert.True(GuestStage.Until(() => !Directory.Exists(profile), 20), "The guest's profile is still there.");
        });
    }

    [Fact]
    public void The_search_goes_on_until_a_call_is_open()
    {
        if (!LocalPages.CanRun) return;
        GuestStage.Run(stage =>
        {
            using var pages = new LocalPages();
            var answers = new Queue<string?>([null, "https://meet.google.com/abc-defg-hij"]);
            using var coordinator = new GuestCoordinator(stage.Recording, () => stage.Settings, stage.Data, () => () => Task.FromResult(answers.Dequeue()));
            GuestWindow? window = null;
            coordinator.BeforeShow = shown => GuestStageSet.OutOfSight(window = shown);
            coordinator.BringIn();
            Assert.False(window!.IsRevealed);
            Assert.True(GuestStage.Until(() => pages.Script("document.title") == "\"meet call\"", 40));
            // In Meet the steps are the person's, so the window came up with the link.
            Assert.True(window.IsRevealed);
            Assert.Empty(answers);
        });
    }

    /// <summary>
    /// The whole way into a real call that is open on this computer. Only with
    /// KRITZEL_REAL_CALL set to the seconds the guest is to stay, because it
    /// needs a Teams call of one's own and somebody who lets the guest in.
    /// </summary>
    [Fact]
    public void Into_the_real_call_that_is_open()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("KRITZEL_REAL_CALL"), out var seconds)) return;
        GuestStage.Run(stage =>
        {
            stage.Settings.UserName = Environment.GetEnvironmentVariable("KRITZEL_REAL_NAME");
            using var coordinator = new GuestCoordinator(stage.Recording, () => stage.Settings, stage.Data, () => new OpenCallFinder().FindAsync);
            GuestWindow? window = null;
            coordinator.BeforeShow = shown => GuestStageSet.OutOfSight(window = shown);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            coordinator.BringIn();
            var said = "";
            var there = GuestStage.Until(() =>
            {
                if (window!.Said != said) Console.WriteLine($"{watch.Elapsed.TotalSeconds:N1} s: {said = window.Said}");
                return window.State == GuestState.Joined;
            }, 120);
            Assert.True(there, window!.Said + " | " + window.Noted);
            Console.WriteLine($"{watch.Elapsed.TotalSeconds:N1} s: in the call");
            GuestStage.Wait(seconds);
            Assert.Equal(GuestState.Joined, window.State);
            Assert.Equal(["pause", "resume"], stage.Recording.Asked);
        });
    }

    [Fact]
    public void From_the_bar_the_recording_waits_and_goes_on_with_the_guest_or_without_it()
    {
        if (LocalPages.CanRun) SideDockTests.FromTheClickToTheGuestAndOnWithoutIt();
    }

    [Fact]
    public void From_the_bar_the_guest_joins_Teams_with_no_window_in_sight()
    {
        if (LocalPages.CanRun) SideDockTests.IntoTeamsOutOfSight(TeamsLink);
    }

    [Fact]
    public void A_text_without_a_meeting_opens_no_page_and_says_so_when_asked_to()
    {
        GuestStage.Run(stage =>
        {
            stage.Coordinator.BringIn("https://example.com/j/1");
            var window = stage.Window!;
            Assert.False(window.AnswerButton.IsEnabled);
            var open = Descendants<Button>(window).Single(button => button.Content as string == "Open page");
            Press(open);
            Assert.Contains("Supported links: Teams / Zoom / Google Meet", window.Noted, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_window_lays_out_in_both_languages_and_themes_with_nothing_clipped()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        GuestStage.Run(stage =>
        {
            foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
            foreach (var dark in new[] { false, true })
            {
                using var spoken = Localized.Use(language);
                var words = new GuestWords(GuestNotice.GuestName(null, "Alexandra Mustermann"), GuestNotice.OwnName("Alexandra Mustermann"), GuestNotice.ChatSentence(stage.Settings));
                var window = new GuestWindow(words, null, () => throw new InvalidOperationException("no page here"));
                GuestStageSet.OutOfSight(window, dark);
                window.Show();
                foreach (var width in new[] { window.Width, window.MinWidth })
                {
                    window.Width = width;
                    window.Height = width == window.MinWidth ? window.MinHeight : window.Height;
                    GuestStage.Wait(0.2);
                    // The whole window, title bar and its buttons included.
                    var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                    foreach (var button in Descendants<Button>(window))
                    {
                        button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        var wanted = button.DesiredSize.Width - button.Margin.Left - button.Margin.Right;
                        var end = button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), root);
                        if (button.ActualWidth < wanted - 0.5 || end.X > root.ActualWidth + 0.5 || end.Y > root.ActualHeight + 0.5)
                            failures.Add($"{language} {(dark ? "dark" : "light")} {width:0}: '{button.Content}'");
                    }
                    if (!string.IsNullOrWhiteSpace(shots)) Save(root, Path.Combine(shots, $"guest-{language}-{(dark ? "dark" : "light")}-{width:0}.png"), Brand.Backdrop(dark));
                }
                window.Close();
            }
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void The_settings_row_says_beta_and_is_off_until_switched_on()
    {
        WindowThread.Run(() => WindowShotsTests.WithRuntime(runtime =>
        {
            var form = new SettingsForm(runtime, SettingsPage.General);
            Assert.Contains(Logical<TextBlock>(form.View), text => text.Text.Contains("Beta", StringComparison.Ordinal));
            var toggle = Assert.Single(Logical<CheckBox>(form.View), box => System.Windows.Automation.AutomationProperties.GetName(box) == "kritzel-Bot");
            Assert.False(toggle.IsChecked);
            toggle.IsChecked = true;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
            Assert.True(runtime.Settings.Guest.Enabled);
            form.Detach();
        }));
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static IEnumerable<T> Logical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in Logical<T>(child)) yield return nested;
        }
    }

    private static void Save(FrameworkElement root, string path, Color backdrop)
    {
        var area = new Rect(0, 0, root.ActualWidth + 32, root.ActualHeight + 32);
        var picture = new DrawingVisual();
        using (var context = picture.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(backdrop), null, area);
            context.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None }, null, new Rect(16, 16, root.ActualWidth, root.ActualHeight));
        }
        var drawn = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        drawn.Render(picture);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(drawn));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }
}

/// <summary>Stands in for the internet: answers every address the guest's browser asks for with a page made here.</summary>
internal sealed class LocalPages : IDisposable
{
    private const string ZoomStart = """
        <title>zoom start</title><p>Join from browser</p>
        <script>setTimeout(() => location.href = 'zoommtg://zoom.us/join?confno=1', 300)</script>
        """;

    // As Zoom has it: the client in a frame of the same origin, its button there before the call and hidden.
    private const string ZoomCall = """
        <title>zoom call</title>
        <iframe id="client" src="/client" width="600" height="400"></iframe>
        <script>function show(yes) { document.getElementById('client').contentDocument.getElementById('leave').style.display = yes ? '' : 'none'; }</script>
        """;

    private const string ZoomClient = """<title>client</title><button id="leave" aria-label="Leave" style="display:none">Leave</button>""";

    // The steps and the ids seen on 25 December 2026. The name counts only when the page heard of it, and brackets are refused.
    private const string TeamsCall = """
        <title>start</title><body><button data-tid="joinOnWeb" onclick="before()">Continue</button>
        <script>
        let name = '', times = 0, joined = '', camera = '', microphone = '';
        function before() {
          document.title = 'before';
          document.body.innerHTML = `<div id="ask"><button data-focus-target="gum-continue" onclick="this.parentElement.remove()">Continue without audio or video</button></div>
            <input data-tid="prejoin-display-name-input"><input type="radio" name="sound" aria-label="Computer audio" checked>
            <input type="radio" name="sound" id="none" aria-label="Don't use audio"><button data-tid="prejoin-join-button">Join now</button>`;
          const join = document.querySelector('[data-tid=prejoin-join-button]');
          document.querySelector('[data-tid=prejoin-display-name-input]').addEventListener('input', event => name = /[()]/.test(event.target.value) ? '' : event.target.value);
          join.onclick = () => { joined = [name, document.getElementById('none').checked ? 'silent' : 'loud', ++times].join('|'); join.disabled = true; };
          navigator.mediaDevices.getUserMedia({ video: true }).then(async stream => { camera = stream.getTracks().map(track => track.kind).join(); await call(stream); });
          navigator.mediaDevices.getUserMedia({ audio: true }).catch(refused => microphone = refused.name);
        }
        // A call from the page to itself, to count the pictures that arrive on the other side.
        let there;
        async function call(stream) {
          const here = new RTCPeerConnection();
          there = new RTCPeerConnection();
          here.onicecandidate = event => there.addIceCandidate(event.candidate);
          there.onicecandidate = event => here.addIceCandidate(event.candidate);
          here.addTrack(stream.getVideoTracks()[0], stream);
          here.addTransceiver('audio');
          await here.setLocalDescription();
          await there.setRemoteDescription(here.localDescription);
          await there.setLocalDescription();
          await here.setRemoteDescription(there.localDescription);
          setInterval(async () => (await there.getStats()).forEach(entry => { if (entry.type === 'inbound-rtp') window.pictures = entry.framesReceived; }), 500);
        }
        let menus = 0, switched = 0;
        function letIn() {
          document.body.innerHTML = `<button id="hangup-button">Leave</button><button id="custom-view-button" onclick="menu()">View</button>
            <div data-tid="Ben Muster" data-stream-type="Video"><span data-tid="voice-level-stream-outline"></span></div>`;
        }
        function menu() {
          menus++;
          document.body.insertAdjacentHTML('beforeend', '<button id="toggle-incoming-video-button" onclick="switched++; this.remove()">Turn off incoming video</button>');
        }
        // Who is in the sound, as the browser would say it, and whose frame is lit.
        let voices = [];
        RTCRtpReceiver.prototype.getContributingSources = () => voices.map(source => ({ source, timestamp: performance.now() }));
        function speak(...sources) {
          voices = sources;
          document.querySelector('[data-tid=voice-level-stream-outline]').setAttribute('data-is-speaking', sources.includes(305));
        }
        function roster() {
          JSON.parse('{"participants":{"a":{"details":{"displayName":"Anna Beispiel"},"endpoints":{"1":{"call":{"mediaStreams":[{"type":"audio","sourceId":201}]}}}}}}');
        }
        function end() { document.body.innerHTML = '<button data-tid="anon-meeting-end-screen-rejoin-button">Rejoin</button>'; }
        </script>
        """;

    private CoreWebView2? core;

    public LocalPages()
    {
        // No name resolves, so a request this class failed to answer gets no further than this computer.
        GuestBrowser.TestArguments = "--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\" --disable-features=WebRtcHideLocalIpsWithMdns";
        GuestBrowser.TestPrepare = Prepare;
    }

    public static bool CanRun
    {
        get
        {
            try { return CoreWebView2Environment.GetAvailableBrowserVersionString() is not null; }
            catch (WebView2RuntimeNotFoundException) { return false; }
        }
    }

    /// <summary>Another page in place of the way into a Teams call.</summary>
    public string? Teams { get; set; }
    public List<string> Asked { get; } = [];
    public bool Muted => core!.IsMuted;
    public int BrowserProcess => (int)core!.BrowserProcessId;

    public void Unmute() => core!.IsMuted = false;

    /// <summary>Does on the page what a person or the platform would do, and gives back what the script answers.</summary>
    public string Script(string script)
    {
        if (core is null) return "";
        var answer = core.ExecuteScriptAsync(script);
        return GuestStage.Until(() => answer.IsCompleted, 10) ? answer.Result : "";
    }

    private void Prepare(CoreWebView2 prepared)
    {
        core = prepared;
        prepared.AddWebResourceRequestedFilter("https://*", CoreWebView2WebResourceContext.All);
        prepared.WebResourceRequested += (_, args) =>
        {
            Asked.Add(args.Request.Uri);
            var uri = new Uri(args.Request.Uri);
            var body = (uri.Host, uri.AbsolutePath) switch
            {
                ("zoom.us", _) => ZoomStart,
                ("app.zoom.us", "/client") => ZoomClient,
                ("app.zoom.us", "/wc/12345678901/join") => ZoomCall,
                ("app.zoom.us", _) => "<title>left</title>",
                ("teams.microsoft.com", _) => Teams ?? TeamsCall,
                ("meet.google.com", _) => """<title>meet call</title><button aria-label="Leave">Leave</button>""",
                ("frame.example.com" or "www.google.com", _) => "<script>parent.postMessage('here', '*')</script>",
                _ => null,
            };
            args.Response = prepared.Environment.CreateWebResourceResponse(
                new MemoryStream(Encoding.UTF8.GetBytes(body ?? "")), body is null ? 404 : 200, body is null ? "Not Found" : "OK", "Content-Type: text/html; charset=utf-8");
        };
    }

    public void Dispose()
    {
        GuestBrowser.TestArguments = null;
        GuestBrowser.TestPrepare = null;
    }
}
