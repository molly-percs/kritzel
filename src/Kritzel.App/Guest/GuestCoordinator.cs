using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Kritzel.Core.Captions;
using Kritzel.Core.Configuration;
using Kritzel.Core.Recording;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App.Guest;

/// <summary>The recording under way: where it is kept, and the clock its transcript will go by.</summary>
internal sealed record GuestSession(string Directory, DateTimeOffset StartedAt, bool IsPaused);

/// <summary>What the guest needs of the recording, and all it may do to it.</summary>
internal interface IGuestRecording
{
    bool IsRecording { get; }

    /// <summary>Null while nothing is recorded.</summary>
    GuestSession? Session { get; }

    /// <summary>Pauses for the guest's sake. A pause the person made stays theirs.</summary>
    Task PauseForGuestAsync();

    /// <summary>Ends the guest's own pause and no other.</summary>
    Task ResumeForGuestAsync();

    /// <summary>The person records without the guest: ends any pause, and no pause for the guest follows in this recording.</summary>
    Task RecordWithoutGuestAsync();

    /// <summary>The person resumed the recording while it waited for the guest. May be raised on any thread.</summary>
    event EventHandler? Overruled;

    /// <summary>The recording is over. May be raised on any thread.</summary>
    event EventHandler? Ended;
}

/// <summary>Why the recording waits for the guest, for the bar to say.</summary>
internal enum GuestHold
{
    None,
    /// <summary>The guest is not in the call yet.</summary>
    Waiting,
    /// <summary>The guest waits in the lobby, and somebody in the call has to let it in.</summary>
    Lobby,
    /// <summary>The guest is gone, or nobody knows whether it is still there.</summary>
    Lost,
}

/// <summary>
/// Brings the kritzel-Bot, "guest" in this code, and the recording together: the recording waits from the
/// click on the guest's button until the guest is in the call, and again whenever
/// nobody can say any more that it is. The recording's end takes the guest out.
/// </summary>
/// <remarks>Lives on the thread of the windows, like everything it touches.</remarks>
internal sealed class GuestCoordinator : IDisposable
{
    private readonly IGuestRecording recording;
    private readonly Func<AppSettings> settings;
    private readonly string dataDirectory;
    private readonly Func<Func<Task<string?>>>? newSearch;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private static readonly TimeSpan SearchAgain = TimeSpan.FromSeconds(3);
    /// <summary>After this many searches in vain a window out of sight comes up, for the person to paste the link.</summary>
    private const int SearchesUnseen = 2;
    private GuestWindow? window;
    /// <summary>The guest was asked for in this recording, so the recording goes by it.</summary>
    private bool coupled;
    /// <summary>The person said to record without the guest. That holds until this recording ends.</summary>
    private bool letGo;
    private bool paused;
    private bool applying;
    /// <summary>Writes down who spoke, for the names in the transcript.</summary>
    private SpeakingRecorder? speaking;
    private string? speakingIn;
    /// <summary>Counts recordings, so that an answer about the last one is not taken for this one.</summary>
    private int round;

    /// <summary>For the tests: a look at the window before it shows.</summary>
    internal Action<GuestWindow>? BeforeShow;

    /// <param name="newSearch">Begins a search for the open call; what it gives is asked again and again until it answers with a link.</param>
    public GuestCoordinator(IGuestRecording recording, Func<AppSettings> settings, string dataDirectory, Func<Func<Task<string?>>>? newSearch = null)
    {
        this.newSearch = newSearch;
        this.recording = recording;
        this.settings = settings;
        this.dataDirectory = dataDirectory;
        recording.Ended += OnEnded;
        recording.Overruled += OnOverruled;
    }

    public GuestHold Hold { get; private set; }
    /// <summary>Whether the guest's window is open. The button then shows it instead of opening one.</summary>
    public bool IsOpen => window is not null;
    /// <summary>What the bar shows of the guest is different now: <see cref="Hold"/> or <see cref="IsOpen"/>.</summary>
    public event EventHandler? Changed;
    /// <summary>The recording could not be paused or resumed, which the person has to know.</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Whether the bar offers the guest: switched on, and there is a recording it could belong to.</summary>
    public bool IsOffered => settings().Guest.Enabled && recording.IsRecording;

    public string ButtonText => IsOpen ? T("Show bot", "Bot anzeigen") : T("Add bot", "Bot hinzufügen");
    public static string WithoutGuestText => T("Record without bot", "Ohne Bot aufnehmen");

    /// <summary>What the bar says while the recording waits, or null while it does not. A pause sign stands beside it.</summary>
    public static string? Describe(GuestHold hold) => hold switch
    {
        GuestHold.Waiting => T("Bot joining", "Bot tritt bei"),
        GuestHold.Lobby => T("Admit bot in Teams", "Bot in Teams zulassen"),
        GuestHold.Lost => T("Bot left the call", "Bot hat den Call verlassen"),
        _ => null,
    };

