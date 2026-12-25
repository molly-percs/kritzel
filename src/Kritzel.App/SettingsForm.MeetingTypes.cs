using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>
    /// What the service is told to write: for every meeting, or with types switched on
    /// for those of the standard one. So it does not wait to be found among the types.
    /// </summary>
    private Grid Template()
    {
        var detail = Ui.Detail("");
        var row = Ui.Row(Ui.Symbol("\uE70F"), Ui.Title(SettingsSchema.Find("summary.template")!.Label!), detail, Ui.Button(T("Edit…", "Bearbeiten…"), () =>
            around.ShowDialog(new MeetingTypeDialog(Owner, runtime, Standard()))));
        refreshers.Add(() =>
        {
            row.Visibility = runtime.Settings.Summary.IsOn ? Visibility.Visible : Visibility.Collapsed;
            detail.Text = MeetingTypeTexts.IsChanged(Standard()) ? T("Custom instructions for structure and style", "Eigene Anweisungen für Aufbau und Stil") : T("Built-in instructions for structure and style", "Anweisungen von kritzel für Aufbau und Stil");
        });
        return row;

        MeetingType Standard() => runtime.MeetingTypes().Single(type => type.Id == Kritzel.Core.Processing.MeetingTypes.Standard);
    }

    /// <summary>A structure of its own for each kind of meeting, there once a service writes summaries. The types have a window of their own.</summary>
    private FrameworkElement? MeetingTypes()
    {
        const string path = "summary.meeting_types";
        var row = Switch(path, settings => settings.Summary.MeetingTypes, (settings, on) => settings.Summary.MeetingTypes = on,
            Ui.Button(T("Manage…", "Verwalten…"), () => MeetingTypesWindow.Open(runtime, Owner)));
        refreshers.Add(() => row.Visibility = runtime.Settings.Summary.IsOn ? Visibility.Visible : Visibility.Collapsed);
        return row;
    }
}
