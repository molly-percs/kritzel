using System.Text.Json.Nodes;
using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class AppSettingsStoreTests
{
    private const string Documents = @"C:\Users\Beta\Documents";

    [Fact]
    public void A_missing_file_means_defaults_and_is_not_written()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");

        var load = new AppSettingsStore(configPath, Documents).Load();

        Assert.Equal(Path.Combine(Documents, "kritzel"), load.Settings.RecordingsDirectory);
        Assert.True(load.Settings.AutoRecord.Enabled);
        Assert.Empty(load.Problems);
        Assert.False(File.Exists(configPath));
    }

    [Fact]
    public void An_unreadable_file_at_startup_means_conservative_settings_and_is_left_alone()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, "{ definitely not json");

        var load = new AppSettingsStore(configPath, Documents).Load();

        Assert.True(load.IsUnreadable);
        Assert.False(load.Settings.AutoRecord.Enabled);
        Assert.Equal("parakeet", load.Settings.Transcription.Engine);
        Assert.Equal("none", load.Settings.Summary.Backend);
        Assert.False(load.Settings.PrivateTalk.Enabled);
        Assert.Equal("none", load.Settings.PrivateTalk.Backend);
        Assert.False(load.Settings.Guest.Enabled);
        // Nothing leaves the computer for this one.
        Assert.True(load.Settings.Transcription.TellVoicesApart);
        Assert.Equal("{ definitely not json", File.ReadAllText(configPath));
        Assert.Single(Directory.GetFiles(temporary.Path));
    }

    [Fact]
    public void An_unreadable_file_later_keeps_the_settings_last_read()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, """{ "summary": { "backend": "ollama" } }""");
        var store = new AppSettingsStore(configPath, Documents);
        var good = store.Load().Settings;

        File.WriteAllText(configPath, """{ "summary": { "backend": "ollama" """);
        var load = store.Load(good);

        Assert.True(load.IsUnreadable);
        Assert.Equal("ollama", load.Settings.Summary.Backend);
        Assert.True(load.Settings.AutoRecord.Enabled);
    }

    [Fact]
    public void Saving_over_an_unreadable_file_is_refused()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, "{ broken");
        var store = new AppSettingsStore(configPath, Documents);

        Assert.Throws<ConfigUnreadableException>(() => store.Save(store.Defaults));
        Assert.Equal("{ broken", File.ReadAllText(configPath));
    }

    [Fact]
    public void A_value_of_the_wrong_kind_falls_back_to_its_default_and_is_reported()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, """{ "auto_record": { "enabled": "false", "start_delay_seconds": 5 }, "summary": { "backend": "olama" } }""");

        var load = new AppSettingsStore(configPath, Documents).Load();

        Assert.False(load.IsUnreadable);
        Assert.Equal(2, load.Problems.Count);
        Assert.True(load.Settings.AutoRecord.Enabled);
        Assert.Equal(5, load.Settings.AutoRecord.StartDelaySeconds);
        // A misspelt service means none, not whichever happens to be installed.
        Assert.Equal("none", load.Settings.Summary.Backend);
    }


    [Fact]
    public void The_bars_height_on_the_edge_is_a_share_from_0_to_1_and_anything_else_is_the_middle()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, """{ "dock": { "vertical_position": 0.25 } }""");
        var store = new AppSettingsStore(configPath, Documents);
        Assert.Equal(0.25, store.Load().Settings.Dock.VerticalPosition);

        File.WriteAllText(configPath, """{ "dock": { "vertical_position": 1.5 } }""");
        var load = store.Load();
        Assert.Single(load.Problems);
        Assert.Equal(0.5, load.Settings.Dock.VerticalPosition);
    }
    [Fact]
    public void Only_what_differs_from_the_defaults_is_written()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        var store = new AppSettingsStore(configPath, Documents);
        var settings = store.Defaults;
        settings.KeepAudio = true;
        settings.AutoRecord.StartDelaySeconds = 4;

        store.Save(settings);

        var written = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal(2, written.Count);
        Assert.True(written["keep_audio"]!.GetValue<bool>());
        Assert.Equal(4, written["auto_record"]!["start_delay_seconds"]!.GetValue<int>());
        var reread = store.Load().Settings;
        Assert.True(reread.KeepAudio);
        Assert.Equal(4, reread.AutoRecord.StartDelaySeconds);
        Assert.Equal(4, reread.AutoRecord.StopDelaySeconds);
    }

    [Theory]
    [InlineData("claude-cli")]
    [InlineData("auto")]
    public void A_summary_service_somebody_picked_stays_picked(string backend)
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        // As 1.0.0 wrote it, when summaries were on by default and only the service was in the file.
        File.WriteAllText(configPath, $$"""{ "summary": { "backend": "{{backend}}" } }""");
        var store = new AppSettingsStore(configPath, Documents);
        var settings = store.Load().Settings;
        Assert.True(settings.Summary.IsOn);

        store.Save(settings);
        Assert.Equal(backend, store.Load().Settings.Summary.Backend);
    }

    [Fact]
    public void Keys_nothing_reads_survive_a_save()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, """{ "from_a_newer_version": { "x": 1 } }""");
        var store = new AppSettingsStore(configPath, Documents);
        var settings = store.Load().Settings;

        settings.KeepAudio = true;
        store.Save(settings);

        Assert.Contains("from_a_newer_version", File.ReadAllText(configPath));
    }

    [Fact]
    public void A_file_from_1_2_0_loads_with_everything_new_at_its_default_and_keeps_all_its_keys()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        const string before = """
            { "recordings_dir": "D:\\Meetings", "keep_audio": true, "user_name": "Kim Muster", "on_stop": { "executable": "C:\\Tools\\sync.exe", "arguments": ["{session}"] },
              "auto_record": { "silence_stop_minutes": 5 }, "transcription": { "engine": "assemblyai", "language": "de" },
              "summary": { "backend": "claude-cli", "template": "Kurz.", "context_folders": ["D:\\Wissen"] },
              "speaker_names": { "backend": "ollama" }, "dock": { "edge": "left", "sounds": true }, "from_somewhere_else": { "x": 1 } }
            """;
        File.WriteAllText(configPath, before);
        var store = new AppSettingsStore(configPath, Documents);

        var load = store.Load();

        Assert.Empty(load.Problems);
        var settings = load.Settings;
        Assert.True(settings.Transcription.TellVoicesApart);
        Assert.False(settings.Dock.RememberButton);
        Assert.False(settings.Summary.MeetingTypes);
        Assert.False(settings.PrivateTalk.Enabled);
        Assert.Equal("summary", settings.PrivateTalk.Backend);
        Assert.False(settings.Guest.Enabled);
        Assert.Null(settings.Guest.Name);

        // Saved, the file says what it said before and nothing about what is new.
        store.Save(settings);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(before), JsonNode.Parse(File.ReadAllText(configPath))), File.ReadAllText(configPath));

        settings.PrivateTalk.Enabled = true;
        settings.Transcription.TellVoicesApart = false;
        store.Save(settings);
        var reread = store.Load().Settings;
        Assert.True(reread.PrivateTalk.Enabled);
        Assert.False(reread.Transcription.TellVoicesApart);
        Assert.Equal("assemblyai", reread.Transcription.Engine);
    }

    [Fact]
    public void Settings_no_window_shows_still_load_survive_a_save_and_report_a_wrong_kind()
    {
        using var temporary = new TemporaryDirectory();
        var configPath = Path.Combine(temporary.Path, "config.json");
        File.WriteAllText(configPath, """
            { "auto_record": { "start_delay_seconds": 9, "stop_delay_seconds": 20 },
              "dock": { "vertical_position": 0.2 },
              "speaker_names": { "backend": "none" },
              "on_stop": { "executable": "C:\\Tools\\sync.exe", "arguments": ["{session}"] } }
            """);
        var store = new AppSettingsStore(configPath, Documents);
        var load = store.Load();

        Assert.Empty(load.Problems);
        var settings = load.Settings;
        Assert.Equal(9, settings.AutoRecord.StartDelaySeconds);
        Assert.Equal(20, settings.AutoRecord.StopDelaySeconds);
        Assert.Equal(0.2, settings.Dock.VerticalPosition);
        Assert.Equal("none", settings.SpeakerNames.Backend);
        Assert.Equal(@"C:\Tools\sync.exe", settings.OnStop!.Executable);

        // A change made in a window keeps every value only the file sets.
        settings.KeepAudio = true;
        store.Save(settings);
        var reread = store.Load().Settings;
        Assert.Equal(9, reread.AutoRecord.StartDelaySeconds);
        Assert.Equal(@"C:\Tools\sync.exe", reread.OnStop!.Executable);

        File.WriteAllText(configPath, """{ "auto_record": { "stop_delay_seconds": "long" }, "on_stop": "sync.exe" }""");
        var wrong = store.Load();
        Assert.Equal(2, wrong.Problems.Count);
        Assert.Equal(4, wrong.Settings.AutoRecord.StopDelaySeconds);
        Assert.Null(wrong.Settings.OnStop);
    }

    [Fact]
    public void Clearing_a_value_by_path_restores_its_default()
    {
        var settings = AppSettings.CreateDefault(Documents);
        settings.AutoRecord.StopDelaySeconds = 99;

        var cleared = SettingsDocument.With(settings, "auto_record.stop_delay_seconds", null, Documents);
        var set = SettingsDocument.With(settings, "summary.language", JsonValue.Create("ru"), Documents);

        Assert.Equal(4, cleared.AutoRecord.StopDelaySeconds);
        Assert.Equal("ru", set.Summary.Language);
        Assert.Equal(99, set.AutoRecord.StopDelaySeconds);
    }
}
