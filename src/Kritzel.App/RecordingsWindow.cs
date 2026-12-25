using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DataGrid = System.Windows.Controls.DataGrid;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Kritzel.App;

/// <summary>
/// Every meeting in the recordings folder, what has been done with it, and the
/// few things worth doing to one by hand: finish what gave up, transcribe again,
/// put a name to a voice, listen, open, delete.
/// </summary>
internal sealed partial class RecordingsWindow : Window
{
    private readonly KritzelRuntime runtime;
    private readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        // Ctrl or Shift with a click, and Ctrl+A, choose several as everywhere in
        // Windows, so a week of meetings can be deleted or finished at once.
        SelectionMode = DataGridSelectionMode.Extended,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.None,
        CanUserResizeRows = false,
    };
    private readonly TextBlock title = Ui.Title("");
    private readonly TextBlock problem = Ui.Status("", Ui.Caution);
    private readonly MarkdownPreview summary = new();
    private readonly TranscriptView transcript = new();
    private readonly LearnedNotice notice = new();
    /// <summary>One edit is written after the other, as they were made.</summary>
    private readonly SemaphoreSlim editing = new(1, 1);
    private readonly TabControl engineTabs = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock processingStatus = Ui.Status("");
    private readonly StackPanel speakers = new() { Margin = new Thickness(12) };
    private readonly TextBlock empty = Ui.Detail("");
    private readonly System.Windows.Controls.Button finish;
    private readonly System.Windows.Controls.Button retranscribe;
    private readonly System.Windows.Controls.Button listen;
    private readonly System.Windows.Controls.Button folder;
    private readonly System.Windows.Controls.Button delete;
    private readonly Grid detail = new();
    private readonly TabControl tabs = new() { Margin = new Thickness(0, 8, 0, 0) };
    private bool loading;
    private bool reloadRequested;
    private bool updatingChoices;
    private string? selectedTranscriptKey;
    private string? selectedTranscriptSession;
    private int transcriptShown;
    // The files' own Markdown as last shown, which the copy buttons copy. Null
    // while a pane shows a placeholder, which is nothing worth copying.
    private string? transcriptMarkdown;
    private string? summaryMarkdown;
    /// <summary>The folder whose transcript is on show, so that one which is only read again stays where it is.</summary>
    private string? shownTranscript;
    private readonly System.Windows.Controls.Button correct;
    private readonly System.Windows.Controls.Button copyTranscript;
    private readonly System.Windows.Controls.Button copySummary;
    private readonly Grid transcriptPanel = new();
    /// <summary>The type the summary is written after, over the summary while that is switched on.</summary>
    private readonly System.Windows.Controls.ComboBox types = new() { MinWidth = 160, MaxWidth = 280 };
    private readonly StackPanel typeLine = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 8), Visibility = Visibility.Collapsed };
    // Set while the list is filled again, so the selection is shown once, when
    // it is complete, and not once for every row put back into it.
    private bool restoringSelection;
    // The folders to choose after the next reload, when an action moved them:
    // a renamed meeting is in a new folder and would otherwise lose its place.
    private IReadOnlyList<string>? reselect;

    /// <summary>
    /// Asks whether to go ahead, with the message and the caption. A message box
    /// in the app; a test answers it without one.
    /// </summary>
    internal Func<string, string, bool> Confirm;

    /// <summary>Moves one meeting to the Recycle Bin; the runtime's in the app, a recorder of calls in a test.</summary>
    internal Action<string> DeleteSession;

    /// <summary>Asks for a meeting's new title, given the old one; null when the person cancels.</summary>
    internal Func<string, string?> AskTitle;

    public RecordingsWindow(KritzelRuntime runtime)
    {
        this.runtime = runtime;
        Title = T("kritzel - Recordings", "kritzel - Aufnahmen");
        MinWidth = 760;
        MinHeight = 520;
        Ui.FitToWorkArea(this, 1040, 760);
        Icon = App.WindowIcon;
        Glass.Apply(this);

        grid.Columns.Add(Column(T("Date", "Datum"), nameof(Row.When), 140));
        grid.Columns.Add(Column(T("Meeting", "Meeting"), nameof(Row.Meeting), 0));
        var transcriptColumn = Column(T("Transcript", "Transkript"), nameof(Row.TranscriptText), 260);
        transcriptColumn.ElementStyle = new Style(typeof(TextBlock));
        transcriptColumn.ElementStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        grid.Columns.Add(transcriptColumn);
        grid.Columns.Add(Column(T("Speakers", "Sprecher"), nameof(Row.NamesText), 90));
        grid.Columns.Add(Column(T("Summary", "Zusammenfassung"), nameof(Row.SummaryText), 130));
        // By the pixel, so the list glides with the wheel like every other page,
        // and still builds only the rows in view.
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
        Rounding.Clip(grid);
        Rounding.Clip(tabs, bottomOnly: true);
        grid.SelectionChanged += async (_, _) => { if (!restoringSelection) await ShowSelectedAsync(); };
        grid.MouseDoubleClick += (_, _) => { if (Selected is { } row) OpenFolder(row); };
        Confirm = (message, caption) => System.Windows.MessageBox.Show(this, message, Ui.Caption(caption),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        DeleteSession = runtime.DeleteSession;
        AskTitle = AskTitleInDialog;
        // A right click on a row outside the selection chooses that row alone, as
        // Explorer does; on a row inside it, the selection stays for the menu.
        grid.PreviewMouseRightButtonDown += (_, args) =>
        {
            if (ItemsControl.ContainerFromElement(grid, (DependencyObject)args.OriginalSource) is DataGridRow { IsSelected: false } row)
                grid.SelectedItem = row.Item;
        };
        grid.ContextMenu = new ContextMenu();
        grid.ContextMenuOpening += (_, args) =>
        {
            if (SelectedRows.Count == 0) { args.Handled = true; return; }
            var menu = BuildContextMenu();
            menu.PlacementTarget = grid;
            grid.ContextMenu = menu;
        };
        grid.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Delete) { DeleteSelected(); args.Handled = true; }
            else if (args.Key == Key.F2) { RenameSelected(); args.Handled = true; }
        };

        finish = Ui.Button(T("Finish", "Fertigstellen"), FinishSelected);
        finish.ToolTip = FinishHelp;
        retranscribe = Ui.Button(T("New transcript ▾", "Neues Transkript ▾"), OpenRetranscribeMenu);
        listen = Ui.Button(T("Listen", "Anhören"), () => { if (Selected is { } row) Listen(row); });
        folder = Ui.Button(T("Folder", "Ordner"), () => { if (Selected is { } row) OpenFolder(row); });
        delete = Ui.Button(T("Delete", "Löschen"), DeleteSelected);

        var toolbar = new DockPanel { Margin = new Thickness(16, 12, 16, 8) };
        var import = Ui.Button(T("Import audio…", "Audio importieren…"), () => _ = App.ImportAsync(this));
        import.ToolTip = T("Transcribes an existing audio or video file",
            "Transkribiert eine vorhandene Audio- oder Videodatei");
        var openRoot = Ui.Button(T("Recordings folder", "Aufnahmeordner"), () =>
        {
            KritzelRuntime.Open(runtime.Settings.RecordingsDirectory);
        });
        openRoot.Margin = new Thickness(8, 0, 0, 0);
        var dictionary = Ui.Button(DictionaryWindow.Label, () => DictionaryWindow.Open(runtime, this));
        dictionary.Margin = new Thickness(8, 0, 0, 0);
        toolbar.Children.Add(import);
        toolbar.Children.Add(openRoot);
        toolbar.Children.Add(dictionary);
        var rootPath = Ui.Status(runtime.Settings.RecordingsDirectory);
        rootPath.HorizontalAlignment = HorizontalAlignment.Right;
        rootPath.TextTrimming = TextTrimming.CharacterEllipsis;
        toolbar.Children.Add(rootPath);

        copyTranscript = CopyButton(() => transcriptMarkdown);
        copySummary = CopyButton(() => summaryMarkdown);
        correct = Ui.Button(T("Correct…", "Korrigieren…"), CorrectSelection);
        correct.IsEnabled = false;
        correct.ToolTip = T("Select a word in the transcript first", "Zuerst ein Wort im Transkript markieren");
        ToolTipService.SetShowOnDisabled(correct, true);
        transcript.SelectionChanged += (_, _) =>
        {
            correct.IsEnabled = SelectedWord.Length > 0;
            correct.ToolTip = correct.IsEnabled ? null : T("Select a word in the transcript first", "Zuerst ein Wort im Transkript markieren");
        };
        transcript.Edited += (line, words) => { if (shownTranscript is { } directory) _ = SaveEditAsync(directory, line, words); };
        Closing += (_, _) => transcript.Commit();
        tabs.Items.Add(new TabItem { Header = T("Transcript", "Transkript"), Content = WithNotice(WithCopy(transcript, copyTranscript, correct)) });
        tabs.Items.Add(new TabItem { Header = T("Speakers", "Sprecher"), Content = Ui.Scroll(speakers) });
        tabs.Items.Add(new TabItem { Header = T("Summary", "Zusammenfassung"), Content = WithType(WithCopy(summary, copySummary)) });
        types.SelectionChanged += (_, _) => ChooseType();
        engineTabs.SelectionChanged += async (_, args) =>
        {
            if (!updatingChoices && args.Source == engineTabs) await ShowTranscriptAsync();
        };
        transcriptPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        transcriptPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        transcriptPanel.Children.Add(engineTabs);
        Grid.SetRow(tabs, 1);
        transcriptPanel.Children.Add(tabs);

        BuildPrivateLine();
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var button in new[] { finish, useAsItIs, retranscribe, listen, folder, delete })
        {
            ToolTipService.SetShowOnDisabled(button, true);
            button.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(button);
        }

        detail.Margin = new Thickness(16, 8, 16, 14);
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        title.FontSize = 18;
        title.FontWeight = FontWeights.SemiBold;
        detail.Children.Add(title);
        Grid.SetRow(problem, 1);
        problem.Margin = new Thickness(0, 4, 0, 0);
        var statusPanel = new StackPanel();
        statusPanel.Children.Add(Ui.GoneWhenEmpty(processingStatus));
        statusPanel.Children.Add(privateLine);
        statusPanel.Children.Add(problem);
        Grid.SetRow(statusPanel, 1);
        detail.Children.Add(statusPanel);
        Grid.SetRow(transcriptPanel, 2);
        detail.Children.Add(transcriptPanel);
        Grid.SetRow(actions, 3);
        detail.Children.Add(actions);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // A third for the list and the rest for the meeting chosen in it: the list
        // is scanned for one line, the transcript and summary are read at length.
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 200 });
        layout.Children.Add(toolbar);
        grid.Margin = new Thickness(16, 0, 16, 0);
        Grid.SetRow(grid, 1);
        layout.Children.Add(grid);
        empty.Margin = new Thickness(32);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(empty, 1);
        layout.Children.Add(empty);
        var splitter = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = System.Windows.Media.Brushes.Transparent };
        Grid.SetRow(splitter, 2);
        layout.Children.Add(splitter);
        Grid.SetRow(detail, 3);
        layout.Children.Add(detail);
        Content = layout;

        EventHandler changed = (_, _) => Dispatcher.InvokeAsync(ReloadAsync);
        runtime.SessionsChanged += changed;
        Closed += (_, _) => runtime.SessionsChanged -= changed;
        // The percentage of the meeting being processed moves on between
        // statuses; once a second is often enough for a number in a list.
        progressClock.Tick += (_, _) => TickProgress();
        Loaded += (_, _) => progressClock.Start();
        Closed += (_, _) => progressClock.Stop();
        Loaded += async (_, _) => await ReloadAsync();
    }

    private readonly System.Windows.Threading.DispatcherTimer progressClock = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>The rows of the meeting being processed read their percentage again, and so does the line over its transcript when it is the one chosen.</summary>
    internal void TickProgress()
    {
        HidePrivateTalkAfterMidnight();
        if (grid.ItemsSource is null) return;
        foreach (var row in grid.ItemsSource.OfType<Row>().Where(row => row.IsMoving))
        {
            row.Tick();
            if (ReferenceEquals(Selected, row)) processingStatus.Text = row.DetailText;
        }
    }

    /// <summary>The one meeting chosen; null when none is, or several are.</summary>
    private Row? Selected => grid.SelectedItems.Count == 1 ? grid.SelectedItem as Row : null;

    private List<Row> SelectedRows => grid.SelectedItems.OfType<Row>().ToList();

    /// <summary>Recording or in processing: such a meeting is neither renamed nor deleted under the hands of what works on it.</summary>
    private static bool IsBusy(Row row) => row.Item.Transcript == ProcessingStep.Recording || row.Status?.IsBusy == true;

    private bool CanFinish(Row row)
    {
        var item = row.Item;
        // Only an answer can bring that one further.
        if (item.PrivateTalk is { State: PrivateTalkState.Asked }) return false;
        var canFinish = item.PrivateTalk is { State: PrivateTalkState.Open or PrivateTalkState.Unfinished or PrivateTalkState.SoundLeft }
            || item.Transcript is ProcessingStep.Failed or ProcessingStep.Deferred
            || item.SpeakerNames is ProcessingStep.Failed or ProcessingStep.Deferred
            || item.Summary is ProcessingStep.Failed or ProcessingStep.Deferred or ProcessingStep.Stale
            || item.Transcript == ProcessingStep.Pending && item.HasAudio
            || item.Transcript == ProcessingStep.Done && (item.SpeakerNames == ProcessingStep.Pending && runtime.Settings.SpeakerNames.Enabled
                || item.Summary == ProcessingStep.Pending && runtime.Settings.Summary.IsOn);
        return !IsBusy(row) && canFinish;
    }

    private static DataGridTextColumn Column(string header, string path, double width) => new()
    {
        Header = header,
        Binding = new System.Windows.Data.Binding(path),
        Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star),
    };

    private async Task ReloadAsync()
    {
        if (loading) { reloadRequested = true; return; }
        loading = true;
        try
        {
            var selectedTab = tabs.SelectedIndex;
            var items = await runtime.LoadSessionsAsync();
            var selected = new HashSet<string>(reselect ?? SelectedRows.Select(row => row.Item.Directory), StringComparer.OrdinalIgnoreCase);
            reselect = null;
            var rows = items.Select(item => new Row(item, runtime.ProcessingStatusFor(item.Directory))).ToList();
            restoringSelection = true;
            try
            {
                grid.ItemsSource = rows;
                var chosen = rows.Where(row => selected.Contains(row.Item.Directory)).ToList();
                if (chosen.Count == 0 && rows.FirstOrDefault() is { } first) chosen.Add(first);
                foreach (var row in chosen) grid.SelectedItems.Add(row);
            }
            finally { restoringSelection = false; }
            tabs.SelectedIndex = selectedTab;
            await ShowSelectedAsync();
            empty.Text = rows.Count == 0
                ? T("Recorded and imported meetings appear here",
                    "Aufgenommene und importierte Meetings erscheinen hier")
                : "";
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            detail.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            loading = false;
            if (reloadRequested)
            {
                reloadRequested = false;
                await ReloadAsync();
            }
        }
    }

    private async Task ShowSelectedAsync()
    {
        // Action availability follows the selection immediately, before reading previews.
        ++transcriptShown;
        speakers.Children.Clear();
        var chosen = SelectedRows;
        transcriptPanel.Visibility = chosen.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
        if (chosen.Count > 1)
        {
            ShowSeveral(chosen);
            return;
        }
        if (Selected is not { } row)
        {
            foreach (var button in new[] { finish, retranscribe, listen, folder, delete }) button.IsEnabled = false;
            ShowPrivateTalk(null);
            title.Text = "";
            processingStatus.Text = "";
            problem.Visibility = Visibility.Collapsed;
            summary.ShowText("");
            transcript.ShowText("");
            SetCopySources(null, null);
            return;
        }
        var item = row.Item;
        var recording = item.Transcript == ProcessingStep.Recording;
        var busy = row.Status?.IsBusy == true;
        var canFinish = CanFinish(row);
        finish.IsEnabled = canFinish;
        retranscribe.IsEnabled = !recording && item.HasAudio && !busy;
        listen.IsEnabled = item.HasAudio && !recording;
        folder.IsEnabled = true;
        delete.IsEnabled = !recording && !busy;
        folder.ToolTip = null;
        delete.ToolTip = null;
        var noAudio = T("No audio file kept", "Keine Audiodatei vorhanden");
        retranscribe.ToolTip = !item.HasAudio ? noAudio : busy ? row.Status!.Message : null;
        listen.ToolTip = !item.HasAudio ? noAudio : null;
        finish.ToolTip = busy ? row.Status!.Message : !canFinish
            ? T("Processing complete", "Verarbeitung abgeschlossen")
            : FinishHelp;
        title.Text = item.Title;
        problem.Text = item.Problem ?? "";
        problem.Visibility = item.Problem is null ? Visibility.Collapsed : Visibility.Visible;
        ShowPrivateTalk(row);
        processingStatus.Text = string.Join("\n", new[] { row.DetailText, !item.HasAudio && !recording ? noAudio : "" }.Where(line => line.Length > 0));
        if (selectedTranscriptSession != item.Directory)
        {
            selectedTranscriptSession = item.Directory;
            selectedTranscriptKey = null;
            // Until the new meeting's files are read, a copy would take the last one's.
            SetCopySources(null, null);
        }
        var entries = item.Transcripts ?? [];
        var choices = entries.Select((entry, index) => new TranscriptChoice(entry,
            entry.EngineName + (entries.Count(other => other.Engine == entry.Engine) > 1 ? $" ({index + 1})" : "")
            + " · " + Row.Step(row.StateFor(entry)))).ToList();
        updatingChoices = true;
        engineTabs.ItemsSource = choices.Select(choice => new TabItem { Header = choice.Label, Tag = choice }).ToList();
        engineTabs.SelectedItem = engineTabs.Items.Cast<TabItem>().FirstOrDefault(tab => ((TranscriptChoice)tab.Tag).Key == selectedTranscriptKey)
            ?? engineTabs.Items.Cast<TabItem>().LastOrDefault();
        engineTabs.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        tabs.Margin = new Thickness(0, choices.Count > 1 ? 0 : 8, 0, 0);
        updatingChoices = false;
        await ShowTranscriptAsync();
    }

    /// <summary>
    /// Several meetings chosen: no one transcript to read, so the detail says how
    /// many and which, and offers only what can be done to all of them at once.
    /// </summary>
    private void ShowSeveral(List<Row> rows)
    {
        // The next single meeting reads its files afresh, whichever it is.
        selectedTranscriptSession = null;
        selectedTranscriptKey = null;
        SetCopySources(null, null);
        title.Text = T($"{rows.Count} meetings selected", $"{rows.Count} Meetings ausgewählt");
        problem.Visibility = Visibility.Collapsed;
        ShowPrivateTalk(null);
        const int named = 6;
        var lines = rows.Take(named).Select(row => $"{row.When}  {row.Item.Title}").ToList();
        if (rows.Count > named) lines.Add(T($"and {rows.Count - named} more", $"und {rows.Count - named} weitere"));
        var minutes = (int)Math.Round(rows.Sum(row => row.Item.DurationSeconds) / 60.0);
        if (minutes > 0) lines.Add(T($"{minutes} min total", $"{minutes} Min. gesamt"));
        processingStatus.Text = string.Join("\n", lines);
        var oneOnly = T("Available for a single meeting only", "Nur für ein einzelnes Meeting verfügbar");
        foreach (var button in new[] { retranscribe, listen, folder })
        {
            button.IsEnabled = false;
            button.ToolTip = oneOnly;
        }
        finish.IsEnabled = rows.Any(CanFinish);
        finish.ToolTip = finish.IsEnabled ? FinishHelp : T("All selected meetings are complete", "Alle gewählten Meetings sind fertig");
        delete.IsEnabled = rows.Any(row => !IsBusy(row));
        delete.ToolTip = delete.IsEnabled ? null : T("Active recordings or processing meetings are locked", "Laufende Aufnahmen oder Verarbeitungen sind gesperrt");
    }

    /// <summary>
    /// The right-click menu for the meetings chosen: what the buttons below do,
    /// and a few things worth a click more, each available only where it applies.
    /// </summary>
    internal ContextMenu BuildContextMenu()
    {
        var rows = SelectedRows;
        var single = rows.Count == 1 ? rows[0] : null;
        var menu = new ContextMenu();
        MenuItem Add(string header, bool enabled, Action click, string? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        Add(T("Rename…", "Umbenennen…"), single is not null && !IsBusy(single), RenameSelected, "F2");
        menu.Items.Add(new Separator());
        Add(T("Copy transcript", "Transkript kopieren"), single is not null && File.Exists(Path.Combine(single.Item.Directory, "transcript.md")),
            () => _ = CopyFileAsync(single!, "transcript.md", transcriptMarkdown));
        Add(T("Copy summary", "Zusammenfassung kopieren"), single is not null && File.Exists(Path.Combine(single.Item.Directory, "summary.md")),
            () => _ = CopyFileAsync(single!, "summary.md", summaryMarkdown));
        menu.Items.Add(new Separator());
        Add(T("Listen", "Anhören"), single is { Item: { HasAudio: true, Transcript: not ProcessingStep.Recording } }, () => Listen(single!));
        Add(T("Open folder", "Ordner öffnen"), single is not null, () => OpenFolder(single!));
        menu.Items.Add(new Separator());
        Add(T("Finish", "Fertigstellen"), rows.Any(CanFinish), FinishSelected);
        var again = new MenuItem
        {
            Header = T("New transcript", "Neues Transkript"),
            IsEnabled = single is { Item.HasAudio: true } && !IsBusy(single),
        };
        if (again.IsEnabled)
        {
            // The engines are listed when the submenu opens, not with every right
            // click: which are ready asks the model folder and the stored keys.
            again.Items.Add(new MenuItem { Header = "…", IsEnabled = false });
            var listed = false;
            again.SubmenuOpened += (_, args) =>
            {
                if (listed || args.OriginalSource != again) return;
                listed = true;
                again.Items.Clear();
                AddRetranscribeItems(again.Items, single!);
            };
        }
        menu.Items.Add(again);
        AddRemovePrivateTalk(menu, single);
        menu.Items.Add(new Separator());
        Add(T("Delete", "Löschen"), rows.Any(row => !IsBusy(row)), DeleteSelected, T("Del", "Entf"));
        return menu;
    }

    /// <summary>
    /// The text the copy button would copy when the meeting is the one on show,
    /// which may be an earlier transcript chosen in the tabs; else its file.
    /// </summary>
    private async Task CopyFileAsync(Row row, string name, string? shown)
    {
        var text = selectedTranscriptSession == row.Item.Directory && shown is not null
            ? shown
            : await ReadAsync(Path.Combine(row.Item.Directory, name));
        if (!string.IsNullOrWhiteSpace(text)) await DockController.CopyToClipboardAsync(text);
    }

    private void FinishSelected()
    {
        // Finishing is a queueing, which leaves a meeting already under way alone.
        foreach (var row in SelectedRows.Where(CanFinish)) runtime.FinishProcessing(row.Item.Directory);
    }

    /// <summary>
    /// Renames the one meeting chosen, with its folder, meta.json and the first
    /// heading of its transcripts and summaries, and keeps it chosen in its new folder.
    /// </summary>
    internal void RenameSelected()
    {
        if (Selected is not { } row || IsBusy(row)) return;
        if (AskTitle(row.Item.Title) is not { } name || string.IsNullOrWhiteSpace(name) || name.Trim() == row.Item.Title) return;
        try { reselect = [runtime.RenameMeeting(row.Item.Directory, name)]; }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException
                                              or JsonException or ArgumentException)
        {
            Ui.ShowError(this, T("Rename failed", "Umbenennen fehlgeschlagen"), exception.Message);
        }
    }

    /// <summary>
    /// Moves the meetings chosen to the Recycle Bin after one question that says
    /// how many. Those recording or in processing are left where they are, and
    /// the question says so, since deleting under them would break what runs.
    /// </summary>
    internal void DeleteSelected()
    {
        var rows = SelectedRows;
        var idle = rows.Where(row => !IsBusy(row)).ToList();
        if (idle.Count == 0) return;
        var skipped = rows.Count - idle.Count;
        var message = idle.Count == 1
            ? T($"Move “{idle[0].Item.Title}” to the Recycle Bin?",
                $"„{idle[0].Item.Title}“ in den Papierkorb verschieben?")
            : T($"Move {idle.Count} meetings to the Recycle Bin?",
                $"{idle.Count} Meetings in den Papierkorb verschieben?");
        if (skipped > 0)
            message += "\n\n" + (skipped == 1
                ? T("1 active meeting will be skipped.", "1 aktives Meeting wird übersprungen.")
                : T($"{skipped} active meetings will be skipped.", $"{skipped} aktive Meetings werden übersprungen."));
        var caption = idle.Count == 1 ? T("Delete meeting", "Meeting löschen") : T("Delete meetings", "Meetings löschen");
        if (!Confirm(message, caption)) return;
        var failures = new List<string>();
        foreach (var row in idle)
        {
            try { DeleteSession(row.Item.Directory); }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                failures.Add(idle.Count == 1 ? exception.Message : $"{row.Item.Title}: {exception.Message}");
            }
        }
        if (failures.Count > 0)
            Ui.ShowError(this, failures.Count == 1 ? T("Delete failed", "Löschen fehlgeschlagen")
                : T("Could not delete all meetings", "Nicht alle Meetings konnten gelöscht werden"), string.Join("\n", failures));
    }

    /// <summary>A small window that asks for the new title, with the old one chosen to type over.</summary>
    private string? AskTitleInDialog(string current)
    {
        var (field, box) = Ui.Field(T("Title", "Titel"), 380);
        box.Text = current;
        var dialog = new Window
        {
            Title = Ui.Caption(T("Rename meeting", "Meeting umbenennen")),
            Owner = this,
            Icon = Icon,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        Glass.Apply(dialog);
        var save = Ui.Button(T("Save", "Speichern"), () => dialog.DialogResult = true, accent: true);
        save.IsDefault = true;
        var cancel = Ui.Button(T("Cancel", "Abbrechen"), () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        var hint = Ui.Status(T("Updates folder name and document headings",
            "Aktualisiert Ordnername und Dokumenttitel"));
        hint.Margin = new Thickness(0, 6, 0, 0);
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(field);
        content.Children.Add(hint);
        content.Children.Add(buttons);
        dialog.Content = content;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? box.Text : null;
    }

    private async Task ShowTranscriptAsync()
    {
        var version = ++transcriptShown;
        speakers.Children.Clear();
        typeLine.Visibility = Visibility.Collapsed;
        var item = Selected?.Item;
        if (engineTabs.SelectedItem is not TabItem { Tag: TranscriptChoice choice })
        {
            var storedSummary = item is null ? null : await ReadAsync(Path.Combine(item.Directory, "summary.md"));
            if (version != transcriptShown) return;
            transcript.ShowText(T("No transcript yet", "Noch kein Transkript"));
            summary.ShowMarkdown(item is null ? "" : storedSummary ?? T("No summary yet", "Noch keine Zusammenfassung"));
            SetCopySources(null, storedSummary);
            speakers.Children.Add(Ui.Detail(T("Speakers appear with the transcript", "Die Sprecher erscheinen mit dem Transkript")));
            return;
        }
        selectedTranscriptKey = choice.Key;
        var directory = choice.Version.Directory;
        if (choice.Version.State != ProcessingStep.Done)
        {
            transcript.ShowText(choice.Label + "\n\n" + (item?.Problem ?? T("Earlier transcripts in the tabs above", "Frühere Transkripte in den Tabs oben")));
            summary.ShowText(T("No summary for this transcript yet", "Noch keine Zusammenfassung für dieses Transkript"));
            SetCopySources(null, null);
            speakers.Children.Add(Ui.Detail(T("Speakers appear with this transcript", "Die Sprecher erscheinen mit diesem Transkript")));
            return;
        }
        var storedTranscript = await ReadAsync(Path.Combine(directory, "transcript.md"));
        var text = storedTranscript ?? T("No transcript text available", "Kein Transkripttext verfügbar");
        var storedSummaryText = await ReadAsync(Path.Combine(directory, "summary.md"));
        var summaryText = storedSummaryText
            ?? (item?.Summary == ProcessingStep.Off ? T("Summaries off", "Zusammenfassungen aus") : T("No summary yet", "Noch keine Zusammenfassung"));
        // One that is only written again belongs to this transcript, and needs no such line.
        if (await ReadAsync(Path.Combine(directory, "summary.stale")) is { } stale
            && stale.Trim() is not (ProcessingCoordinator.RewriteReason or PrivateTalkService.BroughtBackReason))
            summaryText = T("Summary of the previous transcript\n\n", "Zusammenfassung des vorherigen Transkripts\n\n") + summaryText;
        if (version != transcriptShown) return;
        await ShowTypeAsync(directory, version);
        if (version != transcriptShown) return;
        transcript.ShowMarkdown(text, again: shownTranscript == directory);
        summary.ShowMarkdown(summaryText, again: shownTranscript == directory);
        shownTranscript = directory;
        SetCopySources(storedTranscript, storedSummaryText);
        await ShowSpeakersAsync(directory, item?.Title ?? "", version);
    }

    private Grid WithType(Grid pane)
    {
        var label = Ui.Title(T("Type", "Typ"));
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 10, 0);
        System.Windows.Automation.AutomationProperties.SetName(types, label.Text);
        typeLine.Children.Add(label);
        typeLine.Children.Add(types);
        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rows.Children.Add(typeLine);
        Grid.SetRow(pane, 1);
        rows.Children.Add(pane);
        return rows;
    }

    /// <summary>The type of the chosen meeting's summary, for its latest transcript only: an earlier one is not written again.</summary>
    private async Task ShowTypeAsync(string directory, int version)
    {
        if (Selected is not { } row || row.Item.Directory != directory || runtime.Settings.Summary is not { IsOn: true, MeetingTypes: true }) return;
        var (choices, chosen) = await Task.Run(() =>
        {
            var all = runtime.MeetingTypes();
            return (all, MeetingTypes.Find(all, MeetingTypeChoice.Read(directory)?.Type));
        });
        if (version != transcriptShown) return;
        updatingChoices = true;
        types.ItemsSource = choices.Select(type => new ComboBoxItem { Content = type.Name, Tag = type.Id }).ToList();
        types.SelectedIndex = choices.ToList().IndexOf(chosen);
        updatingChoices = false;
        types.IsEnabled = !IsBusy(row);
        typeLine.Visibility = Visibility.Visible;
    }

    private void ChooseType()
    {
        if (updatingChoices || Selected is not { } row || types.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        types.IsEnabled = false;
        try { runtime.SetMeetingType(row.Item.Directory, id); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Ui.ShowError(this, T("Couldn’t change the type", "Typ konnte nicht geändert werden"), exception.Message);
            _ = ReloadAsync();
        }
    }

    private void SetCopySources(string? transcriptText, string? summaryText)
    {
        transcriptMarkdown = string.IsNullOrWhiteSpace(transcriptText) ? null : transcriptText;
        summaryMarkdown = string.IsNullOrWhiteSpace(summaryText) ? null : summaryText;
        copyTranscript.IsEnabled = transcriptMarkdown is not null;
        copySummary.IsEnabled = summaryMarkdown is not null;
    }

    /// <summary>
    /// A text pane with its copy button over the top right corner, clear of the
    /// scroll bar, so the whole text is one click away without selecting it.
    /// </summary>
    private static Grid WithCopy(MarkdownPreview preview, System.Windows.Controls.Button copy, System.Windows.Controls.Button? beside = null)
    {
        var pane = new Grid();
        pane.Children.Add(preview);
        var corner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 22, 0),
        };
        if (beside is not null)
        {
            beside.Margin = new Thickness(0, 0, 8, 0);
            corner.Children.Add(beside);
        }
        corner.Children.Add(copy);
        pane.Children.Add(corner);
        return pane;
    }

    private Grid WithNotice(Grid pane)
    {
        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.Children.Add(pane);
        Grid.SetRow(notice, 1);
        rows.Children.Add(notice);
        return rows;
    }

    /// <summary>Saves what somebody wrote in the transcript, and says what kritzel learned from it.</summary>
    private async Task SaveEditAsync(string directory, SpokenLine line, string words)
    {
        await editing.WaitAsync();
        try
        {
            if (await runtime.EditTranscriptAsync(directory, line, words, Spelling.IsWord) is not { } edit)
            {
                // The file says something else by now, which is what to show.
                shownTranscript = null;
                await ShowTranscriptAsync();
                return;
            }
            if (edit.Learned.Count > 0) notice.Learned(edit.Learned, () => _ = Safely(() => runtime.UnlearnAsync(edit)));
            foreach (var change in edit.Offered)
                notice.Ask(change, () => _ = Safely(() => runtime.CorrectAsync(directory, change.Heard, change.Meant)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { Failed(exception); }
        finally { editing.Release(); }
    }

    private async Task Safely(Func<Task> act)
    {
        try { await act(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { Failed(exception); }
    }

    private void Failed(Exception exception) => Ui.ShowError(this, T("Change not saved", "Änderung nicht gespeichert"), exception.Message);

    private string SelectedWord => Corrections.Chosen(transcript.Selection.Text);

    /// <summary>Asks what was meant by the word selected in the transcript; it is then right in this meeting and in all to come.</summary>
    private void CorrectSelection()
    {
        if (SelectedWord is not { Length: > 0 } word || shownTranscript is not { } directory) return;
        new WordDialog(this, new WordChange(word, word), entry => _ = Safely(() => runtime.CorrectAsync(directory, entry.Heard, entry.Meant)), fromTranscript: true).ShowDialog();
    }

    /// <summary>
    /// "Kopieren" with the copy symbol, which says "Kopiert" with a check for a
    /// moment after a click, so the person knows the text is on the clipboard
    /// without having to paste it somewhere to find out.
    /// </summary>
    private static System.Windows.Controls.Button CopyButton(Func<string?> text)
    {
        var glyph = new TextBlock
        {
            Text = "",
            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var label = new TextBlock { Text = T("Copy", "Kopieren"), VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(glyph);
        content.Children.Add(label);
        // One timer for the button, restarted by every click, so quick clicks
        // still show "Kopiert" for the full moment after the last of them.
        var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        back.Tick += (_, _) =>
        {
            back.Stop();
            glyph.Text = "";
            label.Text = T("Copy", "Kopieren");
        };
        async Task CopyAsync()
        {
            if (text() is not { } markdown || !await DockController.CopyToClipboardAsync(markdown)) return;
            glyph.Text = "";
            label.Text = T("Copied", "Kopiert");
            back.Stop();
            back.Start();
        }
        var button = Ui.Button("", () => _ = CopyAsync());
        button.Content = content;
        button.MinWidth = 0;
        button.IsEnabled = false;
        System.Windows.Automation.AutomationProperties.SetName(button, T("Copy", "Kopieren"));
        return button;
    }

    private sealed record TranscriptChoice(TranscriptVersion Version, string Label)
    {
        public string Key => Version.State == ProcessingStep.Done ? $"{Version.Engine}:{Version.CreatedAt:O}" : "pending";
        public override string ToString() => Label;
    }

    private async Task ShowSpeakersAsync(string directory, string meetingTitle, int version)
    {
        var transcriptPath = Path.Combine(directory, "transcript.json");
        if (!File.Exists(transcriptPath))
        {
            speakers.Children.Add(Ui.Detail(T("Speakers appear with the transcript", "Die Sprecher erscheinen mit dem Transkript")));
            return;
        }
        TranscriptDocument? document;
        try { document = JsonSerializer.Deserialize<TranscriptDocument>(await Core.AtomicFiles.ReadTextAsync(transcriptPath)); }
        catch (JsonException) { return; }
        if (document is null) return;
        var file = await SpeakerFile.ReadAsync(directory, CancellationToken.None);
        if (version != transcriptShown) return;
        var learned = document.Corrections();
        if (AboutVoices(document) is { } about)
        {
            var line = Ui.Detail(about);
            line.Margin = new Thickness(0, 0, 0, 12);
            speakers.Children.Add(line);
        }
        foreach (var group in document.Segments.Where(segment => segment.Speaker is not null).GroupBy(segment => segment.Speaker!))
        {
            var label = group.Key;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.RowDefinitions.Add(new RowDefinition());
            row.RowDefinitions.Add(new RowDefinition());
            var name = Ui.Title(SpeakerLabels.Display(label));
            name.FontWeight = FontWeights.SemiBold;
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            var (view, box) = Ui.Field(T("name", "Name"), 230);
            box.Text = file.Names.GetValueOrDefault(label) ?? "";
            Grid.SetColumn(view, 1);
            row.Children.Add(view);
            var source = file.Sources.GetValueOrDefault(label) switch
            {
                "manual" => T("Manual · ", "Manuell · "),
                "model" => T("AI · ", "KI · "),
                "account" => T("Account · ", "Konto · "),
                _ => "",
            };
            var count = Ui.Status(source + T($"Lines: {group.Count()}", $"Beiträge: {group.Count()}"));
            count.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
            var first = Ui.Detail(T("First line: ", "Erster Beitrag: ") + group.First().Words(learned));
            first.TextTrimming = TextTrimming.CharacterEllipsis;
            first.TextWrapping = TextWrapping.NoWrap;
            Grid.SetRow(first, 1);
            Grid.SetColumnSpan(first, 3);
            row.Children.Add(first);
            speakers.Children.Add(row);

            var stored = box.Text;
            async Task CommitAsync()
            {
                if (box.Text.Trim() == stored) return;
                stored = box.Text.Trim();
                try { await runtime.SetSpeakerNameAsync(directory, label, stored, title: meetingTitle); }
                catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
                {
                    Ui.ShowError(this, T("Couldn’t save the name", "Name konnte nicht gespeichert werden"), exception.Message);
                }
            }
            box.LostKeyboardFocus += async (_, _) => await CommitAsync();
            box.KeyDown += async (_, args) => { if (args.Key == Key.Enter) await CommitAsync(); };
        }
    }

    /// <summary>What somebody reading the labels should know about how they came about; null when there is nothing to say.</summary>
    internal static string? AboutVoices(TranscriptDocument document)
    {
        if (document.VoicesTold == false)
            return T("Speaker separation unavailable for this recording", "Stimmunterscheidung für diese Aufnahme nicht möglich");
        const int most = Speech.VoiceFrames.Voices;
        var labels = document.Segments.Select(segment => segment.Speaker).OfType<string>().Distinct().ToArray();
        return document.VoicesTold == true && (labels.Count(SpeakerLabels.IsThem) >= most || labels.Count(label => !SpeakerLabels.IsThem(label)) >= most)
            ? T($"Speaker limit reached ({most}): additional voices may share a label",
                $"Stimmenlimit erreicht ({most}): weitere Personen teilen sich ggf. eine Bezeichnung")
            : null;
    }

    private void OpenRetranscribeMenu()
    {
        if (Selected is not { } row) return;
        var menu = new ContextMenu { PlacementTarget = retranscribe, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        AddRetranscribeItems(menu.Items, row);
        menu.IsOpen = true;
    }

    /// <summary>The engines to transcribe a meeting again with, for the button's menu and the right-click menu alike.</summary>
    private void AddRetranscribeItems(ItemCollection items, Row row)
    {
        void Add(string text, string? engine, bool enabled, string? why = null)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled, ToolTip = why };
            item.Click += async (_, _) =>
            {
                try
                {
                    retranscribe.IsEnabled = false;
                    processingStatus.Text = T("Transcription starting…", "Transkription startet…");
                    await runtime.RetranscribeAsync(row.Item.Directory, engine);
                    selectedTranscriptKey = "pending";
                    await ReloadAsync();
                }
                catch (Exception exception) when (exception is InvalidOperationException or IOException)
                {
                    Ui.ShowError(this, T("New transcript failed", "Neues Transkript fehlgeschlagen"), exception.Message);
                    await ReloadAsync();
                }
            };
            items.Add(item);
        }
        Add(T("Default from Settings", "Standard aus Einstellungen"), null, true);
        // The engines on this computer come before the ones that upload the audio,
        // as everywhere kritzel lists engines, so the private choice is seen first.
        items.Add(new Separator());
        foreach (var engine in TranscriptionSettings.LocalEngines)
        {
            var ready = runtime.IsLocalModelReady(engine);
            Add(EngineResolver.DisplayName(engine) + T(" (Local)", " (Lokal)"), engine, ready,
                ready ? null : T("Download speech model in Settings first", "Sprachmodell zuerst in den Einstellungen laden"));
        }
        items.Add(new Separator());
        foreach (var engine in TranscriptionSettings.CloudEngines)
        {
            var ready = EngineResolver.ServiceReady(engine, runtime.Settings.Transcription, runtime.GetSecret);
            var own = engine == TranscriptionSettings.OwnServer;
            Add(EngineResolver.DisplayName(engine) + (own ? "" : T(" (Cloud)", " (Cloud)")), engine, ready,
                ready ? null : own ? T("Add server URL in Settings first", "Server-Adresse zuerst in den Einstellungen hinterlegen")
                : T("Add API key in Settings first", "API-Schlüssel zuerst in den Einstellungen hinterlegen"));
        }
    }

    private static string FinishHelp => T("Retries pending or failed steps without losing existing data",
        "Wiederholt offene oder fehlgeschlagene Schritte ohne Datenverlust");

    private void Listen(Row row)
    {
        var audio = new[] { "audio.m4a", "mic.wav" }.Select(name => Path.Combine(row.Item.Directory, name)).FirstOrDefault(File.Exists)
                    ?? Directory.EnumerateFiles(row.Item.Directory, "source.*").FirstOrDefault();
        if (audio is null) return;
        KritzelRuntime.Open(audio);
    }

    private void OpenFolder(Row row)
    {
        KritzelRuntime.Open(row.Item.Directory);
    }

    private static async Task<string?> ReadAsync(string path)
    {
        try
        {
            return await Core.AtomicFiles.ReadTextAsync(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            // Gone between the list and the click — a re-transcription clears it.
            return null;
        }
    }

    /// <summary>One line of the list, in words.</summary>
    /// <remarks>
    /// The meeting being processed carries its percentage, which moves between
    /// statuses; <see cref="Tick"/> tells the list to read it again, so the cell
    /// counts up without the whole list being loaded once a second.
    /// </remarks>
    private sealed class Row(SessionListItem item, ProcessingStatus? status) : System.ComponentModel.INotifyPropertyChanged
    {
        public SessionListItem Item { get; } = item;
        public ProcessingStatus? Status { get; } = status;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Whether this is the meeting being processed, whose cells show a moving percentage.</summary>
        public bool IsMoving => Status is { IsBusy: true, Progress: not null };

        public void Tick()
        {
            foreach (var name in new[] { nameof(TranscriptText), nameof(NamesText), nameof(SummaryText), nameof(DetailText) })
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        }

        /// <summary>The place in the queue of a meeting waiting its turn, 1 for the next; null for one being processed or not queued.</summary>
        private int? Waiting => Status is { IsBusy: true, QueuePlace: > 0 and var place } ? place : null;

        /// <summary>" 42 %" after the step of the meeting being processed, nothing for any other.</summary>
        private string Percent => Status is { IsBusy: true, Progress: { } progress } ? " " + StatusWindow.Percent(progress.Fraction) : "";

        private string QueuedText => Waiting is { } place ? T($"queued ({place})", $"in Warteschlange ({place})") : Step(ProcessingStep.Pending);

        /// <summary>A transcript step in words, with the percentage while it runs and the place in the queue while it waits.</summary>
        private string StepText(ProcessingStep step) => step switch
        {
            ProcessingStep.Transcribing => Step(step) + Percent,
            ProcessingStep.Pending => QueuedText,
            _ => Step(step),
        };

        /// <summary>Whether the transcript column already says where in the queue the meeting stands.</summary>
        private bool TranscriptWaits => Item.Transcripts is { Count: > 0 } versions
            ? versions.Any(version => version.State != ProcessingStep.Done)
            : Item.Transcript is ProcessingStep.Pending or ProcessingStep.Transcribing;

        /// <summary>The line over the meeting's transcript: what is being done with the percentage, or its place in the queue. A finished one is said in the table already.</summary>
        public string DetailText => Status is { IsBusy: true } busy
            ? Waiting is { } place ? T($"Queued ({place})", $"In Warteschlange ({place})") : busy.Message + Percent
            : "";

        public string When => Item.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Culture);

        public string Meeting => Item.DurationSeconds > 0
            ? $"{Item.Title} ({Math.Max(1, (int)Math.Round(Item.DurationSeconds / 60.0))} {T("min", "Min.")})"
            : Item.Title;

        public ProcessingStep StateFor(TranscriptVersion version) => version.State != ProcessingStep.Done ? Status?.Stage switch
        {
            "transcribing" or "private" when Status.IsBusy => ProcessingStep.Transcribing,
            "queued" when Status.IsBusy => ProcessingStep.Pending,
            "deferred" => ProcessingStep.Deferred,
            "failed" => ProcessingStep.Failed,
            _ => version.State,
        } : version.State;

        public string TranscriptText => Item.Transcripts is { Count: > 0 } versions
            ? string.Join("\n", versions.Select(version => $"{version.EngineName}: {StepText(StateFor(version))}"))
            : Item.Transcript switch
        {
            ProcessingStep.Done => T("done", "fertig") + (Item.Engine is { } engine ? $" ({engine})" : ""),
            ProcessingStep.Recording => T("recording", "Aufnahme läuft"),
            ProcessingStep.Off => T("off", "aus"),
            _ => StepText(Status is { IsBusy: true, Stage: "transcribing" or "private" } && Item.Transcript != ProcessingStep.Done ? ProcessingStep.Transcribing : Item.Transcript),
        };

        /// <summary>Names and summary wait until it is known whether private talk may stay in the transcript.</summary>
        private bool HeldBack(ProcessingStep step) => step == ProcessingStep.Pending && Item.PrivateTalk is { HoldsBack: true };

        public string NamesText => Status is { IsBusy: true, Stage: "speakers" } ? T("naming…", "benennt…") + Percent
            : Item.SpeakerCount > 0 ? $"{Item.NamedSpeakerCount}/{Item.SpeakerCount}"
            : HeldBack(Item.SpeakerNames) ? Step(ProcessingStep.Deferred)
            : Item.Transcript == ProcessingStep.Done ? Step(Item.SpeakerNames) : "";

        /// <summary>
        /// The summary step, with its percentage while it is written. A meeting
        /// queued for its names or summary alone has a finished transcript, so
        /// its place in the queue is said here instead.
        /// </summary>
        public string SummaryText => Status is { IsBusy: true, Stage: "summary" } ? Status.Message + Percent
            : Waiting is not null && !TranscriptWaits ? QueuedText
            : Item.Summary == ProcessingStep.Pending && Item.Transcript is ProcessingStep.Pending or ProcessingStep.Transcribing
                ? T("after transcription", "nach der Transkription")
            : HeldBack(Item.Summary) ? Step(ProcessingStep.Deferred) : Item.Summary switch
        {
            ProcessingStep.Stale => T("out of date", "veraltet"),
            _ => Step(Item.Summary),
        };

        public static string Step(ProcessingStep step) => step switch
        {
            ProcessingStep.Done => T("done", "fertig"),
            ProcessingStep.Off => T("off", "aus"),
            ProcessingStep.Failed => T("failed", "fehlgeschlagen"),
            ProcessingStep.Deferred => T("waiting", "wartet"),
            ProcessingStep.Transcribing => T("transcribing…", "transkribiert…"),
            _ => T("queued", "in der Warteschlange"),
        };
    }
}
