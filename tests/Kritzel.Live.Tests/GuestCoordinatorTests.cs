using System.IO;
using System.Windows;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.App.Guest;
using Kritzel.Core.Configuration;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using Xunit;

#pragma warning disable WPF0001 // The same native Fluent ThemeMode API as the app.

namespace Kritzel.Live.Tests;

/// <summary>A recording that only writes down what the guest asks of it.</summary>
internal sealed class FakeRecording : IGuestRecording
{
    public bool IsRecording { get; set; } = true;
    public GuestSession? Session { get; set; }
    public List<string> Asked { get; } = [];
    /// <summary>While set, a pause or a resume takes until this is done.</summary>
    public Task? Slow { get; set; }
    public Exception? Fails { get; set; }
    public event EventHandler? Ended;
    public event EventHandler? Overruled;

    public Task PauseForGuestAsync() => Ask("pause");
    public Task ResumeForGuestAsync() => Ask("resume");
    public Task RecordWithoutGuestAsync() => Ask("without");

    public void Overrule() => Overruled?.Invoke(this, EventArgs.Empty);

    public void End()
    {
        IsRecording = false;
        Ended?.Invoke(this, EventArgs.Empty);
    }

    private async Task Ask(string what)
    {
        Asked.Add(what);
        if (Fails is { } failure) throw failure;
        if (Slow is { } slow) await slow;
    }
}

/// <summary>Runs a guest's window out of sight, on a thread that awaits like the app's.</summary>
internal static class GuestStage
{
    public static void Run(Action<GuestStageSet> body) => WindowThread.Run(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var data = Path.Combine(Path.GetTempPath(), "kritzel-guest-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        using var stage = new GuestStageSet(data);
        try { body(stage); }
        finally
        {
            stage.Dispose();
            Until(() => !Directory.Exists(GuestProfile.Folder(data)) || !Directory.EnumerateFileSystemEntries(GuestProfile.Folder(data)).Any(), 15);
            try { Directory.Delete(data, true); }
            catch (IOException) { }
        }
    });

    /// <summary>Lets the window work until something is so. False when it did not become so in time.</summary>
    public static bool Until(Func<bool> so, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!so())
        {
            if (DateTime.UtcNow > end) return false;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(10);
        }
        return true;
    }

    public static void Wait(double seconds) => Until(() => false, seconds);
}

internal sealed class GuestStageSet : IDisposable
{
    public string Data { get; }
    public FakeRecording Recording { get; } = new();
    public AppSettings Settings { get; }
    public GuestCoordinator Coordinator { get; }
    public GuestWindow? Window { get; private set; }

    public GuestStageSet(string data)
    {
        Data = data;
        Settings = AppSettings.CreateConservative(data);
        Settings.Guest.Enabled = true;
        Settings.UserName = "Deniz";
        Coordinator = new GuestCoordinator(Recording, () => Settings, data)
        {
            BeforeShow = window =>
            {
                Window = window;
                OutOfSight(window);
            },
        };
    }

    public static void OutOfSight(Window window, bool dark = false)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Left = window.Top = -12000;
        // A window that comes into sight does so for the code alone, never on the screen.
        if (window is GuestWindow guest) guest.RevealElsewhere = () => { };
        window.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        BrandTheme.Apply(window.Resources, dark, glass: true);
    }

    public void Dispose() => Coordinator.Dispose();
}

public sealed class GuestCoordinatorTests
{
    [Fact]
    public void Without_the_switch_or_a_recording_the_click_does_nothing()
    {
        GuestStage.Run(stage =>
        {
            stage.Settings.Guest.Enabled = false;
            stage.Coordinator.BringIn(null);
            stage.Settings.Guest.Enabled = true;
            stage.Recording.IsRecording = false;
            Assert.False(stage.Coordinator.IsOffered);
            stage.Coordinator.BringIn(null);
            Assert.Null(stage.Window);
            Assert.Empty(stage.Recording.Asked);
        });
    }

    [Fact]
    public void The_recording_waits_from_the_click_and_closing_the_window_counts_as_losing_the_guest()
    {
        GuestStage.Run(stage =>
        {
            stage.Coordinator.BringIn(null);
            Assert.Equal(["pause"], stage.Recording.Asked);
            Assert.Equal(GuestHold.Waiting, stage.Coordinator.Hold);
            stage.Window!.Close();
            Assert.Equal(GuestHold.Lost, stage.Coordinator.Hold);
            Assert.Equal(["pause"], stage.Recording.Asked);
            // Another click brings a new window, and the recording goes on waiting.
            var first = stage.Window;
            stage.Coordinator.BringIn(null);
            Assert.NotSame(first, stage.Window);
            Assert.Equal(GuestHold.Waiting, stage.Coordinator.Hold);
            Assert.Equal(["pause"], stage.Recording.Asked);
        });
    }

