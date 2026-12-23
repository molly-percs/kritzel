using Kritzel.Core.Calendar;

namespace Kritzel.Core.Tests;

public sealed class MeetingMatcherTests
{
    private static readonly DateTimeOffset Nine = new(2026, 11, 9, 9, 0, 0, TimeSpan.FromHours(1));

    private static CalendarEvent Event(string subject, int startMinute, int endMinute, bool allDay = false) =>
        new(subject, Nine.AddMinutes(startMinute), Nine.AddMinutes(endMinute), allDay);

    [Fact]
    public void A_recording_takes_the_appointment_it_overlaps_longest()
    {
        var events = new[] { Event("Weekly", 0, 60), Event("Standup", 55, 70) };

        // 09:01–09:22, as the first real call on the test laptop ran.
        var match = MeetingMatcher.Best(events, Nine.AddMinutes(1), Nine.AddMinutes(22));

        Assert.Equal("Weekly", match?.Subject);
    }

    [Fact]
    public void Two_appointments_overlapped_alike_go_to_the_one_that_started_with_the_recording()
    {
        var events = new[] { Event("All morning", -120, 120), Event("One to one", 0, 30) };

        var match = MeetingMatcher.Best(events, Nine, Nine.AddMinutes(30));

        Assert.Equal("One to one", match?.Subject);
    }

    [Fact]
    public void A_call_just_outside_its_slot_is_still_that_meeting()
    {
        var events = new[] { Event("Review", 0, 30) };

        var late = MeetingMatcher.Best(events, Nine.AddMinutes(35), Nine.AddMinutes(50));
        var unrelated = MeetingMatcher.Best(events, Nine.AddMinutes(50), Nine.AddMinutes(70));

        Assert.Equal("Review", late?.Subject);
        Assert.Null(unrelated);
    }

    [Fact]
    public void Holidays_and_day_long_blockers_never_name_a_recording()
    {
        var events = new[]
        {
            Event("Urlaub", -600, 840, allDay: true),
            Event("Out of office", -60, 13 * 60),
            Event("", 0, 30),
        };

        Assert.Null(MeetingMatcher.Best(events, Nine, Nine.AddMinutes(30)));
        Assert.Null(MeetingMatcher.At(events, Nine));
    }

    [Fact]
    public void A_call_joined_a_minute_early_is_the_meeting_about_to_start()
    {
        var events = new[] { Event("Eight o'clock", -60, 0), Event("Nine o'clock", 0, 60) };

        Assert.Equal("Nine o'clock", MeetingMatcher.At(events, Nine.AddMinutes(-1))?.Subject);
    }

    [Fact]
    public void A_call_in_the_middle_of_a_meeting_is_that_meeting()
    {
        var events = new[] { Event("Workshop", -90, 90), Event("Later", 40, 70) };

        Assert.Equal("Workshop", MeetingMatcher.At(events, Nine)?.Subject);
    }

    [Fact]
    public void A_call_with_nothing_in_the_calendar_has_no_meeting()
    {
        var events = new[] { Event("Earlier", -120, -60), Event("Much later", 60, 90) };

        Assert.Null(MeetingMatcher.At(events, Nine));
        Assert.Null(MeetingMatcher.At([], Nine));
    }
}
