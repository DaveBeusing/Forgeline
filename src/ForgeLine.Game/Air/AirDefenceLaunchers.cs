using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>The radar of a launcher for the air. Without it the launcher cannot fire.</summary>
/// <param name="LocatedFromMeters">From how far away aircraft of the other side notice where the signal comes from.</param>
/// <param name="LinkMeters">A radar building with power that is this close helps the launcher.</param>
/// <param name="LinkFactor">How much farther the launcher then finds targets.</param>
public sealed record LauncherRadarSetup(float LocatedFromMeters, float LinkMeters, float LinkFactor)
{
    public bool IsValid => float.IsFinite(LocatedFromMeters) && LocatedFromMeters > 0 && float.IsFinite(LinkMeters) && LinkMeters >= 0 &&
        float.IsFinite(LinkFactor) && LinkFactor >= 1;
}

/// <param name="On">What the player has chosen. It stays while the vehicle drives.</param>
/// <param name="IsLinked">Whether a radar building helps.</param>
public readonly record struct LauncherRadar(LauncherRadarSetup Setup, bool On, bool IsLinked)
{
    /// <summary>The other side knows the place of the signal only within a square of this size.</summary>
    public const float LocatedCellMeters = Jammer.LocatedCellMeters;

    /// <summary>The antenna only turns while the vehicle stands and is set up.</summary>
    public static bool Works(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out LauncherRadar radar) && radar.On &&
            (!entities.TryGetComponent(unit, out WeaponSetupState setup) || setup.Status == WeaponSetupStatus.Ready) &&
            (!entities.TryGetComponent(unit, out HealthState health) || !health.IsDepleted);
    }

    /// <summary>Whether the unit needs a radar to fire and the player has switched it off.</summary>
    public static bool IsOff(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out LauncherRadar radar) && !radar.On;
    }

    public static float RangeFactor(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out LauncherRadar radar) && radar.IsLinked ? radar.Setup.LinkFactor : 1;
    }

    /// <summary>Links the launchers to the radar buildings of their side that work and are close.</summary>
    internal static void Link(EntityRegistry entities)
    {
        if (entities.GetComponentCount<LauncherRadar>() == 0) return;
        List<(PlayerId Owner, Vector3 Place)>? buildings = null;
        foreach (EntityId building in entities.Query<CompletedBuilding, RadarSensorState>(QueryIterationOrder.StableByEntityIndex))
        {
            CompletedBuilding completed = entities.GetComponent<CompletedBuilding>(building);
            if (completed.BuildingId == BuildingIds.Radar && RadarOperation.IsOperational(entities, building) && entities.TryGetComponent(building, out WorldTransform place))
                (buildings ??= []).Add((completed.Owner, place.Position));
        }

        List<(EntityId, LauncherRadar)>? changed = null;
        foreach (EntityId unit in entities.Query<LauncherRadar, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            LauncherRadar radar = entities.GetComponent<LauncherRadar>(unit);
            Vector3 place = entities.GetComponent<WorldTransform>(unit).Position;
            PlayerId owner = entities.TryGetComponent(unit, out ControllableEntity control) ? control.Owner : default;
            bool linked = buildings?.Exists(building => building.Owner == owner &&
                VehicleDockPose.HorizontalDistanceSquared(building.Place, place) <= radar.Setup.LinkMeters * radar.Setup.LinkMeters) == true;
            if (linked != radar.IsLinked) (changed ??= []).Add((unit, radar with { IsLinked = linked }));
        }

        if (changed is null) return;
        foreach ((EntityId unit, LauncherRadar radar) in changed) entities.SetComponent(unit, radar);
    }
}

/// <summary>
/// What launchers of one side already do about each target, so that they take different ones and do not fire at one that
/// will not survive the missiles on the way. It is made anew every tick and follows the choices within the tick.
/// </summary>
internal sealed class SharedAirTargets(InventoryStore inventories, WeaponCatalog weapons)
{
    /// <summary>More than the distance or the kind of a target can outweigh.</summary>
    public const int FreePriority = 1_000_000;

    private const int SoonTicks = FixedTickClock.DefaultTicksPerSecond;
    private readonly Dictionary<(FactionId Side, EntityId Target), double> _flying = [];
    private readonly Dictionary<EntityId, (FactionId Side, EntityId Target, double Damage)> _aiming = [];

    public void Collect(SimulationContext context)
    {
        _flying.Clear();
        _aiming.Clear();
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<LauncherRadar>() == 0) return;
        foreach (EntityId projectile in entities.Query<SeekingMissile, ProjectileState>(QueryIterationOrder.StableByEntityIndex))
        {
            SeekingMissile missile = entities.GetComponent<SeekingMissile>(projectile);
            ProjectileState state = entities.GetComponent<ProjectileState>(projectile);
            if (missile.Loss != MissileLoss.None || !weapons.TryGet(state.Weapon, out WeaponDefinition? weapon) || !weapon!.SharesTargets) continue;
            (FactionId, EntityId) key = (state.Faction, missile.Target);
            _flying[key] = _flying.GetValueOrDefault(key) + weapon.Damage.Amount;
        }

        foreach (EntityId unit in entities.Query<LauncherRadar, WeaponState>(QueryIterationOrder.StableByEntityIndex)) Follow(context, unit);
    }

    /// <summary>Notes the target of a launcher that is about to fire. One that cannot fire soon leaves its target to the others.</summary>
    public void Follow(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        _aiming.Remove(unit);
        WeaponState state = entities.GetComponent<WeaponState>(unit);
        if (!state.Target.IsValid || state.ReloadUntilTick.Value > context.Tick.Value + SoonTicks || !LauncherRadar.Works(entities, unit) ||
            !entities.TryGetComponent(unit, out Combatant own) || !entities.TryGetComponent(unit, out AmmunitionState ammunition)) return;
        WeaponDefinition weapon = weapons.GetRequired(state.WeaponId);
        if (!inventories.Contains(ammunition.InventoryId) || inventories.GetAvailableQuantity(ammunition.InventoryId, ResourceIds.Ammunition) < weapon.AmmunitionPerShot) return;
        _aiming.Add(unit, (own.Faction, state.Target, weapon.Damage.Amount));
    }

    /// <summary>Whether nobody else of the side fires at it.</summary>
    public bool IsFree(FactionId side, EntityId unit, EntityId target) => !_flying.ContainsKey((side, target)) && Aimed(side, unit, target) == 0;

    /// <summary>Whether the missiles on the way and the ones about to leave are enough for it.</summary>
    public bool IsCovered(FactionId side, EntityId unit, EntityId target, double health) =>
        _flying.GetValueOrDefault((side, target)) + Aimed(side, unit, target) >= health;

    private double Aimed(FactionId side, EntityId unit, EntityId target)
    {
        double damage = 0;
        foreach ((EntityId other, (FactionId otherSide, EntityId aim, double amount)) in _aiming)
            if (other != unit && otherSide == side && aim == target) damage += amount;
        return damage;
    }
}
