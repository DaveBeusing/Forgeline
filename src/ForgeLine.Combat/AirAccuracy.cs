using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Combat;

/// <summary>
/// Chance to hit a target in flight. It falls with the angle that the target covers each second as seen from the
/// weapon, so one that crosses fast is harder to hit than one that comes closer.
/// </summary>
public readonly record struct AirAccuracy
{
    /// <param name="hitChance">Chance against a target that hangs in the air.</param>
    /// <param name="trackingRadiansPerSecond">Angle per second at which only half of that is left.</param>
    /// <param name="droneFraction">Part of the chance that is left against something as small as a drone.</param>
    public AirAccuracy(float hitChance, float trackingRadiansPerSecond, float droneFraction = 1.0f)
    {
        if (!(droneFraction is > 0.0f and <= 1.0f)) throw new ArgumentOutOfRangeException(nameof(droneFraction));
        if (!(hitChance is > 0.0f and <= 1.0f)) throw new ArgumentOutOfRangeException(nameof(hitChance));
        if (!float.IsFinite(trackingRadiansPerSecond) || trackingRadiansPerSecond <= 0.0f)
            throw new ArgumentOutOfRangeException(nameof(trackingRadiansPerSecond));
        HitChance = hitChance;
        TrackingRadiansPerSecond = trackingRadiansPerSecond;
        DroneFraction = droneFraction;
    }

    public float HitChance { get; }

    public float TrackingRadiansPerSecond { get; }

    public float DroneFraction { get; }

    public float ChanceAt(Vector3 toTarget, Vector3 targetVelocity, TargetClass? targetClass = null)
    {
        float chance = targetClass == TargetClass.Drone ? HitChance * DroneFraction : HitChance;
        float distance = toTarget.Length();
        if (distance < 0.001f) return chance;
        float crossing = Vector3.Cross(toTarget / distance, targetVelocity).Length() / distance;
        return chance / (1.0f + crossing / TrackingRadiansPerSecond);
    }

    /// <summary>Depends only on who shoots at whom and when, so every replay gives the same result.</summary>
    public bool Hits(EntityId source, EntityId target, SimulationTick tick, Vector3 toTarget, Vector3 targetVelocity, TargetClass? targetClass = null)
    {
        ulong hash = (tick.Value + 1) * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)source.Index * 0xC2B2AE3D27D4EB4FUL ^
            (ulong)(uint)target.Index * 0x165667B19E3779F9UL;
        hash = (hash ^ hash >> 30) * 0xBF58476D1CE4E5B9UL;
        hash = (hash ^ hash >> 27) * 0x94D049BB133111EBUL;
        return (hash >> 40) / (float)(1 << 24) < ChanceAt(toTarget, targetVelocity, targetClass);
    }
}
