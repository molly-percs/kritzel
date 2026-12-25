using System.IO;
using System.Windows;
using System.Windows.Controls;
using Kritzel.App;
using Kritzel.App.Guest;
using Kritzel.Core.Dock;
using Kritzel.Core.Localization;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// The visible guest on the bar, with the real recorder and the real window of
/// the guest behind it; only the sound and the meeting's page are made up.
/// </summary>
public sealed partial class SideDockTests
{
    private sealed record GuestBar(World World, DockController Controller, RecordingCoordinator Recorder, GuestCoordinator Guest)
    {
        public GuestWindow? Window { get; set; }
        public SideDock Dock => Controller.Dock;
        /// <summary>What each button is called: its symbol's name, or the words on it.</summary>
        private static string Called(Button button) => button.Content as string ?? Name(button);
        public string[] Names() => SideDockTests.Buttons(Dock.Surface).Select(Called).ToArray();
        public Button Button(string name) => SideDockTests.Buttons(Dock.Surface).Single(button => Called(button) == name);

        /// <summary>Waits until the open panel says so.</summary>
        public void Says(string text) => SideDockTests.Until(() => Visible<TextBlock>(Dock.Surface).Any(block => block.Text == text) && !Dock.Animating, Dock);
    }

    private static void WithGuest(Action<GuestBar> body, bool enabled = true) => GuestStage.Run(stage =>
    {
        var world = new World();
        world.Settings.Guest.Enabled = enabled;
        world.Settings.UserName = "Deniz";
        var options = new AutoRecordOptions(false, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(10), TimeSpan.FromHours(5));
        var recorder = new RecordingCoordinator(new SessionStore(Path.Combine(stage.Data, "recordings"), processId: 99), new AutoRecordPolicy(options), new GuestCoordinatorTests.NoCapture());
        using var guest = new GuestCoordinator(new GuestRecording(recorder), () => world.Settings, stage.Data);
        var actions = world.Actions with { TogglePause = () => recorder.TogglePauseAsync(), Stop = () => recorder.StopAsync(DateTimeOffset.Now, "manual") };
        var controller = new DockController(actions, new SideDock(OffScreen), guest: guest);
        var bar = new GuestBar(world, controller, recorder, guest);
        guest.BeforeShow = window =>
        {
            bar.Window = window;
            GuestStageSet.OutOfSight(window);
        };
        recorder.StateChanged += (_, next) => controller.Dock.Dispatcher.InvokeAsync(() => controller.StateChanged(next));
        try
        {
            recorder.StartManualAsync(DateTimeOffset.Now).GetAwaiter().GetResult();
            Until(() => controller.Shown.Mode == DockMode.Recording, controller.Dock);
            controller.Dock.HeldOverride = true;
            Until(() => controller.Shown.Expanded && !controller.Dock.Animating, controller.Dock);
            body(bar);
        }
        finally { controller.Dispose(); }
    });

    [Fact]
    public void Without_the_switch_the_bar_is_the_one_it_was() => WithGuest(bar =>
    {
        Assert.Equal(["Pause", "Stop"], bar.Names());
        Click(bar.Button("Pause"));
        Until(() => bar.Controller.Shown.Mode == DockMode.Paused, bar.Dock);
        Until(() => bar.Names() is ["Resume", "Stop"], bar.Dock);
        bar.Guest.BringIn();
        Assert.Null(bar.Window);
        Assert.Equal(PauseReason.Manual, bar.Recorder.State.Pause);
    }, enabled: false);

    [Fact]
    public void The_guests_button_comes_and_goes_with_its_switch_and_stop_stays_last() => WithGuest(bar =>
    {
        Assert.Equal(["Pause", "Add bot", "Stop"], bar.Names());
        bar.World.Settings.Dock.RememberButton = true;
        bar.Controller.SettingsChanged();
        Until(() => bar.Names() is ["Pause", "Bookmark moment", "Add bot", "Stop"], bar.Dock);
        bar.World.Settings.Guest.Enabled = false;
        bar.Controller.SettingsChanged();
        Until(() => bar.Names() is ["Pause", "Bookmark moment", "Stop"], bar.Dock);
    });

