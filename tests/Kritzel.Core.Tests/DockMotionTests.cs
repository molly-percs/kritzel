using Kritzel.Core.Dock;

namespace Kritzel.Core.Tests;

public sealed class PointerVisitTests
{
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(20);

    private static int LooksUntil(PointerVisit visit, bool onGlass, bool quiet, Func<bool> reached)
    {
        for (var looks = 1; looks < 100; looks++)
        {
            visit.Look(onGlass, pressed: false, carried: false, quiet, Look);
            if (reached()) return looks;
        }
        throw new InvalidOperationException("The bar never answered.");
    }

    [Theory]
    [InlineData(false, 100)]
    [InlineData(true, 250)]
    public void The_bar_opens_only_for_a_pointer_that_rests_on_it(bool quiet, int milliseconds)
    {
        var visit = new PointerVisit();
        // The first look finds the pointer there and counts for nothing: it may have arrived just now.
        var looks = LooksUntil(visit, onGlass: true, quiet, () => visit.Hovered);
        Assert.Equal((int)Math.Ceiling(milliseconds / Look.TotalMilliseconds) + 1, looks);

        LooksUntil(visit, onGlass: false, quiet, () => !visit.Hovered);
        // A pointer that only passes over does not open it, however often it does.
        for (var pass = 0; pass < 10; pass++)
        {
            visit.Look(onGlass: true, pressed: false, carried: false, quiet, Look);
            visit.Look(onGlass: true, pressed: false, carried: false, quiet, Look);
            Assert.False(visit.Hovered);
            visit.Look(onGlass: false, pressed: false, carried: false, quiet, Look);
        }
    }

    [Fact]
    public void A_pointer_that_slips_off_for_a_moment_keeps_the_bar_open()
    {
        var visit = new PointerVisit();
        LooksUntil(visit, onGlass: true, quiet: false, () => visit.Hovered);
        visit.Look(onGlass: false, pressed: false, carried: false, quiet: false, Look);
        visit.Look(onGlass: false, pressed: false, carried: false, quiet: false, Look);
        Assert.True(visit.Hovered);
        visit.Look(onGlass: true, pressed: false, carried: false, quiet: false, Look);
        Assert.True(visit.Hovered);
    }

    [Fact]
    public void After_a_click_the_pointer_has_to_leave_and_come_back()
    {
        var visit = new PointerVisit();
        LooksUntil(visit, onGlass: true, quiet: false, () => visit.Hovered);
        visit.Disarm();
        visit.End();
        for (var look = 0; look < 50; look++) visit.Look(onGlass: true, pressed: false, carried: false, quiet: false, Look);
        Assert.False(visit.Hovered);

        visit.Look(onGlass: false, pressed: false, carried: false, quiet: false, Look);
        Assert.False(visit.Disarmed);
        LooksUntil(visit, onGlass: true, quiet: false, () => visit.Hovered);
    }

    [Fact]
    public void Held_down_it_counts_as_pointed_at_and_carried_it_does_not()
    {
        var visit = new PointerVisit();
        visit.Look(onGlass: false, pressed: true, carried: false, quiet: false, Look);
        Assert.True(visit.Over);
        visit.Look(onGlass: true, pressed: false, carried: true, quiet: false, Look);
        Assert.False(visit.Over);
    }
}

public sealed class DockMotionTests
{
    private const double Frame = 1 / 60.0;
    private static readonly DockPose Folded = new(32, 60, Open: false, Shown: true, Pill: false, Lying: false);
    private static readonly DockPose Open = Folded with { Width = 220, Height = 140, Open = true };

    private static double Run(DockMotion motion, DockPose to, Action? each = null)
    {
        var seconds = 0.0;
        do
        {
            motion.Step(to, Frame, reduced: false);
            each?.Invoke();
            seconds += Frame;
            Assert.True(seconds < 3, "The bar never came to rest.");
        } while (!motion.AtRest);
        return seconds;
    }

    [Fact]
    public void It_opens_in_one_direction_and_folds_quicker_than_it_opened()
    {
        var motion = new DockMotion();
        motion.Settle(Folded);
        var width = motion.Width;
        var opening = Run(motion, Open, () =>
        {
            Assert.InRange(motion.Width, width, Open.Width + 0.5);
            width = motion.Width;
        });
        Assert.Equal((Open.Width, Open.Height, 1), (motion.Width, motion.Height, motion.Reveal));

        var folding = Run(motion, Folded);
        Assert.Equal((Folded.Width, Folded.Height, 0), (motion.Width, motion.Height, motion.Reveal));
        Assert.True(folding < opening, $"Folding took {folding:0.00} s and opening {opening:0.00} s.");
    }

    [Fact]
    public void Called_back_half_way_it_turns_round_from_where_it_is()
    {
        var motion = new DockMotion();
        motion.Settle(Folded);
        for (var frame = 0; frame < 6; frame++) motion.Step(Open, Frame, reduced: false);
        var before = motion.Width;
        motion.Step(Folded, Frame, reduced: false);
        Assert.InRange(Math.Abs(motion.Width - before), 0, (Open.Width - Folded.Width) / 4);
        Run(motion, Folded);
        Assert.Equal(Folded.Width, motion.Width);
    }

    [Fact]
    public void A_movement_starts_with_one_frame_however_long_nothing_moved()
    {
        var motion = new DockMotion();
        motion.Settle(Folded);
        Assert.Equal(Frame, motion.Step(Open, 0.1, reduced: false), 6);
        // Under way, a long frame counts in full.
        Assert.Equal(0.1, motion.Step(Open, 0.1, reduced: false), 6);
    }

    [Theory]
    [InlineData(false, 32)]
    [InlineData(true, 60)]
    public void It_leaves_over_its_edge_by_its_thickness_and_the_gap(bool lying, double thickness)
    {
        var motion = new DockMotion();
        var there = Folded with { Lying = lying };
        motion.Settle(there);
        Assert.Equal((0, 1), (motion.Slide, motion.Opacity));
        Run(motion, there with { Shown = false });
        Assert.True(motion.Gone(reduced: false));
        Assert.Equal(0, motion.Opacity);
        Assert.Equal(thickness + DockGeometry.Gap, motion.Slide, 6);
    }

    [Fact]
    public void Without_animations_it_is_there_at_once_and_fades()
    {
        var motion = new DockMotion();
        motion.Place(Open with { Shown = false });
        motion.Step(Open, 0.08, reduced: true);
        Assert.Equal((Open.Width, 0), (motion.Width, motion.Slide));
        Assert.Equal(0.5, motion.Opacity, 6);
        motion.Step(Open, 0.08, reduced: true);
        Assert.Equal(1, motion.Opacity, 6);
    }

    [Fact]
    public void Carried_off_its_edge_it_follows_and_glides_into_the_dock_it_is_dropped_on()
    {
        var motion = new DockMotion();
        motion.Settle(Folded);
        motion.Lift(new DockPoint(1000, 500));
        motion.Follow(new DockPoint(600, 700));
        for (var frame = 0; frame < 60; frame++) motion.Step(Folded, Frame, reduced: false);
        Assert.Equal(new DockPoint(600, 700), motion.Centre);
        Assert.Equal(0, motion.Docked, 3);

        motion.Land(new DockPoint(22, 400));
        Assert.False(motion.Landed);
        for (var frame = 0; frame < 120 && !motion.Landed; frame++) motion.Step(Folded, Frame, reduced: false);
        Assert.True(motion.Landed);
        Assert.Equal(new DockPoint(22, 400), motion.Centre);
        Assert.Equal(1, motion.Docked);
    }
}
