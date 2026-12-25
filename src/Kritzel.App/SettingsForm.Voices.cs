using System.Windows;
using System.Windows.Controls;
using Kritzel.App.Speech;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;
using static Kritzel.Core.Localization.Localized;

namespace Kritzel.App;

internal sealed partial class SettingsForm
{
    /// <summary>
    /// Telling the voices on a call apart, on this computer. A button until the
    /// model for it is there, then a switch. The services do it by themselves,
    /// so there is no such row with one of them. Null in a build without the libraries.
    /// </summary>
    private FrameworkElement? Voices()
    {
        if (!SherpaVoices.Installed) return null;
        var entry = SettingsSchema.Find("transcription.tell_voices_apart")!;
        var toggle = Ui.Switch(entry.Label!);
        toggle.Click += (_, _) => Change(settings => settings.Transcription.TellVoicesApart = toggle.IsChecked == true);
        var symbol = Ui.Symbol("\uE716");
        var leading = new Grid();
        leading.Children.Add(toggle);
        leading.Children.Add(symbol);
        var detail = Ui.Detail("");
        var download = Ui.Button(T("Download", "Laden"), () => _ = DownloadAsync(SpeechModels.Voices));
        var row = Ui.Row(leading, Ui.Title(entry.Label!), detail, download);
        refreshers.Add(() =>
        {
            var ready = runtime.IsLocalModelReady(SpeechModels.Voices);
            var here = runtime.Settings.Transcription.Enabled && Provider(runtime.Settings) is null;
            row.Visibility = here ? Visibility.Visible : Visibility.Collapsed;
            toggle.IsChecked = runtime.Settings.Transcription.TellVoicesApart;
            toggle.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            symbol.Visibility = download.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            var size = Ui.Megabytes(runtime.LocalModelSize(SpeechModels.Voices));
            detail.Text = ready ? entry.Help! : DownloadState(SpeechModels.Voices)
                ?? T($"Requires an additional model ({size})", $"Benötigt ein zusätzliches Modell ({size})");
            download.IsEnabled = !runtime.IsLocalModelDownloading(SpeechModels.Voices);
        });
        return row;
    }

    /// <summary>Whether the first download brings the voices along: only for somebody who has neither model yet.</summary>
    private bool VoicesComeAlong =>
        SherpaVoices.Installed && runtime.Settings.Transcription.TellVoicesApart && !runtime.IsLocalModelReady(SpeechModels.Voices);

    /// <summary>
    /// The model for the words, and then the one for the voices. kritzel is
    /// ready with the first, so what happens to the second holds nothing up.
    /// </summary>
    private async Task DownloadSpeechAsync()
    {
        await DownloadAsync(TranscriptionSettings.OnThisComputer);
        if (VoicesComeAlong && runtime.IsLocalModelReady(TranscriptionSettings.OnThisComputer)) await DownloadAsync(SpeechModels.Voices);
    }
}
