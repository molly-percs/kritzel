using Kritzel.Core.Recording;

namespace Kritzel.Core.Tests;

public sealed class CallTrackChoiceTests
{
    private static TrackLevels Heard(double activeSeconds, long lastActive100ns = 1) =>
        new(activeSeconds > 0 ? 0.3 : 0, activeSeconds > 0 ? 0.05 : 0, activeSeconds, 1800, activeSeconds > 0 ? lastActive100ns : 0);

    private static EndpointTrack Device(string name, double activeSeconds, bool callApp = true) =>
        new(name, name + " speakers", callApp, Heard(activeSeconds));

    [Fact]
    public void A_silent_app_track_with_speech_on_the_speakers_gives_way_to_the_speakers()
    {
        var decision = CallTrackChoice.Choose(Heard(0), [Device("endpoint-1", 900)]);

        Assert.True(decision.UseEndpoints);
        Assert.Equal(["endpoint-1"], decision.Mixed);
        Assert.Equal("endpoints", decision.Chosen);
    }

    [Fact]
    public void An_app_track_that_heard_as_much_as_the_speakers_is_kept()
    {
        var decision = CallTrackChoice.Choose(Heard(850), [Device("endpoint-1", 900)]);

        Assert.False(decision.UseEndpoints);
        Assert.Empty(decision.Mixed);
    }

    [Fact]
    public void With_nothing_heard_anywhere_the_app_track_stays()
    {
        Assert.False(CallTrackChoice.Choose(Heard(0), [Device("endpoint-1", 0)]).UseEndpoints);
        Assert.False(CallTrackChoice.Choose(Heard(0), []).UseEndpoints);
    }

    [Fact]
    public void A_chime_on_the_app_track_does_not_outweigh_a_meeting_on_the_speakers()
    {
        Assert.True(CallTrackChoice.Choose(Heard(1.5), [Device("endpoint-1", 1200)]).UseEndpoints);
    }

    [Fact]
    public void A_headset_plugged_in_mid_call_is_mixed_with_the_speakers_it_replaced()
    {
        var decision = CallTrackChoice.Choose(Heard(0),
        [
            Device("endpoint-1", 300),
            Device("endpoint-2", 900),
        ]);

        Assert.True(decision.UseEndpoints);
        Assert.Equal(["endpoint-1", "endpoint-2"], decision.Mixed);
    }

    [Fact]
    public void Music_on_a_device_without_the_call_stays_out_when_the_calls_device_was_heard()
    {
        var decision = CallTrackChoice.Choose(Heard(0),
        [
            Device("endpoint-1", 1700, callApp: false),
            Device("endpoint-2", 600),
        ]);

        Assert.Equal(["endpoint-2"], decision.Mixed);
    }

    [Fact]
    public void Music_elsewhere_does_not_push_out_an_app_track_that_works()
    {
        // The app's track is compared with the device the call played on, so
        // a monitor playing music all along does not make it look weak.
        var decision = CallTrackChoice.Choose(Heard(600),
        [
            Device("endpoint-1", 1800, callApp: false),
            Device("endpoint-2", 620),
        ]);

        Assert.False(decision.UseEndpoints);
    }

    [Fact]
    public void Without_a_device_known_to_carry_the_call_every_device_that_was_heard_counts()
    {
        var decision = CallTrackChoice.Choose(Heard(0),
        [
            Device("endpoint-1", 0, callApp: false),
            Device("endpoint-2", 400, callApp: false),
        ]);

        Assert.Equal(["endpoint-2"], decision.Mixed);
    }

    [Fact]
    public void An_app_track_that_never_started_leaves_the_devices()
    {
        var decision = CallTrackChoice.Choose(null, [Device("endpoint-1", 0)]);

        Assert.True(decision.UseEndpoints);
        Assert.Equal(["endpoint-1"], decision.Mixed);
    }

    [Fact]
    public void Every_sound_asked_for_mixes_every_device_that_played()
    {
        var decision = CallTrackChoice.Choose(Heard(900),
        [
            Device("endpoint-1", 900, callApp: false),
            Device("endpoint-2", 300, callApp: false),
            Device("endpoint-3", 0, callApp: false),
        ], wholeSystem: true);

        Assert.True(decision.UseEndpoints);
        Assert.Equal(["endpoint-1", "endpoint-2"], decision.Mixed);
    }
}

