using System.Text.Json.Nodes;
using Kritzel.Core.Configuration;
using Kritzel.Core.Localization;

namespace Kritzel.Core.Tests;

public sealed class SettingsSchemaTests
{
    private static IEnumerable<string> Leaves(JsonObject node, string prefix = "")
    {
        foreach (var (key, value) in node)
        {
            var path = prefix.Length == 0 ? key : $"{prefix}.{key}";
            if (value is JsonObject nested && path != "on_stop")
                foreach (var leaf in Leaves(nested, path)) yield return leaf;
            else yield return path;
        }
    }

    [Fact]
    public void Every_setting_kritzel_reads_is_described_in_the_schema()
    {
        var settings = AppSettings.CreateDefault("C:\\Docs");
        settings.OnStop = new CommandHook { Executable = "x" };
        settings.Transcription.Language = "ru";
        settings.Transcription.AssemblyAi.SpeechModel = "m";
        settings.Summary.Language = "ru";
        settings.Summary.Template = "t";
        settings.Summary.Model = "m";
        settings.Summary.OpenAiCompatible = true;
        settings.SpeakerNames.Model = "m";
        settings.UserName = "me";
        settings.Export.Folder = "C:\\Team";
        settings.Export.OneNoteSection = "Notebook › Section";
        settings.Export.SummaryFolder = @"C:\Team\Summaries";

        var described =SettingsSchema.Entries.Select(entry => entry.Path).ToHashSet();
        var missing = Leaves(SettingsDocument.ToNode(settings)).Where(path => !described.Contains(path)).ToArray();

        Assert.Empty(missing);
    }

    [Fact]
    public void Every_schema_path_is_a_real_setting()
    {
        var settings = AppSettings.CreateDefault("C:\\Docs");
        settings.OnStop = new CommandHook { Executable = "x" };
        settings.Transcription.Language = "ru";
        settings.Transcription.AssemblyAi.SpeechModel = "m";
        settings.Summary.Language = "ru";
        settings.Summary.Template = "t";
        settings.Summary.Model = "m";
        settings.Summary.OpenAiCompatible = true;
        settings.SpeakerNames.Model = "m";
        settings.UserName = "me";
        settings.Export.Folder = "C:\\Team";
        settings.Export.OneNoteSection = "Notebook › Section";
        settings.Export.SummaryFolder = @"C:\Team\Summaries";
        var node = SettingsDocument.ToNode(settings);

        foreach (var entry in SettingsSchema.Entries)
            Assert.True(SettingsDocument.Get(node, entry.Path) is not null, entry.Path);
    }

    [Fact]
    public void Every_choice_default_is_one_of_its_options()
    {
        foreach (var entry in SettingsSchema.Entries.Where(entry => entry.Kind == SettingKind.Choice))
        {
            var value = SettingsSchema.DefaultFor(entry.Path, "C:\\Docs")!.GetValue<string>();
            Assert.Contains(value, entry.Options!);
        }
    }

    [Fact]
    public void Every_number_setting_offers_presets_with_its_default_among_them()
    {
        foreach (var entry in SettingsSchema.Entries.Where(entry => entry.Kind == SettingKind.Number))
        {
            Assert.NotNull(entry.Presets);
            var fallback = SettingsSchema.DefaultFor(entry.Path, "C:\\Docs")!.ToString();
            Assert.Contains(entry.Presets!, preset => preset.Value == fallback);
        }
    }

    [Fact]
    public void Every_choice_is_offered_by_name_not_by_its_stored_value()
    {
        foreach (var entry in SettingsSchema.Entries.Where(entry => entry.Kind == SettingKind.Choice))
        {
            Assert.NotNull(entry.Presets);
            Assert.Equal(entry.Options!, entry.Presets!.Select(preset => preset.Value));
        }
        using var german = Localized.Use(InterfaceLanguage.German);
        var (items, selected) = SettingsSchema.Menu(SettingsSchema.Find("summary.backend")!, JsonValue.Create("claude-cli"), "C:\\Docs");
        Assert.Equal("Claude Code (Abo)", items[selected].Label);
        Assert.Equal("Automatisch (Standard)", items[0].Label);
    }

    [Fact]
    public void A_value_from_the_file_that_is_no_preset_stays_selectable()
    {
        using var german = Localized.Use(InterfaceLanguage.German);
        var entry = SettingsSchema.Find("auto_record.start_delay_seconds")!;
        var (items, selected) = SettingsSchema.Menu(entry, JsonValue.Create(4), "C:\\Docs");
        Assert.Equal("Eigener Wert: 4 Sekunden", items[selected].Label);
        Assert.Equal(4, items[selected].Store!.GetValue<int>());
        // The default is written as nothing, so a better default later still arrives.
        Assert.Null(items.Single(item => item.Value == "3").Store);
        Assert.Equal(10, items.Single(item => item.Value == "10").Store!.GetValue<int>());
    }

