using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;
using Kritzel.Core.Processing;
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
    public void The_summary_page_shows_only_what_the_chosen_service_needs()
    {
        ModelPicker? open = null;
        On(SettingsPage.Notes, (runtime, form) =>
        {
            bool Says(string text) => Visible<TextBlock>(form.View).Any(block => block.Text == text);
            Assert.False(runtime.Settings.Summary.IsOn);
            Assert.True(Says("Aus (Standard)"));
            Assert.DoesNotContain(Visible<TextBlock>(form.View), text => text.Text is "Zugang" or "Ausgabesprache");

            // Picking an own server shows the server address and keeps local privacy wording.
            runtime.Update(settings =>
            {
                settings.Summary.Enabled = true;
                settings.Summary.Backend = "openai-api";
                settings.Summary.OpenAiCompatible = true;
                settings.Summary.OpenAiBaseUrl = "http://localhost:8000/v1";
                settings.Summary.ServerModel = "local-model";
            });
            Settle(form);
            Assert.True(Says("Transkript bleibt auf diesem PC"));
            Assert.False(Says("Zugang"));
            Assert.Equal(2, Visible<TextBox>(form.View).Count());

            // Switching to a cloud provider shows Access and the cloud privacy wording.
            runtime.ChooseModel(new ModelChoice(ModelProvider.Claude, "claude-sonnet-5-6", "medium"));
            runtime.SetAccess(ModelProvider.Claude, ModelAccess.ApiKey);
            Settle(form);
            Assert.True(Says("Transkript verlässt diesen PC"));
            Assert.True(Says("Zugang"));
            Assert.Single(Visible<TextBox>(form.View));
            Assert.Single(Visible<PasswordBox>(form.View));

            // Gemini uses an API key directly, without an Access switch.
            runtime.ChooseModel(new ModelChoice(ModelProvider.Gemini, "gemini-4-neon", "high"));
            Settle(form);
            Assert.True(Says("Transkript verlässt diesen PC"));
            Assert.False(Says("Zugang"));
            Assert.Single(Visible<PasswordBox>(form.View));

            // Turning summaries off via the model picker hides the extra rows.
            Visible<Button>(form.View).Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "Modell")
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.NotNull(open);
            Visible<RadioButton>(open!).Single(item => System.Windows.Automation.AutomationProperties.GetName(item) == "Aus (Standard)").IsChecked = true;
            Settle(form);
            Assert.False(runtime.Settings.Summary.IsOn);
            Assert.DoesNotContain(Visible<TextBlock>(form.View), text => text.Text is "Zugang" or "Ausgabesprache");

            // Legacy auto from config.json still shows cleanly.
            runtime.Update(settings => { settings.Summary.Enabled = true; settings.Summary.Backend = "auto"; });
            Settle(form);
            Assert.True(Says("Automatisch"));
            Assert.True(Says("Erster verfügbarer Dienst: Transkript verlässt diesen PC"));
        }, new SettingsForm.Surroundings { ShowPicker = picker => open = picker });
    }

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

    /// <summary>The text every summary is written after is a row of its own, also for somebody who never switched the types on.</summary>
    [Fact]
    public void The_text_for_summaries_is_changed_from_its_row_and_reaches_the_service()
    {
        MeetingTypeDialog? dialog = null;
        On(SettingsPage.Notes, (runtime, form) =>
        {
            bool Says(string text) => Visible<TextBlock>(form.View).Any(block => block.Text == text);
            void Press(DependencyObject root, string words) =>
                Visible<Button>(root).Single(button => button.Content as string == words).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            string Asked()
            {
                var session = System.IO.Path.Combine(runtime.DataDirectory, "session");
                System.IO.Directory.CreateDirectory(session);
                System.IO.File.WriteAllText(System.IO.Path.Combine(session, "meta.json"), """{"title":"Budget","started":"2026-12-01T09:00:00+01:00"}""");
                var model = new TestOllama((_, _) => "The note");
                using var http = new System.Net.Http.HttpClient(model);
                Task.Run(() => new SummaryService(new LanguageModels(http, new SecretStore(), () => runtime.Settings), () => runtime.Settings)
                    .GenerateAsync(session, "**me:** Good morning", CancellationToken.None)).GetAwaiter().GetResult();
                return Assert.Single(model.Asked).System;
            }
            Assert.False(Says("Standardvorlage"));
            runtime.Update(TestOllama.Use);
            Settle(form);
            Assert.False(runtime.Settings.Summary.MeetingTypes);
            Assert.True(Says("Standardvorlage") && Says("Anweisungen von kritzel für Aufbau und Stil") && !Says("Eigene Anweisungen für Aufbau und Stil"));
            Assert.Contains(Kritzel.Core.Processing.SummaryTemplate.Default, Asked());

            Press(form.View, "Bearbeiten…");
            Assert.Equal("kritzel - Standardvorlage", dialog!.Title);
            var text = Visible<TextBox>(dialog).Single();
            Assert.StartsWith("Schreibe aus dem Transkript", text.Text);
            text.Text = "Nur Beschlüsse und Aufgaben.";
            Press(dialog, "Speichern");
            Settle(form);
            Assert.True(Says("Eigene Anweisungen für Aufbau und Stil") && !Says("Anweisungen von kritzel für Aufbau und Stil"));
            Assert.Contains("Nur Beschlüsse und Aufgaben.", Asked());
            Assert.DoesNotContain(Kritzel.Core.Processing.SummaryTemplate.Default, Asked());

            Press(form.View, "Bearbeiten…");
            Assert.Equal("Nur Beschlüsse und Aufgaben.", Visible<TextBox>(dialog).Single().Text);
            Press(dialog, "Zurücksetzen");
            Assert.NotNull(runtime.Settings.Summary.Template);
            Press(dialog, "Speichern");
            Settle(form);
            Assert.Null(runtime.Settings.Summary.Template);
            Assert.True(Says("Anweisungen von kritzel für Aufbau und Stil"));
            Assert.Contains(Kritzel.Core.Processing.SummaryTemplate.Default, Asked());
        }, new SettingsForm.Surroundings
        {
            ShowDialog = window =>
            {
                dialog = (MeetingTypeDialog)window;
                (dialog.WindowStartupLocation, dialog.Left, dialog.Top, dialog.ShowActivated) = (WindowStartupLocation.Manual, -12000, -12000, false);
                BrandTheme.Apply(dialog.Resources, false, glass: true);
                dialog.Show();
                dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            },
        });
    }

    [Fact]
    public void Summaries_by_meeting_type_are_offered_once_there_are_summaries() => On(SettingsPage.Notes, (runtime, form) =>
    {
        const string name = "Meeting-Typen";
        CheckBox[] Toggles() => Visible<CheckBox>(form.View).Where(box => System.Windows.Automation.AutomationProperties.GetName(box) == name).ToArray();
        Assert.Empty(Toggles());
        runtime.ChooseModel(new ModelChoice(ModelProvider.Claude, "claude-sonnet-4-6", null));
        Settle(form);
        var toggle = Assert.Single(Toggles());
        Assert.False(toggle.IsChecked);
        Assert.Contains(Visible<Button>(form.View), button => button.Content as string == "Verwalten…");
        toggle.IsChecked = true;
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(runtime.Settings.Summary.MeetingTypes);
        // Without summaries the row goes, and what was switched on is still on when they are back.
        runtime.ChooseModel(null);
        Settle(form);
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

        const string elsewhere = "Zum Filtern geht das volle Transkript an den Dienst für Zusammenfassungen";
        const string here = "Das Filtern läuft lokal auf diesem PC";
        runtime.Update(settings => { settings.Summary.Enabled = true; settings.Summary.Backend = "auto"; });
        Settle(form);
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

        // Local custom OpenAI-compatible server also counts as local; a remote one does not.
        runtime.Update(settings =>
        {
            settings.Summary.Backend = "openai-api";
            settings.Summary.OpenAiCompatible = true;
            settings.Summary.OpenAiBaseUrl = "http://localhost:8000/v1";
        });
        Settle(form);
        Assert.True(Says(here));
        runtime.Update(settings => settings.Summary.OpenAiBaseUrl = "https://server.example/v1");
        Settle(form);
        Assert.True(Says(elsewhere));

        // The service goes: it says so, and can still be switched off.
        runtime.ChooseModel(null);
        Settle(form);
        Assert.True(Says("Erfordert zuerst einen Dienst für die Zusammenfassung"));
        Assert.True(Toggle().IsEnabled);
        Toggle().IsChecked = false;
        Toggle().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.False(runtime.Settings.PrivateTalk.Enabled);
        Settle(form);
        Assert.False(Toggle().IsEnabled);
    });

    /// <summary>A line under a switch says what holds now, never what would hold in the other state, and the page stays where it is.</summary>
    [Theory]
    [InlineData(nameof(SettingsPage.General))]
    [InlineData(nameof(SettingsPage.Notes))]
    public void A_hint_says_what_holds_now_and_changes_with_its_switch(string page) => On(Enum.Parse<SettingsPage>(page), (runtime, form) =>
    {
        if (page == nameof(SettingsPage.Notes))
        {
            runtime.ChooseModel(new ModelChoice(ModelProvider.Claude, "claude-sonnet-4-6", null));
            Settle(form);
        }
        var changing = SettingsSchema.Entries.Where(entry => entry.HelpOff is not null).ToDictionary(entry => entry.Label!);
        var seen = 0;
        foreach (var toggle in Visible<CheckBox>(form.View).ToArray())
        {
            string[] Lines() => Visible<TextBlock>(form.View).Select(text => text.Text).ToArray();
            for (var turn = 0; turn < 2; turn++)
            {
                Assert.DoesNotContain(Lines(), line => new[] { "An:", "Aus:", "On:", "Off:" }.Any(state => line.StartsWith(state, StringComparison.Ordinal)));
                if (!changing.TryGetValue(System.Windows.Automation.AutomationProperties.GetName(toggle), out var entry)) break;
                seen++;
                var (now, other) = toggle.IsChecked == true ? (entry.Help, entry.HelpOff) : (entry.HelpOff, entry.Help);
                Assert.Contains(now, Lines());
                Assert.DoesNotContain(other, Lines());
                var height = form.View.ActualHeight;
                toggle.IsChecked = !toggle.IsChecked;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Settle(form);
                Assert.Contains(other, Lines());
                Assert.DoesNotContain(now, Lines());
                Assert.Equal(height, form.View.ActualHeight);
            }
        }
        Assert.Equal(page == nameof(SettingsPage.General) ? 6 : 2, seen);
    });

    [Fact]
    public void One_dropdown_decides_where_copies_go_and_shows_what_that_needs()
    {
        string? answer = null;
        var asked = 0;
        On(SettingsPage.General, (runtime, form) =>
        {
            string Chosen() => (string)((ComboBoxItem)Combo(form, "Export").SelectedItem).Content;
            bool Says(string text) => Visible<TextBlock>(form.View).Any(block => block.Text == text);
            Assert.Equal("Aus (Standard)", Chosen());
            Assert.False(Says("Exportordner") || Says("OneNote-Abschnitt"));

            // A folder has to be named; with none the choice goes back.
            Pick(form, "Export", "Ordner");
            Assert.Equal((1, "Aus (Standard)"), (asked, Chosen()));
            Assert.Null(runtime.Settings.Export.Folder);
            answer = @"C:\Copies";
            Pick(form, "Export", "Ordner");
            Assert.Equal((2, "Ordner"), (asked, Chosen()));
            Assert.Equal(@"C:\Copies", runtime.Settings.Export.TranscriptTarget);
            Assert.True(Says("Exportordner") && Says(@"C:\Copies") && !Says("OneNote-Abschnitt"));
            Assert.True(Says("Kopien als Dateien in einem gewählten Ordner wie OneDrive / Obsidian"));

            Pick(form, "Export", "Ordner und OneNote");
            Assert.Equal((ExportChoice.FolderAndOneNote, 2), (Export.Read(runtime.Settings)!.Value, asked));
            Assert.True(Says("Exportordner") && Says("OneNote-Abschnitt"));
            Assert.Contains("Work > Meetings", Combo(form, "OneNote-Abschnitt").Items.OfType<string>());
            Combo(form, "OneNote-Abschnitt").SelectedItem = "Work > Meetings";
            Assert.Equal("Work > Meetings", runtime.Settings.Export.OneNoteSection);

            Pick(form, "Export", "OneNote");
            Assert.Null(runtime.Settings.Export.TranscriptTarget);
            Assert.True(!Says("Exportordner") && Says("OneNote-Abschnitt") && Says("Nur das Transkript als eigene Seite pro Meeting"));

            // Off forgets neither the folder nor the section.
            Pick(form, "Export", "Aus (Standard)");
            Assert.Equal((null, false), (runtime.Settings.Export.TranscriptTarget, runtime.Settings.Export.OneNote));
            Assert.False(Says("Exportordner") || Says("OneNote-Abschnitt"));
            Pick(form, "Export", "Ordner und OneNote");
            Assert.Equal((@"C:\Copies", "Work > Meetings", 2), (runtime.Settings.Export.TranscriptTarget, runtime.Settings.Export.OneNoteSection, asked));
        }, new SettingsForm.Surroundings
        {
            OneNoteInstalled = () => true,
            OneNoteSections = () => Task.FromResult<IReadOnlyList<string>>(["Work > Meetings"]),
            PickFolder = (_, _) => { asked++; return answer; },
        });
    }

    [Fact]
    public void Without_OneNote_only_the_folder_is_offered() => On(SettingsPage.General, (runtime, form) =>
    {
        string[] Offered() => Combo(form, "Export").Items.OfType<ComboBoxItem>().Where(item => item.Visibility == Visibility.Visible).Select(item => (string)item.Content).ToArray();
        Assert.Equal(["Aus (Standard)", "Ordner"], Offered());
        // Switched on elsewhere, it says what is missing and can still be switched off.
        runtime.Update(settings => settings.Export.OneNote = true);
        Settle(form);
        Assert.Equal(["Aus (Standard)", "Ordner", "OneNote"], Offered());
        Assert.Contains(Visible<TextBlock>(form.View), text => text.Text == "kritzel braucht die OneNote-App auf diesem Rechner");
        Pick(form, "Export", "Aus (Standard)");
        Assert.False(runtime.Settings.Export.OneNote);
    }, new SettingsForm.Surroundings { OneNoteInstalled = () => false });

    private static void On(SettingsPage page, Action<KritzelRuntime, SettingsForm> test, SettingsForm.Surroundings? around = null) => WindowThread.Run(() =>
    {
        using var german = Localized.Use(InterfaceLanguage.German);
        WindowShotsTests.WithRuntime(runtime =>
        {
            runtime.Update(settings => settings.UserName = "Test");
            var form = new SettingsForm(runtime, page, around);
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
