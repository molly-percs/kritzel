using Kritzel.Core.Dock;

namespace Kritzel.Core.Tests;

public sealed class DockModelTests
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(33);

    [Fact]
    public void An_idle_bar_is_hidden()
    {
        Assert.Equal(DockView.Hidden, new DockModel().View);
    }

    [Fact]
    public void Switched_on_the_quiet_strip_stays_under_everything_and_opens_only_when_pointed_at()
    {
        var model = new DockModel { AlwaysVisible = true };
        Assert.Equal(new DockView(DockMode.Idle, 0, false), model.View);
        Assert.True(model.View.Visible);
        model.Held = true;
        Assert.True(model.View.Expanded);
        model.Held = false;

        // Anything with something to say covers it, and it comes back after.
        model.SetRecording(true, false);
        Assert.Equal(DockMode.Recording, model.View.Mode);
        model.SetRecording(false, false);
        var done = model.ShowDone();
        Assert.Equal(DockMode.Done, model.View.Mode);
        model.Dismiss(done);
        Assert.Equal(DockMode.Idle, model.View.Mode);
        Assert.Empty(model.Advance(TimeSpan.FromMinutes(10)));
        Assert.Equal(DockMode.Idle, model.View.Mode);

        model.AlwaysVisible = false;
        Assert.Equal(DockView.Hidden, model.View);
    }

    [Fact]
    public void A_marked_moment_opens_over_its_recording_for_six_seconds_whoever_rests_on_the_bar()
    {
        var model = new DockModel();
        model.SetRecording(true, false);
        var mark = model.AskMark();
        Assert.Equal(new DockView(DockMode.Marked, mark, true), model.View);

        // The pointer still rests on the button that was clicked, and keeps nothing open.
        model.Held = true;
        Assert.Empty(model.Advance(TimeSpan.FromSeconds(5)));
        Assert.Equal(1 / 6.0, model.TimeLeft, 3);
        // A key starts the time again.
        model.TouchMark();
        Assert.Empty(model.Advance(TimeSpan.FromSeconds(5)));
        Assert.Equal([new DockTimeout(DockMode.Marked, mark)], model.Advance(TimeSpan.FromSeconds(1)));
        Assert.Equal(DockMode.Recording, model.View.Mode);
        Assert.False(model.EndMark(mark));
        model.TouchMark();

        // A warning covers it with its clock stopped; a pause and the end of the recording take it away.
        var second = model.AskMark();
        var notice = model.ShowNotice(DockNoticeKind.Warning);
        Assert.Equal(DockMode.Notice, model.View.Mode);
        model.Held = false;
        model.Advance(TimeSpan.FromSeconds(7));
        model.Dismiss(notice);
        Assert.Equal(new DockView(DockMode.Marked, second, true), model.View);
        Assert.Equal(1, model.TimeLeft);
        model.SetRecording(true, true);
        model.SetRecording(true, false);
        Assert.Equal(DockMode.Recording, model.View.Mode);
        model.AskMark();
        model.SetRecording(false, false);
        Assert.Equal(DockView.Hidden, model.View);
    }

    [Fact]
    public void A_notice_comes_first_then_recording_then_the_call_question_then_the_keep_question()
    {
        var model = new DockModel();
        model.ShowDone();
        model.SetProcessing(true);
        Assert.Equal(DockMode.Processing, model.View.Mode);

        var keep = model.AskKeep();
        Assert.Equal(new DockView(DockMode.KeepQuestion, keep, true), model.View);

        var call = model.AskCall();
        Assert.Equal(new DockView(DockMode.CallQuestion, call, true), model.View);

        model.SetRecording(true, false);
        Assert.Equal(DockMode.Recording, model.View.Mode);
        model.SetRecording(true, true);
        Assert.Equal(DockMode.Paused, model.View.Mode);

        var notice = model.ShowNotice(DockNoticeKind.Error);
        Assert.Equal(new DockView(DockMode.Notice, notice, true), model.View);

        // Each comes back up when what covered it goes.
        model.Dismiss(notice);
        Assert.Equal(DockMode.Paused, model.View.Mode);
        model.SetRecording(false, false);
        Assert.Equal(DockMode.CallQuestion, model.View.Mode);
        model.EndCall(call);
        Assert.Equal(DockMode.KeepQuestion, model.View.Mode);
        model.EndKeep(keep);
        Assert.Equal(DockMode.Processing, model.View.Mode);
        model.SetProcessing(false);
        Assert.Equal(DockMode.Done, model.View.Mode);
    }

    [Fact]
    public void A_notice_shows_over_a_recording_for_its_time_and_then_the_bars_come_back()
    {
        var model = new DockModel();
        model.SetRecording(true, false);
        model.ShowNotice(DockNoticeKind.Warning);
        Assert.Equal(DockMode.Notice, model.View.Mode);
        Assert.True(model.View.Expanded);

        model.Advance(TimeSpan.FromSeconds(7.5));
        Assert.Equal(DockMode.Notice, model.View.Mode);
        model.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new DockView(DockMode.Recording, 0, false), model.View);
    }

    [Fact]
    public void A_notice_over_a_question_stops_its_clock_and_gives_it_back_where_it_was()
    {
        var model = new DockModel();
        var call = model.AskCall();
        model.Advance(TimeSpan.FromSeconds(1));
        model.ShowNotice(DockNoticeKind.Warning);
        Assert.Empty(model.Advance(TimeSpan.FromSeconds(9)));

        Assert.Equal(new DockView(DockMode.CallQuestion, call, true), model.View);
        Assert.Equal(3 / 4.0, model.TimeLeft, 3);
    }

    [Fact]
    public void A_call_question_waits_out_the_keep_question_whose_clock_stands_still_meanwhile()
    {
        var model = new DockModel();
        var keep = model.AskKeep();
        model.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(3 / 7.0, model.TimeLeft, 3);

        // Answered: the keep question comes back with the 3 s it had.
        var call = model.AskCall();
        Assert.Equal(DockMode.CallQuestion, model.View.Mode);
        model.Advance(TimeSpan.FromSeconds(10));
        model.EndCall(call);
        Assert.Equal(new DockView(DockMode.KeepQuestion, keep, true), model.View);
        Assert.Equal(3 / 7.0, model.TimeLeft, 3);

        // Withdrawn, or run out: the same.
        var second = model.AskCall();
        var ranOut = model.Advance(TimeSpan.FromSeconds(16));
        Assert.Equal([new DockTimeout(DockMode.CallQuestion, second)], ranOut);
        Assert.Equal(new DockView(DockMode.KeepQuestion, keep, true), model.View);
        Assert.Equal(3 / 7.0, model.TimeLeft, 3);
    }

    [Fact]
    public void A_question_runs_out_once_and_reports_itself()
    {
        var model = new DockModel(new DockTimes(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)));
        var call = model.AskCall();
        var timeouts = new List<DockTimeout>();
        for (var tick = 0; tick < 60; tick++) timeouts.AddRange(model.Advance(Frame));

        Assert.Equal([new DockTimeout(DockMode.CallQuestion, call)], timeouts);
        Assert.Equal(DockView.Hidden, model.View);
        Assert.False(model.EndCall(call));
    }

    [Fact]
    public void The_clock_stands_still_while_somebody_is_at_the_bar()
    {
        var model = new DockModel();
        model.AskKeep();
        model.Advance(TimeSpan.FromSeconds(3.5));
        Assert.Equal(0.5, model.TimeLeft, 3);

        model.Held = true;
        Assert.Empty(model.Advance(TimeSpan.FromMinutes(10)));
        Assert.Equal(0.5, model.TimeLeft, 3);

        model.Held = false;
        Assert.Single(model.Advance(TimeSpan.FromSeconds(7)));
    }

    [Fact]
    public void A_question_nobody_can_see_does_not_count_down()
    {
        var model = new DockModel();
        var call = model.AskCall();
        model.SetRecording(true, false);

        // The call question waits under the recording, and is not decided there.
        Assert.Empty(model.Advance(TimeSpan.FromSeconds(60)));
        model.SetRecording(false, false);
        Assert.Equal(DockMode.CallQuestion, model.View.Mode);
        Assert.Equal(1, model.TimeLeft);

        var ranOut = model.Advance(TimeSpan.FromSeconds(16));
        Assert.Equal([new DockTimeout(DockMode.CallQuestion, call)], ranOut);
    }

    [Fact]
    public void Keep_questions_wait_their_turn_oldest_first()
    {
        var model = new DockModel();
        var first = model.AskKeep();
        var second = model.AskKeep();
        Assert.Equal(first, model.View.Id);

        var ranOut = model.Advance(TimeSpan.FromSeconds(13)).ToArray();
        Assert.Equal([new DockTimeout(DockMode.KeepQuestion, first)], ranOut);
        Assert.Equal(second, model.View.Id);
        Assert.Equal(1, model.TimeLeft);
    }

    [Fact]
    public void A_new_call_question_replaces_the_open_one()
    {
        var model = new DockModel();
        var first = model.AskCall();
        var second = model.AskCall();
        Assert.False(model.EndCall(first));
        Assert.True(model.EndCall(second));
        Assert.Equal(DockView.Hidden, model.View);
    }

    [Fact]
    public void Signs_open_to_words_only_when_pointed_at()
    {
        var model = new DockModel();
        model.SetRecording(true, false);
        Assert.False(model.View.Expanded);
        model.Held = true;
        Assert.True(model.View.Expanded);
        model.Held = false;

        model.SetRecording(false, false);
        model.SetProcessing(true);
        Assert.False(model.View.Expanded);
        model.SetProcessing(false);
        // The finished transcript opens by itself, so its copy button is in view.
        model.ShowDone();
        Assert.True(model.View.Expanded);
        model.ShowNotice(DockNoticeKind.Error);
        Assert.Equal(new DockView(DockMode.Notice, model.View.Id, true), model.View);
        Assert.Equal(DockNoticeKind.Error, model.NoticeKind);
    }

    [Fact]
    public void An_announced_recording_opens_for_a_few_seconds_then_folds()
    {
        var model = new DockModel();
        model.SetRecording(true, false);
        model.Announce();
        Assert.Equal(TimeSpan.FromSeconds(3), DockTimes.Standard.Announce);
        Assert.True(model.View.Expanded);
        Assert.True(model.Announcing);
        // Counted in the frames' small steps, as the bar counts it, with nobody at the bar.
        for (var passed = TimeSpan.Zero; passed < TimeSpan.FromSeconds(2.9); passed += Frame) model.Advance(Frame);
        Assert.True(model.View.Expanded);
        for (var step = 0; step < 6; step++) model.Advance(Frame);
        Assert.False(model.View.Expanded);
        Assert.False(model.Announcing);

        // A click on one of its buttons means it was seen: it folds at once.
        model.Announce();
        model.EndAnnounce();
        Assert.False(model.View.Expanded);
    }

    [Fact]
    public void Nothing_but_a_pointer_opens_the_quiet_strip_a_pause_or_the_ring()
    {
        var model = new DockModel { AlwaysVisible = true };
        // However long it stands there, the quiet strip does not open by itself.
        model.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(new DockView(DockMode.Idle, 0, false), model.View);
        model.Held = true;
        Assert.True(model.View.Expanded);
        model.Held = false;
        Assert.False(model.View.Expanded);

        model.SetProcessing(true);
        Assert.Equal(new DockView(DockMode.Processing, 0, false), model.View);
        model.SetProcessing(false);

        // Processing stays folded however long it runs, with the quiet strip
        // switched off as well, and opens for a pointer alone.
        var busy = new DockModel { AlwaysVisible = false };
        busy.SetProcessing(true);
        busy.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(new DockView(DockMode.Processing, 0, false), busy.View);
        busy.Held = true;
        Assert.True(busy.View.Expanded);
        busy.Held = false;
        Assert.False(busy.View.Expanded);

        model.SetRecording(true, true);
        model.Announce();
        Assert.Equal(new DockView(DockMode.Paused, 0, false), model.View);
        Assert.False(model.Announcing);
    }

    [Fact]
    public void The_check_stays_open_long_enough_to_copy_and_a_notice_long_enough_to_read()
    {
        var model = new DockModel();
        var done = model.ShowDone();
        Assert.Equal(TimeSpan.FromSeconds(8), DockTimes.Standard.Done);
        model.Advance(TimeSpan.FromSeconds(7.5));
        Assert.Equal(new DockView(DockMode.Done, done, true), model.View);
        model.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(DockView.Hidden, model.View);

        model.ShowNotice(DockNoticeKind.Warning);
        model.Advance(TimeSpan.FromSeconds(7));
        Assert.Equal(DockMode.Notice, model.View.Mode);
        model.Advance(TimeSpan.FromSeconds(1.5));
        Assert.Equal(DockView.Hidden, model.View);
    }

    [Fact]
    public void A_check_that_happened_behind_something_else_is_not_shown_late()
    {
        var model = new DockModel();
        model.SetRecording(true, false);
        model.ShowDone();
        model.Advance(TimeSpan.FromSeconds(30));
        model.SetRecording(false, false);
        Assert.Equal(DockView.Hidden, model.View);
    }

    [Fact]
    public void Dismissing_takes_the_check_or_notice_away()
    {
        var model = new DockModel();
        var notice = model.ShowNotice(DockNoticeKind.Error);
        Assert.True(model.Dismiss(notice));
        Assert.False(model.Dismiss(notice));
        Assert.Equal(DockView.Hidden, model.View);
    }

    [Fact]
    public void A_check_somebody_points_at_stays_and_lingers_a_moment_after()
    {
        var model = new DockModel();
        var done = model.ShowDone();
        model.Advance(TimeSpan.FromSeconds(7.5));
        model.Held = true;
        model.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(done, model.View.Id);

        model.Held = false;
        model.Advance(DockModel.Linger - TimeSpan.FromMilliseconds(100));
        Assert.Equal(DockMode.Done, model.View.Mode);
        model.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Equal(DockView.Hidden, model.View);
    }

    /// <summary>
    /// The last meeting still being transcribed takes nothing from the next: a
    /// new call's question comes at once over the ring and runs out on its own
    /// clock, and the recording it starts is what the bar shows.
    /// </summary>
    [Fact]
    public void Processing_in_the_background_holds_back_neither_the_call_question_nor_the_recording()
    {
        var model = new DockModel();
        model.SetProcessing(true);
        model.AskKeep();
        var call = model.AskCall();
        Assert.Equal(new DockView(DockMode.CallQuestion, call, true), model.View);
        Assert.Equal([new DockTimeout(DockMode.CallQuestion, call)], model.Advance(TimeSpan.FromSeconds(4.1)).ToArray());

        model.SetRecording(true, false);
        Assert.Equal(DockMode.Recording, model.View.Mode);
        model.SetRecording(false, false);
        Assert.Equal(DockMode.KeepQuestion, model.View.Mode);
    }

    [Fact]
    public void A_wait_for_the_guest_is_no_pause_by_hand_and_opens_to_say_so()
    {
        var model = new DockModel();
        model.SetRecording(true, false);
        model.Announce();
        model.SetRecording(true, true);
        Assert.Equal(new DockView(DockMode.Paused, 0, false), model.View);
        model.AnnounceWait(lost: true);
        Assert.False(model.View.Expanded);

        model.SetRecording(true, true, waitsForGuest: true);
        Assert.Equal(new DockView(DockMode.GuestWait, 0, false), model.View);
        model.AnnounceWait(lost: false);
        Assert.True(model.View.Expanded);
        Assert.True(model.Announcing);
        model.Advance(TimeSpan.FromSeconds(3.1));
        Assert.False(model.View.Expanded);

        // Losing it comes unasked, and stands as long as a warning.
        model.AnnounceWait(lost: true);
        model.Advance(TimeSpan.FromSeconds(7.9));
        Assert.True(model.View.Expanded);
        model.Advance(TimeSpan.FromSeconds(0.2));
        Assert.False(model.View.Expanded);
        model.Held = true;
        Assert.True(model.View.Expanded);
        model.Held = false;

        // Back in the call, the bar folds to its meter with nothing left to announce.
        model.AnnounceWait(lost: true);
        model.SetRecording(true, false);
        Assert.Equal(new DockView(DockMode.Recording, 0, false), model.View);
        // Without a recording there is nothing that waits.
        model.SetRecording(false, true, waitsForGuest: true);
        Assert.Equal(DockMode.Hidden, model.View.Mode);
    }
}

