using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Kritzel.Core.Captions;
using Kritzel.Core.Recording;
using static Kritzel.Core.Localization.Localized;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App.Guest;

/// <summary>What the guest's window says and hands out for copying.</summary>
/// <param name="GuestName">The name to enter on the meeting's page.</param>
/// <param name="OwnName">For somebody without a guest: their own name with the notice behind it.</param>
/// <param name="ChatSentence">For the chat, saying only what the settings bear out.</param>
internal sealed record GuestWords(string GuestName, string OwnName, string ChatSentence);

/// <summary>
/// A small window with the meeting's page, where a person lets the guest in: a
/// participant the others can see, named after kritzel. It
/// records nothing. In Teams it notes who is speaking and when, and no word of
/// what is said.
/// </summary>
/// <remarks>
/// In Teams the guest joins by itself, and the window stays out of sight unless
/// the person is needed or asks for it (<see cref="StartHidden"/>, <see cref="Reveal"/>).
/// In Zoom and Meet the person takes every step on the page: kritzel offers the
/// name for copying, looks whether the guest is in the call where it knows how,
/// and asks where it does not. The two texts at the bottom do the same job without a guest and are
/// always there, because a company may turn guests away.
/// </remarks>
internal sealed class GuestWindow : Window
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StepEvery = TimeSpan.FromSeconds(1);
    /// <summary>Often enough to tell where one speaker ends and the next begins.</summary>
    private static readonly TimeSpan ListenEvery = TimeSpan.FromMilliseconds(250);
    /// <summary>One look in so many reads the lit frames too, if they are wanted.</summary>
    private const int FramesEvery = 4;
    /// <summary>After this long without getting anywhere the person is asked to look at the page.</summary>
    private static readonly TimeSpan StepsTake = TimeSpan.FromSeconds(45);

    private const double Wide = 1100, High = 980;

    private readonly Func<string> newProfile;
    private readonly string guestName;
    private readonly DispatcherTimer looks = new() { Interval = LookEvery };
    private readonly DispatcherTimer listens = new() { Interval = ListenEvery };
    private int listened;
    private readonly TextBox link;
    private readonly Border stage = new() { ClipToBounds = true };
    private readonly TextBlock stageText = Ui.Status();
    private readonly TextBlock state = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock detail = Ui.Status();
    private readonly TextBlock note = Ui.Status("", Ui.Caution);
    private readonly Button answer;
    private GuestBrowser? browser;
    private GuestPresence? presence;
    private MeetingPlatform platform;
    private GuestProgress progress;
    /// <summary>Since when the guest should be getting somewhere: the page opened, or it was last seen in the lobby.</summary>
    private DateTimeOffset underwaySince;
    private bool stuck;
    private bool closed;
    private bool searching;

    public GuestWindow(GuestWords words, string? invitation, Func<string> newProfile)
    {
        this.newProfile = newProfile;
        guestName = GuestNotice.ForTeams(words.GuestName);
        Title = Ui.Caption("Bot");
        MinWidth = 720;
        MinHeight = 620;
        Ui.FitToWorkArea(this, Wide, High);
        Icon = App.WindowIcon;
        Glass.Apply(this);

        (var linkView, link) = Ui.Field(T("Paste meeting link", "Meeting-Link einfügen"));
        System.Windows.Automation.AutomationProperties.SetName(link, T("Meeting link", "Meeting-Link"));
        link.KeyDown += (_, args) => { if (args.Key == Key.Enter) OpenLink(); };
        answer = Ui.Button("", Answer);

        var root = new Grid { Margin = new Thickness(16) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        root.Children.Add(Above(words, linkView));
        stage.Margin = new Thickness(0, 12, 0, 12);
        stage.Brush(Border.BackgroundProperty, Brand.Inset);
        stageText.HorizontalAlignment = HorizontalAlignment.Center;
        stageText.TextAlignment = TextAlignment.Center;
        stageText.MaxWidth = 460;
        ShowText(T("Meeting page loads here", "Meeting-Seite erscheint hier"));
        Place(root, stage, 1);
        Place(root, Below(), 2);
        Place(root, WithoutGuest(words), 3);
        Content = root;

        looks.Tick += (_, _) => _ = LookAsync();
        listens.Tick += (_, _) => _ = ListenAsync();
        StateChanged += (_, _) => Settle();
        Loaded += (_, _) => Invite(invitation);
        ShowState();
    }

    // MARK: in sight or not

    /// <summary>Whether the window is there for the person, even if minimized.</summary>
    public bool IsRevealed { get; private set; } = true;

    /// <summary>The guest gets no further by itself: a step only a person can take, or something failed.</summary>
    public event EventHandler? NeedsPerson;

    /// <summary>For the tests: takes the place of bringing the window in front of the person.</summary>
    internal Action? RevealElsewhere;

    /// <summary>
    /// Before the window shows: it opens where nobody sees it, at its full size,
    /// because the steps into the call go by what is visible on a laid-out page.
    /// </summary>
    public void StartHidden()
    {
        IsRevealed = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -32000;
        Opacity = 0;
        SourceInitialized += (_, _) => { if (!IsRevealed) DockNative.KeepOutOfTheWay(Handle); };
    }

    /// <summary>Brings the window in front of the person, from out of sight or from the taskbar.</summary>
    public void Reveal()
    {
        if (closed) return;
        if (!IsRevealed)
        {
            IsRevealed = true;
            Opacity = 1;
            if (Handle is var handle && handle != 0) DockNative.BringBack(handle, Appear);
            else Appear();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (RevealElsewhere is null) Activate();
        Settle();
    }

    private void Appear()
    {
        if (RevealElsewhere is { } elsewhere)
        {
            elsewhere();
            return;
        }
        ShowInTaskbar = true;
        Ui.FitToWorkArea(this, Wide, High);
    }

    private nint Handle => new System.Windows.Interop.WindowInteropHelper(this).Handle;

    /// <summary>
    /// Opens the meeting whose link is in the text, if there is one. The search
    /// answers a while after the window is there, so whoever has put in a link
    /// or opened a page by then is left alone.
    /// </summary>
    /// <returns>Whether the page opens.</returns>
    public bool Invite(string? invitation)
    {
        if (!WantsInvitation || GuestLink.Find(invitation) is not { } found) return false;
        link.Text = found.Address.AbsoluteUri;
        _ = OpenAsync(found);
        return true;
    }

    /// <summary>Whether a link from elsewhere is still of use.</summary>
    public bool WantsInvitation => browser is null && link.Text.Length == 0;

    /// <summary>Whether kritzel is looking for the open call, for the window to say.</summary>
    public bool IsSearching
    {
        get => searching;
        set
        {
            searching = value;
            if (browser is null) ShowState();
        }
    }

    /// <summary>Whether the guest is in the call. Before a page is open it is outside.</summary>
    public GuestState State { get; private set; } = GuestState.Outside;
    public event EventHandler? GuestStateChanged;

    /// <summary>How far the guest is on a page it joins by itself.</summary>
    public GuestProgress Progress
    {
        get => progress;
        private set
        {
            if (progress == value) return;
            progress = value;
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public event EventHandler? ProgressChanged;

    /// <summary>For the tests: another time than <see cref="StepsTake"/>.</summary>
    internal TimeSpan StuckAfter { get; set; } = StepsTake;

    /// <summary>Who is speaking in the call, several times a second while the guest is in it.</summary>
    public event Action<SpeakingLook>? Heard;
    /// <summary>Asks whoever listens whether the frames on the page are needed too.</summary>
    public Func<bool>? WantsFrames { get; set; }

    internal GuestPresence? Presence => presence;
    internal string Said => $"{state.Text} | {detail.Text}";
    internal string Noted => note.Text;
    internal Button AnswerButton => answer;

    // MARK: layout

    /// <summary>What to do on the page: the name to enter, and the link the page comes from.</summary>
    private static Border Above(GuestWords words, UIElement linkView)
    {
        var name = Ui.Title(words.GuestName);
        name.FontWeight = FontWeights.SemiBold;
        var nameRow = Ui.Row(null, name,
            Ui.Detail(T("Joins Teams automatically (manual in Zoom and Meet)", "Tritt Teams automatisch bei (Zoom und Meet manuell)")),
            Copy(T("Copy name", "Name kopieren"), words.GuestName));
        var linkRow = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var open = Ui.Button(T("Open page", "Seite öffnen"), () => (GetWindow(linkRow) as GuestWindow)?.OpenLink());
        var opening = Ui.Actions(open);
        DockPanel.SetDock(opening, Dock.Right);
        linkRow.Children.Add(opening);
        linkRow.Children.Add(linkView);
        return Ui.Box(nameRow, linkRow);
    }

    /// <summary>Whether the guest is in the call, and the button that answers for the page where it cannot tell.</summary>
    private Border Below()
    {
        state.Brush(TextBlock.ForegroundProperty, Ui.Primary);
        detail.Margin = new Thickness(0, 2, 0, 0);
        note.Margin = new Thickness(0, 4, 0, 0);
        note.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(state, System.Windows.Automation.AutomationLiveSetting.Polite);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(state);
        words.Children.Add(detail);
        words.Children.Add(note);
        var answering = Ui.Actions(answer);
        DockPanel.SetDock(answering, Dock.Right);
        var row = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        row.Children.Add(answering);
        row.Children.Add(words);
        return Ui.Box(row);
    }

    private static StackPanel WithoutGuest(GuestWords words)
    {
        var heading = Ui.Heading(T("Manual alternatives", "Manuelle Alternativen"));
        heading.Margin = new Thickness(0, 14, 0, Ui.HeaderGap);
        var box = Ui.Box(
            Ui.Row(null, Ui.Title(words.OwnName), Ui.Detail(T("Display name in the call", "Anzeigename im Call")), Copy(T("Copy", "Kopieren"), words.OwnName)),
            Ui.Row(null, Ui.Title(words.ChatSentence), Ui.Detail(T("Message for the meeting chat", "Nachricht für den Chat")), Copy(T("Copy", "Kopieren"), words.ChatSentence)));
        return new StackPanel { Children = { heading, box } };
    }

    private static Button Copy(string label, string text)
    {
        Button button = null!;
        button = Ui.Button(label, () => _ = CopyAsync());
        System.Windows.Automation.AutomationProperties.SetName(button, $"{label}: {text}");
        return button;

        async Task CopyAsync()
        {
            if (!await DockController.CopyToClipboardAsync(text)) return;
            button.MinWidth = button.ActualWidth;
            button.Content = T("Copied", "Kopiert");
            await Task.Delay(1500);
            button.Content = label;
        }
    }

    private static void Place(Grid grid, UIElement element, int row)
    {
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    // MARK: the page

    private void OpenLink()
    {
        if (GuestLink.Find(link.Text) is { } found) _ = OpenAsync(found);
        else Note(T("Supported links: Teams / Zoom / Google Meet", "Unterstützte Links: Teams / Zoom / Google Meet"));
    }

    internal async Task OpenAsync(GuestLink meeting)
    {
        LeavePage();
        platform = meeting.Platform;
        Progress = GuestProgress.Underway;
        underwaySince = DateTimeOffset.UtcNow;
        stuck = false;
        var page = GuestPages.For(platform);
        var opened = new GuestBrowser(page, newProfile(), guestName);
        var guest = new GuestPresence(page.CanTell);
        browser = opened;
        presence = guest;
        guest.Changed += (_, _) => { if (presence == guest) ShowState(); };
        opened.Moved += () =>
        {
            Note(null);
            guest.PageLeft();
        };
        opened.Died += () =>
        {
            guest.PageDied();
            ShowText(T("Page crashed: reopen link to reconnect", "Seite abgestürzt: Link erneut öffnen"));
            answer.IsEnabled = false;
            NeedsPerson?.Invoke(this, EventArgs.Empty);
        };
        opened.LoadFailed += () =>
        {
            Note(T("Page failed to load", "Seite konnte nicht geladen werden"));
            NeedsPerson?.Invoke(this, EventArgs.Empty);
        };
        opened.AppLinkStopped += () => { if (!page.JoinsItself) Note(T("Desktop app blocked: continue in browser", "Desktop-App blockiert: im Browser fortfahren")); };
        opened.Refused += host => Note(T($"External link blocked: {host}", $"Externer Link blockiert: {host}"));
        Note(null);
        stage.Child = opened.View;
        ShowState();
        if (!page.JoinsItself) NeedsPerson?.Invoke(this, EventArgs.Empty);
        try
        {
            await opened.OpenAsync(meeting.Address);
            looks.Interval = page.JoinsItself ? StepEvery : LookEvery;
            if (browser == opened) looks.Start();
        }
        catch (GuestBrowserMissingException)
        {
            if (browser == opened) GiveUp(T("Requires Microsoft Edge WebView2", "Benötigt Microsoft Edge WebView2"));
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            // Closing the window while the browser starts ends here as well, and then nobody is left to tell.
            if (browser == opened) GiveUp(T($"Page could not be opened: {exception.Message}", $"Seite konnte nicht geöffnet werden: {exception.Message}"));
        }
    }

    private void GiveUp(string why)
    {
        LeavePage();
        ShowText(why);
        ShowState();
        NeedsPerson?.Invoke(this, EventArgs.Empty);
    }

    private void LeavePage()
    {
        looks.Stop();
        listens.Stop();
        stage.Child = null;
        browser?.Dispose();
        browser = null;
        presence = null;
    }

    private void ShowText(string text)
    {
        stageText.Text = text;
        stage.Child = stageText;
    }

    private async Task LookAsync()
    {
        if (browser is not { } page || presence is not { } guest) return;
        if (!GuestPages.For(platform).JoinsItself)
        {
            var seen = await page.SeesSignAsync();
            if (presence == guest) guest.Look(seen, DateTimeOffset.UtcNow);
            return;
        }
        var step = await page.StepAsync(act: guest.State == GuestState.Outside);
        if (presence != guest) return;
        // A slow page is no sign that the guest left the lobby.
        var now = step ?? (progress == GuestProgress.Lobby ? GuestProgress.Lobby : GuestProgress.Underway);
        var wasOutside = guest.State == GuestState.Outside;
        guest.Look(now == GuestProgress.Joined, DateTimeOffset.UtcNow);
        if (now == GuestProgress.Over) guest.PageLeft();
        // Let in after a long wait, the guest gets the full time again for the rest of the way.
        if (now == GuestProgress.Lobby) underwaySince = DateTimeOffset.UtcNow;
        var stopped = now == GuestProgress.Underway && guest.State == GuestState.Outside && DateTimeOffset.UtcNow - underwaySince >= StuckAfter;
        if (now != progress || stopped != stuck)
        {
            var stops = stopped && !stuck;
            stuck = stopped;
            Progress = now;
            ShowState();
            if (stops) NeedsPerson?.Invoke(this, EventArgs.Empty);
        }
        // It has done its work; the button on the bar brings the window back.
        if (wasOutside && now == GuestProgress.Joined && IsRevealed) WindowState = WindowState.Minimized;
        // Inside there is nothing left to do for it but to stay, which is asked half as often.
        looks.Interval = guest.State == GuestState.Joined ? LookEvery : StepEvery;
        listens.IsEnabled = guest.State == GuestState.Joined;
        Settle();
    }

    private async Task ListenAsync()
    {
        if (browser is not { } page) return;
        var frames = listened++ % FramesEvery == 0 && WantsFrames?.Invoke() != false;
        if (await page.ListenAsync(frames) is { } look && browser == page) Heard?.Invoke(look);
    }

    /// <summary>In the call and out of sight the page may be as small as it can be.</summary>
    private void Settle() => browser?.BeQuiet((!IsRevealed || WindowState == WindowState.Minimized) && State == GuestState.Joined && GuestPages.For(platform).JoinsItself);

    // MARK: in the call or not

    /// <summary>The person answers for the page: the guest is in the call, or it is not any more.</summary>
    private void Answer()
    {
        if (presence is not { } guest) return;
        if (guest.IsJoined) guest.SaidGone();
        else guest.SaidJoined();
    }

    private void ShowState()
    {
        (state.Text, detail.Text) = presence is null && searching
            ? (T("Searching for active call", "Suche nach aktivem Call"), T("Keep browser call tab visible or paste link above", "Browser-Tab sichtbar halten oder Link oben einfügen"))
            : Describe(presence, platform, progress, stuck);
        answer.Content = presence?.IsJoined == true ? T("Confirm bot left", "Nicht im Call") : T("Confirm bot joined", "Beitritt bestätigen");
        answer.IsEnabled = browser is not null;
        var now = presence?.State ?? GuestState.Outside;
        if (now == State) return;
        State = now;
        GuestStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The state in words, which claim no more than is known on this platform.</summary>
    internal static (string State, string Detail) Describe(GuestPresence? guest, MeetingPlatform platform, GuestProgress progress = GuestProgress.Underway, bool stuck = false)
    {
        if (guest is null)
            return (T("No meeting open", "Kein Meeting geöffnet"), T("Paste link above and open page", "Link oben einfügen und Seite öffnen"));
        var askAgain = T("Reopen link to add bot again", "Link zum erneuten Beitritt öffnen");
        return guest.State switch
        {
            GuestState.Joined when guest.OnPersonsWord =>
                (T("In call (confirmed manually)", "Im Call (manuell bestätigt)"),
                 T("Removal is not detected automatically on this platform", "Entfernung wird auf dieser Plattform nicht automatisch erkannt")),
            GuestState.Joined =>
                (T("In call", "Im Call"), T("Recording pauses automatically if the bot leaves", "Ohne Bot pausiert die Aufnahme automatisch")),
            GuestState.Unknown =>
                (T("Status unclear", "Status unklar"), T("Check page and confirm status with the button", "Seite prüfen und Status per Button bestätigen")),
            GuestState.Gone => (T("No longer in call", "Nicht mehr im Call"), askAgain),
            _ when platform == MeetingPlatform.Teams && progress == GuestProgress.Lobby =>
                (T("Waiting in lobby", "Im Wartebereich"), T("Admit bot in Teams", "Bot in Teams zulassen")),
            _ when platform == MeetingPlatform.Teams && stuck =>
                (T("Join blocked", "Beitritt blockiert"), T("Check page or guest access for this meeting", "Seite oder Gastzugang im Meeting prüfen")),
            _ when platform == MeetingPlatform.Teams =>
                (T("Joining call", "Beitritt läuft"), T("Takes a few seconds", "Dauert wenige Sekunden")),
            _ when guest.PageCanTell =>
                (T("Not in call yet", "Noch nicht im Call"), T("Auto-detection active or confirm manually", "Automatische Erkennung aktiv oder manuell bestätigen")),
            _ =>
                (T("Confirm join", "Beitritt bestätigen"),
                 T("Manual confirmation required for Google Meet", "In Google Meet ist eine manuelle Bestätigung erforderlich")),
        };
    }

    private void Note(string? text)
    {
        note.Text = text ?? "";
        note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        // Closing takes the guest out of the call, whatever was known about it.
        presence?.Closed();
        LeavePage();
        if (State != GuestState.Gone)
        {
            State = GuestState.Gone;
            GuestStateChanged?.Invoke(this, EventArgs.Empty);
        }
        base.OnClosed(e);
    }
}