    [Fact]
    public void An_unset_claude_model_reads_as_opus_5_5_and_choosing_it_stores_nothing()
    {
        var (items, selected) = SettingsSchema.Menu(SettingsSchema.Find("summary.model")!, null, "C:\\Docs");
        Assert.Equal("claude-sonnet-5-5", items[selected].Value);
        Assert.Null(items[selected].Store);
        Assert.Equal(SummarySettings.ClaudeModels, items.Select(item => item.Value));
        var (efforts, effort) = SettingsSchema.Menu(SettingsSchema.Find("summary.effort")!, JsonValue.Create("medium"), "C:\\Docs");
        Assert.Equal(["low", "medium", "high", "xhigh", "max"], efforts.Select(item => item.Value));
        Assert.Equal("medium", efforts[effort].Value);
    }

    [Fact]
    public void Every_longer_explanation_is_two_to_four_plain_sentences_in_both_languages()
    {
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        {
            using var scope = Localized.Use(language);
            var explained = SettingsSchema.Entries.Where(entry => entry.Details is not null).ToArray();
            Assert.Contains(explained, entry => entry.Path == "summary.effort");
            foreach (var entry in explained)
            {
                var sentences = entry.Details!.Split(". ", StringSplitOptions.RemoveEmptyEntries).Length;
                Assert.InRange(sentences, 2, 4);
                Assert.DoesNotContain("—", entry.Details);
                Assert.DoesNotContain(" - ", entry.Details);
            }
        }
    }

    [Fact]
    public void The_advanced_list_leaves_out_what_the_forms_ask_and_what_only_the_file_sets()
    {
        var advanced = SettingsSchema.AdvancedSections.SelectMany(section => section.Entries).ToArray();
        Assert.DoesNotContain(advanced, entry => entry.AskedInSetup);
        Assert.DoesNotContain(advanced, entry => entry.Place != SettingPlace.Advanced);
        Assert.Contains(advanced, entry => entry.Path == "auto_record.min_duration_seconds");
        Assert.DoesNotContain(advanced, entry => entry.Path == "auto_record.stop_delay_seconds");
        Assert.DoesNotContain(advanced, entry => entry.Path == "on_stop");
        Assert.DoesNotContain(SettingsSchema.AdvancedSections, section => section.Entries.Count == 0);
        Assert.Equal(["recording", "transcription", "program"], SettingsSchema.AdvancedSections.Select(section => section.Id));
        Assert.Equal(["summary", "context", "names"], SettingsSchema.NotesSections.Select(section => section.Id));
    }

    [Fact]
    public void Every_setting_has_exactly_one_place()
    {
        var places = SettingsSchema.Entries.ToDictionary(entry => entry.Path, entry =>
            (entry.AskedInSetup ? 1 : 0)
            + SettingsSchema.AdvancedSections.SelectMany(section => section.Entries).Count(listed => listed.Path == entry.Path)
            + SettingsSchema.NotesSections.SelectMany(section => section.Entries).Count(listed => listed.Path == entry.Path)
            + SettingsSchema.FileOnlyEntries.Count(listed => listed.Path == entry.Path));
        Assert.All(places, place => Assert.True(place.Value == 1, $"{place.Key} has {place.Value} places"));
        Assert.Equal(SettingsSchema.Entries.Count(), SettingsSchema.Entries.Select(entry => entry.Path).Distinct().Count());
        // A hand-built form that draws a setting does not leave it to the file too.
        Assert.DoesNotContain(SettingsSchema.Entries, entry => entry.AskedInSetup && entry.Place == SettingPlace.FileOnly);
        Assert.Equal(
            ["analytics", "auto_record.ignore_apps", "auto_record.mic_activity", "auto_record.start_delay_seconds", "auto_record.stop_delay_seconds",
             "dock.edge", "dock.vertical_position", "on_stop", "speaker_names.backend", "speaker_names.model",
             "transcript_echo_filter", "transcription.assemblyai.speech_model", "transcription.openai.model"],
            SettingsSchema.FileOnlyEntries.Select(entry => entry.Path).Order());
    }

    [Fact]
    public void Every_help_line_on_screen_is_one_plain_sentence()
    {
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        {
            using var scope = Localized.Use(language);
            foreach (var entry in SettingsSchema.Entries.Where(entry => entry.Place != SettingPlace.FileOnly))
            {
                foreach (var separator in new[] { ".", "·", ";" })
                    Assert.False(entry.Help.Contains(separator, StringComparison.Ordinal), $"{entry.Path}: '{entry.Help}' contains '{separator}'");
                if (language != InterfaceLanguage.German) continue;
                foreach (var word in new[] { " aber ", " nicht " })
                    Assert.False((" " + entry.Help + " ").Contains(word, StringComparison.OrdinalIgnoreCase), $"{entry.Path}: '{entry.Help}' says '{word.Trim()}'");
            }
        }
    }

