namespace GlazeShell.Core.Display;

/// <summary>A critically damped dock spring. Retargeting keeps velocity, so icons do not jump as the cursor moves.</summary>
public readonly record struct DockSpring(double Position, double Velocity = 0)
{
    private const double Response = 25.0;

    public DockSpring Advance(double target, double seconds)
    {
        if (seconds <= 0) return this;

        var offset = Position - target;
        var slope = Velocity + Response * offset;
        var decay = Math.Exp(-Response * seconds);
        return new(target + (offset + slope * seconds) * decay, (Velocity - Response * slope * seconds) * decay);
    }

    public bool IsSettled(double target, double tolerance) =>
        Math.Abs(Position - target) <= tolerance && Math.Abs(Velocity) <= tolerance * Response;
}