public sealed class LevelEnvelopeTests
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(33);
    private const double Speech = 0.3;

    [Fact]
    public void Loudness_is_in_decibels_between_the_floor_and_the_ceiling()
    {
        Assert.Equal(0, LevelEnvelope.Loudness(0));
        Assert.Equal(0, LevelEnvelope.Loudness(0.001));
        Assert.Equal(1, LevelEnvelope.Loudness(0.5));
        Assert.Equal(0.5, LevelEnvelope.Loudness(Math.Pow(10, -30 / 20.0)), 3);
    }

    [Fact]
    public void A_syllable_lifts_the_level_at_once_and_it_sinks_back_slowly()
    {
        var envelope = new LevelEnvelope();
        envelope.Step(Speech, TimeSpan.FromMilliseconds(30));
        var target = LevelEnvelope.Loudness(Speech);
        Assert.True(envelope.Level > 0.6 * target, $"attack too slow: {envelope.Level:0.00} of {target:0.00}");

        for (var tick = 0; tick < 10; tick++) envelope.Step(Speech, Frame);
        var loud = envelope.Level;
        envelope.Step(0, TimeSpan.FromMilliseconds(100));
        Assert.True(envelope.Level > 0.6 * loud, $"release too fast: {envelope.Level:0.00} after {loud:0.00}");

        for (var tick = 0; tick < 60; tick++) envelope.Step(0, Frame);
        Assert.True(envelope.IsSilent);
        Assert.All(envelope.Bars, bar => Assert.Equal(0, bar));
    }

    [Fact]
    public void Five_bars_move_on_their_own_and_never_in_lock_step()
    {
        var envelope = new LevelEnvelope();
        var ratios = new HashSet<string>();
        for (var tick = 0; tick < 90; tick++)
        {
            envelope.Step(Speech, Frame);
            var bars = envelope.Bars.ToArray();
            Assert.Equal(LevelEnvelope.BarCount, bars.Length);
            if (tick < 5) continue;
            Assert.All(bars, bar => Assert.InRange(bar, 0.04, 1));
            Assert.True(bars.Distinct().Count() > 1, "all five bars are the same height");
            // Bars that only scaled together would keep the same proportions.
            ratios.Add(string.Join(",", bars.Select(bar => (bar / bars[2]).ToString("0.00"))));
        }
        Assert.True(ratios.Count > 40, $"the bars kept their proportions: {ratios.Count} patterns");
    }

    [Fact]
    public void Seven_bars_still_peak_in_the_middle_and_move_on_their_own()
    {
        // Spread over five bars the curves are the five bars themselves, so the
        // usual meter moves exactly as it always did.
        Assert.Equal([0.62, 0.86, 1.0, 0.8, 0.66], LevelEnvelope.Spread([0.62, 0.86, 1.0, 0.8, 0.66], 5));
        var envelope = new LevelEnvelope(7);
        Assert.Equal(7, envelope.Count);
        var ratios = new HashSet<string>();
        var sums = new double[7];
        for (var tick = 0; tick < 90; tick++)
        {
            envelope.Step(Speech, Frame);
            var bars = envelope.Bars.ToArray();
            Assert.Equal(7, bars.Length);
            if (tick < 5) continue;
            Assert.All(bars, bar => Assert.InRange(bar, 0.04, 1));
            for (var index = 0; index < bars.Length; index++) sums[index] += bars[index];
            ratios.Add(string.Join(",", bars.Select(bar => (bar / bars[3]).ToString("0.00"))));
        }
        Assert.True(ratios.Count > 40, $"the bars kept their proportions: {ratios.Count} patterns");
        // On average the middle stands tallest and the ends lowest, as with five.
        Assert.True(sums[3] > sums[0] && sums[3] > sums[6], string.Join(", ", sums.Select(sum => sum.ToString("0.0"))));
    }

    [Fact]
    public void Silence_is_dots_from_the_start()
    {
        var envelope = new LevelEnvelope();
        envelope.Step(0.0005, Frame);
        Assert.True(envelope.IsSilent);
        Assert.All(envelope.Bars, bar => Assert.Equal(0, bar));
    }
}

