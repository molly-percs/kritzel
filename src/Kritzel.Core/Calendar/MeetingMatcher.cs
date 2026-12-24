namespace Kritzel.Core.Calendar;

/// <summary>One appointment, as much of it as naming a recording needs.</summary>
/// <param name="Location">The appointment's place, where the link to an online meeting often is. Null unless it was asked for.</param>
public sealed record CalendarEvent(string Subject, DateTimeOffset Start, DateTimeOffset End, bool AllDay = false, string? Location = null);

/// <summary>
/// Works out which appointment a recording belongs to. The calendar is only
/// ever read for a name: a recording with no appointment near it is still a
/// recording, and keeps the timestamp it was given.
/// </summary>
public static class MeetingMatcher
{
    /// <summary>How far an appointment may lie from a recording and still be its meeting.</summary>
    public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan LongestMeeting = TimeSpan.FromHours(12);

    /// <summary>
    /// The appointment a finished recording was most likely of: the one it
    /// overlaps longest, the start nearest the recording's own breaking a tie.
    /// With no overlap at all, the nearest one within the tolerance — a call
    /// that began a few minutes after its slot ended is still that meeting.
    /// </summary>
    public static CalendarEvent? Best(
        IEnumerable<CalendarEvent> events,
        DateTimeOffset start,
        DateTimeOffset end,
        TimeSpan? tolerance = null)
    {
        var allowed = tolerance ?? DefaultTolerance;
        CalendarEvent? best = null;
        var bestScore = double.MinValue;
        foreach (var candidate in events.Where(IsMeeting))
        {
            var overlap = (Earlier(candidate.End, end) - Later(candidate.Start, start)).TotalSeconds;
            double score;
            if (overlap > 0)
            {
                score = overlap - Math.Abs((candidate.Start - start).TotalSeconds) / 1000;
            }
            else
            {
                var gap = -overlap;
                if (gap > allowed.TotalSeconds) continue;
                score = -gap;
            }
            if (score <= bestScore) continue;
            bestScore = score;
            best = candidate;
        }
        return best;
    }

    /// <summary>
    /// The appointment a call that is beginning now most likely is: the one
    /// whose start is nearest, among those running now or about to start. People
    /// join a nine o'clock a minute early, while the eight o'clock is, by the
    /// calendar, still running — the nearer start is the one they joined.
    /// </summary>
    public static CalendarEvent? At(IEnumerable<CalendarEvent> events, DateTimeOffset now, TimeSpan? tolerance = null)
    {
        var allowed = tolerance ?? DefaultTolerance;
        return events.Where(IsMeeting)
            .Where(candidate => candidate.Start - allowed <= now && now <= candidate.End)
            .OrderBy(candidate => Math.Abs((candidate.Start - now).TotalSeconds))
            .FirstOrDefault();
    }

    /// <summary>Holidays, absences and day-long blockers are in the calendar and are not meetings.</summary>
    private static bool IsMeeting(CalendarEvent candidate) =>
        !candidate.AllDay
        && !string.IsNullOrWhiteSpace(candidate.Subject)
        && candidate.End > candidate.Start
        && candidate.End - candidate.Start <= LongestMeeting;

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;

    private static DateTimeOffset Later(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;
}