    [Fact]
    public void Recording_without_the_guest_holds_until_this_recording_ends()
    {
        GuestStage.Run(stage =>
        {
            stage.Coordinator.RecordWithoutGuest();
            Assert.Empty(stage.Recording.Asked);
            stage.Coordinator.BringIn(null);
            stage.Coordinator.RecordWithoutGuest();
            GuestStage.Wait(0.1);
            Assert.Equal(GuestHold.None, stage.Coordinator.Hold);
            stage.Window!.Close();
            stage.Coordinator.BringIn(null);
            GuestStage.Wait(0.1);
            Assert.Equal(["pause", "without"], stage.Recording.Asked);

            stage.Recording.End();
            Assert.False(stage.Window!.IsVisible);
            stage.Recording.IsRecording = true;
            stage.Coordinator.BringIn(null);
            Assert.Equal(["pause", "without", "pause"], stage.Recording.Asked);
        });
    }

    [Fact]
    public void The_link_of_the_open_call_comes_later_and_never_over_the_persons_own()
    {
        GuestStage.Run(stage =>
        {
            var search = new TaskCompletionSource<string?>();
            var (asked, changes) = (0, 0);
            using var coordinator = new GuestCoordinator(stage.Recording, () => stage.Settings, stage.Data, () => () =>
            {
                asked++;
                return search.Task;
            });
            coordinator.Changed += (_, _) => changes++;
            GuestWindow? window = null;
            coordinator.BeforeShow = shown =>
            {
                window = shown;
                // What the app itself does with the window, before the test moves it.
                Assert.Equal((false, false, false, 0.0), (shown.IsRevealed, shown.ShowInTaskbar, shown.ShowActivated, shown.Opacity));
                Assert.True(shown.Left < -10000 && shown.Top < -10000, $"{shown.Left}, {shown.Top}");
                Assert.True(shown.Width >= shown.MinWidth && shown.Height >= shown.MinHeight);
                GuestStageSet.OutOfSight(shown);
            };
            Assert.Equal("Add bot", coordinator.ButtonText);
            coordinator.BringIn();
            // The recording does not wait for the search before it waits for the guest.
            Assert.Equal(["pause"], stage.Recording.Asked);
            Assert.Equal((1, true, "Show bot"), (asked, coordinator.IsOpen, coordinator.ButtonText));
            Assert.True(changes > 0);
            Assert.StartsWith("Searching for active call", window!.Said, StringComparison.Ordinal);
            Assert.False(window!.IsRevealed);
            Assert.True(DockNative.IsOutOfTheWay(HandleOf(window)));
            var link = Find<System.Windows.Controls.TextBox>(window!).First();
            link.Text = "https://meet.google.com/";
            search.SetResult("https://zoom.us/j/12345678901");
            GuestStage.Wait(0.3);
            Assert.Equal("https://meet.google.com/", link.Text);
            Assert.Contains("No meeting open", window!.Said, StringComparison.Ordinal);

            window.Close();
            Assert.Equal((false, "Add bot"), (coordinator.IsOpen, coordinator.ButtonText));
        });
    }

    private static nint HandleOf(Window window) => new System.Windows.Interop.WindowInteropHelper(window).Handle;

    [Fact]
    public void A_search_in_vain_brings_the_window_up_and_so_does_a_second_click()
    {
        GuestStage.Run(stage =>
        {
            GuestWindow? window = null;
            var searches = 0;
            using var coordinator = new GuestCoordinator(stage.Recording, () => stage.Settings, stage.Data, () => () =>
            {
                searches++;
                return Task.FromResult<string?>(null);
            });
            coordinator.BeforeShow = shown => GuestStageSet.OutOfSight(window = shown);
            coordinator.BringIn();
            GuestStage.Wait(1);
            Assert.False(window!.IsRevealed);
            Assert.True(GuestStage.Until(() => window.IsRevealed, 15), "The window stayed out of sight.");
            Assert.InRange(searches, 2, 3);
            Assert.Equal(1, window.Opacity);
            Assert.False(DockNative.IsOutOfTheWay(HandleOf(window)));
            Assert.True(window.IsVisible);

            // Another recording: "Show bot" does not wait for the search.
            stage.Recording.End();
            stage.Recording.IsRecording = true;
            var first = window;
            coordinator.BringIn();
            Assert.NotSame(first, window);
            Assert.False(window.IsRevealed);
            Assert.Equal("Show bot", coordinator.ButtonText);
            coordinator.BringIn();
            Assert.True(window.IsRevealed);
            window.WindowState = WindowState.Minimized;
            coordinator.BringIn();
            Assert.Equal(WindowState.Normal, window.WindowState);
        });
    }

    [Fact]
    public void Whoever_records_without_the_guest_is_not_shown_its_window_unasked()
    {
        GuestStage.Run(stage =>
        {
            GuestWindow? window = null;
            using var coordinator = new GuestCoordinator(stage.Recording, () => stage.Settings, stage.Data, () => () => Task.FromResult<string?>(null));
            coordinator.BeforeShow = shown => GuestStageSet.OutOfSight(window = shown);
            coordinator.BringIn();
            coordinator.RecordWithoutGuest();
            GuestStage.Wait(8);
            Assert.False(window!.IsRevealed);
            coordinator.BringIn();
            Assert.True(window.IsRevealed);
        });
    }

