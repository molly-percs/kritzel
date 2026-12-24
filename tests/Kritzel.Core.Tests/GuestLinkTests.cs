using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

/// <summary>Links as invitations hold them; every id and code here is made up.</summary>
public sealed class GuestLinkTests
{
    [Theory]
    [InlineData(MeetingPlatform.Teams, "https://teams.microsoft.com/l/meetup-join/19%3ameeting_AbC123%40thread.v2/0?context=%7b%22Tid%22%3a%22x%22%7d")]
    [InlineData(MeetingPlatform.Teams, "https://teams.microsoft.com/meet/1234567890123?p=AbCdEf")]
    [InlineData(MeetingPlatform.Teams, "https://teams.live.com/meet/9312345678901?p=AbCdEf")]
    [InlineData(MeetingPlatform.Zoom, "https://zoom.us/j/12345678901?pwd=AbC.1")]
    [InlineData(MeetingPlatform.Zoom, "https://example.zoom.us/j/12345678901")]
    [InlineData(MeetingPlatform.Zoom, "https://us02web.zoom.us/my/somebody")]
    [InlineData(MeetingPlatform.Zoom, "https://app.zoom.us/wc/12345678901/join?pwd=x")]
    [InlineData(MeetingPlatform.Meet, "https://meet.google.com/abc-defg-hij")]
    public void A_link_into_a_meeting_is_taken_as_it_is(MeetingPlatform platform, string address)
    {
        var link = GuestLink.Find(address);
        Assert.Equal(platform, link?.Platform);
        Assert.Equal(new Uri(address), link!.Address);
    }

    [Theory]
    [InlineData("http://zoom.us/j/12345678901")]
    [InlineData("https://zoom.us.example.com/j/12345678901")]
    [InlineData("https://notzoom.us/j/12345678901")]
    [InlineData("https://zoom.us@example.com/j/12345678901")]
    [InlineData("https://zoom.us:8443/j/12345678901")]
    [InlineData("https://somebody@zoom.us/j/12345678901")]
    [InlineData("https://example.com/?next=https://zoom.us/j/12345678901")]
    [InlineData("https://zооm.us/j/12345678901")] // two Cyrillic letters
    [InlineData("https://meet.google.com.example.com/abc-defg-hij")]
    [InlineData("https://teams.microsoft.com.example.com/meet/123")]
    [InlineData("https://safelinks.protection.outlook.com.example.com/?url=https%3A%2F%2Fzoom.us%2Fj%2F1")]
    [InlineData("https://eur01.safelinks.protection.outlook.com/?url=https%3A%2F%2Fexample.com%2Fj%2F1")]
    [InlineData("file:///C:/zoom.us/j/1")]
    [InlineData("javascript:alert(1)")]
    public void Anything_but_https_at_a_known_host_is_refused(string address) => Assert.Null(GuestLink.Find(address));

    [Theory]
    [InlineData("https://zoom.us/signin")]
    [InlineData("https://zoom.us/test")]
    [InlineData("https://teams.microsoft.com/meetingOptions/?organizerId=1")]
    [InlineData("https://meet.google.com/landing")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Weekly, room 4.02")]
    public void A_page_that_is_no_meeting_is_none(string? text) => Assert.Null(GuestLink.Find(text));

    [Fact]
    public void A_whole_Teams_invitation_gives_its_join_link_and_not_the_help_or_the_options()
    {
        const string invitation = """
            ________________________________________________________________________________
            Microsoft Teams  Benötigen Sie Hilfe? <https://aka.ms/JoinTeamsMeeting?omkt=de-DE>
            Jetzt an der Besprechung teilnehmen <https://teams.microsoft.com/meet/1234567890123?p=AbCdEf>
            Besprechungs-ID: 123 456 789 012 3
            Für Organisatoren: Besprechungsoptionen <https://teams.microsoft.com/meetingOptions/?organizerId=1>
            """;
        Assert.Equal("https://teams.microsoft.com/meet/1234567890123?p=AbCdEf", GuestLink.Find(invitation)?.Address.AbsoluteUri);
    }

    [Fact]
    public void A_whole_Zoom_invitation_gives_its_join_link()
    {
        const string invitation = """
            Somebody is inviting you to a scheduled Zoom meeting.
            Join Zoom Meeting: https://example.zoom.us/j/12345678901?pwd=AbC.1.
            Find your local number: https://example.zoom.us/u/abc
            """;
        Assert.Equal("https://example.zoom.us/j/12345678901?pwd=AbC.1", GuestLink.Find(invitation)?.Address.AbsoluteUri);
    }

    [Fact]
    public void A_link_wrapped_by_Outlook_is_unwrapped_and_the_ampersands_of_a_mail_are_read()
    {
        var link = GuestLink.Find("Join (https://eur01.safelinks.protection.outlook.com/?url=https%3A%2F%2Fmeet.google.com%2Fabc-defg-hij&amp;data=05%7C01&amp;reserved=0)");
        Assert.Equal("https://meet.google.com/abc-defg-hij", link?.Address.AbsoluteUri);
        Assert.Equal("https://zoom.us/j/12345678901?a=1&pwd=x", GuestLink.Find("https://zoom.us/j/12345678901?a=1&amp;pwd=x")?.Address.AbsoluteUri);
    }

    [Fact]
    public void A_link_typed_without_https_is_understood_and_opened_with_it()
    {
        Assert.Equal("https://meet.google.com/abc-defg-hij", GuestLink.Find(" meet.google.com/abc-defg-hij ")?.Address.AbsoluteUri);
        Assert.Null(GuestLink.Find("example.com/abc-defg-hij"));
    }
}
