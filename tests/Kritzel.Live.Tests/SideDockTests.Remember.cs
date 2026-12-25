using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Kritzel.App;
using Kritzel.Core.Dock;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>The remember button on the recording's pill and the panel it opens.</summary>
public sealed partial class SideDockTests
{
    private static RecordingState RecordingIn(string directory, bool paused = false) =>
        new(true, paused, DateTimeOffset.Now.AddMinutes(-12).AddSeconds(-34), directory, SessionTrigger.MicrophoneActivity, "ms-teams.exe");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    /// <summary>A recording's bar with the remember switch on, opened as by a pointer, over a real session folder.</summary>
    private static void WithRecording(Action<World, DockController, string> body, TimeSpan? patience = null) => WindowThread.Run(() =>
    {
        var session = Directory.CreateTempSubdirectory("kritzel-remember-").FullName;
        var world = new World();
        world.Settings.Dock.RememberButton = true;
        var controller = new DockController(world.Actions, new SideDock(OffScreen), DockTimes.Standard with { Mark = patience ?? TimeSpan.FromSeconds(30) });
        try
        {
            controller.StateChanged(RecordingIn(session));
            controller.Dock.HeldOverride = true;
            Until(() => controller.Shown.Expanded && !controller.Dock.Animating, controller.Dock);
            body(world, controller, session);
        }
        finally
        {
            controller.Dispose();
            if (Directory.Exists(session)) Directory.Delete(session, true);
        }
    });

    [Fact]
    public void The_remember_button_stands_between_pause_and_stop_and_only_with_the_switch_on() => WithRecording((world, controller, session) =>
    {
        string[] Names() => Buttons(controller.Dock.Surface).Select(Name).ToArray();
        Assert.Equal(["Pause", "Bookmark moment", "Stop"], Names());

        // Flipped during a call, the switch takes effect at once.
        world.Settings.Dock.RememberButton = false;
        controller.SettingsChanged();
        Pump(controller.Dock);
        Assert.Equal(["Pause", "Stop"], Names());
        world.Settings.Dock.RememberButton = true;
        controller.SettingsChanged();
        Pump(controller.Dock);
        Assert.Equal(["Pause", "Bookmark moment", "Stop"], Names());

        // While paused there is nothing to mark.
        controller.StateChanged(RecordingIn(session, paused: true));
        Pump(controller.Dock);
        Assert.Equal(["Resume", "Stop"], Names());
        controller.Remember();
        Pump(controller.Dock);
        Assert.Equal(DockMode.Paused, controller.Shown.Mode);
        Assert.Empty(Directory.GetFiles(session));
    });

    [Fact]
    public void One_click_marks_the_moment_and_whoever_ignores_the_panel_has_still_set_it() => WithRecording((_, controller, session) =>
    {
        Click(Named(controller.Dock.Surface, "Bookmark moment"));
        Assert.Equal(DockMode.Marked, controller.Shown.Mode);
        Until(() => MeetingMarks.Read(session).Count == 1, controller.Dock);
        Assert.InRange(MeetingMarks.Read(session)[0].AtMs, 754_000, 760_000);
        Pump(controller.Dock, TimeSpan.FromMilliseconds(100));
        Assert.Contains(Visible<TextBlock>(controller.Dock.Surface), text => text.Text.StartsWith("Bookmarked (12:3"));
        // The call keeps the keyboard until somebody clicks into the field.
        Assert.False(controller.Dock.IsActive);
        Assert.True(controller.Dock.KeyboardOnClick);

        // The pointer still rests on the bar; the panel goes all the same.
        Until(() => controller.Shown.Mode == DockMode.Recording, controller.Dock);
        Assert.Null(Assert.Single(MeetingMarks.Read(session)).Keyword);
    }, TimeSpan.FromSeconds(2));

    [Fact]
    public void Typing_keeps_the_panel_open_and_the_keyword_is_kept_however_it_closes() => WithRecording((_, controller, session) =>
    {
        void Mark(string word)
        {
            // The pill is back once the panel's contents have gone.
            Until(() => Buttons(controller.Dock.Surface).Any(button => Name(button) == "Bookmark moment"), controller.Dock);
            Click(Named(controller.Dock.Surface, "Bookmark moment"));
            Pump(controller.Dock, TimeSpan.FromMilliseconds(100));
            Visible<TextBox>(controller.Dock.Surface).Single().Text = word;
        }
        MeetingMark[] Marks() => MeetingMarks.Read(session).ToArray();
        void Press(Key key) => controller.Dock.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(controller.Dock)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });

