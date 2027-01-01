using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public static class GrenadeRules
{
    /// <summary>Infantry does not get faster than this. A grenade is thrown only where nobody of the own side can run to in time.</summary>
    public const float FastestSquad = 8;

    /// <summary>Whether a squad could be within the burst when the grenade comes down.</summary>
    /// <param name="distance">From the squad to the place of the burst.</param>
    /// <param name="flight">From the thrower to the place of the burst.</param>
    public static bool CouldHit(ArtilleryWeaponDefinition grenade, float distance, float flight)
    {
        ArgumentNullException.ThrowIfNull(grenade);
        return distance <= grenade.AreaRadiusMeters + grenade.DispersionRadiusMeters + FastestSquad * (flight / grenade.ProjectileSpeedMetersPerSecond + 1f / FixedTickClock.DefaultTicksPerSecond);
    }
}

/// <summary>
/// Squads with an <see cref="AssaultKitState"/> throw a grenade at enemy infantry in cover on their own. They never throw where
/// it could hit a squad of their own side.
/// </summary>
public sealed class GrenadeSystem(
    ArtilleryWeaponCatalog weapons, ArtilleryFireMissionSystem shells, InventoryStore inventories, FactionIntelligenceStore intelligence,
    SpatialGridIndex spatialIndex, CoverMap cover, SolidObstacleSet obstacles) : ISimulationSystem
{
    /// <summary>A squad looks around this often. Not all squads do it in the same tick.</summary>
    private const ulong LookTicks = 5;
    private readonly List<EntityId> _throwers = [];
    private readonly SpatialQueryBuffer _near = new(64);

    public SimulationPhase Phase => SimulationPhase.Combat;

    public ulong Thrown { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<AssaultKitState>() == 0) return;
        _throwers.Clear();
        foreach (EntityId unit in entities.Query<AssaultKitState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            if ((context.Tick.Value + unit.Index) % LookTicks == 0 && context.Tick >= entities.GetComponent<AssaultKitState>(unit).NextThrowTick &&
                CanThrow(entities, unit)) _throwers.Add(unit);
        foreach (EntityId unit in _throwers) Throw(context, unit);
    }

    private static bool CanThrow(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out HealthState health) && !health.IsDepleted && !entities.HasComponent<Passenger>(unit) && !entities.HasComponent<Garrison>(unit) &&
        !(entities.TryGetComponent(unit, out ClearObstacleOrder work) && work.Working) && !(entities.TryGetComponent(unit, out RecoverWreckOrder salvage) && salvage.Working) &&
        !(entities.TryGetComponent(unit, out SuppressionState suppression) && suppression.Level == SuppressionLevel.Pinned) &&
        FirePolicyRules.PolicyOf(entities, unit).Policy == FirePolicy.FireAtWill;

    private void Throw(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        AssaultKitState kit = entities.GetComponent<AssaultKitState>(unit);
        ArtilleryWeaponDefinition grenade = weapons.GetRequired(kit.Grenade);
        Vector3 from = entities.GetComponent<WorldTransform>(unit).Position;
        if (!entities.TryGetComponent(unit, out Combatant side) || !entities.TryGetComponent(unit, out AmmunitionState ammunition) ||
            !TryFindTarget(entities, side.Faction, grenade, from, out Vector3 target) ||
            !AmmunitionConsumption.TryConsume(inventories, ammunition, grenade.AmmunitionPerShot)) return;
        shells.Launch(context, unit, grenade, from, target);
        entities.SetComponent(unit, kit with { NextThrowTick = new(context.Tick.Value + (ulong)grenade.FireIntervalTicks) });
        Thrown++;
    }

    private bool TryFindTarget(EntityRegistry entities, FactionId side, ArtilleryWeaponDefinition grenade, Vector3 from, out Vector3 target)
    {
        target = default;
        // Own squads that could run into the burst stand at most this far behind the farthest target.
        float reach = grenade.MaximumRangeMeters, around = grenade.AreaRadiusMeters + grenade.DispersionRadiusMeters +
            GrenadeRules.FastestSquad * (reach / grenade.ProjectileSpeedMetersPerSecond + 1);
        spatialIndex.QueryRadius(from, reach + around, _near, new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        float nearest = float.MaxValue;
        foreach (EntityId enemy in _near.Results)
        {
            if (!IsSquadOnFoot(entities, enemy, out FactionId faction, out Vector3 place) || faction == side || !grenade.IsInRange(from, place)) continue;
            float distance = Flat(from, place);
            if (distance >= nearest || cover.ProtectionAt(place, place - from).DamageMultiplier >= 1 ||
                !intelligence.TryGetContact(side, IntelligenceContactKey.FromEntity(enemy), out IntelligenceContact contact) || !contact.IsCurrent ||
                contact.IsHeard || IsBlocked(from, place) || WouldHitFriends(entities, side, grenade, place, distance)) continue;
            (nearest, target) = (distance, place);
        }
        return nearest < float.MaxValue;
    }

    private bool WouldHitFriends(EntityRegistry entities, FactionId side, ArtilleryWeaponDefinition grenade, Vector3 burst, float flight)
    {
        foreach (EntityId friend in _near.Results)
            if (IsSquadOnFoot(entities, friend, out FactionId faction, out Vector3 place) && faction == side && GrenadeRules.CouldHit(grenade, Flat(place, burst), flight)) return true;
        return false;
    }

    // A grenade flies over fences and field walls, but not over houses.
    private bool IsBlocked(Vector3 from, Vector3 to) => !obstacles.IsEmpty && obstacles.Blocks(from, to);

    private static bool IsSquadOnFoot(EntityRegistry entities, EntityId unit, out FactionId side, out Vector3 place)
    {
        side = default;
        place = default;
        if (!entities.IsAlive(unit) || entities.HasComponent<Garrison>(unit) || entities.HasComponent<Passenger>(unit) ||
            !entities.TryGetComponent(unit, out Targetable targetable) || targetable.Class != TargetClass.Infantry ||
            !entities.TryGetComponent(unit, out Combatant combatant) || !entities.TryGetComponent(unit, out WorldTransform pose) ||
            entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) return false;
        (side, place) = (combatant.Faction, pose.Position);
        return true;
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
