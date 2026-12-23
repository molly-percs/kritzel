using System.IO;
using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Kritzel.App;

/// <summary>
/// The Storage tab: where kritzel keeps recordings, and where a finished transcript and its summary are filed
/// besides the session folder. A folder is chosen with Windows' own folder dialog, starting at the
/// folder OneDrive syncs, if there is one; a OneNote section is picked from
/// the sections OneNote actually has open, so neither is a name to type exactly.
/// </summary>
internal sealed class StorageSettings
{
    private readonly KritzelRuntime runtime;
    private readonly TextBlock recordingsDetail = Ui.Detail("");
    private readonly CheckBox keepAudio = Ui.Switch(T("Audio file retention", "Aufbewahrung der Tondatei"));
    /// <summary>Said under the folder for a moment after it changed while a recording ran.</summary>
    private string? recordingsNote;
    private readonly CheckBox folderSwitch = Ui.Switch(T("Transcript folder", "Ablageordner für Transkripte"));
    private readonly TextBlock folderDetail = Ui.Detail("");
    private readonly System.Windows.Controls.Button chooseFolder;
    private readonly CheckBox summarySwitch = Ui.Switch(T("Summary folder", "Ablageordner für Zusammenfassungen"));
    private readonly TextBlock summaryDetail = Ui.Detail("");
    private readonly System.Windows.Controls.Button chooseSummaryFolder;
    private readonly CheckBox oneNoteSwitch = Ui.Switch(T("OneNote page per meeting", "OneNote-Seite pro Meeting"));
    private readonly TextBlock oneNoteDetail = Ui.Detail("");
    private readonly ComboBox sections = new() { MinWidth = 320, IsEditable = false };
    private readonly System.Windows.Controls.Button reload;
    private bool refreshing;

    public StackPanel View { get; } = new() { Margin = new Thickness(Ui.Gutter, 20, Ui.Gutter, 16), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };

    public StorageSettings(KritzelRuntime runtime)
    {
        this.runtime = runtime;
        chooseFolder = Ui.Button(T("Choose…", "Auswählen…"), ChooseFolder);
        chooseSummaryFolder = Ui.Button(T("Choose…", "Auswählen…"), ChooseSummaryFolder);
        reload = Ui.Button(T("Reload", "Neu laden"), () => _ = LoadSectionsAsync());

        // Where kritzel keeps its own files comes first, then the copies it files
        // for others: the first is every recording, the second an extra.
        View.Children.Add(Ui.Section(T("Recordings", "Aufnahmen"), Ui.Box(
            Ui.Row(Ui.Symbol("\uE8B7"), Ui.Title(SettingsSchema.Find("recordings_dir")!.Label), recordingsDetail,
                Ui.Button(T("Choose…", "Auswählen…"), ChooseRecordingsFolder)),
            Ui.Row(keepAudio, Ui.Title(SettingsSchema.Find("keep_audio")!.Label), Ui.Detail(SettingsSchema.Find("keep_audio")!.Help)))));
        keepAudio.Click += (_, _) =>
        {
            if (refreshing) return;
            Change(settings => settings.KeepAudio = keepAudio.IsChecked == true);
            Refresh();
        };

        View.Children.Add(Ui.Section(T("Copies for the team", "Kopien für das Team"), Ui.Box(
            Ui.Row(folderSwitch, Ui.Title(T("Transcript folder", "Ablageordner für Transkripte")), folderDetail, chooseFolder),
            Ui.Row(summarySwitch, Ui.Title(T("Summary folder", "Ablageordner für Zusammenfassungen")), summaryDetail, chooseSummaryFolder))));
        View.Children.Add(Ui.Detail(T(
            "A Teams or SharePoint folder synced by OneDrive shares each transcript and summary with the whole team as \"date time name.md\"",
            "Ein mit OneDrive synchronisierter Teams- oder SharePoint-Ordner teilt jedes Transkript und jede Zusammenfassung als „Datum Uhrzeit Name.md“ mit dem ganzen Team")));
        ((FrameworkElement)View.Children[^1]).Margin = new Thickness(0, -Ui.SectionGap + 8, 0, Ui.SectionGap);

        var picker = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Ui.Indent + 16, 0, 16, 14) };
        picker.Children.Add(sections);
        reload.Margin = new Thickness(8, 0, 0, 0);
        picker.Children.Add(reload);
        var oneNoteCard = Ui.Box(Ui.Row(oneNoteSwitch, Ui.Title(T("OneNote page per meeting", "OneNote-Seite pro Meeting")), oneNoteDetail));
        ((StackPanel)oneNoteCard.Child).Children.Add(picker);
        View.Children.Add(Ui.Section("OneNote", oneNoteCard));

        folderSwitch.Click += (_, _) =>
        {
            if (refreshing) return;
            if (folderSwitch.IsChecked == true) ChooseFolder();
            else Change(settings => settings.Export.Folder = null);
            Refresh();
        };
        // Off, the summary is filed with the transcripts, so a separate folder is
        // only something to set up for people who want the two apart.
        summarySwitch.Click += (_, _) =>
        {
            if (refreshing) return;
            if (summarySwitch.IsChecked == true) ChooseSummaryFolder();
            else Change(settings => settings.Export.SummaryFolder = null);
            Refresh();
        };
        oneNoteSwitch.Click += (_, _) =>
        {
            if (refreshing) return;
            Change(settings => settings.Export.OneNote = oneNoteSwitch.IsChecked == true);
            Refresh();
        };
        sections.SelectionChanged += (_, _) =>
        {
            if (refreshing || sections.SelectedItem is not string chosen) return;
            Change(settings => settings.Export.OneNoteSection = chosen);
            Refresh();
        };

        runtime.SettingsChanged += OnSettingsChanged;
        Refresh();
        _ = LoadSectionsAsync();
    }

    public void Detach() => runtime.SettingsChanged -= OnSettingsChanged;

    private void OnSettingsChanged(object? sender, EventArgs e) => View.Dispatcher.InvokeAsync(Refresh);

    private void Change(Action<Core.Configuration.AppSettings> change) =>
        Ui.TryUpdate(Window.GetWindow(View), () => runtime.Update(change));

    private void Refresh()
    {
        refreshing = true;
        try
        {
            recordingsDetail.Inlines.Clear();
            recordingsDetail.Inlines.Add(new System.Windows.Documents.Run(recordingsNote ?? SettingsSchema.Find("recordings_dir")!.Help));
            recordingsDetail.Inlines.Add(new System.Windows.Documents.LineBreak());
            recordingsDetail.Inlines.Add(new System.Windows.Documents.Run(runtime.Settings.RecordingsDirectory)
            {
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            });
            keepAudio.IsChecked = runtime.Settings.KeepAudio;

            var export = runtime.Settings.Export;
            var folder = export.Folder;
            folderSwitch.IsChecked = !string.IsNullOrWhiteSpace(folder);
            folderDetail.Text = string.IsNullOrWhiteSpace(folder)
                ? T("A copy of each transcript also lands in a folder of your choice", "Eine Kopie jedes Transkripts landet zusätzlich in einem Ordner deiner Wahl")
                : Directory.Exists(folder) ? folder
                : folder + T(", created with the next transcript",
                    ", entsteht mit dem nächsten Transkript");

            var summaryFolder = export.SummaryFolder;
            summarySwitch.IsChecked = !string.IsNullOrWhiteSpace(summaryFolder);
            summaryDetail.Text = !string.IsNullOrWhiteSpace(summaryFolder)
                ? Directory.Exists(summaryFolder) ? summaryFolder
                    : summaryFolder + T(", created with the next summary", ", entsteht mit der nächsten Zusammenfassung")
                : string.IsNullOrWhiteSpace(folder)
                    ? T("A copy of each summary also lands in a folder of your choice", "Eine Kopie jeder Zusammenfassung landet zusätzlich in einem Ordner deiner Wahl")
                    : T("Summaries land in the transcript folder until you choose another", "Zusammenfassungen landen im Ablageordner für Transkripte, bis du einen anderen wählst");

            oneNoteSwitch.IsChecked = export.OneNote;
            oneNoteSwitch.IsEnabled = OneNoteNotebook.Installed;
            sections.IsEnabled = export.OneNote;
            reload.IsEnabled = export.OneNote;
            var section = export.OneNoteSection;
            if (section is not null && !sections.Items.Contains(section)) sections.Items.Add(section);
            sections.SelectedItem = section;
            oneNoteDetail.Text = !OneNoteNotebook.Installed
                ? T("Works once the OneNote app is installed on this computer", "Funktioniert mit der OneNote-App auf diesem Rechner")
                : !export.OneNote ? T("Each meeting gets its own page in your OneNote notebook", "Jedes Meeting bekommt eine eigene Seite in deinem OneNote-Notizbuch")
                : string.IsNullOrWhiteSpace(section) ? T("Pick the section that receives the pages", "Wähle den Abschnitt für die Seiten")
                : T("Each meeting gets its own page in this section", "Jedes Meeting bekommt eine eigene Seite in diesem Abschnitt");
        }
        finally { refreshing = false; }
    }

    private void ChooseRecordingsFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = T("kritzel - Recordings folder", "kritzel - Aufnahmeordner"),
            InitialDirectory = runtime.Settings.RecordingsDirectory,
        };
        if (dialog.ShowDialog(Window.GetWindow(View)) != true) return;
        // A recording running now finishes in the folder it started in, and that is
        // worth saying before somebody goes looking for it in the new one.
        recordingsNote = runtime.State.IsRecording
            ? T("The next recording lands here and the running one finishes in the old folder",
                "Die nächste Aufnahme landet hier und die laufende endet im alten Ordner")
            : null;
        Change(settings => settings.RecordingsDirectory = dialog.FolderName);
        Refresh();
    }

    private void ChooseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = T("kritzel - Transcript folder", "kritzel - Ablageordner für Transkripte"),
            InitialDirectory = StartingFolder(runtime.Settings.Export.Folder),
        };
        if (dialog.ShowDialog(Window.GetWindow(View)) == true) Change(settings => settings.Export.Folder = dialog.FolderName);
        Refresh();
    }

    private void ChooseSummaryFolder()
    {
        var export = runtime.Settings.Export;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = T("kritzel - Summary folder", "kritzel - Ablageordner für Zusammenfassungen"),
            InitialDirectory = StartingFolder(export.SummaryFolder ?? export.Folder),
        };
        if (dialog.ShowDialog(Window.GetWindow(View)) == true) Change(settings => settings.Export.SummaryFolder = dialog.FolderName);
        Refresh();
    }

    /// <summary>Where a folder dialog opens: the folder chosen before, else the OneDrive folder, else the profile.</summary>
    private static string StartingFolder(string? current)
    {
        var synced = Environment.GetEnvironmentVariable("OneDrive");
        return !string.IsNullOrWhiteSpace(current) && Directory.Exists(current) ? current
            : !string.IsNullOrWhiteSpace(synced) && Directory.Exists(synced) ? synced
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>The sections OneNote has open, asked of OneNote in the background: it may take a moment to start.</summary>
    private async Task LoadSectionsAsync()
    {
        if (!OneNoteNotebook.Installed) return;
        reload.IsEnabled = false;
        try
        {
            var found = await OneNoteNotebook.SectionsAsync();
            await View.Dispatcher.InvokeAsync(() =>
            {
                refreshing = true;
                try
                {
                    sections.Items.Clear();
                    foreach (var path in found) sections.Items.Add(path);
                }
                finally { refreshing = false; }
                Refresh();
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await View.Dispatcher.InvokeAsync(() => oneNoteDetail.Text =
                T("No answer from OneNote: ", "Keine Antwort von OneNote: ") + exception.Message);
        }
        finally
        {
            await View.Dispatcher.InvokeAsync(() => reload.IsEnabled = runtime.Settings.Export.OneNote);
        }
    }
}