    /// <summary>
    /// The click on the guest's button: the recording pauses and the window opens,
    /// out of sight where the guest may get in by itself. A second click shows it.
    /// </summary>
    /// <param name="invitation">Any text that may hold the meeting's link. Without one it is looked for while the window is already there.</param>
    public void BringIn(string? invitation = null)
    {
        if (!IsOffered) return;
        if (window is { } open)
        {
            open.Reveal();
            return;
        }
        coupled = true;
        GuestProfile.ClearLeftovers(dataDirectory);
        var current = settings();
        var person = SpeakerNamingService.OwnName(current);
        var opened = new GuestWindow(
            new GuestWords(GuestNotice.GuestName(current.Guest.Name, person), GuestNotice.OwnName(person), GuestNotice.ChatSentence(current)),
            invitation,
            () => GuestProfile.New(dataDirectory));
        window = opened;
        opened.GuestStateChanged += (_, _) =>
        {
            if (opened.State != GuestState.Joined) StopHearing();
            Follow(opened);
        };
        opened.ProgressChanged += (_, _) => Follow(opened);
        opened.NeedsPerson += (_, _) => ShowTo(opened);
        opened.Heard += Hear;
        opened.WantsFrames = () => speaking?.WantsTiles ?? true;
        opened.Closed += (_, _) =>
        {
            if (window != opened) return;
            window = null;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        Follow(opened);
        if (MayJoinUnseen(invitation)) opened.StartHidden();
        BeforeShow?.Invoke(opened);
        opened.Show();
        Changed?.Invoke(this, EventArgs.Empty);
        if (invitation is null && newSearch is not null) _ = InviteAsync(opened, newSearch());
    }

    /// <summary>In Teams the guest finds its own way in, and until a search has found something, it may be Teams.</summary>
    private bool MayJoinUnseen(string? invitation) =>
        GuestLink.Find(invitation) is { } link ? GuestPages.For(link.Platform).JoinsItself : invitation is null && newSearch is not null;

    /// <summary>
    /// The guest gets no further without the person. A window they have seen
    /// already is left where they put it, and whoever records without the guest is
    /// not disturbed for it.
    /// </summary>
    private void ShowTo(GuestWindow opened)
    {
        if (window == opened && !letGo && !opened.IsRevealed) opened.Reveal();
    }

    private async Task InviteAsync(GuestWindow opened, Func<Task<string?>> find)
    {
        try
        {
            opened.IsSearching = true;
            // The call may open later than the guest's window, or its tab may not be in front yet.
            for (var searches = 1; window == opened && opened.WantsInvitation; searches++)
            {
                if (await find() is { } found && window == opened && opened.Invite(found)) return;
                if (window != opened || !opened.WantsInvitation) return;
                await Task.Delay(SearchAgain);
                if (searches == SearchesUnseen && opened.WantsInvitation) ShowTo(opened);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The field stays empty, and the person pastes the link.
            App.WriteCrashLog(exception);
            ShowTo(opened);
        }
        finally
        {
            opened.IsSearching = false;
        }
    }

    private void Hear(SpeakingLook look)
    {
        if (recording.Session is not { } session) return;
        if (speaking is null || speakingIn != session.Directory)
        {
            StopHearing();
            speakingIn = session.Directory;
            speaking = new SpeakingRecorder(entry => Write(() => SpeakingLog.Append(session.Directory, entry)),
                GuestNotice.ForTeams(GuestNotice.GuestName(settings().Guest.Name, SpeakerNamingService.OwnName(settings()))));
        }
        speaking.Look(look, (long)(DateTimeOffset.Now - session.StartedAt).TotalMilliseconds, session.IsPaused);
    }

    /// <summary>The guest is out of the call or the recording is over: the last turns are written, and how the listening went.</summary>
    private void StopHearing()
    {
        if (speaking is not { } heard || speakingIn is not { } directory) return;
        heard.End();
        Write(() => File.WriteAllText(Path.Combine(directory, SpeakingLog.DiagnosticFileName), JsonSerializer.Serialize(heard.Summary())));
    }

    /// <summary>The names are an extra: a folder that is gone, as after a recording too short to keep, takes them with it.</summary>
    private static void Write(Action write)
    {
        try { write(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The person wants to record whatever the guest does: "Record without the
    /// guest", or resuming a recording that waits for it. The window stays, and
    /// what happens in it no longer matters to this recording.
    /// </summary>
    public void RecordWithoutGuest()
    {
        if (!coupled) return;
        letGo = true;
        SetHold(GuestHold.None);
    }

    private void Follow(GuestWindow opened) => SetHold(!coupled || letGo ? GuestHold.None : opened.State switch
    {
        GuestState.Joined => GuestHold.None,
        GuestState.Outside when opened.Progress == GuestProgress.Lobby => GuestHold.Lobby,
        GuestState.Outside => GuestHold.Waiting,
        _ => GuestHold.Lost,
    });

    private void SetHold(GuestHold hold)
    {
        if (Hold != hold)
        {
            Hold = hold;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        _ = ApplyAsync();
    }

    /// <summary>
    /// Brings the recording to what is wanted now, one step after the other. The
    /// guest may come and go while a pause is still being made, and two of them
    /// under way at once could end in the wrong order.
    /// </summary>
    private async Task ApplyAsync()
    {
        if (applying) return;
        applying = true;
        try
        {
            while (paused != (Hold != GuestHold.None))
            {
                var (wanted, asked) = (!paused, round);
                if (wanted) await recording.PauseForGuestAsync();
                else if (letGo) await recording.RecordWithoutGuestAsync();
                else await recording.ResumeForGuestAsync();
                if (asked == round) paused = wanted;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Failed?.Invoke(this, exception);
        }
        finally
        {
            applying = false;
        }
    }

    private void OnEnded(object? sender, EventArgs e) => OnWindowThread(End);

    private void OnOverruled(object? sender, EventArgs e) => OnWindowThread(RecordWithoutGuest);

    private void OnWindowThread(Action action)
    {
        if (dispatcher.CheckAccess()) action();
        else _ = dispatcher.InvokeAsync(action);
    }

    private void End()
    {
        round++;
        StopHearing();
        (speaking, speakingIn) = (null, null);
        // Before the window closes, so that its closing pauses nothing.
        coupled = letGo = paused = false;
        SetHold(GuestHold.None);
        window?.Close();
        window = null;
    }

    public void Dispose()
    {
        recording.Ended -= OnEnded;
        recording.Overruled -= OnOverruled;
        End();
    }
}
