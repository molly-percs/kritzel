using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kritzel.Core.Processing;
using Kritzel.App.Speech;
using Kritzel.Core.Recording;
using Kritzel.Core.Sessions;
using static Kritzel.Core.Localization.Localized;
using CheckBox = System.Windows.Controls.CheckBox;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Kritzel.App;

/// <summary>
/// A small ordinary window with the same controls as the tray menu. It answers one
/// question — am I being recorded — and borrows height only while a live
/// transcript needs it. Closing it hides it: the recorder keeps running, and the
/// tray icon or opening kritzel again brings it back.
/// </summary>
/// <remarks>
/// Laid out as the plan has it: the state large on a glass card, with the bars
/// moving to the voice while it records; one magenta button for the one thing
/// the window is for, starting and stopping; and everything else below as a
/// quiet list, switches first, then the places it leads to.
/// </remarks>
internal sealed class StatusWindow : Window
{
    /// <summary>The line around the window and every card in it, which counts towards the distance to what is inside.</summary>
    private const double Edge = 1;
    private const double Gap = Rounding.CardGap - Edge;
    private const double ButtonInset = Rounding.ControlInset - Edge;
    /// <summary>What the words in the top card stand in further than its buttons.</summary>
    private const double WordInset = 18 - ButtonInset;
    private const double CardWidth = 326;
    /// <summary>The room the window's shadow takes on its left and right.</summary>
    private const double ShadowRoom = 24;