    [Fact]
    public void The_bar_at_the_screen_edge_is_set_on_the_advanced_tab_hidden_from_sharing_and_silent()
    {
        var advanced = SettingsSchema.AdvancedSections.SelectMany(section => section.Entries).ToDictionary(entry => entry.Path);
        Assert.Equal(SettingKind.Toggle, advanced["dock.hide_from_screen_share"].Kind);
        // The sounds switch moved to the setup form, where people looked for it.
        Assert.Equal(SettingKind.Toggle, SettingsSchema.Find("dock.sounds")!.Kind);
        Assert.True(SettingsSchema.Find("dock.sounds")!.AskedInSetup);
        Assert.False(advanced.ContainsKey("dock.sounds"));
        Assert.True(SettingsSchema.DefaultFor("dock.hide_from_screen_share", "C:\\Docs")!.GetValue<bool>());
        Assert.False(SettingsSchema.DefaultFor("dock.sounds", "C:\\Docs")!.GetValue<bool>());
        using var german = Localized.Use(InterfaceLanguage.German);
        Assert.Equal("an", SettingsSchema.DescribeDefault(SettingsSchema.Find("dock.hide_from_screen_share")!, "C:\\Docs"));
        Assert.Equal("aus", SettingsSchema.DescribeDefault(SettingsSchema.Find("dock.sounds")!, "C:\\Docs"));
        // Placed by dragging the bar; the number is the file's alone.
        Assert.Equal(SettingKind.Fraction, SettingsSchema.Find("dock.vertical_position")!.Kind);
        Assert.Equal(SettingPlace.FileOnly, SettingsSchema.Find("dock.vertical_position")!.Place);
        Assert.False(advanced.ContainsKey("dock.vertical_position"));
        Assert.Equal(0.5, SettingsSchema.DefaultFor("dock.vertical_position", "C:\\Docs")!.GetValue<double>());
        Assert.Equal("die Mitte", SettingsSchema.DescribeDefault(SettingsSchema.Find("dock.vertical_position")!, "C:\\Docs"));
        Assert.False(SettingsSchema.Find("dock.vertical_position")!.Help.EndsWith('.'));
        Assert.Equal(SettingKind.Toggle, SettingsSchema.Find("dock.always_visible")!.Kind);
        Assert.True(SettingsSchema.Find("dock.always_visible")!.AskedInSetup);
        Assert.False(advanced.ContainsKey("dock.always_visible"));
        Assert.True(SettingsSchema.DefaultFor("dock.always_visible", "C:\\Docs")!.GetValue<bool>());
        Assert.Equal("an", SettingsSchema.DescribeDefault(SettingsSchema.Find("dock.always_visible")!, "C:\\Docs"));
    }

    [Fact]
    public void Performance_mode_is_an_advanced_toggle_that_is_off_and_explains_itself()
    {
        var entry = SettingsSchema.AdvancedSections.SelectMany(section => section.Entries).Single(entry => entry.Path == "transcription.performance_mode");
        Assert.Equal(SettingKind.Toggle, entry.Kind);
        Assert.False(SettingsSchema.DefaultFor(entry.Path, "C:\\Docs")!.GetValue<bool>());
        Assert.False(AppSettings.CreateDefault("C:\\Docs").Transcription.PerformanceMode);
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        {
            using var scope = Localized.Use(language);
            var described = SettingsSchema.Find(entry.Path)!;
            Assert.False(described.Help.EndsWith('.'));
            Assert.False(string.IsNullOrWhiteSpace(described.Details));
        }
        using var german = Localized.Use(InterfaceLanguage.German);
        Assert.Equal("Leistungsmodus", SettingsSchema.Find(entry.Path)!.Label);
    }

    [Fact]
    public void Both_languages_say_something_for_every_entry()
    {
        foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.German })
        {
            using var scope = Localized.Use(language);
            foreach (var entry in SettingsSchema.Entries)
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Label), entry.Path);
                Assert.False(string.IsNullOrWhiteSpace(entry.Help), entry.Path);
            }
        }
    }

    [Theory]
    [InlineData(null, "de-DE", InterfaceLanguage.German)]
    [InlineData(null, "de-AT", InterfaceLanguage.German)]
    [InlineData("auto", "pl-PL", InterfaceLanguage.English)]
    [InlineData("auto", "de-CH", InterfaceLanguage.German)]
    [InlineData("en", "de-DE", InterfaceLanguage.English)]
    [InlineData("de", "en-US", InterfaceLanguage.German)]
    [InlineData("DE", "fr-FR", InterfaceLanguage.German)]
    // An old config's Russian, or anything else not spoken, is no choice: Windows decides.
    [InlineData("ru", "en-US", InterfaceLanguage.English)]
    [InlineData("ru", "de-DE", InterfaceLanguage.German)]
    [InlineData("fr", "ru-RU", InterfaceLanguage.English)]
    public void Interface_language_follows_the_config_then_windows(string? configured, string system, InterfaceLanguage expected)
    {
        Assert.Equal(expected, Localized.Choose(configured, system));
    }
}
