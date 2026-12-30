using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A weapon that has to be set up before it fires, and then only covers one direction.</summary>
public readonly record struct WeaponSetup
{
    public WeaponSetup(int ticks, float arcDegrees)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticks);
        if (!float.IsFinite(arcDegrees) || arcDegrees is <= 0 or > 360) throw new ArgumentOutOfRangeException(nameof(arcDegrees));
        Ticks = ticks;
        ArcDegrees = arcDegrees;
    }

    public int Ticks { get; }
    /// <summary>The whole angle that the weapon covers.</summary>
    public float ArcDegrees { get; }
}

public enum WeaponSetupStatus : byte
{
    /// <summary>The crew carries the weapon.</summary>
    Packed = 0,
    SettingUp = 1,
    Ready = 2
}

/// <param name="Direction">Level direction in which the weapon points, or will point.</param>
/// <param name="ChangedAt">When the current status began.</param>
/// <param name="ReadyAt">When the weapon can fire. Only meaningful once it is being set up.</param>
public readonly record struct WeaponSetupState(WeaponSetup Setup, WeaponSetupStatus Status, Vector3 Direction, SimulationTick ChangedAt, SimulationTick ReadyAt);

/// <summary>
/// Crews set up as soon as they stand and pack up when they move. They turn the weapon, which takes as long as setting it up,
/// for an ordered target and when they are shot at from a direction that the weapon does not cover.
/// </summary>
public sealed class WeaponSetupSystem : ISimulationSystem
{
    /// <summary>A crew pushed aside by others does not count as moving.</summary>
    private const float MovingMetersPerSecond = .5f;
    private const int UnderFireTicks = FixedTickClock.DefaultTicksPerSecond;

    // After movement and before the targets are chosen.
    public SimulationPhase Phase => SimulationPhase.Movement;

    /// <summary>Whether the weapon can be pointed at this place without setting it up again. A carried weapon can still go anywhere.</summary>
    public static bool Covers(EntityRegistry entities, EntityId unit, Vector3 from, Vector3 to)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return !entities.TryGetComponent(unit, out WeaponSetupState state) || state.Status == WeaponSetupStatus.Packed || Covers(state, to - from);
    }

    /// <summary>Whether nothing about the setup keeps the unit from firing at this place now.</summary>
    public static bool CanFire(EntityRegistry entities, EntityId unit, Vector3 from, Vector3 to)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return !entities.TryGetComponent(unit, out WeaponSetupState state) || state.Status == WeaponSetupStatus.Ready && Covers(state, to - from);
    }

    public static bool Covers(in WeaponSetupState state, Vector3 offset)
    {
        Vector2 way = new(offset.X, offset.Z), ahead = new(state.Direction.X, state.Direction.Z);
        return way == Vector2.Zero || Vector2.Dot(way, ahead) >= way.Length() * MathF.Cos(state.Setup.ArcDegrees * MathF.PI / 360) - 1e-3f;
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        foreach (EntityId unit in entities.Query<WeaponSetupState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            WeaponSetupState state = entities.GetComponent<WeaponSetupState>(unit), next = state;
            WorldTransform transform = entities.GetComponent<WorldTransform>(unit);
            GroundMovementState movement = entities.TryGetComponent(unit, out GroundMovementState moving) ? moving : default;
            if (new Vector2(movement.Velocity.X, movement.Velocity.Z).LengthSquared() > MovingMetersPerSecond * MovingMetersPerSecond || movement.Status == GroundMovementStatus.Moving && !Halted(entities, unit))
            {
                if (state.Status != WeaponSetupStatus.Packed) next = state with { Status = WeaponSetupStatus.Packed, ChangedAt = context.Tick };
            }
            else
            {
                Vector3? wanted = Wanted(context, unit, transform.Position, state);
                if (state.Status == WeaponSetupStatus.Packed) next = Begin(state, wanted ?? Ahead(movement.HeadingRadians), context.Tick);
                else if (wanted is { } direction && !Covers(state, direction)) next = Begin(state, direction, context.Tick);
                else if (state.Status == WeaponSetupStatus.SettingUp && context.Tick >= state.ReadyAt) next = state with { Status = WeaponSetupStatus.Ready, ChangedAt = context.Tick };
            }
            if (next == state) continue;
            entities.SetComponent(unit, next);
            if (next.Status != WeaponSetupStatus.SettingUp || state.Status == WeaponSetupStatus.SettingUp && next.Direction == state.Direction) continue;
            // A weapon that turns on its vehicle does not turn the vehicle.
            if (next.Setup.ArcDegrees >= 360) continue;
            float heading = MathF.Atan2(next.Direction.X, next.Direction.Z);
            entities.SetComponent(unit, transform with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            if (entities.HasComponent<GroundMovementState>(unit)) entities.SetComponent(unit, movement with { HeadingRadians = GroundMovementState.NormalizeAngle(heading) });
        }
    }

    private static bool Halted(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out TacticalMovementConstraint constraint) && !constraint.CanMove;

    private static WeaponSetupState Begin(in WeaponSetupState state, Vector3 direction, SimulationTick now)
    {
        direction.Y = 0;
        return state with
        {
            Status = WeaponSetupStatus.SettingUp, Direction = direction.LengthSquared() < 1e-6f ? state.Direction : Vector3.Normalize(direction),
            ChangedAt = now, ReadyAt = new(now.Value + (ulong)state.Setup.Ticks)
        };
    }

    /// <summary>What the crew would like to point the weapon at, if it has a reason.</summary>
    private static Vector3? Wanted(SimulationContext context, EntityId unit, Vector3 position, in WeaponSetupState state)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(unit, out AreaFire area)) return area.Center - position;
        if (entities.TryGetComponent(unit, out FireMissionState mission) && mission.Status is not (FireMissionStatus.Complete or FireMissionStatus.Cancelled)) return mission.TargetPosition - position;
        // The tactical state names an ordered target only while the own side knows where it is.
        if (entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind == CombatOrderKind.Attack &&
            entities.TryGetComponent(unit, out TacticalCombatState tactical) && tactical.HasLastLegitimateTargetPosition) return tactical.LastLegitimateTargetPosition - position;
        if (entities.TryGetComponent(unit, out WeaponState weapon) && weapon.Target.IsValid && entities.TryGetComponent(weapon.Target, out WorldTransform target)) return target.Position - position;
        return state.Status != WeaponSetupStatus.Packed && entities.TryGetComponent(unit, out SuppressionState fire) && fire.LastImpactTick.Value > 0 &&
            context.Tick.Value - fire.LastImpactTick.Value <= UnderFireTicks && fire.FireDirection != Vector3.Zero ? -fire.FireDirection : null;
    }

    private static Vector3 Ahead(float heading) => new(MathF.Sin(heading), 0, MathF.Cos(heading));
}