    /// <summary>
    /// A test of <see cref="GuestWindowTests"/>, which calls it: tests that open a
    /// page share one browser setup and have to run one after the other, and
    /// after the look at what is loaded before any page.
    /// </summary>
    internal static void FromTheClickToTheGuestAndOnWithoutIt()
    {
        WithGuest(bar =>
        {
            using var pages = new LocalPages();
            Click(bar.Button("Add bot"));
            Assert.NotNull(bar.Window);
            bar.Says("Bot joining");
            Assert.Equal(DockMode.GuestWait, bar.Controller.Shown.Mode);
            Assert.Equal(PauseReason.Guest, bar.Recorder.State.Pause);
            Assert.Equal(["Record without bot", "Show bot", "Stop"], bar.Names());

            // The person opens the page, lets the guest in and says so.
            bar.Window!.Invite("https://meet.google.com/abc-defg-hij");
            Assert.True(GuestStage.Until(() => pages.Script("document.title") == "\"meet call\"", 30));
            Click(bar.Window.AnswerButton);
            Until(() => bar.Controller.Shown.Mode == DockMode.Recording, bar.Dock);
            Assert.False(bar.Recorder.State.IsPaused);
            Until(() => bar.Names() is ["Pause", "Show bot", "Stop"], bar.Dock);

            // Gone in the middle of the call: the bar opens by itself, without a pointer.
            bar.Dock.HeldOverride = false;
            Until(() => !bar.Controller.Shown.Expanded, bar.Dock);
            bar.Window.Close();
            bar.Says("Bot left the call");
            Assert.True(bar.Controller.Shown.Expanded);
            Assert.Equal(["Record without bot", "Add bot", "Stop"], bar.Names());

            Click(bar.Button("Record without bot"));
            Until(() => bar.Controller.Shown.Mode == DockMode.Recording, bar.Dock);
            Assert.False(bar.Recorder.State.IsPaused);
            // From here on the guest pauses nothing in this recording.
            bar.Guest.BringIn();
            bar.Window!.Close();
            Pump(bar.Dock, TimeSpan.FromMilliseconds(300));
            Assert.Equal(DockMode.Recording, bar.Controller.Shown.Mode);
            Assert.False(bar.Recorder.State.IsPaused);
        });
    }

    /// <summary>A test of <see cref="GuestWindowTests"/> too, for the same reason.</summary>
    internal static void IntoTeamsOutOfSight(string link)
    {
        WithGuest(bar =>
        {
            using var pages = new LocalPages();
            bar.Dock.HeldOverride = false;
            Until(() => !bar.Controller.Shown.Expanded, bar.Dock);
            bar.Guest.BringIn(link);
            bar.Says("Bot joining");
            Assert.True(GuestStage.Until(() => bar.Guest.Hold == GuestHold.Lobby, 40), bar.Window!.Said);
            // Open by itself, without a pointer, for the person to let the guest in.
            bar.Says("Admit bot in Teams");
            Assert.True(bar.Controller.Shown.Expanded);
            Assert.Equal(["Record without bot", "Show bot", "Stop"], bar.Names());
            Assert.False(bar.Window!.IsRevealed);
            pages.Script("letIn()");
            Assert.True(GuestStage.Until(() => bar.Guest.Hold == GuestHold.None, 10), bar.Window.Said);
            Until(() => bar.Controller.Shown.Mode == DockMode.Recording, bar.Dock);
            Assert.False(bar.Recorder.State.IsPaused);
            Assert.False(bar.Window.IsRevealed);
        });
    }