    private readonly KritzelRuntime runtime;
    private readonly Ellipse dot = new() { Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly SoundBars bars = new() { BarWidth = 4, Gap = 3.5, TallestBar = 30, Visibility = Visibility.Collapsed };
    private readonly AudioLevels levels = new();
    private readonly DispatcherTimer meter = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private DateTime lastMeter = DateTime.UtcNow;
    private readonly TextBlock state = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock decision = Ui.Status();
    private readonly TextBlock processingLine = Ui.Status();
    /// <summary>The meeting the processing line is about, above it, so a percentage is never read without knowing whose it is.</summary>
    private readonly TextBlock processingTitle = new()
    {
        FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed,
    };
    /// <summary>The meetings waiting behind the one being processed: how many, then their titles in the order they come.</summary>
    private readonly StackPanel waitingPanel = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock waitingHeader = Ui.Status();
    private readonly StackPanel waitingList = new() { Margin = new Thickness(0, 2, 0, 0) };
    private IReadOnlyList<string> waitingShown = [];

    /// <summary>The processing queue as it stands; the runtime's in the app, a fixed one in a test.</summary>
    internal Func<ProcessingQueue> Queue;

    /// <summary>The most waiting meetings listed by name; the rest are counted, so a long queue does not push the buttons off the window.</summary>
    internal const int WaitingListed = 3;
    private readonly TextBlock problemLine = Ui.Status("", Ui.Caution);
    private readonly System.Windows.Controls.Button record;
    private readonly System.Windows.Controls.Button pause;
    private readonly CheckBox autoRecord = Ui.Switch("");
    private readonly TextBlock autoRecordTitle = Ui.Title("");
    private readonly StackPanel places = new() { Margin = new Thickness(Rounding.LineInset - Edge) };
    private string spoken = "";
    private readonly Grid livePanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock liveReveal = new() { FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(4, 10, 0, 0) };
    private readonly Run liveRevealText = new();
    private readonly RichTextBox liveText = new()
    {
        IsReadOnly = true,
        Height = 240,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BorderThickness = new Thickness(1),
    };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer processingFade = new() { Interval = TimeSpan.FromSeconds(8) };
    private bool operationPending;
    private bool wasRecording;
    private bool allowClose;
    /// <summary>What is shown of the running call, in the order it was said.</summary>
    private readonly List<(TimeSpan At, Paragraph Paragraph)> liveLines = [];

    public StatusWindow(KritzelRuntime runtime)
    {
        this.runtime = runtime;
        Queue = () => runtime.ProcessingQueue;
        Title = "kritzel";
#if DEBUG
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KRITZEL_TEST_DATA")))
            Title = "kritzel - Live transcript test";
#endif
        Width = CardWidth + 2 * (Rounding.CardGap + ShadowRoom);
        SizeToContent = SizeToContent.Height;
        MinWidth = Width;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = App.WindowIcon;
        WindowFrame.ApplyRound(this);
        AllowDrop = true;

        record = Ui.Button(T("Start recording", "Aufnahme starten"), () => _ = ToggleRecordingAsync(), accent: true);
        pause = Ui.Button(T("Pause", "Pause"), () => _ = TogglePauseAsync());
        // A FlowDocument keeps its own serif default rather than the window's font.
        liveText.Document = new FlowDocument { PagePadding = new Thickness(6), FontFamily = SystemFonts.MessageFontFamily, FontSize = 13 };
        Ui.KeepOnScreen(this);

        var stack = new StackPanel { Margin = new Thickness(Gap, 4, Gap, Gap) };
        stack.Children.Add(Hero());

        var switches = Card(Ui.Row(autoRecord, autoRecordTitle));
        switches.Margin = new Thickness(0, Rounding.CardGap, 0, 0);
        stack.Children.Add(switches);
        liveReveal.Inlines.Add(new Hyperlink(liveRevealText));
        ((Hyperlink)liveReveal.Inlines.FirstInline).Click += (_, _) => ShowLive(livePanel.Visibility != Visibility.Visible);
        ShowLive(false);
        stack.Children.Add(liveReveal);
        livePanel.Children.Add(liveText);
        stack.Children.Add(livePanel);

        var list = Card(places);
        list.Margin = new Thickness(0, Rounding.CardGap, 0, 0);
        stack.Children.Add(list);
        Content = stack;

        autoRecord.Click += (_, _) =>
        {
            if (!Ui.TryUpdate(this, () => runtime.SetAutoRecord(autoRecord.IsChecked == true))) Refresh();
        };
        runtime.StateChanged += (_, _) => Dispatcher.InvokeAsync(Refresh);
        runtime.SettingsChanged += (_, _) => Dispatcher.InvokeAsync(Refresh);
        runtime.ProcessingStatusChanged += (_, status) => Dispatcher.InvokeAsync(() => ShowProcessing(status));
        runtime.ProcessingQueueChanged += (_, _) => Dispatcher.InvokeAsync(() => ShowQueue(Queue()));
        runtime.LiveLineReady += (_, line) => Dispatcher.InvokeAsync(() => AppendLive(line));
        runtime.LiveTextRemoved += (_, _) => Dispatcher.InvokeAsync(() => LiveTextRemoved(runtime.State.IsRecording));
        // Without a tray icon this window is where people look for kritzel, so a
        // warning or error is repeated here besides the bar at the screen edge.
        runtime.NotificationRequested += (_, notice) => Dispatcher.InvokeAsync(() =>
        {
            if (runtime.Settings.TrayIcon || notice.Kind == NotificationKind.Information) return;
            processingFade.Stop();
            working = null;
            processingTitle.Visibility = Visibility.Collapsed;
            processingLine.Margin = new Thickness(0, 10, 0, 0);
            processingLine.Visibility = Visibility.Visible;
            processingLine.Text = $"{notice.Title}: {notice.Message}";
            processingLine.SetResourceReference(TextBlock.ForegroundProperty, notice.Kind == NotificationKind.Error ? Ui.Critical : Ui.Caution);
        });
        clock.Tick += (_, _) =>
        {
            Refresh();
            // The percentage moves on between statuses; once a second is often enough for a number.
            if (working is { } status) processingLine.Text = ProcessingText(status);
        };
        clock.Start();
        meter.Tick += (_, _) => Meter();
        // The bars move only while the window is there to see them: the meters
        // are read for nobody otherwise.
        IsVisibleChanged += (_, _) => RunMeter();
        Closed += (_, _) =>
        {
            meter.Stop();
            levels.Dispose();
        };
        processingFade.Tick += (_, _) =>
        {
            processingFade.Stop();
            processingLine.Visibility = Visibility.Collapsed;
            processingTitle.Visibility = Visibility.Collapsed;
        };
        Drop += OnDrop;
        DragOver += (_, args) =>
        {
            args.Effects = args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        };
        processingLine.Visibility = Visibility.Collapsed;
        // A window opened while meetings are being processed shows the queue at
        // once rather than at the next change of step.
        if (Queue() is { ActiveStatus: { } under }) ShowProcessing(under);
        else ShowQueue(Queue());
        Refresh();
    }

    /// <summary>A card whose shadow has faded out where the window ends.</summary>
    private static Border Card(UIElement content)
    {
        var card = Ui.Box(content);
        card.SetValue(GlassCard.ShadowReachProperty, Gap - GlassCard.ShadowOffset);
        return card;
    }

    /// <summary>The card at the top: the sign, the state in large type, what is going on, and the buttons.</summary>
    private Border Hero()
    {
        var mark = new Grid { Width = 44, Height = 36, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        mark.Children.Add(dot);
        mark.Children.Add(bars);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        state.SetResourceReference(TextBlock.ForegroundProperty, Ui.Primary);
        words.Children.Add(state);
        decision.TextTrimming = TextTrimming.CharacterEllipsis;
        decision.TextWrapping = TextWrapping.NoWrap;
        decision.Margin = new Thickness(0, 2, 0, 0);
        words.Children.Add(Ui.GoneWhenEmpty(decision));
        var top = new DockPanel();
        top.Children.Add(mark);
        top.Children.Add(words);

        var buttons = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        record.HorizontalAlignment = HorizontalAlignment.Stretch;
        record.MinHeight = 36;
        pause.MinHeight = 36;
        pause.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(pause, 1);
        buttons.Children.Add(record);
        buttons.Children.Add(pause);

        // The words keep clear of the round corners, the buttons run along with them.
        var content = new StackPanel { Margin = new Thickness(WordInset, 0, WordInset, 0) };
        content.Children.Add(top);
        processingTitle.Margin = new Thickness(0, 10, 0, 0);
        processingTitle.SetResourceReference(TextBlock.ForegroundProperty, Ui.Primary);
        content.Children.Add(processingTitle);
        processingLine.Margin = new Thickness(0, 10, 0, 0);
        content.Children.Add(processingLine);
        waitingHeader.SetResourceReference(TextBlock.ForegroundProperty, Ui.Secondary);
        waitingPanel.Children.Add(waitingHeader);
        waitingPanel.Children.Add(waitingList);
        content.Children.Add(waitingPanel);
        problemLine.Margin = new Thickness(0, 6, 0, 0);
        content.Children.Add(problemLine);
        var card = new StackPanel { Margin = new Thickness(ButtonInset, 16, ButtonInset, ButtonInset) };
        card.Children.Add(content);
        card.Children.Add(buttons);
        return Card(card);
    }

    /// <summary>One line of the quiet list: a symbol, the words, a chevron.</summary>
    private static System.Windows.Controls.Button Place(string glyph, string text, Action action)
    {
        var line = new DockPanel();
        var symbol = Ui.Symbol(glyph);
        symbol.FontSize = 16;
        symbol.Width = 28;
        symbol.TextAlignment = TextAlignment.Left;
        symbol.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(symbol);
        var chevron = Ui.Symbol("");
        chevron.FontSize = 11;
        chevron.Width = 16;
        chevron.VerticalAlignment = VerticalAlignment.Center;
        chevron.SetResourceReference(TextBlock.ForegroundProperty, Ui.Tertiary);
        DockPanel.SetDock(chevron, Dock.Right);
        line.Children.Add(chevron);
        line.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var button = new System.Windows.Controls.Button { Content = line };
        button.SetResourceReference(FrameworkElement.StyleProperty, "Brand.ListButton");
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    public void Reveal()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void AllowClose() => allowClose = true;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!allowClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    public async Task ToggleRecordingAsync()
    {
        if (operationPending) return;
        operationPending = true;
        Refresh();
        try
        {
            if (runtime.State.IsRecording) await runtime.StopManualAsync();
            else
            {
                ClearLive();
                await runtime.StartManualAsync();
            }
        }
        catch (Exception exception)
        {
            Ui.ShowError(IsVisible ? this : null, T("Recording error", "Aufnahmefehler"), exception.Message);
        }
        finally
        {
            operationPending = false;
            Refresh();
        }
    }

    public async Task TogglePauseAsync()
    {
        if (!runtime.State.IsRecording || operationPending) return;
        try { await runtime.TogglePauseAsync(); }
        catch (Exception exception) { Ui.ShowError(this, T("Pause failed", "Pause fehlgeschlagen"), exception.Message); }
        finally { Refresh(); }
    }

    /// <summary>The words that stay, in the language of the moment. The others are written again with every refresh.</summary>
    private void Say()
    {
        if (spoken == Code) return;
        spoken = Code;
        autoRecordTitle.Text = T("Automatic call recording", "Automatische Call-Aufnahme");
        System.Windows.Automation.AutomationProperties.SetName(autoRecord, autoRecordTitle.Text);
        ShowLive(livePanel.Visibility == Visibility.Visible);
        // Importing a file lives in the Recordings window only, next to the
        // recordings it adds to, where its button can say what it does.
        places.Children.Clear();
        foreach (var (glyph, text, action) in new (string, string, Action)[]
        {
            ("", T("Recordings folder", "Aufnahmeordner"), () => KritzelRuntime.Open(runtime.Settings.RecordingsDirectory)),
            ("", T("Recordings…", "Aufnahmen…"), App.ShowRecordings),
            ("\uE82D", $"{DictionaryWindow.Label}…", () => DictionaryWindow.Open(runtime)),
            ("", T("Settings…", "Einstellungen…"), () => App.ShowSettings(0)),
        })
            places.Children.Add(Place(glyph, text, action));
    }

    private void Refresh()
    {
        Say();
        var current = runtime.State;
        var settings = runtime.Settings;
        var elapsed = current.StartedAt is { } started ? DateTimeOffset.Now - started : TimeSpan.Zero;
        var display = RecordingDisplay.From(current, elapsed);
        state.Text = display.Heading;
        dot.SetResourceReference(Shape.FillProperty, Ui.Tertiary);
        dot.Visibility = current.IsRecording ? Visibility.Collapsed : Visibility.Visible;
        bars.Visibility = current.IsRecording ? Visibility.Visible : Visibility.Collapsed;
        bars.Paused = current.IsPaused;
        record.Content = display.RecordAction;
        record.IsEnabled = !operationPending;
        pause.Content = display.PauseAction;
        // Pause belongs to a recording; with none running it is not there to press.
        pause.Visibility = display.CanPause ? Visibility.Visible : Visibility.Collapsed;
        pause.IsEnabled = !operationPending;
        autoRecord.IsChecked = settings.AutoRecord.Enabled;
        decision.Text = current.IsRecording
            ? $"{display.Elapsed} · " + (current.Trigger == SessionTrigger.Manual
                ? T("Started manually", "Manuell gestartet")
                : T($"Call in {current.ProcessFamily}", $"Call in {current.ProcessFamily}"))
            : settings.AutoRecord.Enabled && !runtime.AutoRecord.OnlyWaiting ? runtime.AutoRecord.LastDecision : "";
        // "Ready" says it, and the switch below says whether calls are recorded:
        // the line is there only when it adds something.
        if (!wasRecording && current.IsRecording)
        {
            ClearLive();
            bars.Reset();
        }
        var problems = runtime.ConfigProblems;
        problemLine.Text = problems.Count > 0 ? problems[0].Headline : "";
        problemLine.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowInTaskbar = settings.TaskbarIcon;
        wasRecording = current.IsRecording;
        RunMeter();
    }

    private void RunMeter()
    {
        var wanted = IsVisible && runtime.State.IsRecording && !runtime.State.IsPaused;
        if (wanted == meter.IsEnabled) return;
        if (wanted)
        {
            lastMeter = DateTime.UtcNow;
            levels.Start();
            meter.Start();
        }
        else
        {
            meter.Stop();
            levels.Stop();
        }
    }

    private void Meter()
    {
        var now = DateTime.UtcNow;
        bars.Feed(levels.Peak, now - lastMeter);
        lastMeter = now;
    }

    internal void ShowProcessing(ProcessingStatus status)
    {
        var queue = Queue();
        // A meeting joining the queue, or leaving it before its turn, changes the
        // list below and not the line above it, which belongs to the meeting
        // being processed: "Wartet auf Verarbeitung" in its place would hide
        // the percentage of the one that is actually moving.
        if (queue.Active is { } active && status.SessionDirectory is { } about
            && !string.Equals(active.Directory, about, StringComparison.OrdinalIgnoreCase))
        {
            ShowQueue(queue);
            return;
        }
        processingTitle.Text = queue.Active?.Title ?? "";
        processingTitle.Visibility = queue.Active is null ? Visibility.Collapsed : Visibility.Visible;
        // Under its meeting's title the line belongs to it, and stands close.
        processingLine.Margin = new Thickness(0, queue.Active is null ? 10 : 2, 0, 0);
        ShowQueue(queue);
        processingFade.Stop();
        processingLine.Visibility = Visibility.Visible;
        working = status.Stage is "transcribing" or "private" or "speakers" or "summary" && status.Progress is not null ? status : null;
        processingLine.Text = ProcessingText(status);
        processingLine.SetResourceReference(TextBlock.ForegroundProperty, status.Stage == "failed" ? Ui.Critical : Ui.Secondary);
        if (status.Stage is "complete" or "deferred" or "asked") processingFade.Start();
    }

    /// <summary>
    /// The meetings waiting behind the one being processed, under its line: how
    /// many, then the first few by title in the order they will be taken up.
    /// </summary>
    internal void ShowQueue(ProcessingQueue queue)
    {
        var waiting = queue.Waiting;
        waitingPanel.Visibility = waiting.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        waitingHeader.Text = WaitingHeading(waiting.Count);
        var names = waiting.Select(session => session.Directory + "\n" + session.Title).ToList();
        if (names.SequenceEqual(waitingShown)) return;
        waitingShown = names;
        waitingList.Children.Clear();
        for (var index = 0; index < Math.Min(waiting.Count, WaitingListed); index++)
        {
            var line = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
            var place = new Run($"{index + 1}") { FontWeight = FontWeights.SemiBold };
            place.SetResourceReference(TextElement.ForegroundProperty, Ui.Tertiary);
            line.Inlines.Add(place);
            line.Inlines.Add(new Run("   " + waiting[index].Title));
            line.SetResourceReference(TextBlock.ForegroundProperty, Ui.Secondary);
            waitingList.Children.Add(line);
        }
        if (waiting.Count > WaitingListed)
        {
            var more = waiting.Count - WaitingListed;
            var rest = new TextBlock { FontSize = 12, Margin = new Thickness(0, 1, 0, 0), Text = T($"+{more} more", $"+{more} weitere") };
            rest.SetResourceReference(TextBlock.ForegroundProperty, Ui.Tertiary);
            waitingList.Children.Add(rest);
        }
    }

    /// <summary>"Warteschlange: 2 Meetings", the count of meetings waiting their turn.</summary>
    internal static string WaitingHeading(int count) => count == 1
        ? T("Queue: 1 meeting", "Warteschlange: 1 Meeting")
        : T($"Queue: {count} meetings", $"Warteschlange: {count} Meetings");

    /// <summary>The session being worked on, whose line carries the same percentage as the bar at the screen edge.</summary>
    private ProcessingStatus? working;

    private static string ProcessingText(ProcessingStatus status) =>
        status.Stage switch
        {
            "queued" => T("Waiting in queue", "In Warteschlange"),
            "transcribing" or "private" or "speakers" or "summary" when status.Progress is { } progress =>
                status.Message + " " + Percent(progress.Fraction),
            "complete" => T("Ready in Recordings", "Fertig unter Aufnahmen"),
            "failed" => T("Failed: ", "Fehlgeschlagen: ") + status.Message,
            "deferred" => T("Paused: ", "Pausiert: ") + status.Message,
            _ => status.Message,
        };

    /// <summary>A whole percentage, written the way each language writes it: "42%" and "42 %".</summary>
    internal static string Percent(double fraction)
    {
        var whole = (int)Math.Floor(Math.Clamp(fraction, 0, 1) * 100);
        return T($"{whole}%", $"{whole} %");
    }

    /// <summary>
    /// Adds a line of the running call where it belongs: the two sides are
    /// transcribed in turn, so a line may come after one that was said later.
    /// </summary>
    private void AppendLive(LiveLine line)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
        paragraph.Inlines.Add(new Run(SpeakerLabels.Display(line.Speaker) + "  ") { FontWeight = FontWeights.SemiBold });
        paragraph.Inlines.Add(new Run(line.Text));
        var place = liveLines.FindLastIndex(shown => shown.At <= line.At);
        if (place < 0 && liveLines.Count > 0) liveText.Document.Blocks.InsertBefore(liveLines[0].Paragraph, paragraph);
        else if (place < 0) liveText.Document.Blocks.Add(paragraph);
        else liveText.Document.Blocks.InsertAfter(liveLines[place].Paragraph, paragraph);
        liveLines.Insert(place + 1, (line.At, paragraph));
        if (liveLines.Count > 400)
        {
            liveText.Document.Blocks.Remove(liveLines[0].Paragraph);
            liveLines.RemoveAt(0);
        }
        liveReveal.Visibility = Visibility.Visible;
        liveText.ScrollToEnd();
    }

    /// <summary>
    /// The text of the last call may hold what was just taken out of its
    /// transcript. While another call runs, the text is that one's already.
    /// </summary>
    internal void LiveTextRemoved(bool recording)
    {
        if (!recording) ClearLive();
    }

    private void ClearLive()
    {
        liveText.Document.Blocks.Clear();
        liveLines.Clear();
        liveReveal.Visibility = Visibility.Collapsed;
        ShowLive(false);
    }

    private void ShowLive(bool visible)
    {
        livePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        liveRevealText.Text = visible ? T("Hide live transcript", "Live-Transkript ausblenden") : T("Show live transcript", "Live-Transkript einblenden");
        if (visible) liveText.ScrollToEnd();
    }

    private async void OnDrop(object sender, DragEventArgs args)
    {
        if (args.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var file in files.Where(File.Exists))
        {
            try { await runtime.ImportAsync(file); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Ui.ShowError(this, T("Import failed", "Import fehlgeschlagen"), exception.Message);
            }
        }
    }
}
