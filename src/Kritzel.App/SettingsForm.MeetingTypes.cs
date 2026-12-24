using System.IO;
using System.Windows;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>A structure of its own for each kind of meeting, there once a service writes summaries.</summary>
    private FrameworkElement? MeetingTypes()
    {
        var entry = SettingsSchema.Find("summary.meeting_types")!;
        var toggle = Ui.Switch(entry.Label!);
        toggle.Click += (_, _) => Change(settings => settings.Summary.MeetingTypes = toggle.IsChecked == true);
        var row = Ui.Row(toggle, Ui.Title(entry.Label!), Ui.Detail(entry.Help!), Ui.Button(T("Edit templates", "Vorlagen bearbeiten"), EditTemplates));
        refreshers.Add(() =>
        {
            row.Visibility = runtime.Settings.Summary.IsOn ? Visibility.Visible : Visibility.Collapsed;
            toggle.IsChecked = runtime.Settings.Summary.MeetingTypes;
        });
        return row;
    }

    /// <summary>Opens the folder with the templates, with kritzel's own in it to start from.</summary>
    private void EditTemplates()
    {
        try
        {
            Kritzel.Core.Processing.MeetingTypes.PrepareFolder(runtime.TemplatesFolder);
            KritzelRuntime.Open(runtime.TemplatesFolder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Ui.ShowError(Owner, T("Couldn’t open the templates", "Vorlagen konnten nicht geöffnet werden"), exception.Message);
        }
    }
}
