using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.Core.Calendar;
using Kritzel.Core.Dock;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>The line with the type of the meeting in the question after it.</summary>
public sealed partial class SideDockTests
{
    private static FinishedMeeting JustEnded(string directory = @"C:\meeting") => new(directory, DateTimeOffset.Now.AddMinutes(-28), DateTimeOffset.Now, "ms-teams.exe");

    /// <summary>The question after a meeting, with summaries by type switched on.</summary>
    private static void WithTypes(Action<World, DockController, ConcurrentQueue<string>> body, Func<World, DockController.Actions, DockController.Actions>? change = null) => WindowThread.Run(() =>
    {
        // What is awaited comes back to the window's thread, as in the app.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var world = new World();
        world.Settings.Summary.Enabled = true;
        world.Settings.Summary.Backend = "ollama";
        world.Settings.Summary.MeetingTypes = true;
        var order = new ConcurrentQueue<string>();
        // Read anew each time, because their names follow the language.
        MeetingType[] Types() => MeetingTypes.Load(Path.Combine(Path.GetTempPath(), "kritzel-no-such-folder"), null).Append(new MeetingType("Board_meeting", "Board_meeting of the whole company", "x")).ToArray();
        var actions = world.Actions with
        {
            Types = Types,
            SuggestType = (_, title) => MeetingTypes.Suggest(title, Types(), _ => null),
            ChooseType = (directory, id) => order.Enqueue($"type {id}"),
            Keep = (directory, title) => order.Enqueue($"keep {title}"),
        };
        using var controller = new DockController(change?.Invoke(world, actions) ?? actions, new SideDock(OffScreen), DockTimes.Standard);
        body(world, controller, order);
    });

    private static Button TypeButton(DockController controller) => Buttons(controller.Dock.Surface).Single(button => Name(button).StartsWith(Localized.T("Type: ", "Typ: ")));

    [Fact]
    public void The_question_after_a_meeting_has_no_type_unless_summaries_are_written_by_it() => WithTypes((world, controller, _) =>
    {
        foreach (var (service, switched) in new[] { ("ollama", false), ("none", true) })
        {
            world.Settings.Summary.Backend = service;
            world.Settings.Summary.MeetingTypes = switched;
            controller.Finished(JustEnded());
            Pump(controller.Dock);
            Assert.DoesNotContain(Visible<TextBlock>(controller.Dock.Surface), text => text.Text == "Type");
            Click(Labelled(controller.Dock, "Save"));
        }
    });

    [Fact]
    public void The_title_from_the_calendar_and_the_one_typed_suggest_the_type() => WithTypes((_, controller, order) =>
    {
        controller.Finished(JustEnded());
        Pump(controller.Dock);
        Until(() => Name(TypeButton(controller)) == "Type: Weekly", controller.Dock);
        Visible<TextBox>(controller.Dock.Surface).Single().Text = "Interview with a candidate";
        Until(() => Name(TypeButton(controller)) == "Type: Interview", controller.Dock);
        // Nobody chose it, so it is not written down as chosen; the rules speak again before the summary.
        Click(Labelled(controller.Dock, "Save"));
        Until(() => order.Count == 1);
        Assert.Equal(["keep Interview with a candidate"], order);
    }, (world, actions) =>
    {
        world.Meeting = new CalendarEvent("Team weekly", DateTimeOffset.Now.AddMinutes(-30), DateTimeOffset.Now, false);
        return actions;
    });

    [Fact]
    public void A_type_somebody_chose_stands_and_is_written_before_the_meeting_is_kept() => WithTypes((_, controller, order) =>
    {
        controller.Finished(JustEnded());
        Pump(controller.Dock);
        Click(TypeButton(controller));
        Until(() => controller.TypeMenu is not null, controller.Dock);
        var menu = controller.TypeMenu;
        // Choosing takes its time, and the question waits for it.
        Assert.Equal(["Standard", "Client", "Interview", "Weekly", "Board_meeting of the whole company"], menu!.Items.OfType<MenuItem>().Select(item => ((TextBlock)item.Header).Text));
        Assert.Equal([true, false, false, false, false], menu.Items.OfType<MenuItem>().Select(item => item.IsChecked));
        ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        Assert.Equal("Type: Client", Name(TypeButton(controller)));
        Visible<TextBox>(controller.Dock.Surface).Single().Text = "Team weekly";
        Pump(controller.Dock, TimeSpan.FromMilliseconds(500));
        Assert.Equal("Type: Client", Name(TypeButton(controller)));
        Click(Labelled(controller.Dock, "Save"));
        Until(() => order.Count == 2);
        Assert.Equal(["type client", "keep Team weekly"], order);
    });

    [Fact]
    public void A_slow_look_at_earlier_meetings_does_not_hold_up_the_question()
    {
        using var slow = new ManualResetEventSlim();
        try
        {
            WithTypes((_, controller, _) =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                controller.Finished(JustEnded());
                // On the window's thread the look would take its ten seconds; a busy computer alone takes far less.
                Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
                Assert.Equal(DockMode.KeepQuestion, controller.Shown.Mode);
                Pump(controller.Dock);
                Assert.Equal("Type: Standard", Name(TypeButton(controller)));
                slow.Set();
                Until(() => Name(TypeButton(controller)) == "Type: Weekly", controller.Dock);
            }, (_, actions) => actions with { SuggestType = (_, _) => { slow.Wait(TimeSpan.FromSeconds(10)); return new MeetingType("weekly", "Weekly", "x"); } });
        }
        finally { slow.Set(); }
    }

    [Fact]
    public void The_question_with_its_type_lays_out_on_every_edge_in_both_languages()
    {
        var shots = Environment.GetEnvironmentVariable("KRITZEL_SHOTS");
        var failures = new List<string>();
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        foreach (var edge in DockGeometry.Edges)
            WithTypes((world, controller, _) =>
            {
                using var spoken = Localized.Use(language);
                controller.Dock.Edge = edge;
                controller.Dock.HeldOverride = true;
                foreach (var (name, title, type) in new[]
                         {
                             ("keep-type", "Kundentermin zum neuen Webshop", null),
                             ("keep-type-long", "Beirat", "Board_meeting of the whole company"),
                         })
                {
                    world.Meeting = new CalendarEvent(title, DateTimeOffset.Now.Date.AddHours(9), DateTimeOffset.Now.Date.AddHours(9.5), false);
                    controller.Finished(JustEnded());
                    Pump(controller.Dock);
                    Until(() => Name(TypeButton(controller)) != Localized.T("Type: Standard", "Typ: Standard"), controller.Dock);
                    controller.Dock.Settle();
                    // The long name is trimmed on purpose, which the check would take for a clipped button.
                    if (edge == DockEdge.Right && name == "keep-type") Check(failures, $"{name} {language}", controller);
                    if (!string.IsNullOrWhiteSpace(shots))
                        foreach (var dark in new[] { false, true })
                            SaveOn(controller.Dock, Path.Combine(shots, $"dock-{name}-{edge.ToString().ToLowerInvariant()}-{(language == InterfaceLanguage.German ? "de" : "en")}-{(dark ? "dark" : "light")}.png"), edge, dark);
                    Click(Labelled(controller.Dock, Localized.T("Save", "Speichern")));
                    Pump(controller.Dock);
                }
            }, (_, actions) => actions with { SuggestType = (_, title) => title == "Beirat" ? actions.Types()[^1] : actions.Types()[1] });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
