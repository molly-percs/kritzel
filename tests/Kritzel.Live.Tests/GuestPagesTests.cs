using Kritzel.App.Guest;
using Kritzel.Core.Recording;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>Where the guest's window may go, and what it may take for a sign.</summary>
public sealed class GuestPagesTests
{
    [Fact]
    public void Zoom_and_Teams_have_a_sign_and_only_Teams_is_joined_by_itself()
    {
        Assert.True(GuestPages.For(MeetingPlatform.Zoom).CanTell);
        Assert.True(GuestPages.For(MeetingPlatform.Teams).CanTell);
        Assert.False(GuestPages.For(MeetingPlatform.Meet).CanTell);
        Assert.Equal([MeetingPlatform.Teams], Enum.GetValues<MeetingPlatform>().Where(platform => GuestPages.For(platform).JoinsItself));
    }

    [Theory]
    // The way the trial saw Zoom go.
    [InlineData(MeetingPlatform.Zoom, "https://zoom.us/j/1?pwd=x", "Open")]
    [InlineData(MeetingPlatform.Zoom, "zoommtg://zoom.us/join?action=join&confno=1", "AppLink")]
    [InlineData(MeetingPlatform.Zoom, "https://zoom.us/wc/join/1?pwd=x", "Open")]
    [InlineData(MeetingPlatform.Zoom, "https://app.zoom.us/wc/1/join?pwd=x", "Open")]
    [InlineData(MeetingPlatform.Teams, "msteams:/meet/1", "AppLink")]
    [InlineData(MeetingPlatform.Teams, "https://teams.live.com/light-meetings/launch", "Open")]
    [InlineData(MeetingPlatform.Meet, "https://meet.google.com/abc-defg-hij", "Open")]
    // Signing in, another platform, a look-alike, plain http, and a page made of its own address.
    [InlineData(MeetingPlatform.Meet, "https://accounts.google.com/signin", "Refuse")]
    [InlineData(MeetingPlatform.Teams, "https://zoom.us/j/1", "Refuse")]
    [InlineData(MeetingPlatform.Zoom, "https://zoom.us.example.com/j/1", "Refuse")]
    [InlineData(MeetingPlatform.Zoom, "http://zoom.us/j/1", "Refuse")]
    [InlineData(MeetingPlatform.Zoom, "data:text/html,hello", "Refuse")]
    [InlineData(MeetingPlatform.Zoom, "about:blank", "Open")]
    public void The_page_goes_only_where_its_meeting_is(MeetingPlatform platform, string address, string expected) =>
        Assert.Equal(expected, GuestPages.Decide(GuestPages.For(platform), address, inFrame: false).ToString());

    [Theory]
    [InlineData(MeetingPlatform.Zoom, "https://www.google.com/recaptcha/enterprise/anchor", "Open")]
    [InlineData(MeetingPlatform.Zoom, "https://mynotes.zoom.us/notes/doc", "Open")]
    [InlineData(MeetingPlatform.Zoom, "about:srcdoc", "Open")]
    [InlineData(MeetingPlatform.Zoom, "https://example.com/", "Refuse")]
    // Nobody has seen what Teams and Meet embed, and a guessed list would break their pages without a word.
    [InlineData(MeetingPlatform.Teams, "https://example.com/", "Open")]
    [InlineData(MeetingPlatform.Teams, "http://example.com/", "Refuse")]
    public void Frames_go_where_they_were_seen_to_go(MeetingPlatform platform, string address, string expected) =>
        Assert.Equal(expected, GuestPages.Decide(GuestPages.For(platform), address, inFrame: true).ToString());
}
