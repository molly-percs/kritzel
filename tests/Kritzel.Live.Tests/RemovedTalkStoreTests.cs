using System.IO;
using Kritzel.App;
using Kritzel.Core.Processing;
using Xunit;

namespace Kritzel.Live.Tests;

/// <summary>A clock the test moves. Its timers ring only when it is moved past them.</summary>
internal sealed class TestClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
{
    private readonly List<Alarm> alarms = [];

    public DateTimeOffset Now { get; private set; } = now;
    public override TimeZoneInfo LocalTimeZone => zone;
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    /// <summary>Moves the clock and rings what is due, once each.</summary>
    public void MoveTo(DateTimeOffset at)
    {
        Now = at;
        foreach (var alarm in alarms.ToArray()) alarm.RingIfDue();
    }

    /// <summary>When the next timer rings; null when none is set.</summary>
    public DateTimeOffset? Next => alarms.Select(alarm => alarm.Due).Where(due => due is not null).Min();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var alarm = new Alarm(this, callback, state);
        alarm.Change(dueTime, period);
        alarms.Add(alarm);
        return alarm;
    }

    private sealed class Alarm(TestClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            return true;
        }

        public void RingIfDue()
        {
            if (Due is not { } due || due > clock.Now) return;
            Due = null;
            callback(state);
        }

        public void Dispose() => clock.alarms.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

public sealed class RemovedTalkStoreTests : IDisposable
{
    private const string Secret = "Zwetschgenkuchen";
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset Afternoon = new(2026, 12, 1, 15, 30, 0, TimeSpan.FromHours(1));
    private static readonly DateTimeOffset Midnight = new(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(1));

