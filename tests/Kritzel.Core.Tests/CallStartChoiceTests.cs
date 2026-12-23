using Kritzel.Core.Configuration;

namespace Kritzel.Core.Tests;

public sealed class CallStartChoiceTests
{
    [Theory]
    [InlineData(true, true, CallStartChoice.AskThenRecord)]
    [InlineData(true, false, CallStartChoice.AskAndWait)]
    [InlineData(false, true, CallStartChoice.RecordAtOnce)]
    [InlineData(false, false, CallStartChoice.RecordAtOnce)]
    public void The_two_prompt_switches_read_as_one_of_three_choices(bool ask, bool startIfUnanswered, CallStartChoice expected)
    {
        var prompts = new MeetingPromptSettings { AskBeforeRecording = ask, StartIfUnanswered = startIfUnanswered };
        Assert.Equal(expected, CallStart.Read(prompts));
    }

    [Fact]
    public void The_default_is_to_ask_and_record_without_an_answer()
    {
        Assert.Equal(CallStartChoice.AskThenRecord, CallStart.Read(new MeetingPromptSettings()));
        Assert.Equal(CallStartChoice.AskThenRecord, CallStart.All[0]);
    }

    [Fact]
    public void Every_choice_survives_being_written_and_read_back()
    {
        foreach (var choice in CallStart.All)
        {
            var prompts = new MeetingPromptSettings();
            choice.ApplyTo(prompts);
            Assert.Equal(choice, CallStart.Read(prompts));
        }
    }

    [Fact]
    public void Recording_at_once_keeps_what_an_unanswered_question_did_before()
    {
        var prompts = new MeetingPromptSettings { StartIfUnanswered = false };
        CallStartChoice.RecordAtOnce.ApplyTo(prompts);
        Assert.False(prompts.AskBeforeRecording);
        Assert.False(prompts.StartIfUnanswered);
        CallStartChoice.AskThenRecord.ApplyTo(prompts);
        Assert.True(prompts.StartIfUnanswered);
    }
}

public sealed class AutoRecordSwitchTests
{
    [Fact]
    public void Switching_on_repairs_a_microphone_watch_turned_off_in_the_file()
    {
        var auto = new AutoRecordSettings { Enabled = false, MicrophoneActivity = false };
        Assert.False(auto.Active);
        auto.Switch(true);
        Assert.True(auto.Enabled);
        Assert.True(auto.MicrophoneActivity);
        Assert.True(auto.Active);
    }

    [Fact]
    public void Switching_off_leaves_the_microphone_watch_alone_and_an_old_file_reads_as_off()
    {
        var auto = new AutoRecordSettings();
        auto.Switch(false);
        Assert.False(auto.Active);
        Assert.True(auto.MicrophoneActivity);
        Assert.False(new AutoRecordSettings { MicrophoneActivity = false }.Active);
    }
}
