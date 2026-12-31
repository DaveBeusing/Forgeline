namespace ForgeLine.Combat;

/// <summary>What the head of a missile can do that finds its target in the air by itself.</summary>
/// <param name="LockTicks">How long the shooter has to keep the target in sight before the first missile leaves.</param>
/// <param name="TurnRadiansPerSecond">How fast the missile can turn. A target that crosses close by gets away from it.</param>
/// <param name="CeilingMeters">Height over the ground up to which it finds a target.</param>
public sealed record MissileSeeker(int LockTicks, float TurnRadiansPerSecond, float CeilingMeters)
{
    public bool IsValid => LockTicks >= 0 && float.IsFinite(TurnRadiansPerSecond) && TurnRadiansPerSecond > 0 &&
        float.IsFinite(CeilingMeters) && CeilingMeters > 0;
}
