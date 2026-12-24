using Kritzel.Core.Localization;
using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class PrivateTalkStatusTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly PrivateTalkTime[] Three = [new(1, 0, 1_000), new(2, 5_000, 6_000), new(3, 8_000, 9_000)];
    private readonly TemporaryDirectory temp = new();

    public void Dispose() => temp.Dispose();

    private PrivateTalkStatus? Status => PrivateTalkStatus.Read(temp.Path);

    private void Mark(string name, string text = "") => File.WriteAllText(Path.Combine(temp.Path, name), text);

    private void Record(params PrivateTalkTime[] passages) => PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, passages, []));

    [Fact]
    public void A_meeting_nobody_checked_says_nothing()
    {
        Assert.Null(Status);
        Mark(PrivateTalkFiles.Off, PrivateTalkStatus.KeptReason);
        Assert.Null(Status);
    }

    [Fact]
    public void What_was_removed_is_counted_and_what_came_back_is_not()
    {
        Record(Three);
        Assert.Equal("3 private passages removed. Private talk can be missed, read the transcript before passing it on", Status!.Text);
        PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, Three, [1, 3]));
        Assert.Equal("1 private passage removed. Private talk can be missed, read the transcript before passing it on", Status!.Text);
        PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, Three, [1, 2, 3]));
        Assert.Equal("Private talk brought back", Status!.Text);
        Record();
        Assert.Equal("Checked for private talk, nothing removed. Private talk can be missed, read the transcript before passing it on", Status!.Text);
        Assert.False(Status.HoldsBack);
    }

    [Fact]
    public void It_says_what_a_cut_could_not_reach()
    {
        PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, Three, [], Filed: true));
        Assert.Equal("3 private passages removed. Copies already filed stay as they are. Private talk can be missed, read the transcript before passing it on", Status!.Text);
        PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, Three, [], Filed: true, OldSummary: true));
        Assert.Equal("3 private passages removed. The summary is older and may still contain them. Private talk can be missed, read the transcript before passing it on", Status!.Text);
    }

    /// <summary>The rule above all others: no line claims that it is gone while a step is open.</summary>
    [Theory]
    [InlineData(PrivateTalkFiles.Deferred, "claude did not answer", PrivateTalkState.Open, "Private talk is still in this transcript: claude did not answer")]
    [InlineData(PrivateTalkFiles.Failed, "", PrivateTalkState.Open, "Private talk is still in this transcript: not checked yet")]
    [InlineData(PrivateTalkFiles.Requested, "", PrivateTalkState.Open, "Private talk is still in this transcript: not checked yet")]
    [InlineData(PrivateTalkFiles.Question, "broken", PrivateTalkState.Asked, "Much of this meeting looks private")]
    [InlineData(PrivateTalkFiles.Off, PrivateTalkStatus.NoServiceReason, PrivateTalkState.NoService, "Private talk was not removed, no language model is chosen")]
    public void An_open_step_goes_before_what_was_removed_earlier(string marker, string text, PrivateTalkState state, string line)
    {
        Record(Three);
        Mark(marker, text);
        Assert.Equal(state, Status!.State);
        Assert.Equal(line, Status.Text);
        Assert.Equal(state != PrivateTalkState.NoService, Status.HoldsBack);
        Assert.DoesNotContain("passages removed", Status.Text);
    }

    [Fact]
    public void The_question_says_how_much_it_is()
    {
        PrivateTalkFiles.WriteQuestion(temp.Path, new PrivateTalkQuestion(0.52, "hash", [new(1, 2, 0, 1_000)]));
        Assert.Equal("52 % of this meeting looks private", Status!.Text);
        using var german = Localized.Use(InterfaceLanguage.German);
        Assert.Equal("52 % dieses Meetings wirken privat", Status.Text);
    }

    [Fact]
    public void A_cut_under_way_is_not_called_done()
    {
        PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, Three, [], Pending: new([1, 2, 3])));
        Assert.Equal("Removing private talk is not finished yet", Status!.Text);
        Assert.True(Status.HoldsBack);
    }

    [Fact]
    public void Sound_that_is_not_silent_is_said_and_holds_nothing_back()
    {
        PrivateTalkFiles.Write(temp.Path, new PrivateTalkRecord(Now, Three, [], Pending: new([1, 2, 3], OnlySound: true)));
        Assert.Equal("The private parts are still in the kept sound", Status!.Text);
        Mark(PrivateTalkFiles.Deferred, "Private passages were cut from the transcript, but are still in the kept sound: locked");
        Assert.Equal("Private passages were cut from the transcript, but are still in the kept sound: locked", Status!.Text);
        Assert.False(Status.HoldsBack);
    }

    [Fact]
    public void A_later_transcript_that_was_kept_as_it_is_was_not_checked()
    {
        Record();
        Mark(PrivateTalkFiles.Off, PrivateTalkStatus.KeptReason);
        Assert.Null(Status);
        // What was cut from the sound before is still missing.
        Record(Three);
        Assert.Equal(PrivateTalkState.Removed, Status!.State);
    }

    [Fact]
    public async Task The_list_of_recordings_carries_it()
    {
        Mark("meta.json", "{\"title\":\"Weekly\",\"started_at\":\"2026-12-24T12:00:00Z\"}");
        Assert.Null((await SessionInventory.ReadAsync(temp.Path)).PrivateTalk);
        Record(Three);
        Assert.Equal(3, (await SessionInventory.ReadAsync(temp.Path)).PrivateTalk!.Count);
    }
}
