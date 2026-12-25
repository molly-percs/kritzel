using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>What became of asking OneNote for its sections, when it did not answer.</summary>
    private string? oneNoteSilence;

    /// <summary>Where copies of a finished meeting go. OneNote is offered only on a computer that has the app.</summary>
    private Grid ExportTarget()
    {
        var detail = Ui.Detail("");
        refreshers.Add(() => detail.Text = Export.Read(runtime.Settings) switch
        {
            { } choice when choice.UsesOneNote() && !around.OneNoteInstalled() => OneNoteNotebook.Missing,
            { } choice when choice.UsesOneNote() && oneNoteSilence is not null => oneNoteSilence,
            ExportChoice.Folder => T("Saves copies as files to one chosen folder like OneDrive / Obsidian", "Kopien als Dateien in einem gewählten Ordner wie OneDrive / Obsidian"),
            ExportChoice.OneNote => T("One page per meeting with the transcript only", "Nur das Transkript als eigene Seite pro Meeting"),
            ExportChoice.FolderAndOneNote => T("Files in the folder and one OneNote page per meeting", "Dateien im Ordner und eine OneNote-Seite pro Meeting"),
            _ => "",
        });
        return Choice<ExportChoice>("\uE72D", SettingsSchema.Find("export.to_folder")!.Label!, detail,
        [
            (ExportChoice.Off, T("Off (default)", "Aus (Standard)")),
            (ExportChoice.Folder, T("Folder", "Ordner")),
            (ExportChoice.OneNote, "OneNote"),
            (ExportChoice.FolderAndOneNote, T("Folder and OneNote", "Ordner und OneNote")),
        ], Export.Read, (settings, choice) => choice.ApplyTo(settings), choice => !choice.UsesOneNote() || around.OneNoteInstalled(), choice =>
        {
            if (!choice.UsesFolder() || !string.IsNullOrWhiteSpace(runtime.Settings.Export.Folder)) Change(settings => choice.ApplyTo(settings));
            // Once the list has closed, which would otherwise stay open behind the question.
            else View.Dispatcher.InvokeAsync(() => ChooseExportFolder(choice));
        });
    }

    /// <summary>Asks for the folder, and with none chosen goes back to what there was.</summary>
    private void ChooseExportFolder(ExportChoice choice)
    {
        if (PickFolder(SettingsSchema.Find("export.folder")!.Label!, runtime.Settings.Export.Folder) is not { } folder) Refresh();
        else Change(settings =>
        {
            settings.Export.Folder = folder;
            choice.ApplyTo(settings);
        });
    }

    private FrameworkElement ExportFolder()
    {
        var detail = Ui.Detail("");
        var row = Below(Ui.Row(null, Ui.Title(SettingsSchema.Find("export.folder")!.Label!), detail,
            Ui.Button(T("Choose…", "Auswählen…"), () => ChooseExportFolder(Export.Read(runtime.Settings) ?? ExportChoice.Folder))));
        refreshers.Add(() =>
        {
            row.Visibility = Export.Read(runtime.Settings) is { } choice && choice.UsesFolder() ? Visibility.Visible : Visibility.Collapsed;
            detail.Text = runtime.Settings.Export.Folder ?? "";
        });
        return row;
    }

    private FrameworkElement OneNoteSection()
    {
        var label = SettingsSchema.Find("export.onenote_section")!.Label!;
        var sections = Combo(label);
        var row = Below(Ui.Row(null, Ui.Title(label), null, sections));
        var asked = false;
        refreshers.Add(() =>
        {
            var export = runtime.Settings.Export;
            row.Visibility = export.OneNote && around.OneNoteInstalled() ? Visibility.Visible : Visibility.Collapsed;
            if (export.OneNoteSection is { } section)
            {
                if (!sections.Items.Contains(section)) sections.Items.Add(section);
                sections.SelectedItem = section;
            }
            if (row.Visibility != Visibility.Visible || asked) return;
            asked = true;
            _ = ListAsync();
        });
        sections.SelectionChanged += (_, _) =>
        {
            if (sections.SelectedItem is string chosen) Change(settings => settings.Export.OneNoteSection = chosen);
        };
        // The sections OneNote has open, asked in the background: it may take a moment to start.
        async Task ListAsync()
        {
            try
            {
                var found = await around.OneNoteSections();
                await View.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var path in found)
                        if (!sections.Items.Contains(path)) sections.Items.Add(path);
                });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await View.Dispatcher.InvokeAsync(() =>
                {
                    oneNoteSilence = T("No answer from OneNote: ", "Keine Antwort von OneNote: ") + exception.Message;
                    Refresh();
                });
            }
        }
        return row;
    }
}
