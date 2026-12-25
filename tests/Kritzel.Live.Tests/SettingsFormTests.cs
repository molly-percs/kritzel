using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>The settings form, driven through its real dropdowns and switches.</summary>
public sealed class SettingsFormTests
{
    [Fact]
    public void One_dropdown_decides_what_happens_at_a_call() => On(SettingsPage.General, (runtime, form) =>
    {
        Pick(form, "Bei Call-Beginn", "Fragen: ohne Antwort nicht aufnehmen");
        Assert.Equal(CallStartChoice.AskAndWait, CallStart.Read(runtime.Settings));
        Pick(form, "Bei Call-Beginn", "Nie automatisch aufnehmen");
        Assert.False(runtime.Settings.AutoRecord.Enabled);
        Pick(form, "Bei Call-Beginn", "Fragen: ohne Antwort aufnehmen (Standard)");
        Assert.Equal(CallStartChoice.AskThenRecord, CallStart.Read(runtime.Settings));
    });

    [Fact]
    public void Picking_a_cloud_service_asks_for_its_key_and_going_back_hides_it() => On(SettingsPage.General, (runtime, form) =>
    {
        Assert.Empty(Visible<PasswordBox>(form.View));
        Pick(form, "Dienst", "AssemblyAI (Cloud)");
        Assert.Equal("assemblyai", runtime.Settings.Transcription.Engine);
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "Audio verlässt diesen PC");
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "Meeting-Sprache");

