using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Rollers in front of a vehicle. They set off mines without harm and push walls and tank traps over.</summary>
public readonly record struct MineRoller
{
    /// <summary>Time that the vehicle needs in front of an obstacle when a player orders it to clear that obstacle.</summary>
    public const uint MineTicks = 3 * FixedTickClock.DefaultTicksPerSecond, WallTicks = 8 * FixedTickClock.DefaultTicksPerSecond;
    /// <summary>One mine after the other goes off under the rollers.</summary>
    public const uint PauseTicks = 4;
    /// <summary>The rollers reach this far ahead of the hull.</summary>
    public const float ReachMeters = 3;

    /// <summary>What the rollers can open. A bunker or a weapon position is too much for them.</summary>
    public static bool CanPush(FortificationKind kind) => kind is FortificationKind.Wall or FortificationKind.TankTrap;
}

/// <summary>A machine gun on the turret that fires at infantry on its own while the main gun does something else.</summary>
/// <param name="Weapon">What it fires.</param>
/// <param name="Target">Whom it fires at, or invalid.</param>
/// <param name="ReadyAtTick">When it may fire again.</param>
/// <param name="Shots">Rounds that are left until it has to be reloaded.</param>
public readonly record struct SecondGun(WeaponId Weapon, EntityId Target, SimulationTick ReadyAtTick, int Shots);

/// <summary>How much longer a repair takes than usual. Every point of health then takes as much more material.</summary>
public readonly record struct HeavyRepair(float Factor);

/// <summary>Aims and fires the machine guns of tanks that have one.</summary>
public sealed class SecondGunSystem(WeaponCatalog weapons, InventoryStore inventories, CombatRuntime combat, SpatialGridIndex spatialIndex,
    ITargetAvailabilityPolicy availability, ILineOfFirePolicy lineOfFire) : ISimulationSystem
{
    private const ulong LookTicks = 10;
    private readonly List<EntityId> _guns = [];
    private readonly SpatialQueryBuffer _near = new(64);

    public SimulationPhase Phase => SimulationPhase.Combat;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        _guns.Clear();
        foreach (EntityId unit in entities.Query<SecondGun, WorldTransform>(QueryIterationOrder.StableByEntityIndex)) _guns.Add(unit);
        foreach (EntityId unit in _guns)
        {
            SecondGun gun = entities.GetComponent<SecondGun>(unit);
            WeaponDefinition weapon = weapons.GetRequired(gun.Weapon);
            SecondGun next = gun;
            if (gun.Target.IsValid && !CanHit(entities, unit, gun.Target, weapon)) next = next with { Target = EntityId.Invalid };
            // Not every tank looks around in the same tick.
            if (!next.Target.IsValid && (context.Tick.Value + unit.Index) % LookTicks == 0) next = next with { Target = Nearest(entities, unit, weapon) };
            if (next.Target.IsValid && context.Tick >= next.ReadyAtTick) next = Fire(context, unit, next, weapon);
            if (next != gun) entities.SetComponent(unit, next);
        }
    }

    private SecondGun Fire(SimulationContext context, EntityId unit, SecondGun gun, WeaponDefinition weapon)
    {
        EntityRegistry entities = context.Entities;
        if (!entities.TryGetComponent(unit, out AmmunitionState ammunition) || !AmmunitionConsumption.TryConsume(inventories, ammunition, weapon.AmmunitionPerShot)) return gun;
        Vector3 from = entities.GetComponent<WorldTransform>(unit).Position, to = entities.GetComponent<WorldTransform>(gun.Target).Position;
        Vector3 way = to - from;
        combat.RecordShot(unit, gun.Target, weapon.Id, from, weapon.AmmunitionPerShot);
        combat.RecordImpact(unit, gun.Target, EntityId.Invalid, weapon.Id, to);
        combat.QueueDamage(unit, gun.Target, EntityId.Invalid, weapon.Id, to, way.LengthSquared() < 1e-6f ? Vector3.UnitZ : Vector3.Normalize(way), weapon.Damage);
        int left = (gun.Shots > 0 ? gun.Shots : weapon.MagazineSize) - 1;
        return gun with { Shots = left, ReadyAtTick = new(context.Tick.Value + (ulong)(left == 0 ? weapon.ReloadTicks : weapon.FireIntervalTicks)) };
    }

    private EntityId Nearest(EntityRegistry entities, EntityId unit, WeaponDefinition weapon)
    {
        Vector3 from = entities.GetComponent<WorldTransform>(unit).Position;
        spatialIndex.QueryRadius(from, weapon.RangeMeters, _near, new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        EntityId best = EntityId.Invalid;
        float shortest = float.MaxValue;
        foreach (EntityId other in _near.Results)
        {
            if (!entities.IsAlive(other) || !entities.TryGetComponent(other, out WorldTransform place)) continue;
            float distance = Vector3.DistanceSquared(from, place.Position);
            if (distance < shortest && CanHit(entities, unit, other, weapon)) (best, shortest) = (other, distance);
        }
        return best;
    }

    private bool CanHit(EntityRegistry entities, EntityId unit, EntityId target, WeaponDefinition weapon)
    {
        if (!entities.IsAlive(target) || entities.HasComponent<Passenger>(target) ||
            !entities.TryGetComponent(unit, out Combatant own) || !entities.TryGetComponent(target, out Combatant other) || own.Faction == other.Faction ||
            !entities.TryGetComponent(target, out HealthState health) || health.IsDepleted ||
            !entities.TryGetComponent(target, out Targetable targetable) || !weapon.Effectiveness.CanEngage(targetable.Class) ||
            !entities.TryGetComponent(target, out WorldTransform place)) return false;
        FirePolicyState policy = FirePolicyRules.PolicyOf(entities, unit);
        Vector3 from = entities.GetComponent<WorldTransform>(unit).Position;
        return policy.Permits(target, targetable.Class) && Vector3.DistanceSquared(from, place.Position) <= weapon.RangeMeters * weapon.RangeMeters &&
            availability.IsTargetAvailable(unit, target) && lineOfFire.HasLineOfFire(unit, target, from, place.Position);
    }
}
