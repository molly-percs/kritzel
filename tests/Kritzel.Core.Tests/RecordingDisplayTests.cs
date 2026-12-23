using Kritzel.Core.Localization;
using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

public sealed class RecordingDisplayTests
{
    [Theory]
    [InlineData(InterfaceLanguage.German, "Bereit", "Aufnahme starten")]
    [InlineData(InterfaceLanguage.English, "Ready", "Start recording")]
    public void Ready_state_offers_start_and_disables_pause(InterfaceLanguage language, string heading, string action)
    {
        using var localized = Localized.Use(language);
        var display = RecordingDisplay.From(RecordingState.Ready, TimeSpan.Zero);

        Assert.Equal(heading, display.Heading);
        Assert.Equal(action, display.RecordAction);
        Assert.False(display.CanPause);
        Assert.Empty(display.Elapsed);
    }

    [Fact]
    public void Recording_state_shows_elapsed_time_and_stop_action()
    {
        var state = new RecordingState(true, false, DateTimeOffset.UtcNow, null, null, null);
        using var german = Localized.Use(InterfaceLanguage.German);

        var display = RecordingDisplay.From(state, TimeSpan.FromSeconds(754));

        Assert.Equal("Aufnahme läuft", display.Heading);
        Assert.Equal("12:34", display.Elapsed);
        Assert.Equal("Aufnahme stoppen", display.RecordAction);
        Assert.Equal("Pause", display.PauseAction);
        Assert.True(display.CanPause);
    }

    [Fact]
    public void Paused_state_keeps_stop_available_and_offers_resume()
    {
        var state = new RecordingState(true, true, DateTimeOffset.UtcNow, null, null, null);

        var display = RecordingDisplay.From(state, TimeSpan.FromHours(1) + TimeSpan.FromSeconds(5));

        Assert.Equal("Paused", display.Heading);
        Assert.Equal("1:00:05", display.Elapsed);
        Assert.Equal("Stop recording", display.RecordAction);
        Assert.Equal("Resume", display.PauseAction);
        Assert.True(display.CanPause);
    }
}