        Pick(form, "Dienst", "Aus");
        Assert.False(runtime.Settings.Transcription.Enabled);
        Pick(form, "Dienst", "Lokal auf diesem PC (Standard)");
        Assert.True(runtime.Settings.Transcription.Enabled);
        Assert.Equal("parakeet", runtime.Settings.Transcription.Engine);
        Assert.Empty(Visible<PasswordBox>(form.View));
        // No model on this computer yet, so the way to it is here.
        Assert.Contains(Visible<Button>(form.View), button => button.Content is "Sprachmodell laden");
    });

    [Fact]
    public void An_own_server_asks_for_its_address_and_needs_no_key() => On(SettingsPage.General, (runtime, form) =>
    {
        Pick(form, "Dienst", "Eigener Server (OpenAI-kompatibel)");
        Assert.Equal("own-server", runtime.Settings.Transcription.Engine);
        Assert.False(runtime.TranscriptionPlan().Usable);
        Assert.Contains(Visible<TextBox>(form.View), box => System.Windows.Automation.AutomationProperties.GetName(box) == "Server-Adresse");
        runtime.Update(settings => settings.Transcription.Server.BaseUrl = "https://speech.example/v1");
        Assert.Equal("own-server", runtime.TranscriptionPlan().Cloud);
        // In the clear only on this computer, where a tunnel to the server ends.
        runtime.Update(settings => settings.Transcription.Server.BaseUrl = "http://speech.example/v1");
        Assert.False(runtime.TranscriptionPlan().Usable);
        runtime.Update(settings => settings.Transcription.Server.BaseUrl = "http://localhost:8000/v1");
        Assert.True(runtime.TranscriptionPlan().Usable);
    });

    [Fact]
    public void What_only_the_file_can_say_is_shown_as_such_and_left_alone() => On(SettingsPage.General, (runtime, form) =>
    {
        var sounds = Combo(form, "Signaltöne");
        Assert.DoesNotContain(sounds.Items.OfType<ComboBoxItem>(), item => item.Visibility == Visibility.Visible && item.Content is "Benutzerdefiniert (Datei)");
        runtime.Update(settings => (settings.Dock.Sounds, settings.Dock.SoundStart, settings.Dock.SoundStop, settings.Dock.SoundDone) = (true, false, true, false));
        Settle(form);
        Assert.Equal("Benutzerdefiniert (Datei)", ((ComboBoxItem)sounds.SelectedItem).Content);
        Assert.True(runtime.Settings.Dock.SoundStop);
        Pick(form, "Signaltöne", "Nur bei fertigem Transkript");
        Assert.Equal((true, false, false, true), (runtime.Settings.Dock.Sounds, runtime.Settings.Dock.SoundStart, runtime.Settings.Dock.SoundStop, runtime.Settings.Dock.SoundDone));
    });

    [Fact]
    public void The_summary_page_shows_only_what_the_chosen_service_needs() => On(SettingsPage.Notes, (runtime, form) =>
    {
        Assert.False(runtime.Settings.Summary.IsOn);
        Pick(form, "Dienst", "Eigener Server (OpenAI-kompatibel)");
        Assert.True(runtime.Settings.Summary is { Enabled: true, Backend: "openai-api", UsesCompatibleOpenAi: true });
        Assert.Equal(2, Visible<TextBox>(form.View).Count());
        Pick(form, "Dienst", "OpenAI (API-Schlüssel)");
        Assert.False(runtime.Settings.Summary.UsesCompatibleOpenAi);
        Assert.Single(Visible<TextBox>(form.View));
        Pick(form, "Dienst", "Aus (Standard)");
        Assert.False(runtime.Settings.Summary.IsOn);
        Assert.DoesNotContain(Visible<TextBlock>(form.View), text => text.Text is "Modell" or "Ausgabesprache");
        Pick(form, "Dienst", "Automatisch");
        Assert.True(runtime.Settings.Summary is { Enabled: true, Backend: "auto" });
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "Modell");
    });

    [Fact]
    public void One_switch_covers_everything_read_from_outlook() => On(SettingsPage.Notes, (runtime, form) =>
    {
        var toggle = Visible<CheckBox>(form.View).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "Namen aus Outlook");
        var before = toggle.IsChecked == true;
        for (var turn = 0; turn < 2; turn++)
        {
            toggle.IsChecked = !toggle.IsChecked;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var on = turn == 0 ? !before : before;
            Assert.Equal((on, on, false), (runtime.Settings.MeetingPrompts.OutlookCalendar, runtime.Settings.MeetingPrompts.OutlookAttendees, runtime.Settings.SpeakerNames.TeamsCaptions));
        }
    });

    [Fact]
    public void Summaries_by_meeting_type_are_offered_once_there_are_summaries() => On(SettingsPage.Notes, (runtime, form) =>
    {
        const string name = "Meeting-Typen";
        CheckBox[] Toggles() => Visible<CheckBox>(form.View).Where(box => System.Windows.Automation.AutomationProperties.GetName(box) == name).ToArray();
        Assert.Empty(Toggles());
        Pick(form, "Dienst", "Automatisch");
        var toggle = Assert.Single(Toggles());
        Assert.False(toggle.IsChecked);
        Assert.Contains(Visible<Button>(form.View), button => button.Content as string == "Vorlagen bearbeiten");
        toggle.IsChecked = true;
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(runtime.Settings.Summary.MeetingTypes);
        // Without summaries the row goes, and what was switched on is still on when they are back.
        Pick(form, "Dienst", "Aus (Standard)");
        Assert.Empty(Toggles());
        Assert.True(runtime.Settings.Summary.MeetingTypes);
    });

    /// <summary>The row that has to be honest: it needs a model, and says where the meeting is read.</summary>
    [Fact]
    public void Removing_private_talk_can_be_switched_on_once_a_service_can_look_for_it() => On(SettingsPage.Notes, (runtime, form) =>
    {
        CheckBox Toggle() => Visible<CheckBox>(form.View).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "Privates entfernen");
        bool Says(string text) => Visible<TextBlock>(form.View).Any(block => block.Text == text);
        Assert.False(Toggle().IsEnabled);
        Assert.False(Toggle().IsChecked);
        Assert.True(Says("Erfordert zuerst einen Dienst für die Zusammenfassung"));

        const string elsewhere = "Sendet das volle Transkript zum Filtern privater Inhalte an den Dienst";
        const string here = "Entfernt erkannte private Inhalte lokal auf diesem PC";
        Pick(form, "Dienst", "Automatisch");
        Assert.True(Says(elsewhere));
        Assert.True(Toggle().IsEnabled);
        // A service alone switches nothing on.
        Assert.False(runtime.Settings.PrivateTalk.Enabled);
        Toggle().IsChecked = true;
        Toggle().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(runtime.CanLookForPrivateTalk);

        runtime.Update(settings => settings.Summary.Backend = "ollama");
        Settle(form);
        Assert.True(Says(here));
        runtime.Update(settings => settings.Summary.OllamaBaseUrl = "https://ollama.example.com");
        Settle(form);
        Assert.True(Says(elsewhere));

        // The service goes: it says so, and can still be switched off.
        Pick(form, "Dienst", "Aus (Standard)");
        Assert.True(Says("Erfordert zuerst einen Dienst für die Zusammenfassung"));
        Assert.True(Toggle().IsEnabled);
        Toggle().IsChecked = false;
        Toggle().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.False(runtime.Settings.PrivateTalk.Enabled);
        Settle(form);
        Assert.False(Toggle().IsEnabled);
    });

    private static void On(SettingsPage page, Action<KritzelRuntime, SettingsForm> test) => WindowThread.Run(() =>
    {
        using var german = Localized.Use(InterfaceLanguage.German);
        WindowShotsTests.WithRuntime(runtime =>
        {
            runtime.Update(settings => settings.UserName = "Test");
            var form = new SettingsForm(runtime, page);
            var window = new Window { Width = 860, Height = 1400, Content = form.View, Left = -12000, Top = -12000, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            Settle(form);
            try { test(runtime, form); }
            finally
            {
                form.Detach();
                window.Close();
            }
        });
    });

    private static ComboBox Combo(SettingsForm form, string label) =>
        Visible<ComboBox>(form.View).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == label);

    private static void Pick(SettingsForm form, string label, string choice)
    {
        var combo = Combo(form, label);
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item => item.Content is string text && text == choice);
        Settle(form);
    }

    private static void Settle(SettingsForm form)
    {
        for (var round = 0; round < 3; round++) form.View.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<T> Visible<T>(DependencyObject root) where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { IsVisible: false }) continue;
            if (child is T match) yield return match;
            foreach (var nested in Visible<T>(child)) yield return nested;
        }
    }
}
