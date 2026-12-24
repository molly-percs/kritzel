using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>The guest that shows the others that notes are being taken: a switch that says that this is a trial and what it costs.</summary>
    private FrameworkElement? Guest()
    {
        var entry = SettingsSchema.Find("guest.enabled")!;
        var label = entry.Label!;
        var toggle = Ui.Switch(label);
        refreshers.Add(() => toggle.IsChecked = runtime.Settings.Guest.Enabled);
        toggle.Click += (_, _) => Change(settings => settings.Guest.Enabled = toggle.IsChecked == true);
        return Ui.Row(toggle, Ui.Title(label), Ui.Detail(entry.Help!));
    }
}
