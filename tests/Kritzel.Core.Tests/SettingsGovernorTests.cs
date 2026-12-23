using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class SettingsGovernorTests
{
    [Fact]
    public void Every_governing_switch_is_a_described_toggle()
    {
        foreach (var entry in SettingsSchema.Entries)
        {
            if (SettingsSchema.Governor(entry.Path) is not { } governor) continue;
            var parent = SettingsSchema.Find(governor);
            Assert.True(parent is { Kind: SettingKind.Toggle }, $"{entry.Path} is governed by {governor}, which is no toggle");
            Assert.NotEqual(entry.Path, governor);
        }
    }

    [Theory]
    [InlineData("auto_record.stop_delay_seconds", "auto_record.enabled")]
    [InlineData("summary.model", "summary.enabled")]
    [InlineData("meeting_prompts.start_if_unanswered", "meeting_prompts.ask_before_recording")]
    [InlineData("meeting_prompts.ask_before_recording", "auto_record.enabled")]
    [InlineData("auto_record.max_duration_minutes", null)]
    [InlineData("transcription.performance_mode", "transcription.enabled")]
    [InlineData("summary.enabled", null)]
    [InlineData("dock.sounds", null)]
    public void Settings_follow_the_switch_they_only_matter_under(string path, string? governor) =>
        Assert.Equal(governor, SettingsSchema.Governor(path));
}
