using System.IO;
using System.Windows;
using System.Windows.Threading;
using Kritzel.App;
using Kritzel.App.Guest;
using Kritzel.Core.Configuration;
using Xunit;

#pragma warning disable WPF0001 // The same native Fluent ThemeMode API as the app.

namespace Kritzel.Live.Tests;

/// <summary>A recording that only writes down what the guest asks of it.</summary>
internal sealed class FakeRecording : IGuestRecording
{
    public bool IsRecording { get; set; } = true;
    public List<string> Asked { get; } = [];
    /// <summary>While set, a pause or a resume takes until this is done.</summary>
    public Task? Slow { get; set; }
    public Exception? Fails { get; set; }
    public event EventHandler? Ended;

    public Task PauseForGuestAsync() => Ask("pause");
    public Task ResumeForGuestAsync() => Ask("resume");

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
            Assert.Equal(["pause", "resume"], stage.Recording.Asked);

            stage.Recording.End();
            Assert.False(stage.Window!.IsVisible);
            stage.Recording.IsRecording = true;
            stage.Coordinator.BringIn(null);
            Assert.Equal(["pause", "resume", "pause"], stage.Recording.Asked);
        });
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
            Assert.Equal(["pause", "resume"], stage.Recording.Asked);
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