    [Fact]
    public void Without_a_search_or_a_Teams_link_the_window_is_there_at_once()
    {
        GuestStage.Run(stage =>
        {
            foreach (var invitation in new[] { null, "no link in here" })
            {
                stage.Coordinator.BringIn(invitation);
                Assert.True(stage.Window!.IsRevealed);
                Assert.False(DockNative.IsOutOfTheWay(HandleOf(stage.Window)));
                stage.Window.Close();
            }
        });
    }

    [Fact]
    public void The_bar_says_in_a_few_words_why_the_recording_waits()
    {
        Assert.Equal([null, "Bot joining", "Admit bot in Teams", "Bot left the call"], Enum.GetValues<GuestHold>().Select(GuestCoordinator.Describe));
        using var german = Kritzel.Core.Localization.Localized.Use(Kritzel.Core.Localization.InterfaceLanguage.German);
        Assert.Equal([null, "Bot tritt bei", "Bot in Teams zulassen", "Bot hat den Call verlassen"], Enum.GetValues<GuestHold>().Select(GuestCoordinator.Describe));
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T found) yield return found;
            foreach (var deeper in Find<T>(child)) yield return deeper;
        }
    }

    [Fact]
    public void Resuming_by_hand_counts_as_recording_without_the_guest()
    {
        GuestStage.Run(stage =>
        {
            stage.Coordinator.BringIn(null);
            // From another thread, as the recording reports it.
            Task.Run(stage.Recording.Overrule).GetAwaiter().GetResult();
            Assert.True(GuestStage.Until(() => stage.Coordinator.Hold == GuestHold.None, 5));
            stage.Window!.Close();
            Assert.Equal(GuestHold.None, stage.Coordinator.Hold);
            Assert.DoesNotContain("resume", stage.Recording.Asked);
        });
    }

    [Fact]
    public async Task The_real_recording_waits_goes_on_and_tells_its_end()
    {
        var data = Path.Combine(Path.GetTempPath(), "kritzel-guest-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var options = new AutoRecordOptions(false, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(10), TimeSpan.FromHours(5));
            await using var recorder = new RecordingCoordinator(new SessionStore(data, processId: 99), new AutoRecordPolicy(options), new NoCapture());
            using var recording = new GuestRecording(recorder);
            var (ended, overruled) = (0, 0);
            recording.Ended += (_, _) => ended++;
            recording.Overruled += (_, _) => overruled++;
            Assert.False(recording.IsRecording);
            await recording.PauseForGuestAsync();

            await recorder.StartManualAsync(DateTimeOffset.Now);
            Assert.True(recording.IsRecording);
            await recording.PauseForGuestAsync();
            Assert.Equal(PauseReason.Guest, recorder.State.Pause);
            await recording.ResumeForGuestAsync();
            Assert.False(recorder.State.IsPaused);
            await recording.PauseForGuestAsync();
            await recorder.TogglePauseAsync();
            Assert.Equal((0, 1), (ended, overruled));

            await recorder.StopAsync(DateTimeOffset.Now, "manual");
            Assert.Equal((1, 1), (ended, overruled));
            Assert.False(recording.IsRecording);
        }
        finally { Directory.Delete(data, true); }
    }

    internal sealed class NoCapture : IAudioCapture
    {
        public Task StartAsync(SessionHandle session, string? processFamily, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<CaptureStopResult> StopAsync(CancellationToken cancellationToken) => Task.FromResult(new CaptureStopResult(0, 0));
        public Task SetPausedAsync(bool paused, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void The_end_of_the_recording_closes_the_window_and_pauses_nothing()
    {
        GuestStage.Run(stage =>
        {
            stage.Coordinator.BringIn(null);
            var window = stage.Window!;
            // From another thread, as recordings end.
            Task.Run(stage.Recording.End).GetAwaiter().GetResult();
            Assert.True(GuestStage.Until(() => !window.IsVisible, 5));
            Assert.Equal(GuestHold.None, stage.Coordinator.Hold);
            Assert.Equal(["pause"], stage.Recording.Asked);
        });
    }

    [Fact]
    public void A_change_of_mind_while_the_pause_is_being_made_ends_in_the_right_order()
    {
        GuestStage.Run(stage =>
        {
            var pausing = new TaskCompletionSource();
            stage.Recording.Slow = pausing.Task;
            stage.Coordinator.BringIn(null);
            stage.Coordinator.RecordWithoutGuest();
            Assert.Equal(["pause"], stage.Recording.Asked);
            stage.Recording.Slow = null;
            pausing.SetResult();
            Assert.True(GuestStage.Until(() => stage.Recording.Asked.Count == 2, 5));
            Assert.Equal(["pause", "without"], stage.Recording.Asked);
        });
    }

    [Fact]
    public void A_pause_that_fails_is_told()
    {
        GuestStage.Run(stage =>
        {
            Exception? told = null;
            stage.Coordinator.Failed += (_, exception) => told = exception;
            stage.Recording.Fails = new InvalidOperationException("no");
            stage.Coordinator.BringIn(null);
            Assert.True(GuestStage.Until(() => told is not null, 5));
        });
    }
}
