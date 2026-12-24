using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

public sealed class GuestPresenceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 13, 0, 0, TimeSpan.Zero);

    /// <summary>A look every two seconds: '+' with the sign, '-' without.</summary>
    private static DateTimeOffset Watch(GuestPresence guest, string looks, DateTimeOffset? from = null)
    {
        var now = from ?? Start;
        foreach (var look in looks)
        {
            guest.Look(look == '+', now);
            now += TimeSpan.FromSeconds(2);
        }
        return now;
    }

    [Fact]
    public void The_sequence_recorded_in_the_trial_joins_once_and_stays()
    {
        // 62 looks from the first page to the click on Join without the sign, then 57 with it.
        var guest = new GuestPresence(pageCanTell: true);
        var changes = 0;
        guest.Changed += (_, _) => changes++;
        var now = Watch(guest, new string('-', 62));
        Assert.Equal(GuestState.Outside, guest.State);
        Watch(guest, new string('+', 57), now);
        Assert.Equal(GuestState.Joined, guest.State);
        Assert.False(guest.OnPersonsWord);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_sign_missing_for_less_than_ten_seconds_changes_nothing()
    {
        var guest = new GuestPresence(true);
        Watch(guest, "+----+----+");
        Assert.True(guest.IsJoined);
    }

    [Fact]
    public void A_sign_missing_for_ten_seconds_means_nobody_knows_and_its_return_ends_that()
    {
        var guest = new GuestPresence(true);
        var now = Watch(guest, "+----");
        Assert.True(guest.IsJoined);
        now = Watch(guest, "-", now);
        Assert.Equal(GuestState.Unknown, guest.State);
        Watch(guest, "+", now);
        Assert.True(guest.IsJoined);
    }

    [Fact]
    public void Where_the_page_cannot_tell_nothing_it_shows_counts_and_the_persons_word_does()
    {
        var guest = new GuestPresence(pageCanTell: false);
        var now = Watch(guest, "++++");
        Assert.Equal(GuestState.Outside, guest.State);
        guest.SaidJoined();
        Assert.True(guest.IsJoined);
        Assert.True(guest.OnPersonsWord);
        Watch(guest, new string('-', 200), now);
        Assert.True(guest.IsJoined);
    }

    [Fact]
    public void The_persons_word_holds_when_the_sign_of_Zoom_stops_working()
    {
        var guest = new GuestPresence(true);
        var now = Watch(guest, "+-----");
        Assert.Equal(GuestState.Unknown, guest.State);
        guest.SaidJoined();
        Watch(guest, new string('-', 60), now);
        Assert.True(guest.IsJoined);
        Assert.True(guest.OnPersonsWord);
    }

    [Fact]
    public void The_persons_word_that_the_guest_is_gone_outweighs_a_sign_that_is_still_there()
    {
        var guest = new GuestPresence(true);
        var now = Watch(guest, "++");
        guest.SaidGone();
        now = Watch(guest, "+++", now);
        Assert.Equal(GuestState.Gone, guest.State);
        // The sign goes and comes again: the guest joined anew.
        Watch(guest, "-+", now);
        Assert.True(guest.IsJoined);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Whatever_ends_the_page_ends_being_in_the_call_at_once(bool onPersonsWord)
    {
        foreach (var (end, expected) in new (Action<GuestPresence>, GuestState)[]
        {
            (guest => guest.PageLeft(), GuestState.Gone),
            (guest => guest.PageDied(), GuestState.Unknown),
            (guest => guest.Closed(), GuestState.Gone),
            (guest => guest.SaidGone(), GuestState.Gone),
        })
        {
            var guest = new GuestPresence(true);
            Watch(guest, "+");
            if (onPersonsWord) guest.SaidJoined();
            end(guest);
            Assert.Equal(expected, guest.State);
            Assert.False(guest.OnPersonsWord);
        }
    }

    [Fact]
    public void Before_the_call_a_new_page_or_a_dead_one_changes_nothing_but_a_closed_window_does()
    {
        var guest = new GuestPresence(true);
        guest.PageLeft();
        guest.PageDied();
        guest.SaidGone();
        Assert.Equal(GuestState.Outside, guest.State);
        guest.Closed();
        Assert.Equal(GuestState.Gone, guest.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_a_sleep_nobody_knows_until_it_is_seen_or_said_again(bool pageCanTell)
    {
        var guest = new GuestPresence(pageCanTell);
        var now = Watch(guest, "+");
        if (!pageCanTell) guest.SaidJoined();
        now += TimeSpan.FromMinutes(5);
        guest.Look(true, now);
        Assert.Equal(GuestState.Unknown, guest.State);
        guest.Look(true, now.AddSeconds(2));
        Assert.Equal(pageCanTell ? GuestState.Joined : GuestState.Unknown, guest.State);
    }
}
