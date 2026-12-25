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
        settings.Summary.OpenAiModel = settings.Summary.OpenAiEffort = settings.Summary.CodexModel = settings.Summary.CodexEffort = "m";
        settings.Summary.GeminiModel = settings.Summary.GeminiEffort = settings.Summary.GeminiApiModel = settings.Summary.GeminiApiEffort = "m";
        settings.Summary.ServerModel = settings.Summary.Server = "m";
        settings.SpeakerNames.Model = "m";
        settings.UserName = "me";
        settings.Guest.Name = "Notes";
        settings.Export.Folder = "C:\\Team";
        settings.Export.OneNoteSection = "Notebook › Section";
        settings.Export.SummaryFolder = @"C:\Team\Summaries";

        var described = SettingsSchema.Entries.Select(entry => entry.Path).ToHashSet();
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
        settings.Summary.OpenAiModel = settings.Summary.OpenAiEffort = settings.Summary.CodexModel = settings.Summary.CodexEffort = "m";
        settings.Summary.GeminiModel = settings.Summary.GeminiEffort = settings.Summary.GeminiApiModel = settings.Summary.GeminiApiEffort = "m";
        settings.Summary.ServerModel = settings.Summary.Server = "m";
        settings.SpeakerNames.Model = "m";
        settings.UserName = "me";
        settings.Guest.Name = "Notes";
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
    public void An_unset_claude_model_reads_as_the_default_and_choosing_it_stores_nothing()
    {
        var (items, selected) = SettingsSchema.Menu(SettingsSchema.Find("summary.model")!, null, "C:\\Docs");
        Assert.Equal(SummarySettings.DefaultAnthropicModel, items[selected].Value);
        Assert.Null(items[selected].Store);
        Assert.Equal(SummarySettings.ClaudeModels, items.Select(item => item.Value));
    }

    [Fact]
    public void A_value_from_the_file_that_is_not_offered_stays_selectable()
    {
        using var german = Localized.Use(InterfaceLanguage.German);
        var (items, selected) = SettingsSchema.Menu(SettingsSchema.Find("summary.language")!, JsonValue.Create("Italian"), "C:\\Docs");
        Assert.Equal("Benutzerdefiniert: Italian", items[selected].Label);
        Assert.Equal("Italian", items[selected].Store!.GetValue<string>());
        // The default is written as nothing, so a better default later still arrives.
        Assert.Equal("Wie im Meeting (Standard)", items[0].Label);
        Assert.Null(items[0].Store);
    }

    [Fact]
    public void Every_setting_is_described_once() =>
        Assert.Equal(SettingsSchema.Entries.Count, SettingsSchema.Entries.Select(entry => entry.Path).Distinct().Count());

    [Fact]
    public void What_the_window_says_is_short_and_said_in_both_languages()
    {
        var english = Words(InterfaceLanguage.English);
        var german = Words(InterfaceLanguage.German);
        Assert.Equal(english.Keys, german.Keys);
        // The settings window is for people, not for every key in the file.
        Assert.InRange(german.Count, 10, 32);
        foreach (var (path, (label, _)) in english.Concat(german)) Assert.False(string.IsNullOrWhiteSpace(label), path);
        foreach (var (path, help) in Hints(english).Concat(Hints(german)))
        {
            // A hint says what holds now, and there is another one for the other state.
            foreach (var state in new[] { "On:", "Off:", "An:", "Aus:" }) Assert.False(help.StartsWith(state, StringComparison.OrdinalIgnoreCase), $"{path}: '{help}'");
            foreach (var separator in new[] { ".", "·", ";", "—", "," })
                Assert.False(help.Contains(separator, StringComparison.Ordinal), $"{path}: '{help}' contains '{separator}'");
        }
        foreach (var (path, help) in Hints(german))
            foreach (var word in new[] { " aber ", " nicht " })
                Assert.False($" {help} ".Contains(word, StringComparison.OrdinalIgnoreCase), $"{path}: '{help}' says '{word.Trim()}'");
    }

    [Fact]
    public void Only_a_switch_has_a_hint_for_each_of_its_states() =>
        Assert.All(SettingsSchema.Entries.Where(entry => entry.HelpOff is not null), entry =>
        {
            Assert.Equal(SettingKind.Toggle, entry.Kind);
            Assert.NotNull(entry.Help);
            Assert.NotEqual(entry.Help, entry.HelpOff);
        });

    private static IEnumerable<(string Path, string Help)> Hints(Dictionary<string, (string Label, string?[] Help)> words) =>
        words.SelectMany(entry => entry.Value.Help.OfType<string>().Select(help => (entry.Key, help)));

    private static Dictionary<string, (string Label, string?[] Help)> Words(InterfaceLanguage language)
    {
        using var scope = Localized.Use(language);
        return SettingsSchema.Entries.Where(entry => entry.Label is not null).ToDictionary(entry => entry.Path, entry => (entry.Label!, new[] { entry.Help, entry.HelpOff }));
    }

    [Theory]
    [InlineData(null, "de-DE", InterfaceLanguage.English)]
    [InlineData("auto", "pl-PL", InterfaceLanguage.English)]
    [InlineData("auto", "de-CH", InterfaceLanguage.German)]
    [InlineData("en", "de-DE", InterfaceLanguage.English)]
    [InlineData("de", "en-US", InterfaceLanguage.German)]
    [InlineData("DE", "fr-FR", InterfaceLanguage.German)]
    // An old config's Russian, or anything else not spoken, is English.
    [InlineData("ru", "en-US", InterfaceLanguage.English)]
    [InlineData("ru", "de-DE", InterfaceLanguage.English)]
    [InlineData("fr", "ru-RU", InterfaceLanguage.English)]
    public void The_interface_is_English_unless_the_config_says_otherwise(string? configured, string system, InterfaceLanguage expected)
    {
        Assert.Equal(expected, Localized.Choose(configured, system));
    }
}
