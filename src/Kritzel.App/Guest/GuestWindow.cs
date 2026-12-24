using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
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
/// participant whose name tells the others that notes are being taken. It
/// neither listens nor records.
/// </summary>
/// <remarks>
/// The person takes every step on the page. kritzel offers the name for copying,
/// looks whether the guest is in the call where it knows how, and asks where it
/// does not. The two texts at the bottom do the same job without a guest and are
/// always there, because a company may turn guests away.
/// </remarks>
internal sealed class GuestWindow : Window
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    private readonly Func<string> newProfile;
    private readonly DispatcherTimer looks = new() { Interval = LookEvery };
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

    public GuestWindow(GuestWords words, string? invitation, Func<string> newProfile)
    {
        this.newProfile = newProfile;
        Title = Ui.Caption(T("Guest", "Gast"));
        MinWidth = 720;
        MinHeight = 620;
        Ui.FitToWorkArea(this, 1100, 980);
        Icon = App.WindowIcon;
        Glass.Apply(this);

        (var linkView, link) = Ui.Field(T("Paste the meeting link", "Link zum Meeting einfügen"));
        System.Windows.Automation.AutomationProperties.SetName(link, T("Meeting link", "Link zum Meeting"));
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
        ShowText(T("The meeting’s page opens here", "Hier öffnet sich die Seite des Meetings"));
        Place(root, stage, 1);
        Place(root, Below(), 2);
        Place(root, WithoutGuest(words), 3);
        Content = root;

        looks.Tick += (_, _) => _ = LookAsync();
        Loaded += (_, _) => Invite(invitation);
        ShowState();
    }

    /// <summary>
    /// Opens the meeting whose link is in the text, if there is one. The calendar
    /// answers a while after the window is there, so whoever has put in a link
    /// or opened a page by then is left alone.
    /// </summary>
    public void Invite(string? invitation)
    {
        if (browser is not null || link.Text.Length > 0 || GuestLink.Find(invitation) is not { } found) return;
        link.Text = found.Address.AbsoluteUri;
        _ = OpenAsync(found);
    }

    /// <summary>Whether the guest is in the call. Before a page is open it is outside.</summary>
    public GuestState State { get; private set; } = GuestState.Outside;
    public event EventHandler? GuestStateChanged;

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
            Ui.Detail(T("Enter this name and join. Microphone and camera stay off", "Trag diesen Namen ein und tritt bei. Mikrofon und Kamera bleiben aus")),
            Copy(T("Copy name", "Name kopieren"), words.GuestName));
        var linkRow = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var open = Ui.Button(T("Open page", "Seite öffnen"), () => (GetWindow(linkRow) as GuestWindow)?.OpenLink());
        open.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(open, Dock.Right);
        linkRow.Children.Add(open);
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
        answer.VerticalAlignment = VerticalAlignment.Center;
        answer.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(answer, Dock.Right);
        var row = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        row.Children.Add(answer);
        row.Children.Add(words);
        return Ui.Box(row);
    }

    private static StackPanel WithoutGuest(GuestWords words)
    {
        var heading = Ui.Heading(T("Or tell them yourself", "Oder sag es selbst"));
        heading.Margin = new Thickness(0, 14, 0, Ui.HeaderGap);
        var box = Ui.Box(
            Ui.Row(null, Ui.Title(words.OwnName), Ui.Detail(T("As your own name in the call", "Als dein eigener Name im Call")), Copy(T("Copy", "Kopieren"), words.OwnName)),
            Ui.Row(null, Ui.Title(words.ChatSentence), Ui.Detail(T("For the chat", "Für den Chat")), Copy(T("Copy", "Kopieren"), words.ChatSentence)));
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
        else Note(T("That is no link to a Teams, Zoom or Meet meeting", "Das ist kein Link zu einem Meeting in Teams, Zoom oder Meet"));
    }

    internal async Task OpenAsync(GuestLink meeting)
    {
        LeavePage();
        platform = meeting.Platform;
        var page = GuestPages.For(platform);
        var opened = new GuestBrowser(page, newProfile());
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
            ShowText(T("The page stopped working. Open the link again to bring the guest back", "Die Seite ist abgestürzt. Öffne den Link noch mal, um den Gast zurückzuholen"));
            answer.IsEnabled = false;
        };
        opened.LoadFailed += () => Note(T("The page did not load", "Die Seite wurde nicht geladen"));
        opened.AppLinkStopped += () => Note(T("The page wanted to start the desktop app. Go on in the browser there", "Die Seite wollte die Desktop-App starten. Mach dort im Browser weiter"));
        opened.Refused += host => Note(T($"This window stays with the meeting and did not open {host}", $"Dieses Fenster bleibt beim Meeting und hat {host} nicht geöffnet"));
        Note(null);
        stage.Child = opened.View;
        ShowState();
        try
        {
            await opened.OpenAsync(meeting.Address);
            if (browser == opened) looks.Start();
        }
        catch (GuestBrowserMissingException)
        {
            if (browser == opened) GiveUp(T("The guest needs Microsoft Edge WebView2", "Der Gast braucht Microsoft Edge WebView2"));
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            // Closing the window while the browser starts ends here as well, and then nobody is left to tell.
            if (browser == opened) GiveUp(T($"The page could not be opened: {exception.Message}", $"Die Seite konnte nicht geöffnet werden: {exception.Message}"));
        }
    }

    private void GiveUp(string why)
    {
        LeavePage();
        ShowText(why);
        ShowState();
    }

    private void LeavePage()
    {
        looks.Stop();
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
        var seen = await page.SeesSignAsync();
        if (presence == guest) guest.Look(seen, DateTimeOffset.UtcNow);
    }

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
        (state.Text, detail.Text) = Describe(presence, platform);
        answer.Content = presence?.IsJoined == true ? T("The guest is gone", "Der Gast ist weg") : T("The guest is in the call", "Der Gast ist im Call");
        answer.IsEnabled = browser is not null;
        var now = presence?.State ?? GuestState.Outside;
        if (now == State) return;
        State = now;
        GuestStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The state in words, which claim no more than is known on this platform.</summary>
    internal static (string State, string Detail) Describe(GuestPresence? guest, MeetingPlatform platform)
    {
        if (guest is null)
            return (T("No meeting open yet", "Noch kein Meeting geöffnet"), T("Paste its link above and open the page", "Füg oben den Link ein und öffne die Seite"));
        var askAgain = T("Open the link again to bring the guest back", "Öffne den Link noch mal, um den Gast zurückzuholen");
        return guest.State switch
        {
            GuestState.Joined when guest.OnPersonsWord =>
                (T("In the call, confirmed by you", "Im Call, von dir bestätigt"),
                 T("kritzel does not notice when the guest is removed here. Press the button once it is gone", "Wird der Gast entfernt, merkt kritzel das hier nicht. Drück den Knopf, sobald er weg ist")),
            GuestState.Joined =>
                (T("In the call", "Im Call"), T("kritzel pauses once the page no longer shows the call", "Zeigt die Seite den Call nicht mehr, pausiert kritzel")),
            GuestState.Unknown =>
                (T("State unclear", "Zustand unklar"), T("Look at the page. If the guest is still in the call, press the button", "Schau auf die Seite. Ist der Gast noch im Call, drück den Knopf")),
            GuestState.Gone => (T("No longer in the call", "Nicht mehr im Call"), askAgain),
            _ when guest.PageCanTell =>
                (T("Not in the call yet", "Noch nicht im Call"), T("kritzel notices when the guest is in. If it does not, press the button", "kritzel merkt, wenn der Gast drin ist. Falls nicht, drück den Knopf")),
            _ =>
                (T("Is the guest in the call?", "Ist der Gast im Call?"),
                 platform == MeetingPlatform.Teams
                    ? T("In Teams kritzel cannot tell by itself. Press the button once the guest is in. A removal is not noticed either", "In Teams erkennt kritzel das nicht selbst. Drück den Knopf, sobald der Gast drin ist. Auch ein Entfernen fällt nicht auf")
                    : T("In Google Meet kritzel cannot tell by itself. Press the button once the guest is in. A removal is not noticed either", "In Google Meet erkennt kritzel das nicht selbst. Drück den Knopf, sobald der Gast drin ist. Auch ein Entfernen fällt nicht auf")),
        };
    }

    private void Note(string? text)
    {
        note.Text = text ?? "";
        note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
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
