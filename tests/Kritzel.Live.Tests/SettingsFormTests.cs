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
        Pick(form, "Erkannte Calls", "Nur nach Ja aufnehmen");
        Assert.Equal(CallStartChoice.AskAndWait, CallStart.Read(runtime.Settings));
        Pick(form, "Erkannte Calls", "Nur von Hand aufnehmen");
        Assert.False(runtime.Settings.AutoRecord.Enabled);
        Pick(form, "Erkannte Calls", "Kurz fragen, dann aufnehmen (Standard)");
        Assert.Equal(CallStartChoice.AskThenRecord, CallStart.Read(runtime.Settings));
    });

    [Fact]
    public void Picking_a_cloud_service_asks_for_its_key_and_going_back_hides_it() => On(SettingsPage.General, (runtime, form) =>
    {
        Assert.Empty(Visible<PasswordBox>(form.View));
        Pick(form, "Dienst", "AssemblyAI, Cloud");
        Assert.Equal("assemblyai", runtime.Settings.Transcription.Engine);
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "Der Dienst erhält den Ton des Meetings");
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "Meeting-Sprache");

        Pick(form, "Dienst", "Aus");
        Assert.False(runtime.Settings.Transcription.Enabled);
        Pick(form, "Dienst", "Auf diesem Rechner (Standard)");
        Assert.True(runtime.Settings.Transcription.Enabled);
        Assert.Equal("parakeet", runtime.Settings.Transcription.Engine);
        Assert.Empty(Visible<PasswordBox>(form.View));
        // No model on this computer yet, so the way to it is here.
        Assert.Contains(Visible<Button>(form.View), button => button.Content is "Sprachmodell laden");
    });

    [Fact]
    public void What_only_the_file_can_say_is_shown_as_such_and_left_alone() => On(SettingsPage.General, (runtime, form) =>
    {
        var sounds = Combo(form, "Signaltöne");
        Assert.DoesNotContain(sounds.Items.OfType<ComboBoxItem>(), item => item.Visibility == Visibility.Visible && item.Content is "Wie in der Datei festgelegt");
        runtime.Update(settings => (settings.Dock.Sounds, settings.Dock.SoundStart, settings.Dock.SoundStop, settings.Dock.SoundDone) = (true, false, true, false));
        Settle(form);
        Assert.Equal("Wie in der Datei festgelegt", ((ComboBoxItem)sounds.SelectedItem).Content);
        Assert.True(runtime.Settings.Dock.SoundStop);
        Pick(form, "Signaltöne", "Bei fertigem Transkript");
        Assert.Equal((true, false, false, true), (runtime.Settings.Dock.Sounds, runtime.Settings.Dock.SoundStart, runtime.Settings.Dock.SoundStop, runtime.Settings.Dock.SoundDone));
    });

    [Fact]
    public void The_summary_page_shows_only_what_the_chosen_service_needs() => On(SettingsPage.Notes, (runtime, form) =>
    {
        Assert.False(runtime.Settings.Summary.IsOn);
        Pick(form, "Dienst", "Eigener OpenAI-kompatibler Server");
        Assert.True(runtime.Settings.Summary is { Enabled: true, Backend: "openai-api", UsesCompatibleOpenAi: true });
        Assert.Equal(2, Visible<TextBox>(form.View).Count());
        Pick(form, "Dienst", "OpenAI, mit API-Schlüssel");
        Assert.False(runtime.Settings.Summary.UsesCompatibleOpenAi);
        Assert.Single(Visible<TextBox>(form.View));
        Pick(form, "Dienst", "Aus (Standard)");
        Assert.False(runtime.Settings.Summary.IsOn);
        Assert.DoesNotContain(Visible<TextBlock>(form.View), text => text.Text is "Modell" or "Sprache der Zusammenfassung");
        Pick(form, "Dienst", "Automatisch");
        Assert.True(runtime.Settings.Summary is { Enabled: true, Backend: "auto" });
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "Modell");
    });

    [Fact]
    public void One_switch_covers_everything_read_from_outlook_and_teams() => On(SettingsPage.Notes, (runtime, form) =>
    {
        var toggle = Visible<CheckBox>(form.View).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "Namen aus Outlook und Teams");
        var before = toggle.IsChecked == true;
        for (var turn = 0; turn < 2; turn++)
        {
            toggle.IsChecked = !toggle.IsChecked;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var on = turn == 0 ? !before : before;
            Assert.Equal((on, on, on), (runtime.Settings.MeetingPrompts.OutlookCalendar, runtime.Settings.MeetingPrompts.OutlookAttendees, runtime.Settings.SpeakerNames.TeamsCaptions));
        }
    });

    [Fact]
    public void Summaries_by_meeting_type_are_offered_once_there_are_summaries() => On(SettingsPage.Notes, (runtime, form) =>
    {
        const string name = "Zusammenfassung nach Meeting-Typ";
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
        Assert.True(Says("Braucht ein Sprachmodell, wähle zuerst einen Dienst für die Zusammenfassung"));

        const string elsewhere = "Smalltalk, Privates und Klatsch verschwinden aus dem Transkript. Dafür liest der Dienst alles mit";
        const string here = "Smalltalk, Privates und Klatsch verschwinden aus dem Transkript, geprüft auf diesem Rechner";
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
        Assert.True(Says("Braucht ein Sprachmodell, wähle zuerst einen Dienst für die Zusammenfassung"));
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
