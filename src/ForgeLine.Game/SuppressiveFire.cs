using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// The ground a unit fires at instead of an entity. Present only while the unit is in range with a clear shot.
/// </summary>
public readonly record struct AreaFire(Vector3 Center);

/// <summary>Suppresses infantry around the impacts of direct weapons, including shots that hit nobody.</summary>
public static class SuppressiveFire
{
    public const float AreaRadiusMeters = 10;

    /// <summary>Infantry also ducks along the last meters of a shot in front of its impact.</summary>
    public const float TrailMeters = 15;

    /// <summary>Impacts per tick that search for infantry. Later impacts of the same tick only do damage.</summary>
    public const int MaximumImpactsPerTick = 256;

    /// <summary>Entities checked per impact, in stable identity order.</summary>
    public const int MaximumCandidatesPerImpact = 128;

    private const float SightHeightMeters = 1.5f;

    /// <summary>Only for weapons that fire bursts. One aimed shot every few seconds keeps nobody down.</summary>
    public static bool CanSuppressArea(WeaponDefinition weapon) =>
        weapon is { Suppression: not null, DeliveryModel: WeaponDeliveryModel.Hitscan, FireIntervalTicks: < FixedTickClock.DefaultTicksPerSecond } &&
        weapon.Effectiveness.CanEngage(TargetClass.Infantry);

    /// <summary>Shots spread evenly over the area. The same unit and tick always give the same point.</summary>
    public static Vector3 ImpactPoint(Vector3 center, EntityId shooter, SimulationTick tick)
    {
        ulong hash = (tick.Value + 1) * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)shooter.Index * 0xC2B2AE3D27D4EB4FUL;
        hash = (hash ^ hash >> 30) * 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        float angle = (hash & 0xFFFF) * (MathF.Tau / 0x10000);
        float distance = MathF.Sqrt((hash >> 16 & 0xFFFF) / 65536f) * AreaRadiusMeters;
        return center + new Vector3(MathF.Cos(angle) * distance, 0, MathF.Sin(angle) * distance);
    }

    internal static bool HasLineOfFire(ILineOfFirePolicy policy, EntityId shooter, Vector3 position, Vector3 center) =>
        // No entity is targeted, so the shooter stands in for it. The policies only read the two positions.
        policy.HasLineOfFire(shooter, shooter, position, center + Vector3.UnitY * SightHeightMeters);

    /// <summary>Distance on the map between a unit and the last part of the shot.</summary>
    public static float DistanceToShot(Vector3 position, Vector3 impact, Vector3 direction)
    {
        Vector2 offset = new(position.X - impact.X, position.Z - impact.Z);
        Vector2 back = new(-direction.X, -direction.Z);
        if (back.LengthSquared() < .0001f) return offset.Length();
        back = Vector2.Normalize(back);
        return Vector2.Distance(offset, back * Math.Clamp(Vector2.Dot(offset, back), 0, TrailMeters));
    }
}

/// <summary>Orders units to keep an area under fire until they get another order or run out of ammunition.</summary>
public sealed class SuppressAreaCommand : ISimulationCommand
{
    private readonly EntityId[] _units;
    private readonly WeaponCatalog _weapons;

    public SuppressAreaCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, Vector3 center,
        SimulationTick submittedAtTick, WeaponCatalog weapons)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        TacticalCommandUtilities.ValidatePosition(center, nameof(center));
        _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
        Issuer = issuer;
        Center = center;
        SubmittedAtTick = submittedAtTick;
        _units = units.ToArray();
    }

    public PlayerId Issuer { get; }
    public Vector3 Center { get; }
    public SimulationTick SubmittedAtTick { get; }
    public int AcceptedTargetCount { get; private set; }
    public int RejectedTargetCount { get; private set; }

    /// <summary>True when the player owns selected combat units, but none has a suitable weapon.</summary>
    public bool LacksSuitableWeapon { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<EntityId> owned = TacticalCommandUtilities.FilterOwnedCombatUnits(context, Issuer, _units, out _);
        AcceptedTargetCount = 0;
        foreach (EntityId unit in owned)
        {
            if (!context.Entities.TryGetComponent(unit, out WeaponState weapon) ||
                !_weapons.TryGet(weapon.WeaponId, out WeaponDefinition? definition) ||
                !SuppressiveFire.CanSuppressArea(definition!)) continue;
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            TacticalCommandUtilities.SetOrder(context, unit, new CombatOrderState(CombatOrderKind.SuppressArea, Issuer,
                EntityId.Invalid, Center, hasDestination: true, context.Entities.GetComponent<WorldTransform>(unit).Position,
                pursuitLeashMeters: 0, FormationTemplate.Compact, SubmittedAtTick, context.Tick));
            AcceptedTargetCount++;
        }
        RejectedTargetCount = _units.Length - AcceptedTargetCount;
        LacksSuitableWeapon = AcceptedTargetCount == 0 && owned.Count > 0;
    }

    /// <summary>Out of ammunition: the unit holds its position, so that it defends itself after a resupply.</summary>
    internal static void HoldPosition(SimulationContext context, EntityId unit, in CombatOrderState order)
    {
        Vector3 position = context.Entities.GetComponent<WorldTransform>(unit).Position;
        TacticalCommandUtilities.SetOrder(context, unit, new CombatOrderState(CombatOrderKind.HoldPosition, order.Issuer,
            EntityId.Invalid, position, hasDestination: false, position, pursuitLeashMeters: 0,
            FormationTemplate.Compact, order.SubmittedAtTick, context.Tick));
    }
}
