using System.Windows;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>
    /// Taking private talk out of the transcript. The line under it says who reads
    /// the meeting for that, because with a service it leaves this computer.
    /// </summary>
    private FrameworkElement? PrivateTalk()
    {
        var title = SettingsSchema.Find("private_talk.enabled")!.Label!;
        var toggle = Ui.Switch(title);
        toggle.Click += (_, _) => Change(settings => SwitchPrivateTalk(settings, toggle.IsChecked == true));
        var detail = Ui.Detail("");
        var row = Ui.Row(toggle, Ui.Title(title), detail);
        refreshers.Add(() =>
        {
            var asOn = runtime.Settings.Clone();
            SwitchPrivateTalk(asOn, on: true);
            var can = MeetingEgress.Route(EgressPurpose.PrivateTalk, asOn) is not null;
            toggle.IsChecked = runtime.Settings.PrivateTalk is { Enabled: true, Backend: not "none" };
            // Switched on before the service went, it can still be switched off.
            toggle.IsEnabled = can || toggle.IsChecked == true;
            detail.Text = !can
                ? T("Needs a language model, choose a service for the summary first", "Braucht ein Sprachmodell, wähle zuerst einen Dienst für die Zusammenfassung")
                : StaysHere(asOn)
                    ? T("Removes small talk, private matters and gossip as far as they are found, checked on this computer",
                        "Entfernt Smalltalk, Privates und Klatsch, soweit erkannt, geprüft auf diesem Rechner")
                    : T("Removes small talk, private matters and gossip as far as the service finds them. For that it reads everything",
                        "Entfernt Smalltalk, Privates und Klatsch, soweit der Dienst sie erkennt. Dafür liest er alles mit");
        });
        return row;
    }

    private static void SwitchPrivateTalk(AppSettings settings, bool on)
    {
        settings.PrivateTalk.Enabled = on;
        // With no service of its own it would be on and do nothing.
        if (on && settings.PrivateTalk.Backend == "none") settings.PrivateTalk.Backend = "summary";
    }

    /// <summary>
    /// Whether the transcript stays on this computer for this. Only for an Ollama
    /// somebody chose that runs here: "automatic" may end with one and asks the others first.
    /// </summary>
    private static bool StaysHere(AppSettings settings)
    {
        var chosen = settings.PrivateTalk.Backend == "summary" ? settings.Summary.Backend : settings.PrivateTalk.Backend;
        return chosen == "ollama" && Uri.TryCreate(settings.Summary.OllamaBaseUrl, UriKind.Absolute, out var server) && server.IsLoopback;
    }
}
