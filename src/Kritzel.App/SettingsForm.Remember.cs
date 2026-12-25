using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>The button on the bar that marks a moment. What a mark does depends on whether there are summaries.</summary>
    private FrameworkElement? Remember()
    {
        var entry = SettingsSchema.Find("dock.remember_button")!;
        var toggle = Ui.Switch(entry.Label!);
        toggle.Click += (_, _) => Change(settings => settings.Dock.RememberButton = toggle.IsChecked == true);
        var detail = Ui.Detail("");
        refreshers.Add(() =>
        {
            toggle.IsChecked = runtime.Settings.Dock.RememberButton;
            detail.Text = runtime.Settings.Summary.IsOn
                ? T("Marks important moments in transcript and summary with one click", "Markiert wichtige Stellen per Klick in Transkript und Zusammenfassung")
                : entry.Help!;
        });
        return Ui.Row(toggle, Ui.Title(entry.Label!), detail);
    }
}
