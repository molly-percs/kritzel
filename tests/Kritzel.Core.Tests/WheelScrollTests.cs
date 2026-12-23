using Kritzel.Core.Dock;

namespace Kritzel.Core.Tests;

public sealed class WheelScrollTests
{
    [Theory]
    [InlineData(-120, 48)]
    [InlineData(-240, 96)]
    [InlineData(120, -48)]
    public void A_wheel_notch_moves_the_page_48_pixels(int delta, double moved)
    {
        Assert.True(WheelScroll.IsNotch(delta));
        Assert.Equal(500 + moved, WheelScroll.Target(500, delta, 2000));
    }

    [Theory]
    [InlineData(-7)]
    [InlineData(-30)]
    [InlineData(45)]
    public void A_touchpad_moves_the_page_by_the_pixel(int delta)
    {
        Assert.False(WheelScroll.IsNotch(delta));
        Assert.Equal(500 - delta, WheelScroll.Target(500, delta, 2000));
    }

    [Fact]
    public void Quick_notches_add_up_from_where_the_page_is_heading()
    {
        var target = 0.0;
        for (var notch = 0; notch < 3; notch++) target = WheelScroll.Target(target, -120, 2000);
        Assert.Equal(144, target);
    }

    [Fact]
    public void The_page_stays_between_its_top_and_its_end()
    {
        Assert.Equal(0, WheelScroll.Target(20, 120, 2000));
        Assert.Equal(2000, WheelScroll.Target(1990, -120, 2000));
        Assert.Equal(0, WheelScroll.Target(0, -120, 0));
    }

    [Fact]
    public void A_glide_toward_a_new_notch_keeps_its_speed_and_arrives_without_overshoot()
    {
        var spring = new Spring(0) { Target = 48 };
        for (var frame = 0; frame < 5; frame++) spring.Step(1 / 60.0);
        var speed = spring.Velocity;
        Assert.True(speed > 0);
        // A second notch mid-glide moves the target; the page carries on from its speed.
        spring.Target = WheelScroll.Target(spring.Target, -120, 2000);
        Assert.Equal(speed, spring.Velocity);
        var highest = 0.0;
        for (var frame = 0; frame < 120; frame++)
        {
            spring.Step(1 / 60.0);
            highest = Math.Max(highest, spring.Value);
        }
        Assert.Equal(96, spring.Value);
        Assert.True(highest <= 96 + 1e-9);
    }
}
