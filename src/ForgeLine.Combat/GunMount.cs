namespace ForgeLine.Combat;

/// <summary>A gun that needs time to turn. It keeps its direction when the vehicle below it turns.</summary>
/// <param name="HeadingRadians">Direction in the world. 0 looks along +Z, and positive angles turn to +X.</param>
public readonly record struct GunMount(float HeadingRadians)
{
    /// <summary>A gun fires when it points at its target this closely.</summary>
    public const float ReadyRadians = 0.06f;

    public GunMount TurnedTowards(float heading, float mostRadians) =>
        new(Wrap(HeadingRadians + Math.Clamp(Wrap(heading - HeadingRadians), -mostRadians, mostRadians)));

    public bool PointsAt(float heading) => MathF.Abs(Wrap(heading - HeadingRadians)) <= ReadyRadians;

    private static float Wrap(float radians) => MathF.IEEERemainder(radians, MathF.Tau);
}