public sealed class SpringTests
{
    [Fact]
    public void It_arrives_in_about_its_response_time_without_overshooting()
    {
        var spring = new Spring(0, response: 0.35) { Target = 100 };
        var time = 0.0;
        var highest = 0.0;
        while (!spring.IsSettled && time < 5)
        {
            spring.Step(1 / 60.0);
            time += 1 / 60.0;
            highest = Math.Max(highest, spring.Value);
        }
        Assert.InRange(time, 0.3, 0.9);
        Assert.True(highest <= 100.000001, $"overshot to {highest}");
        Assert.Equal(100, spring.Value);
        Assert.Equal(0, spring.Velocity);
    }

    [Fact]
    public void A_new_target_mid_flight_turns_from_where_it_is_and_as_fast_as_it_goes()
    {
        var spring = new Spring(0) { Target = 100 };
        for (var frame = 0; frame < 6; frame++) spring.Step(1 / 60.0);
        var (value, velocity) = (spring.Value, spring.Velocity);
        Assert.True(velocity > 0);

        spring.Target = 0;
        spring.Step(1 / 1000.0);
        // No jump: one millisecond later it is almost where it was, still moving on.
        Assert.InRange(spring.Value, value, value + velocity / 500);
        for (var frame = 0; frame < 120; frame++) spring.Step(1 / 60.0);
        Assert.Equal(0, spring.Value);
    }