public sealed class CallSideWatchTests
{
    private static readonly long Second = TimeSpan.FromSeconds(1).Ticks;

    private static TrackLevels Heard(double activeSeconds, long lastActive100ns) => new(0.3, 0.05, activeSeconds, 60, lastActive100ns);

    [Fact]
    public void A_silent_app_track_while_the_speakers_and_microphone_are_heard_switches_after_twenty_seconds()
    {
        var watch = new CallSideWatch(0);
        var mic = Heard(5, 18 * Second);

        Assert.Null(watch.Update(10 * Second, TrackLevels.Silent, mic, Heard(8, 9 * Second)));
        Assert.False(watch.UsingEndpoints);

        var change = watch.Update(21 * Second, TrackLevels.Silent, mic, Heard(15, 20 * Second));
        Assert.NotNull(change);
        Assert.True(watch.UsingEndpoints);
        // Said once, not every second after.
        Assert.Null(watch.Update(22 * Second, TrackLevels.Silent, mic, Heard(16, 22 * Second)));
    }

    [Fact]
    public void A_working_app_track_is_left_alone()
    {
        var watch = new CallSideWatch(0);

        Assert.Null(watch.Update(30 * Second, Heard(12, 29 * Second), Heard(5, 28 * Second), Heard(12, 29 * Second)));
        Assert.False(watch.UsingEndpoints);
    }

    [Fact]
    public void Silence_everywhere_is_no_reason_to_switch()
    {
        var watch = new CallSideWatch(0);

        Assert.Null(watch.Update(60 * Second, TrackLevels.Silent, Heard(5, 50 * Second), TrackLevels.Silent));
        Assert.Null(watch.Update(60 * Second, TrackLevels.Silent, TrackLevels.Silent, Heard(10, 59 * Second)));
        Assert.False(watch.UsingEndpoints);
    }

    [Fact]
    public void The_app_track_takes_over_again_only_after_a_few_seconds_of_its_own_sound()
    {
        var watch = new CallSideWatch(0);
        var mic = Heard(5, 18 * Second);
        watch.Update(25 * Second, Heard(0.5, 1 * Second), mic, Heard(20, 24 * Second));
        Assert.True(watch.UsingEndpoints);

        // A chime is not enough.
        Assert.Null(watch.Update(30 * Second, Heard(1.5, 29 * Second), mic, Heard(25, 29 * Second)));
        Assert.True(watch.UsingEndpoints);

        Assert.NotNull(watch.Update(40 * Second, Heard(6, 39 * Second), mic, Heard(30, 39 * Second)));
        Assert.False(watch.UsingEndpoints);
    }
}

public sealed class LevelMeterTests
{
    [Fact]
    public void Speech_counts_in_tenths_of_a_second_and_digital_silence_does_not()
    {
        var meter = new LevelMeter(16_000);
        meter.Add(new float[16_000], 1);
        var tone = Enumerable.Range(0, 8_000).Select(index => (float)(0.1 * Math.Sin(index * 0.2))).ToArray();
        meter.Add(tone, 2 * 10_000_000L);
        meter.AddSilence(16_000);

        var levels = meter.Snapshot();
        Assert.Equal(0.5, levels.ActiveSeconds, 1);
        Assert.Equal(2.5, levels.Seconds, 1);
        Assert.InRange(levels.Peak, 0.09, 0.1);
        Assert.True(levels.LastActive100ns >= 2 * 10_000_000L);
    }

    [Fact]
    public void Quiet_dither_stays_below_the_speech_floor()
    {
        var meter = new LevelMeter(48_000);
        var random = new Random(7);
        meter.Add(Enumerable.Range(0, 48_000).Select(_ => (float)((random.NextDouble() * 2 - 1) * 0.001)).ToArray(), 1);

        Assert.Equal(0, meter.Snapshot().ActiveSeconds);
        Assert.Equal(0, meter.Snapshot().LastActive100ns);
    }
}
