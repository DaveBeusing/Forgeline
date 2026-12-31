using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Belongs to every unit with seeking missiles: the target that the seeker holds and for how long.</summary>
/// <param name="HeldAt">The last tick in which nothing stood in the way.</param>
public readonly record struct SeekerLock(EntityId Target, SimulationTick StartedAt, SimulationTick HeldAt)
{
    private const float StandingMetersPerSecond = .5f;

    /// <summary>Whether the target flies low enough. Always true for weapons without a seeker.</summary>
    public static bool Reaches(ITerrainQuery? terrain, WeaponDefinition weapon, Vector3 target)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        return weapon.Seeker is not { } seeker || terrain is null || !terrain.TrySampleHeight(target.X, target.Z, out float ground) || target.Y - ground <= seeker.CeilingMeters;
    }

    /// <summary>From 0 to 1, or nothing while the seeker looks at no target.</summary>
    public float? Progress(MissileSeeker seeker, SimulationTick tick)
    {
        ArgumentNullException.ThrowIfNull(seeker);
        return !Target.IsValid || tick.Value > HeldAt.Value + 1 ? null
            : seeker.LockTicks == 0 ? 1 : Math.Clamp((tick.Value - StartedAt.Value) / (float)seeker.LockTicks, 0, 1);
    }

    /// <summary>Goes on with the lock for this tick, or begins a new one. True when the missile may leave. Whoever walks cannot aim.</summary>
    internal static bool Hold(SimulationContext context, EntityId shooter, EntityId target, MissileSeeker seeker)
    {
        if (context.Entities.TryGetComponent(shooter, out GroundMovementState movement) && movement.Velocity.LengthSquared() > StandingMetersPerSecond * StandingMetersPerSecond) return false;
        SeekerLock held = context.Entities.TryGetComponent(shooter, out SeekerLock known) && known.Target == target && context.Tick.Value <= known.HeldAt.Value + 1
            ? known with { HeldAt = context.Tick }
            : new(target, context.Tick, context.Tick);
        if (context.Entities.HasComponent<SeekerLock>(shooter)) context.Entities.SetComponent(shooter, held);
        return context.Tick.Value >= held.StartedAt.Value + (ulong)seeker.LockTicks;
    }
}

/// <summary>A missile in flight that finds its target by itself. The shooter is free as soon as it has left.</summary>
public readonly record struct SeekingMissile(EntityId Target, SimulationTick LaunchedAt, MissileLoss Loss)
{
    private const float LostTurnRadians = .5f, LostDive = .35f;

    internal static SeekingMissile Fly(SimulationContext context, EntityId projectile, SeekingMissile missile, Vector3 position, MissileSeeker seeker, ref ProjectileState state)
    {
        if (missile.Loss != MissileLoss.None) return missile;
        EntityRegistry entities = context.Entities;
        if (!entities.IsAlive(missile.Target) || !entities.TryGetComponent(missile.Target, out WorldTransform place) ||
            entities.TryGetComponent(missile.Target, out HealthState health) && health.IsDepleted) return missile.Lose(projectile, MissileLoss.TargetGone, ref state);
        if (FlareLauncher.Deceives(entities, missile.Target, position, context.Tick)) return missile.Lose(projectile, MissileLoss.Flares, ref state);
        float speed = state.Velocity.Length();
        Vector3 way = place.Position - position;
        if (speed <= 0 || way.LengthSquared() < .0001f) return missile;
        Vector3 flight = entities.TryGetComponent(missile.Target, out AirMovementState air) ? air.Velocity : Vector3.Zero;
        // It flies to where the target will be, as far as it can turn.
        Vector3 aim = Vector3.Normalize(way + flight * (way.Length() / speed)), ahead = state.Velocity / speed;
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(ahead, aim), -1, 1)), turn = seeker.TurnRadiansPerSecond * (float)context.TickDuration.TotalSeconds;
        if (angle > turn)
        {
            Vector3 axis = Vector3.Cross(ahead, aim);
            axis = axis.LengthSquared() > .000001f ? Vector3.Normalize(axis) : Vector3.UnitY;
            aim = Vector3.Normalize(Vector3.Transform(ahead, Quaternion.CreateFromAxisAngle(axis, turn)));
        }

        state = state with { Velocity = aim * speed };
        return missile;
    }

    /// <summary>It turns away from the target and falls to the ground.</summary>
    internal SeekingMissile Lose(EntityId projectile, MissileLoss loss, ref ProjectileState state)
    {
        // To which side it turns depends only on the missile, so replays match.
        float turn = projectile.Index % 2 == 0 ? LostTurnRadians : -LostTurnRadians, speed = state.Velocity.Length();
        Vector3 turned = Vector3.Transform(state.Velocity with { Y = 0 }, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn));
        turned = turned.LengthSquared() > .0001f ? Vector3.Normalize(turned) : Vector3.UnitZ;
        state = state with { Velocity = Vector3.Normalize(turned - Vector3.UnitY * LostDive) * speed };
        return this with { Loss = loss };
    }
}