    [Fact]
    public void A_long_frame_moves_it_along_the_same_curve()
    {
        var fine = new Spring(0) { Target = 1 };
        for (var frame = 0; frame < 10; frame++) fine.Step(0.01);
        var coarse = new Spring(0) { Target = 1 };
        coarse.Step(0.1);
        Assert.Equal(fine.Value, coarse.Value, 9);
        coarse.Step(10);
        Assert.Equal(1, coarse.Value, 6);
    }

    /// <summary>
    /// The side bar's opening: a spring with a half-pixel tolerance is most of
    /// the way there early, never moves at one constant speed, and is done in
    /// well under half a second instead of creeping the last hundredths.
    /// </summary>
    [Fact]
    public void With_a_pixel_tolerance_it_eases_out_and_is_done_early()
    {
        var spring = new Spring(32, response: 0.28) { Tolerance = 0.5, Target = 200 };
        var steps = new List<double>();
        var frames = 0;
        var previous = spring.Value;
        while (!spring.IsSettled && frames < 200)
        {
            spring.Step(1 / 60.0);
            frames++;
            steps.Add(spring.Value - previous);
            previous = spring.Value;
        }
        Assert.Equal(200, spring.Value);
        Assert.InRange(frames, 12, 26);
        Assert.True(steps.Take(9).Sum() > 0.8 * 168, $"{steps.Take(9).Sum():0.0} of 168 after nine frames");
        // Ease-out after its first few frames: each step smaller than the one
        // before, up to the last, which only puts it on the target from under
        // half a pixel away.
        for (var index = 4; index < steps.Count - 2; index++)
            Assert.True(steps[index + 1] <= steps[index] + 1e-9, $"frame {index + 1} moved {steps[index + 1]:0.00} after {steps[index]:0.00}");
        Assert.True(steps[^1] < 0.5 + steps[^2], $"the last frame jumped {steps[^1]:0.00}");
    }

    [Fact]
    public void Snap_puts_it_at_rest()
    {
        var spring = new Spring(0) { Target = 5 };
        spring.Step(0.05);
        spring.Snap(3);
        Assert.True(spring.IsSettled);
        Assert.Equal(3, spring.Value);
    }
}
