using System.Diagnostics;
using Kritzel.App;
using Kritzel.Core.Calendar;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>
/// Reads the real Outlook calendar of whoever runs it, so it runs only when
/// asked to: with KRITZEL_OUTLOOK_LIVE=1 on a computer with classic Outlook set up.
/// It checks that the calendar answers, in time, and that an Outlook started
/// for the question is closed again — not what any one appointment is called.
/// </summary>
public sealed class OutlookCalendarTests
{
    [Fact]
    public async Task The_calendar_of_the_last_days_reads_and_leaves_outlook_as_it_found_it()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_OUTLOOK_LIVE") != "1") return;
        var wasRunning = Process.GetProcessesByName("OUTLOOK").Length > 0;
        var now = DateTimeOffset.Now;

        var watch = Stopwatch.StartNew();
        var events = await OutlookCalendar.ReadAsync(now.AddDays(-7), now.AddDays(1));
        watch.Stop();

        Assert.NotEmpty(events);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), $"Outlook took {watch.Elapsed.TotalSeconds:N1} s.");
        Assert.All(events, item => Assert.True(item.End >= item.Start));
        var meetings = events.Where(item => !item.AllDay).ToArray();
        // The first meeting of the week is the one a recording at its start would be named after.
        if (meetings.Length > 0)
        {
            var first = meetings.OrderBy(item => item.Start).First();
            Assert.Equal(first.Subject, MeetingMatcher.Best(meetings, first.Start.AddMinutes(1), first.Start.AddMinutes(5))?.Subject);
        }
        Console.WriteLine($"Outlook: {events.Count} appointments ({meetings.Length} not all-day) in {watch.Elapsed.TotalSeconds:N1} s.");

        await LeftAsFoundAsync(wasRunning);
    }

    /// <summary>
    /// Reads the people of the latest meeting of the past week. It writes only how many
    /// came back and how many Exchange could name, never a name or an address.
    /// </summary>
    [Fact]
    public async Task The_attendees_of_a_recent_meeting_read_in_time_and_clean_to_names()
    {
        if (Environment.GetEnvironmentVariable("KRITZEL_OUTLOOK_LIVE") != "1") return;
        var wasRunning = Process.GetProcessesByName("OUTLOOK").Length > 0;
        var today = new DateTimeOffset(DateTime.Today);
        var meetings = (await OutlookCalendar.ReadAsync(today.AddDays(-7), DateTimeOffset.Now)).Where(item => !item.AllDay && item.Start < DateTimeOffset.Now).ToArray();
        if (meetings.Length == 0)
        {
            Console.WriteLine("Outlook: no meeting in the past week to read attendees of.");
            return;
        }
        var meeting = meetings.OrderBy(item => item.Start).Last();

        var watch = Stopwatch.StartNew();
        var recipients = await OutlookCalendar.ReadAttendeesAsync(meeting.Start.AddMinutes(1), meeting.End.AddMinutes(-1));
        watch.Stop();
        var attendees = AttendeeNames.Clean(recipients);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(13), $"Outlook took {watch.Elapsed.TotalSeconds:N1} s.");
        Assert.True(attendees.Count <= AttendeeNames.MaximumAttendees);
        Assert.All(attendees, attendee => Assert.DoesNotContain("@", attendee.Name));
        Console.WriteLine($"Outlook: {recipients.Count} recipients, {recipients.Count(item => item.FirstName is { Length: > 0 } && item.LastName is { Length: > 0 })} named by Exchange, "
            + $"{recipients.Count(item => item.IsResource)} rooms, {attendees.Count} people after cleaning, in {watch.Elapsed.TotalSeconds:N1} s.");
        await LeftAsFoundAsync(wasRunning);
    }

    /// <summary>What Outlook hands out for an appointment, counting how often its place is looked at.</summary>
    public sealed class Appointment
    {
        public string Subject => "Weekly";
        public DateTime Start => new(2026, 9, 21, 10, 0, 0);
        public DateTime End => new(2026, 9, 21, 10, 30, 0);
        public bool AllDayEvent => false;
        public string? Place { get; init; }
        public bool Refuses { get; init; }
        public int Looks { get; private set; }
        public string? Location
        {
            get
            {
                Looks++;
                return Refuses ? throw new System.Runtime.InteropServices.COMException("no") : Place;
            }
        }
    }

    [Fact]
    public void The_place_of_an_appointment_is_looked_at_only_when_asked_for()
    {
        var appointment = new Appointment { Place = "https://zoom.us/j/1" };
        var plain = OutlookCalendar.Event(appointment, withLocation: false);
        Assert.Equal(("Weekly", null, 0), (plain.Subject, plain.Location, appointment.Looks));
        Assert.Equal(new CalendarEvent("Weekly", new DateTimeOffset(appointment.Start), new DateTimeOffset(appointment.End)), plain);

        Assert.Equal("https://zoom.us/j/1", OutlookCalendar.Event(appointment, withLocation: true).Location);
        Assert.Equal(1, appointment.Looks);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Room 5", true)]
    public void An_appointment_whose_place_is_empty_or_refused_is_still_one(string? place, bool refuses)
    {
        var read = OutlookCalendar.Event(new Appointment { Place = place, Refuses = refuses }, withLocation: true);
        Assert.Equal(("Weekly", null), (read.Subject, read.Location));
    }

    [Theory]
    [InlineData(2, 1, null, false)]
    [InlineData(1, 2, new[] { 0x61100 }, true)]
    [InlineData(0, null, new[] { 0x61100 }, true)]
    [InlineData(null, 2, null, false)]
    [InlineData(null, 1, new[] { 0x61100 }, true)]
    [InlineData(null, null, new[] { 0x61100 }, false)]
    [InlineData(null, 0, new[] { 0x60100, 0x61110 }, true)]
    [InlineData(null, null, new int[0], true)]
    [InlineData(null, null, null, true)]
    public void Addresses_are_read_only_where_outlooks_guard_would_not_ask(int? policy, int? guard, int[]? antivirus, bool asks) =>
        Assert.Equal(asks, OutlookCalendar.GuardAsks(policy, guard, antivirus));

    private static async Task LeftAsFoundAsync(bool wasRunning)
    {
        if (!wasRunning)
        {
            // Quit is asked for; Outlook takes a moment to go.
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (Process.GetProcessesByName("OUTLOOK").Length > 0 && DateTime.UtcNow < deadline) await Task.Delay(500);
            Assert.Empty(Process.GetProcessesByName("OUTLOOK"));
        }
    }
}
