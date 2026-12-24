using System.Text.Json;
using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void Windows_defaults_keep_the_product_contract()
    {
        var settings = AppSettings.CreateDefault(@"C:\Users\Tester\Documents");

        Assert.Equal(Path.Combine(@"C:\Users\Tester\Documents", "kritzel"), settings.RecordingsDirectory);
        Assert.Equal("summary", settings.SpeakerNames.Backend);
        Assert.True(settings.AutoRecord.Enabled);
        Assert.Contains("Zoom.exe", settings.AutoRecord.CallProcesses);
        // Parakeet on this computer: a fresh install uploads nothing until a cloud engine is picked.
        Assert.Equal("parakeet", settings.Transcription.Engine);
        Assert.True(settings.LiveTranscription.Enabled);
        // Nor does its transcript reach a language model until a service is picked.
        Assert.False(settings.Summary.IsOn);
        // Voices are told apart on this computer. Everything else that came with 1.3.0 waits to be switched on.
        Assert.True(settings.Transcription.TellVoicesApart);
        Assert.False(settings.Dock.RememberButton);
        Assert.False(settings.Summary.MeetingTypes);
        Assert.False(settings.PrivateTalk.Enabled);
        Assert.Equal("summary", settings.PrivateTalk.Backend);
        Assert.False(settings.Guest.Enabled);
        Assert.Null(settings.Guest.Name);
        // No folder is chosen for anybody: copies go nowhere until somebody picks one.
        Assert.Null(settings.Export.Folder);
        Assert.Null(settings.Export.SummaryFolder);
        Assert.Empty(settings.Summary.ContextFolders);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(settings, AppSettings.JsonOptions));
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
