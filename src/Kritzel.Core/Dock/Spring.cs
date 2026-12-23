namespace Kritzel.Core.Dock;

/// <summary>
/// One value that moves towards a target like a critically damped spring: as
/// fast as it can without overshooting, and from wherever it is and however fast
/// it is already going. A new target mid-flight bends the motion rather than
/// restarting it, which is what makes an animation interruptible.
/// </summary>
/// <remarks>
/// The step is the spring's exact solution, not a numerical integration, so a
/// long frame — a busy dispatcher, a dropped vsync — moves it further along the
/// same curve instead of making it jump or ring. Damping is fixed at 1.0: the
/// bar at the screen edge should arrive, not bounce.
/// </remarks>
public struct Spring
{

    /// <param name="value">Where it starts, at rest.</param>
    /// <param name="response">
    /// Roughly how long, in seconds, the motion takes: the period the spring would
    /// swing with if it were not damped. 0.3 to 0.4 s reads as quick but unhurried.
    /// </param>
    public Spring(double value, double response = 0.35)
    {
        Value = value;
        Target = value;
        Velocity = 0;
        Response = response;
    }

    public double Value { get; private set; }

    /// <summary>Units per second.</summary>
    public double Velocity { get; private set; }

    public double Target { get; set; }

    public double Response { get; set; }

    /// <summary>
    /// Closer than this counts as arrived, as long as it would also cover no
    /// more than this in a sixtieth of a second. A hundredth by default; half a
    /// pixel for something drawn on screen, where the spring's long creep over
    /// the last few hundredths is invisible and would only cost frames.
    /// </summary>
    public double Tolerance { get; init; } = 0.01;

    public readonly bool IsSettled => Math.Abs(Value - Target) < Tolerance && Math.Abs(Velocity) < Tolerance * 60;

    /// <summary>Moves on by <paramref name="seconds"/>; arrived, it snaps onto the target and stops.</summary>
    public void Step(double seconds)
    {
        if (seconds <= 0) return;
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
            return;
        }
        // x(t) = target + (c1 + c2·t)·e^(−ωt), the critically damped solution
        // through the present value and velocity.
        var omega = 2 * Math.PI / Math.Max(Response, 0.001);
        var c1 = Value - Target;
        var c2 = Velocity + omega * c1;
        var decay = Math.Exp(-omega * seconds);
        Value = Target + (c1 + c2 * seconds) * decay;
        Velocity = (c2 - omega * (c1 + c2 * seconds)) * decay;
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
        }
    }

    /// <summary>Puts it at <paramref name="value"/> and at rest there — where there is to be no motion at all.</summary>
    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }
}
