using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Why a unit does not fire at a target, in the words of the player.</summary>
public enum FireObstacle : byte
{
    None = 0,
    TargetGone = 1,
    Friendly = 2,
    NotATarget = 3,
    NotIdentified = 4,
    CannotHurt = 5,
    HoldsFire = 6,
    NoAmmunition = 7,
    Pinned = 8,
    OutOfRange = 9,
    NoLineOfFire = 10,
    Reloading = 11,
    /// <summary>The crew carries the weapon or is still setting it up.</summary>
    NotSetUp = 12,
    OutsideArc = 13,
    TooClose = 14,
    /// <summary>The team has used all attack drones that it carried.</summary>
    NoDrones = 15,
    DronesInAir = 16,
    /// <summary>The whole side has as many attack drones in the air as a match allows.</summary>
    DroneLimit = 17,
    /// <summary>A jammer reaches the team.</summary>
    Jammed = 18,
    /// <summary>It flies above the reach of a seeking missile.</summary>
    TooHigh = 19,
    /// <summary>The seeker looks at the target, but the missile does not follow it yet.</summary>
    LockingOn = 20,
    /// <summary>The launcher fires only with its radar.</summary>
    RadarOff = 21,
    /// <summary>Other launchers already fire enough missiles at it.</summary>
    Covered = 22
}

/// <param name="Meters">How much closer the unit must come, or how far it must move away from a target that is too close.</param>
public readonly record struct FireReport(FireObstacle Obstacle, float Meters = 0);

