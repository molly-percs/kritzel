using System.Text.Json;
using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void Windows_defaults_keep_the_product_contract_without_the_macos_calendar_setting()
    {
        var settings = AppSettings.CreateDefault(@"C:\Users\Samat\Documents");

        Assert.Equal(Path.Combine(@"C:\Users\Samat\Documents", "kritzel Aufnahmen"), settings.RecordingsDirectory);
        Assert.Equal("summary", settings.SpeakerNames.Backend);
        Assert.True(settings.AutoRecord.Enabled);
        Assert.True(settings.AutoRecord.MicrophoneActivity);
        Assert.Contains("Zoom.exe", settings.AutoRecord.CallProcesses);
        // Parakeet on this computer: a fresh install uploads nothing until a cloud engine is picked.
        Assert.Equal("parakeet", settings.Transcription.Engine);
        Assert.Equal("parakeet", settings.Transcription.LocalEngine);
        Assert.True(settings.Summary.Enabled);
        // kritzel sends no statistics; the switch is off even where it has no effect.
        Assert.False(settings.Analytics);

        // macOS's top-level "calendar" means the system calendar and its
        // participants; a config file shared between the two must not have
        // Windows read it as something else. The Outlook calendar is a setting
        // of its own, under the prompts that use it.
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
        Assert.False(json.RootElement.TryGetProperty("calendar", out _));
        Assert.True(json.RootElement.GetProperty("meeting_prompts").GetProperty("outlook_calendar").GetBoolean());
        // The bar stays out of shared screens and makes no sound unless asked to.
        Assert.True(json.RootElement.GetProperty("dock").GetProperty("hide_from_screen_share").GetBoolean());
        Assert.False(json.RootElement.GetProperty("dock").GetProperty("sounds").GetBoolean());
    }

    [Fact]
    public void Existing_shared_setting_names_deserialize_and_unknown_fields_are_ignored()
    {
        const string json = """
            {
              "recordings_dir": "D:\\Meetings",
              "keep_audio": true,
              "calendar": true,
              "auto_record": {
                "enabled": false,
                "start_delay_seconds": 7,
                "apps": ["custom-call.exe"]
              },
              "transcription": { "engine": "openai", "language": "ru" },
              "summary": { "enabled": false, "backend": "ollama" }
            }
            """;

        var settings = JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions)!;

        Assert.Equal(@"D:\Meetings", settings.RecordingsDirectory);
        Assert.True(settings.KeepAudio);
        Assert.False(settings.AutoRecord.Enabled);
        Assert.Equal(7, settings.AutoRecord.StartDelaySeconds);
        Assert.Equal(["custom-call.exe"], settings.AutoRecord.CallProcesses);
        Assert.Equal("openai", settings.Transcription.Engine);
        Assert.Equal("ru", settings.Transcription.Language);
        Assert.False(settings.Summary.Enabled);
        Assert.Equal("ollama", settings.Summary.Backend);
    }
}
