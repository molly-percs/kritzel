using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class CallStartChoiceTests
{
    [Theory]
    [InlineData(true, true, true, CallStartChoice.AskThenRecord)]
    [InlineData(true, true, false, CallStartChoice.AskAndWait)]
    [InlineData(true, false, true, CallStartChoice.RecordAtOnce)]
    [InlineData(true, false, false, CallStartChoice.RecordAtOnce)]
    [InlineData(false, true, true, CallStartChoice.Never)]
    public void The_three_switches_read_as_one_choice(bool enabled, bool ask, bool startIfUnanswered, CallStartChoice expected)
    {
        var settings = new AppSettings();
        settings.AutoRecord.Enabled = enabled;
        settings.MeetingPrompts.AskBeforeRecording = ask;
        settings.MeetingPrompts.StartIfUnanswered = startIfUnanswered;
        Assert.Equal(expected, CallStart.Read(settings));
    }

    [Fact]
    public void The_default_is_to_ask_and_record_without_an_answer() =>
        Assert.Equal(CallStartChoice.AskThenRecord, CallStart.Read(new AppSettings()));

    [Fact]
    public void Every_choice_survives_being_written_and_read_back()
    {
        foreach (var choice in Enum.GetValues<CallStartChoice>())
        {
            var settings = new AppSettings();
            choice.ApplyTo(settings);
            Assert.Equal(choice, CallStart.Read(settings));
        }
    }

    [Fact]
    public void Turning_recording_off_and_on_again_returns_to_the_choice_before()
    {
        var settings = new AppSettings();
        CallStartChoice.AskAndWait.ApplyTo(settings);
        CallStartChoice.Never.ApplyTo(settings);
        Assert.Equal(CallStartChoice.Never, CallStart.Read(settings));
        settings.AutoRecord.Enabled = true;
        Assert.Equal(CallStartChoice.AskAndWait, CallStart.Read(settings));
    }
}
