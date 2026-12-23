using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kritzel.Core.Processing;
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
    private readonly CheckBox autoRecord = Ui.Switch(T("Automatic meeting recording", "Automatische Meeting-Aufnahme"));
    private readonly CheckBox live = Ui.Switch(T("Live transcript", "Live-Transkript"));
    private readonly TextBlock liveStatus = Ui.Detail("");
    private readonly Grid livePanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock livePlaceholder = new()
    {
        Margin = new Thickness(16),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };
    private readonly TextBlock liveReveal = new() { FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(4, 8, 0, 0) };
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
    private bool? wasLiveEnabled;
    private bool allowClose;
    private readonly Dictionary<long, (Paragraph Paragraph, Run Text)> liveParagraphs = [];

    public StatusWindow(KritzelRuntime runtime)
    {
        this.runtime = runtime;
        Queue = () => runtime.ProcessingQueue;
        Title = "kritzel";
#if DEBUG
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KRITZEL_TEST_DATA")))
            Title = "kritzel - Live transcript test";
#endif
        Width = 380;
        SizeToContent = SizeToContent.Height;
        MinWidth = 340;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = App.WindowIcon;
        Glass.Apply(this);
        AllowDrop = true;

        record = Ui.Button(T("Start recording", "Aufnahme starten"), () => _ = ToggleRecordingAsync(), accent: true);
        pause = Ui.Button(T("Pause", "Pause"), () => _ = TogglePauseAsync());
        // A FlowDocument keeps its own serif default rather than the window's font.
        liveText.Document = new FlowDocument { PagePadding = new Thickness(6), FontFamily = SystemFonts.MessageFontFamily, FontSize = 13 };
        Ui.KeepOnScreen(this);

        var stack = new StackPanel { Margin = new Thickness(20, 18, 20, 20) };
        stack.Children.Add(Hero());

        var switches = Ui.Box(
            Ui.Row(autoRecord, Ui.Title(T("Automatic meeting recording", "Automatische Meeting-Aufnahme")),
                Ui.Detail(T("kritzel records every call by itself from start to end", "kritzel nimmt jeden Call von selbst von Anfang bis Ende auf"))),
            Ui.Row(live, Ui.Title(T("Live transcript", "Live-Transkript")), liveStatus));
        switches.Margin = new Thickness(0, 14, 0, 0);
        stack.Children.Add(switches);
        liveReveal.Inlines.Add(new Hyperlink(new Run(T("Show the live transcript", "Live-Transkript einblenden"))));
        ((Hyperlink)liveReveal.Inlines.FirstInline).Click += (_, _) => ShowLive(true);
        stack.Children.Add(liveReveal);
        livePanel.Children.Add(liveText);
        livePanel.Children.Add(livePlaceholder);
        stack.Children.Add(livePanel);

        // Importing a file lives in the Recordings window only, next to the
        // recordings it adds to, where its button can say what it does.
        var places = new StackPanel { Margin = new Thickness(4) };
        foreach (var (glyph, text, action) in new (string, string, Action)[]
        {
            ("", T("Recordings folder", "Aufnahmeordner"), () => { runtime.TrackArtifact("recordings_root"); KritzelRuntime.Open(runtime.Settings.RecordingsDirectory); }),
            ("", T("Recordings…", "Aufnahmen…"), App.ShowRecordings),
            ("", T("Settings…", "Einstellungen…"), () => App.ShowSettings(0)),
        })
            places.Children.Add(Place(glyph, text, action));
        var list = Ui.Box(places);
        list.Margin = new Thickness(0, 14, 0, 0);
        stack.Children.Add(list);
        Content = stack;

        autoRecord.Click += (_, _) =>
        {
            if (!Ui.TryUpdate(this, () => runtime.SetAutoRecord(autoRecord.IsChecked == true))) Refresh();
        };
        live.Click += (_, _) =>
        {
            Ui.TryUpdate(this, () => runtime.Update(settings => settings.LiveTranscription.Enabled = live.IsChecked == true));
            Refresh();
        };
        runtime.StateChanged += (_, _) => Dispatcher.InvokeAsync(Refresh);
        runtime.SettingsChanged += (_, _) => Dispatcher.InvokeAsync(Refresh);
        runtime.ProcessingStatusChanged += (_, status) => Dispatcher.InvokeAsync(() => ShowProcessing(status));
        runtime.ProcessingQueueChanged += (_, _) => Dispatcher.InvokeAsync(() => ShowQueue(Queue()));
        runtime.LiveLineReady += (_, line) => Dispatcher.InvokeAsync(() => AppendLive(line));
        runtime.LiveStatusChanged += (_, _) => Dispatcher.InvokeAsync(RefreshLivePlaceholder);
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
        words.Children.Add(decision);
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

        var content = new StackPanel { Margin = new Thickness(18, 16, 18, 18) };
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
        content.Children.Add(buttons);
        return Ui.Box(content);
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
                liveText.Document.Blocks.Clear();
                liveParagraphs.Clear();
                ShowLive(runtime.Settings.LiveTranscription.Enabled);
                await runtime.StartManualAsync();
            }
        }
        catch (Exception exception)
        {
            Ui.ShowError(IsVisible ? this : null, T("Recording error", "Fehler bei der Aufnahme"), exception.Message);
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

    private void Refresh()
    {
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
        autoRecord.IsChecked = settings.AutoRecord.Active;
        decision.Text = current.IsRecording
            ? $"{display.Elapsed}, " + (current.Trigger == SessionTrigger.Manual
                ? T("by hand with microphone and call audio", "von Hand mit Mikrofon und Call-Ton")
                : T($"microphone in use by {current.ProcessFamily}", $"Mikrofon bei {current.ProcessFamily}"))
            : settings.AutoRecord.Active ? runtime.AutoRecord.LastDecision : T("Automatic recording off", "Automatische Aufnahme aus");
        live.IsChecked = settings.LiveTranscription.Enabled;
        live.IsEnabled = settings.Transcription.Enabled;
        if (wasLiveEnabled != settings.LiveTranscription.Enabled)
        {
            wasLiveEnabled = settings.LiveTranscription.Enabled;
            ShowLive(settings.LiveTranscription.Enabled);
        }
        if (!wasRecording && current.IsRecording)
        {
            liveText.Document.Blocks.Clear();
            liveParagraphs.Clear();
            liveReveal.Visibility = Visibility.Collapsed;
            bars.Reset();
            ShowLive(settings.LiveTranscription.Enabled);
        }
        var problems = runtime.ConfigProblems;
        problemLine.Text = problems.Count > 0 ? problems[0].Headline : "";
        problemLine.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowInTaskbar = settings.TaskbarIcon;
        if (wasRecording && !current.IsRecording)
        {
            // A recording that stopped folds its transcript away, and leaves a way back to it.
            ShowLive(false);
            liveReveal.Visibility = liveText.Document.Blocks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        wasRecording = current.IsRecording;
        RunMeter();
        RefreshLivePlaceholder();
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
        working = status.Stage is "transcribing" or "speakers" or "summary" && status.Progress is not null ? status : null;
        processingLine.Text = ProcessingText(status);
        processingLine.SetResourceReference(TextBlock.ForegroundProperty, status.Stage == "failed" ? Ui.Critical : Ui.Secondary);
        if (status.Stage is "complete" or "deferred") processingFade.Start();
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
            "queued" => T("Waiting to be processed", "Wartet auf Verarbeitung"),
            "transcribing" or "speakers" or "summary" when status.Progress is { } progress =>
                status.Message + " " + Percent(progress.Fraction),
            "transcribing" or "speakers" or "summary" => status.Message,
            "complete" => T("Ready to read in Recordings", "Fertig zum Lesen unter Aufnahmen"),
            "failed" => T("Processing failed: ", "Verarbeitung fehlgeschlagen: ") + status.Message,
            "deferred" => T("Waiting: ", "Wartet: ") + status.Message,
            _ => status.Message,
        };

    /// <summary>A whole percentage, written the way each language writes it: "42%" and "42 %".</summary>
    internal static string Percent(double fraction)
    {
        var whole = (int)Math.Floor(Math.Clamp(fraction, 0, 1) * 100);
        return T($"{whole}%", $"{whole} %");
    }

    private void AppendLive(LiveLine line)
    {
        if (!liveParagraphs.TryGetValue(line.Id, out var existing))
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
            paragraph.Inlines.Add(new Run(SpeakerLabels.Display(line.Speaker) + "  ") { FontWeight = FontWeights.SemiBold });
            existing = (paragraph, new Run());
            paragraph.Inlines.Add(existing.Text);
            liveParagraphs[line.Id] = existing;
            liveText.Document.Blocks.Add(paragraph);
            if (liveParagraphs.Count > 200)
            {
                var first = liveParagraphs.First();
                liveText.Document.Blocks.Remove(first.Value.Paragraph);
                liveParagraphs.Remove(first.Key);
            }
        }
        existing.Text.Text = line.Text;
        RefreshLivePlaceholder();
        liveText.ScrollToEnd();
        // A final result may arrive after disabling live recognition. Keep the
        // text, but do not reopen a panel the user has just switched off.
        if (runtime.State.IsRecording && runtime.Settings.LiveTranscription.Enabled) ShowLive(true);
    }

    private void ShowLive(bool visible)
    {
        livePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) liveReveal.Visibility = Visibility.Collapsed;
        RefreshLivePlaceholder();
    }

    private void RefreshLivePlaceholder()
    {
        var recognitionStatus = runtime.LiveStatus;
        var current = runtime.State;
        var enabled = runtime.Settings.LiveTranscription.Enabled;
        liveStatus.Text = enabled && !string.IsNullOrWhiteSpace(recognitionStatus)
            ? recognitionStatus
            : T("You read along during the recording with a model on this computer", "Du liest während der Aufnahme mit, über ein Modell auf diesem Rechner");
        livePlaceholder.Visibility = liveParagraphs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        livePlaceholder.Text = !runtime.Settings.Transcription.Enabled
            ? T("Transcription is switched off in Settings", "Die Transkription ist in den Einstellungen aus")
            : !current.IsRecording
                ? T("The live text appears as soon as a recording starts", "Der Live-Text erscheint, sobald eine Aufnahme startet")
                : current.IsPaused
                    ? T("Recording paused", "Aufnahme pausiert")
                    : !runtime.IsLocalModelReady("nemotron-live")
                        ? T("The live text starts once the live model is downloaded in Settings", "Der Live-Text startet mit dem Live-Modell aus den Einstellungen")
                        : !string.IsNullOrWhiteSpace(recognitionStatus) && recognitionStatus != T("live", "live")
                            ? recognitionStatus
                            : T("Waiting for speech…", "Warten auf Sprache…");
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
