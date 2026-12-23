using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Kritzel.App;

/// <summary>
/// A check box that UI Automation toggles by clicking it. Every switch in kritzel
/// saves its setting in Click, and WPF's own peer flips IsChecked without raising
/// Click — so Narrator or Voice Access would move the switch and save nothing,
/// leaving it showing a setting that isn't in config.json.
/// </summary>
internal sealed class ClickCheckBox : CheckBox
{
    // Derived controls do not receive Fluent's implicit CheckBox foreground style.
    // Keep labels in the native theme palette, including changes while the window is open.
    public ClickCheckBox() => SetResourceReference(ForegroundProperty, Ui.Primary);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private void ClickFromAutomation() => OnClick();

    private sealed class Peer(ClickCheckBox owner) : CheckBoxAutomationPeer(owner), IToggleProvider
    {
        ToggleState IToggleProvider.ToggleState => owner.IsChecked switch
        {
            true => ToggleState.On,
            false => ToggleState.Off,
            null => ToggleState.Indeterminate,
        };

        void IToggleProvider.Toggle()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            owner.ClickFromAutomation();
        }
    }
}
