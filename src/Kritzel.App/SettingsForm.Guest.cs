using System.Windows;
using System.Windows.Controls;
using Kritzel.Core.Configuration;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>
    /// The guest that shows the others that notes are being taken. Null until the
    /// bar has its button: a switch that changes nothing would be worse than none.
    /// The row itself is ready in <see cref="GuestRow"/>.
    /// </summary>
    private FrameworkElement? Guest() => null;

    /// <summary>The switch, which says that this is a trial and what it costs.</summary>
    internal Grid GuestRow()
    {
        var label = SettingsSchema.Find("guest.enabled")!.Label!;
        var toggle = Ui.Switch(label);
        refreshers.Add(() => toggle.IsChecked = runtime.Settings.Guest.Enabled);
        toggle.Click += (_, _) => Change(settings => settings.Guest.Enabled = toggle.IsChecked == true);
        return Ui.Row(toggle, Ui.Title(label), Ui.Detail(T(
            "On trial: a guest named kritzel shows the others that notes are being taken. You let it into the call yourself. It needs over 1 GB of memory",
            "Im Test: Ein Gast namens kritzel zeigt den anderen, dass mitgeschrieben wird. Du lässt ihn selbst in den Call. Er braucht über 1 GB Arbeitsspeicher")));
    }
}