        Mark("B");
        var began = DateTime.UtcNow;
        foreach (var word in new[] { "Bu", "Bud", "Budg", "Budge", "Budget" })
        {
            Pump(controller.Dock, TimeSpan.FromMilliseconds(400));
            Assert.Equal(DockMode.Marked, controller.Shown.Mode);
            Visible<TextBox>(controller.Dock.Surface).Single().Text = word;
        }
        Assert.True(DateTime.UtcNow - began > TimeSpan.FromSeconds(1));
        Until(() => controller.Shown.Mode == DockMode.Recording, controller.Dock);
        Until(() => Marks() is [{ Keyword: "Budget" }], controller.Dock);

        Mark("Enter");
        Press(Key.Enter);
        Assert.Equal(DockMode.Recording, controller.Shown.Mode);
        Until(() => Marks().Any(mark => mark.Keyword == "Enter"), controller.Dock);

        Mark("Esc");
        Press(Key.Escape);
        Assert.Equal(DockMode.Recording, controller.Shown.Mode);
        Until(() => Marks().Any(mark => mark.Keyword == "Esc"), controller.Dock);

        // The recording ends under it.
        Mark("End");
        controller.StateChanged(RecordingState.Ready);
        Until(() => Marks().Any(mark => mark.Keyword == "End"), controller.Dock);
        Assert.NotEqual(DockMode.Marked, controller.Shown.Mode);
        Assert.Equal(4, Marks().Length);
    }, TimeSpan.FromSeconds(1));

    [Fact]
    public void Undo_takes_the_mark_back_and_a_second_click_sets_a_second_one() => WithRecording((_, controller, session) =>
    {
        Click(Named(controller.Dock.Surface, "Bookmark moment"));
        Pump(controller.Dock);
        Click(Labelled(controller.Dock, "Undo"));
        Assert.Equal(DockMode.Recording, controller.Shown.Mode);
        Pump(controller.Dock);
        Assert.Contains("removed", File.ReadAllText(Path.Combine(session, MeetingMarks.FileName)));
        Assert.Empty(MeetingMarks.Read(session));

        controller.Remember();
        controller.Remember();
        Until(() => MeetingMarks.Read(session).Count == 2, controller.Dock);
    });

    [Fact]
    public void A_mark_that_cannot_be_saved_is_said_and_the_recording_goes_on() => WithRecording((_, controller, session) =>
    {
        Directory.Delete(session);
        Click(Named(controller.Dock.Surface, "Bookmark moment"));
        Until(() => Visible<TextBlock>(controller.Dock.Surface).Any(text => text.Text == "Bookmark not saved"), controller.Dock);
        Assert.Empty(Visible<TextBox>(controller.Dock.Surface));
        Assert.DoesNotContain(Buttons(controller.Dock.Surface), button => button.Content as string == "Undo");
        Click(Close(controller.Dock));
        Assert.Equal(DockMode.Recording, controller.Shown.Mode);
    });

    [Fact]
    public void The_new_states_lay_out_on_every_edge_in_both_languages()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        foreach (var edge in DockGeometry.Edges)
            WithRecording((_, controller, session) =>
            {
                using var spoken = Localized.Use(language);
                controller.Dock.Edge = edge;
                foreach (var state in new[] { "remember", "marked", "marked-typed", "marked-lost" })
                {
                    if (state == "marked") controller.Remember();
                    else if (state == "marked-typed") Visible<TextBox>(controller.Dock.Surface).Single().Text = "Budget für das zweite Quartal und die Reise";
                    else if (state == "marked-lost")
                    {
                        Pump(controller.Dock);
                        Directory.Delete(session, true);
                        controller.Remember();
                    }
                    Pump(controller.Dock, TimeSpan.FromMilliseconds(400));
                    // Built in the language it is pictured in, which the bar never changes while it is open.
                    controller.WordBars.Show(0.45, 0.8, 0.62, 0.9, 0.5);
                    controller.Dock.Settle();
                    if (edge == DockEdge.Right) Check(failures, $"{state} {language}", controller);
                    if (!string.IsNullOrWhiteSpace(shots))
                        foreach (var dark in new[] { false, true })
                            SaveOn(controller.Dock, Path.Combine(shots, $"dock-{state}-{edge.ToString().ToLowerInvariant()}-{(language == InterfaceLanguage.German ? "de" : "en")}-{(dark ? "dark" : "light")}.png"), edge, dark);
                }
            });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
