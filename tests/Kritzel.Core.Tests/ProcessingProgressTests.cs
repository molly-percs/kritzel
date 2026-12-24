using Kritzel.Core.Processing;

namespace Kritzel.Core.Tests;

public sealed class ProcessingProgressTests
{
    /// <summary>A clock the test moves by hand.</summary>
    private sealed class Clock
    {
        public TimeSpan Now { get; set; }
        public void Pass(double seconds) => Now += TimeSpan.FromSeconds(seconds);
    }

    private static (ProcessingProgress Progress, Clock Clock) Started(bool transcribes = true)
    {
        var clock = new Clock();
        var progress = new ProcessingProgress(transcribes, () => clock.Now);
        progress.Begin(transcribes ? ProgressStep.Transcribing : ProgressStep.Speakers);
        return (progress, clock);
    }

    [Fact]
    public void Finished_chunks_are_the_transcription_share_of_the_bar()
    {
        var (progress, clock) = Started();
        progress.Plan(600);
        Assert.Equal(0, progress.Fraction);
        for (var chunk = 0; chunk < 10; chunk++)
        {
            progress.Piece(chunk * 60, 60);
            clock.Pass(30);
            progress.Finished((chunk + 1) * 60);
            Assert.Equal(0.85 * (chunk + 1) / 10, progress.Fraction, 6);
        }
    }

    [Fact]
    public void Within_a_chunk_the_bar_creeps_by_the_measured_pace_but_stays_below_the_next_milestone()
    {
        var (progress, clock) = Started();
        progress.Plan(600);
        // The first chunk took 30 s; the second is expected to take as long.
        progress.Piece(0, 60);
        clock.Pass(30);
        progress.Finished(60);
        var milestone = progress.Fraction;
        progress.Piece(60, 60);
        clock.Pass(15);
        var halfway = progress.Fraction;
        Assert.InRange(halfway, milestone + 0.02, milestone + 0.085 * ProcessingProgress.PieceCap);
        clock.Pass(30);
        var late = progress.Fraction;
        Assert.True(late > halfway);
        Assert.True(late >= milestone + 0.085 * 0.8, $"After the expected time the bar stood at {late}.");
        // Hours late it is still below the chunk's end.
        clock.Pass(3600);
        Assert.True(progress.Fraction < 0.85 * 2 / 10, $"The bar reached {progress.Fraction} before the chunk ended.");
        Assert.Equal(0.85 * ProcessingProgress.PieceCap * 0.1 + milestone, progress.Fraction, 3);
    }

    [Fact]
    public void Before_anything_was_measured_the_guess_paces_the_first_chunk()
    {
        var (progress, clock) = Started();
        progress.Plan(120, secondsPerUnit: 0.5);
        progress.Piece(0, 60);
        clock.Pass(30);
        // Expected 30 s, so after 30 s it is most of the way through its cap of the chunk.
        Assert.InRange(progress.Fraction, 0.85 * 0.5 * 0.75, 0.85 * 0.5 * ProcessingProgress.PieceCap);
    }

    [Fact]
    public void The_bar_never_goes_backwards()
    {
        var (progress, clock) = Started();
        progress.Plan(180);
        progress.Piece(0, 60);
        clock.Pass(20);
        progress.Finished(60);
        progress.Piece(60, 60);
        clock.Pass(15);
        var before = progress.Fraction;
        // Live transcription preempted the pass and the file starts over.
        progress.Piece(0, 60);
        progress.Finished(30);
        clock.Pass(1);
        Assert.True(progress.Fraction >= before);
        // A late report of an earlier step changes nothing either.
        progress.Begin(ProgressStep.Summary);
        var summary = progress.Fraction;
        progress.Begin(ProgressStep.Speakers);
        progress.Begin(ProgressStep.Transcribing);
        Assert.True(progress.Fraction >= summary);
        var last = 0.0;
        for (var second = 0; second < 600; second++)
        {
            clock.Pass(1);
            var now = progress.Fraction;
            Assert.True(now >= last);
            last = now;
        }
    }