    private readonly string directory = Path.Combine(Path.GetTempPath(), "kritzel-removed-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private static RemovedPassage Passage(int id) => new(id, Afternoon, [new TranscriptSegment(id * 1000, id * 1000 + 900, $"{Secret} {id}", "me")]);

    private string[] Files() => Directory.GetFiles(directory);

    [Fact]
    public void What_was_cut_can_be_read_until_midnight_and_not_after()
    {
        var clock = new TestClock(Afternoon, Berlin);
        using var store = new RemovedTalkStore(directory, clock);
        var (id, expires) = store.Save([Passage(1), Passage(2)]);

        Assert.Equal(Midnight, expires);
        clock.MoveTo(Midnight.AddSeconds(-1));
        Assert.Equal([1, 2], store.Read(id).Select(passage => passage.Id));
        Assert.Equal(Secret + " 1", store.Read(id)[0].Segments[0].Text);
        Assert.Equal(Afternoon, store.Read(id)[0].Transcript);

        clock.MoveTo(Midnight);
        // Nothing has purged yet, and it is over all the same.
        Assert.Single(Files());
        Assert.Empty(store.Read(id));
        Assert.True(store.Purge());
        Assert.Empty(Files());
    }

    [Fact]
    public void The_file_does_not_show_what_was_said()
    {
        using var store = new RemovedTalkStore(directory, new TestClock(Afternoon, Berlin));
        store.Save([Passage(1)]);
        var bytes = File.ReadAllBytes(Assert.Single(Files()));
        Assert.DoesNotContain(Secret, System.Text.Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain(Secret, System.Text.Encoding.Unicode.GetString(bytes));
    }

    [Theory]
    // The day clocks go forward has 23 hours, the one they go back 25.
    [InlineData("2027-03-28T01:00:00+01:00", "2027-03-29T00:00:00+02:00")]
    [InlineData("2026-10-25T01:00:00+02:00", "2026-10-26T00:00:00+01:00")]
    [InlineData("2026-12-31T23:59:59+01:00", "2027-01-01T00:00:00+01:00")]
    [InlineData("2026-12-01T00:00:00+01:00", "2026-12-02T00:00:00+01:00")]
    public void Midnight_is_the_one_on_the_wall(string now, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected), RemovedTalkStore.NextMidnight(DateTimeOffset.Parse(now), Berlin));

    [Fact]
    public void A_day_that_begins_at_one_or_twice_has_a_midnight_too()
    {
        // A zone whose clocks go from 0:00 to 1:00 on 10 March and from 1:00 back to 0:00 on 10 October.
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.Zero, "test", "test", "test summer",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 10),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 10)),
        ]);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero),
            RemovedTalkStore.NextMidnight(new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero), zone));
        Assert.Equal(new DateTimeOffset(2026, 10, 9, 23, 0, 0, TimeSpan.Zero),
            RemovedTalkStore.NextMidnight(new DateTimeOffset(2026, 10, 9, 12, 0, 0, TimeSpan.FromHours(1)), zone));
    }

    [Fact]
    public void A_clock_set_back_to_before_the_cut_ends_it_at_once()
    {
        var clock = new TestClock(Afternoon, Berlin);
        using var store = new RemovedTalkStore(directory, clock);
        var (id, _) = store.Save([Passage(1)]);

        // A correction by a minute is nothing.
        clock.MoveTo(Afternoon.AddMinutes(-1));
        Assert.True(store.Purge());
        Assert.Single(store.Read(id));

        clock.MoveTo(Afternoon.AddDays(-1));
        Assert.Empty(store.Read(id));
        Assert.True(store.Purge());
        Assert.Empty(Files());
    }

    [Fact]
    public void A_computer_that_was_off_at_midnight_purges_when_kritzel_starts()
    {
        using (var before = new RemovedTalkStore(directory, new TestClock(Afternoon, Berlin))) before.Save([Passage(1)]);
        using var store = new RemovedTalkStore(directory, new TestClock(Afternoon.AddDays(3), Berlin));
        store.Start();
        Assert.Empty(Files());
    }

    [Fact]
    public void The_timer_rings_at_least_hourly_and_right_after_midnight()
    {
        var clock = new TestClock(Midnight.AddMinutes(-90), Berlin);
        using var store = new RemovedTalkStore(directory, clock);
        store.Start();
        store.Save([Passage(1)]);
        Assert.Equal(Midnight.AddMinutes(-30).AddSeconds(1), clock.Next);
        clock.MoveTo(clock.Next!.Value);
        Assert.Single(Files());
        Assert.InRange(clock.Next!.Value, Midnight, Midnight.AddSeconds(2));
        clock.MoveTo(clock.Next!.Value);
        Assert.Empty(Files());
        Assert.NotNull(clock.Next);
    }

    [Fact]
    public void A_locked_file_is_tried_again_every_minute()
    {
        var clock = new TestClock(Midnight.AddMinutes(-1), Berlin);
        using var store = new RemovedTalkStore(directory, clock);
        var (id, _) = store.Save([Passage(1)]);
        store.Start();
        using (File.Open(Assert.Single(Files()), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            clock.MoveTo(Midnight.AddSeconds(5));
            Assert.Single(Files());
            Assert.False(store.Purge());
            Assert.Empty(store.Read(id));
            Assert.InRange(clock.Next!.Value - clock.Now, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(62));
        }
        clock.MoveTo(clock.Next!.Value);
        Assert.Empty(Files());
    }

    [Fact]
    public void Passages_leave_the_file_one_by_one_and_the_rest_expires_when_it_would_have()
    {
        var clock = new TestClock(Afternoon, Berlin);
        using var store = new RemovedTalkStore(directory, clock);
        var (id, _) = store.Save([Passage(1), Passage(2)]);
        var name = Assert.Single(Files());

        clock.MoveTo(Afternoon.AddHours(1));
        store.Drop(id, [1]);
        Assert.Equal(2, Assert.Single(store.Read(id)).Id);
        Assert.Equal(name, Assert.Single(Files()));

        store.Drop(id, [2]);
        Assert.Empty(Files());
        store.Drop(id, [2]);
        store.Delete(id);
    }

    [Fact]
    public void A_file_that_cannot_be_opened_just_now_is_not_taken_for_an_empty_one()
    {
        using var store = new RemovedTalkStore(directory, new TestClock(Afternoon, Berlin));
        var (id, _) = store.Save([Passage(1), Passage(2)]);
        using (File.Open(Assert.Single(Files()), FileMode.Open, FileAccess.Read, FileShare.Delete))
            Assert.ThrowsAny<IOException>(() => store.Drop(id, [1]));
        Assert.Equal(2, store.Read(id).Count);
    }

    [Fact]
    public void What_a_crash_or_somebody_else_left_there_goes_with_the_next_purge()
    {
        using var store = new RemovedTalkStore(directory, new TestClock(Afternoon, Berlin));
        var (id, _) = store.Save([Passage(1)]);
        var file = Assert.Single(Files());
        File.WriteAllText(file + ".tmp-0123", "half");
        File.WriteAllText(Path.Combine(directory, "nonsense.bin"), "x");
        Assert.True(store.Purge());
        Assert.Equal(file, Assert.Single(Files()));

        // Damaged, or encrypted for somebody else: nothing to bring back, and no error.
        File.WriteAllText(file, "not encrypted");
        Assert.Empty(store.Read(id));
        Assert.Empty(store.Read(null));
        Assert.Empty(store.Read("unknown"));
    }

    [Fact]
    public void Without_a_folder_there_is_nothing_to_do()
    {
        using var store = new RemovedTalkStore(directory, new TestClock(Afternoon, Berlin));
        Assert.True(store.Purge());
        store.Delete("unknown");
        Assert.False(Directory.Exists(directory));
    }
}