    [Fact]
    public void Resuming_a_pause_by_hand_while_the_guest_is_missing_records_without_it() => WithGuest(bar =>
    {
        Click(bar.Button("Pause"));
        Until(() => bar.Names() is ["Resume", "Add bot", "Stop"], bar.Dock);
        Click(bar.Button("Add bot"));
        // Still the person's own pause, and the bar says no other.
        Until(() => bar.Names() is ["Resume", "Show bot", "Stop"], bar.Dock);
        Assert.Equal((DockMode.Paused, GuestHold.Waiting), (bar.Controller.Shown.Mode, bar.Guest.Hold));
        Click(bar.Button("Resume"));
        Until(() => bar.Controller.Shown.Mode == DockMode.Recording && bar.Guest.Hold == GuestHold.None, bar.Dock);
        bar.Window!.Close();
        Pump(bar.Dock, TimeSpan.FromMilliseconds(300));
        Assert.False(bar.Recorder.State.IsPaused);
    });

    [Fact]
    public void Stop_ends_a_recording_that_waits_for_the_guest_and_closes_its_window() => WithGuest(bar =>
    {
        Click(bar.Button("Add bot"));
        bar.Says("Bot joining");
        Click(bar.Button("Stop"));
        Until(() => !bar.Recorder.State.IsRecording && !bar.Window!.IsVisible, bar.Dock);
        Until(() => bar.Controller.Shown.Mode == DockMode.Hidden, bar.Dock);
        Assert.Equal((GuestHold.None, false), (bar.Guest.Hold, bar.Guest.IsOpen));
    });

    [Fact]
    public void The_guests_states_lay_out_on_every_edge_in_both_languages()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        foreach (var edge in DockGeometry.Edges)
            WithGuest(bar =>
            {
                using var spoken = Localized.Use(language);
                bar.World.Settings.Dock.RememberButton = true;
                // In the settings, from which every change of them takes the edge again.
                bar.World.Settings.Dock.Edge = DockGeometry.Name(edge);
                bar.Controller.SettingsChanged();
                Assert.Equal(edge, bar.Dock.Edge);
                foreach (var state in new[] { "four-buttons", "paused", "waiting", "waiting-folded", "lost" })
                {
                    if (state == "paused") bar.Recorder.TogglePauseAsync().GetAwaiter().GetResult();
                    else if (state == "waiting")
                    {
                        bar.Recorder.TogglePauseAsync().GetAwaiter().GetResult();
                        bar.Guest.BringIn();
                    }
                    else if (state == "waiting-folded")
                    {
                        bar.Dock.HeldOverride = false;
                        Until(() => !bar.Controller.Shown.Expanded && !bar.Dock.Animating, bar.Dock);
                    }
                    else if (state == "lost")
                    {
                        bar.Dock.HeldOverride = true;
                        bar.Window!.Close();
                    }
                    Pump(bar.Dock, TimeSpan.FromMilliseconds(500));
                    if (state == "four-buttons") bar.Controller.WordBars.Show(0.45, 0.8, 0.62, 0.9, 0.5);
                    bar.Dock.Settle();
                    var inner = new Rect(bar.Dock.Bar.Left + 2, bar.Dock.Bar.Top + 2, bar.Dock.Bar.Width - 4, bar.Dock.Bar.Height - 4);
                    foreach (var element in Visible<FrameworkElement>(bar.Dock.Surface).Where(element => element is Button or TextBlock { Text.Length: > 0 }))
                    {
                        var box = element.TransformToVisual(bar.Dock.Surface).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                        if (!inner.Contains(box)) failures.Add($"{state} {language} {edge}: {element.GetType().Name} {box} is outside the glass {inner}.");
                    }
                    if (edge == DockEdge.Right) Check(failures, $"{state} {language}", bar.Controller);
                    if (!string.IsNullOrWhiteSpace(shots))
                        foreach (var dark in new[] { false, true })
                            SaveOn(bar.Dock, Path.Combine(shots, $"dock-guest-{state}-{edge.ToString().ToLowerInvariant()}-{(language == InterfaceLanguage.German ? "de" : "en")}-{(dark ? "dark" : "light")}.png"), edge, dark);
                }
            });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