    [Fact]
    public void Each_step_starts_where_the_one_before_ends_and_only_complete_fills_the_bar()
    {
        var (progress, clock) = Started();
        progress.Plan(60);
        progress.Piece(0, 60);
        clock.Pass(10);
        progress.Finished(60);
        Assert.Equal(0.85, progress.Fraction, 6);
        progress.Begin(ProgressStep.Speakers);
        Assert.Equal(0.85, progress.Fraction, 6);
        progress.Begin(ProgressStep.Summary, TimeSpan.FromSeconds(20));
        Assert.Equal(0.90, progress.Fraction, 6);
        clock.Pass(20);
        // Nearly through the summary after the time it was expected to take.
        Assert.InRange(progress.Fraction, 0.96, 0.98);
        progress.Begin(ProgressStep.Finishing);
        clock.Pass(86_400);
        Assert.True(progress.Fraction < 1);
        Assert.True(progress.Fraction <= ProcessingProgress.MostBeforeDone);
        Assert.True(progress.Fraction > 0.99);
        progress.Complete();
        Assert.Equal(1, progress.Fraction);
        Assert.True(progress.IsComplete);
    }

    [Fact]
    public void Without_anything_to_count_a_step_creeps_toward_its_cap_and_never_past_it()
    {
        var (progress, clock) = Started();
        // A cloud engine reports nothing until it answers.
        progress.Begin(ProgressStep.Transcribing, TimeSpan.FromSeconds(60));
        var last = 0.0;
        for (var second = 0; second < 3600; second += 5)
        {
            clock.Pass(5);
            var now = progress.Fraction;
            Assert.True(now >= last);
            Assert.True(now < 0.85 * ProcessingProgress.StepCap + 1e-9);
            last = now;
        }
        Assert.Equal(0.85 * ProcessingProgress.StepCap, last, 3);
    }

    [Fact]
    public void A_session_that_needs_no_transcript_gives_the_whole_bar_to_the_later_steps()
    {
        var (progress, clock) = Started(transcribes: false);
        Assert.Equal(0, progress.Fraction);
        progress.Begin(ProgressStep.Transcribing);
        progress.Begin(ProgressStep.Summary);
        Assert.Equal(5.0 / 15, progress.Fraction, 6);
        clock.Pass(600);
        Assert.InRange(progress.Fraction, 0.8, 13.0 / 15);
    }

    [Fact]
    public void Looking_for_private_talk_takes_its_share_from_transcribing()
    {
        var clock = TimeSpan.Zero;
        var progress = new ProcessingProgress(clock: () => clock, privateTalk: true);
        progress.Plan(60);
        progress.Finished(60);
        Assert.Equal(0.80, progress.Fraction, 6);
        progress.Begin(ProgressStep.Speakers);
        progress.Begin(ProgressStep.PrivateTalk);
        Assert.Equal(0.85, progress.Fraction, 6);
        progress.Begin(ProgressStep.Speakers);
        Assert.Equal(0.85, progress.Fraction, 6);
        progress.Begin(ProgressStep.Summary);
        Assert.Equal(0.90, progress.Fraction, 6);
    }

    [Fact]
    public void A_pass_that_does_not_look_for_private_talk_has_no_place_for_it()
    {
        var clock = TimeSpan.Zero;
        var progress = new ProcessingProgress(clock: () => clock);
        progress.Begin(ProgressStep.PrivateTalk);
        Assert.Equal(0, progress.Fraction);
        progress.Begin(ProgressStep.Speakers);
        Assert.Equal(0.85, progress.Fraction, 6);
        progress.Begin(ProgressStep.Summary);
        Assert.Equal(0.90, progress.Fraction, 6);
    }

    [Fact]
    public void The_measured_pace_is_what_a_second_of_audio_took()
    {
        var (progress, clock) = Started();
        progress.Plan(120);
        Assert.Null(progress.MeasuredSecondsPerUnit);
        progress.Piece(0, 60);
        clock.Pass(45);
        progress.Finished(60);
        Assert.Equal(0.75, progress.MeasuredSecondsPerUnit!.Value, 6);
    }
}