/// <summary>
/// Explains in the order in which a player can do something about it. It follows the rules of target acquisition and of
/// firing, but looks only at the own unit and at enemies that the own side identifies right now.
/// </summary>
public sealed class FireObstacleFinder(WeaponCatalog weapons, InventoryStore inventories, FactionIntelligenceStore intelligence,
    ITargetAvailabilityPolicy availability, ILineOfFirePolicy lineOfFire)
{
    /// <summary>Seeking missiles only find what flies low over it.</summary>
    public ITerrainQuery? Terrain { get; init; }

    public FireReport Find(EntityRegistry entities, SimulationTick tick, EntityId unit, EntityId target)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out WeaponState weapon) || !entities.TryGetComponent(unit, out Combatant own) ||
            entities.HasComponent<CloseCombat>(unit) || !entities.TryGetComponent(unit, out WorldTransform from) || !weapons.TryGet(weapon.WeaponId, out WeaponDefinition? definition) || definition is null) return default;
        // Nothing else about an enemy may be told before it is identified, not even that it is gone.
        bool isOwn = entities.IsAlive(target) && entities.TryGetComponent(target, out Combatant other) && other.Faction == own.Faction;
        if (!isOwn && !intelligence.IsEntityCurrentlyIdentified(own.Faction, target)) return new(FireObstacle.NotIdentified);
        if (!entities.IsAlive(target) || !entities.TryGetComponent(target, out WorldTransform to)) return new(FireObstacle.TargetGone);
        if (isOwn) return new(FireObstacle.Friendly);
        if (!entities.HasComponent<Combatant>(target) || !entities.TryGetComponent(target, out HealthState health)) return new(FireObstacle.NotATarget);
        if (health.IsDepleted) return new(FireObstacle.TargetGone);
        if (entities.TryGetComponent(target, out Targetable targetable) && !GarrisonRules.CanFight(entities, definition.Effectiveness, target, targetable.Class))
            return new(FireObstacle.CannotHurt);
        TargetClass? kind = FirePolicyRules.ClassOf(entities, target);
        if (!FirePolicyRules.PolicyOf(entities, unit).Permits(target, kind)) return new(FireObstacle.HoldsFire);
        if (Empty(entities, unit, definition)) return new(FireObstacle.NoAmmunition);
        if (LauncherRadar.IsOff(entities, unit)) return new(FireObstacle.RadarOff);
        if (entities.TryGetComponent(unit, out SuppressionState suppression) && suppression.Level == SuppressionLevel.Pinned) return new(FireObstacle.Pinned);
        float distance = Vector3.Distance(from.Position, to.Position);
        float range = RadarOperation.RangeOf(entities, unit, definition, kind);
        if (distance > range) return new(FireObstacle.OutOfRange, distance - range);
        if (distance < definition.MinimumRangeMeters) return new(FireObstacle.TooClose, definition.MinimumRangeMeters - distance);
        if (!availability.IsTargetAvailable(unit, target)) return new(FireObstacle.NotIdentified);
        if (!SeekerLock.Reaches(Terrain, definition, to.Position)) return new(FireObstacle.TooHigh);
        if (entities.TryGetComponent(unit, out StrikeLauncher drones) && drones.Hold != StrikeHold.None)
            return new(drones.Hold switch { StrikeHold.NoDrones => FireObstacle.NoDrones, StrikeHold.AllInAir => FireObstacle.DronesInAir, StrikeHold.Jammed => FireObstacle.Jammed, _ => FireObstacle.DroneLimit });
        if (definition.NeedsLineOfFire && !lineOfFire.HasLineOfFire(unit, target, from.Position, to.Position)) return new(FireObstacle.NoLineOfFire);
        if (!WeaponSetupSystem.CanFire(entities, unit, from.Position, to.Position))
            return new(WeaponSetupSystem.Covers(entities, unit, from.Position, to.Position) ? FireObstacle.NotSetUp : FireObstacle.OutsideArc);
        return weapon.ReloadUntilTick > tick || entities.TryGetComponent(unit, out MissileRack rack) && rack.Ready == 0 && weapon.MagazineInitialized ? new(FireObstacle.Reloading) :
            definition.Seeker is not null ? new(FireObstacle.LockingOn) : default;
    }

    /// <summary>What keeps a unit from firing at anything, for units that have no target.</summary>
    public FireReport FindWithoutTarget(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out WeaponState weapon) || entities.HasComponent<CloseCombat>(unit) ||
            !weapons.TryGet(weapon.WeaponId, out WeaponDefinition? definition) || definition is null) return default;
        if (Empty(entities, unit, definition)) return new(FireObstacle.NoAmmunition);
        if (LauncherRadar.IsOff(entities, unit)) return new(FireObstacle.RadarOff);
        return entities.TryGetComponent(unit, out SuppressionState suppression) && suppression.Level == SuppressionLevel.Pinned ? new(FireObstacle.Pinned) : default;
    }

    private bool Empty(EntityRegistry entities, EntityId unit, WeaponDefinition definition) =>
        !entities.TryGetComponent(unit, out AmmunitionState ammunition) || !inventories.Contains(ammunition.InventoryId) ||
        inventories.GetAvailableQuantity(ammunition.InventoryId, ResourceIds.Ammunition) < definition.AmmunitionPerShot;

    /// <summary>The words for what target acquisition found out.</summary>
    public static FireObstacle Of(TargetRejectionReason reason) => reason switch
    {
        TargetRejectionReason.None => FireObstacle.None,
        TargetRejectionReason.Dead or TargetRejectionReason.MissingHealth or TargetRejectionReason.MissingTransform => FireObstacle.TargetGone,
        TargetRejectionReason.Friendly => FireObstacle.Friendly,
        TargetRejectionReason.NotTargetable => FireObstacle.NotATarget,
        TargetRejectionReason.UnsupportedTargetClass => FireObstacle.CannotHurt,
        TargetRejectionReason.OutOfRange => FireObstacle.OutOfRange,
        TargetRejectionReason.UnavailableIntelligence => FireObstacle.NotIdentified,
        TargetRejectionReason.BlockedLineOfFire => FireObstacle.NoLineOfFire,
        TargetRejectionReason.FirePolicy => FireObstacle.HoldsFire,
        TargetRejectionReason.OutsideArc => FireObstacle.OutsideArc,
        TargetRejectionReason.TooClose => FireObstacle.TooClose,
        TargetRejectionReason.TooHigh => FireObstacle.TooHigh,
        TargetRejectionReason.RadarOff => FireObstacle.RadarOff,
        TargetRejectionReason.Covered => FireObstacle.Covered,
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };
}
