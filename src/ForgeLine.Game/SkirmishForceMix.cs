using System.Numerics;
using System.Text.Json.Serialization;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Why the opponent chose a unit. It never names an enemy unit or its place.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpponentUnitReason>))]
public enum OpponentUnitReason : byte
{
    None, WatchTheFront, KnownArmor, KnownInfantry, KnownStrongpoints, RaidsOnSupply, LongWays, Preference, KnownAircraft, AircraftPossible, KnownDrones, AttackFromTheAir
}

/// <summary>How often an opponent has ordered a unit since the start or the last load, and the reason of the last time.</summary>
public readonly record struct OpponentUnitChoice(ulong Player, string Unit, OpponentUnitReason Reason, int Orders, ulong LastTick);

public sealed partial class SkirmishOpponentSystem
{
    private const float ObserverLeadMeters = 90, ObserverHomeMeters = 200, ObserverSpacingMeters = 120;
    private const float HunterLineMeters = 60, HunterHomeMeters = 100, HunterSpacingMeters = 40;
    /// <summary>Raiders meet at least this many trucks for each other enemy that is known.</summary>
    private const int TrucksOfARaid = 3;
    /// <summary>The stores have to hold this many times the price before a special unit is ordered.</summary>
    private const double SpecialReserve = 1.5;

    // Only for reports. No decision reads it, so it is not part of a save.
    private readonly SortedDictionary<(ulong Player, uint Unit), OpponentUnitChoice> _unitChoices = [];

    public IReadOnlyList<OpponentUnitChoice> CaptureUnitChoices() => [.. _unitChoices.Values];

    /// <summary>A task, how many units it takes and why.</summary>
    private readonly record struct SpecialTask(UnitRole Role, int Count, OpponentUnitReason Reason);

    // The main force stays what it is. Every task here answers something that has been identified, or the style of the commander.
    private static IEnumerable<SpecialTask> SpecialTasks(OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        KnownEnemies enemies = owned.KnownEnemies;
        UnitRole favours = configuration.Commander.Favours;
        SpecialTask[] tasks =
        [
            Task(UnitRole.Observer, 1, OpponentUnitReason.WatchTheFront),
            Task(UnitRole.TankHunter, enemies.Armor >= 5 ? 2 : enemies.Armor >= 2 ? 1 : 0, OpponentUnitReason.KnownArmor),
            Task(UnitRole.CloseAssault, enemies.Infantry >= 4 || enemies.Strongpoints > 0 ? 2 : 0, enemies.Strongpoints > 0 ? OpponentUnitReason.KnownStrongpoints : OpponentUnitReason.KnownInfantry),
            Task(UnitRole.Raider, configuration.Raids.Enabled ? 1 : 0, OpponentUnitReason.RaidsOnSupply),
            Task(UnitRole.TroopTruck, LineInfantry(owned) >= 6 ? 1 : 0, OpponentUnitReason.LongWays),
            Task(UnitRole.Marksman, enemies.Infantry >= 4 ? 1 : 0, OpponentUnitReason.KnownInfantry),
            Task(UnitRole.Jammer, configuration.Tools.HasFlag(OpponentTools.AirDefence) && owned.AirThreat.Drones >= 2 ? 1 : 0, OpponentUnitReason.KnownDrones),
            Task(UnitRole.Breacher, enemies.Strongpoints >= 2 ? 1 : 0, OpponentUnitReason.KnownStrongpoints)
        ];
        // What the commander prefers comes first.
        return tasks.Where(static task => task.Count > 0).OrderBy(task => favours.Has(task.Role) ? 0 : 1);

        SpecialTask Task(UnitRole role, int count, OpponentUnitReason reason) =>
            favours.Has(role) ? new(role, count + 1, count == 0 ? OpponentUnitReason.Preference : reason) : new(role, count, reason);
    }

    // Specialists come once the main force and its artillery stand, and only while the stores hold more than their price.
    // Without electronics the opponent therefore goes on with its standard units.
    private UnitId SelectSpecialUnit(SimulationContext context, OwnedState owned, in UnitProductionFacility facility,
        SkirmishOpponentConfiguration configuration, out OpponentUnitReason reason)
    {
        reason = OpponentUnitReason.AttackFromTheAir;
        if (facility.Supports(UnitProductionCapability.Infantry) && MachineGuns() >= 2 &&
            SelectAircraft(context, owned, facility, configuration) is { IsSpecified: true } drones && CanAfford(owned, _units[drones])) return drones;
        reason = OpponentUnitReason.None;
        if (!configuration.Tools.HasFlag(OpponentTools.SpecialUnits) || !HasLiveCoreAssaultForce(owned, configuration)) return UnitId.None;
        // The machine guns that belong to every force come out of the barracks first.
        bool ready = HasFullBattery(owned) && (!facility.Supports(UnitProductionCapability.Infantry) ||
            !configuration.Tools.HasFlag(OpponentTools.SupportTeams) || MachineGuns() >= 2);
        if (!owned.AirThreat.IsKnown && SelectAirDefence(context, owned, facility, configuration, out reason) is { IsSpecified: true } guard) return guard;
        reason = OpponentUnitReason.None;
        foreach (SpecialTask task in SpecialTasks(owned, configuration))
        {
            if (!ready && !configuration.Commander.Favours.Has(task.Role) || CountOf(owned, task.Role) >= task.Count) continue;
            if (ChooseFor(context, owned, facility, task.Role) is not { } unit) continue;
            reason = task.Reason;
            return unit.Id;
        }
        return UnitId.None;

        // Machine guns, anti-tank teams and mortars.
        int MachineGuns() => !configuration.Tools.HasFlag(OpponentTools.SupportTeams) ? 2 :
            CountOf(owned, static roles => roles.Has(UnitRole.SupportWeapon) && !roles.Has(UnitRole.AirDefence)) - Ordered(owned, UnitIds.DroneTeam);
    }

    // Among several units for the same task, the duels decide which one answers the known enemies.
    private UnitDefinition? ChooseFor(SimulationContext context, OwnedState owned, in UnitProductionFacility facility, UnitRole role)
    {
        UnitProductionFacility place = facility;
        UnitDefinition[] units = [.. _units.Definitions.Where(unit => unit.Roles.Has(role) && !unit.Roles.Has(UnitRole.Drone) &&
            place.Supports(unit.RequiredProductionCapability) &&
            TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, place.Owner, unit.RequiredTechnologyCapability) && CanAfford(owned, unit))];
        if (units.Length < 2) return units.FirstOrDefault();
        var enemies = new SortedDictionary<UnitId, int>(owned.KnownEnemies.Units ?? []);
        if (role == UnitRole.Raider)
            foreach (UnitDefinition truck in _units.Definitions.Where(static unit => unit.Roles.Has(UnitRole.Truck)))
                enemies[truck.Id] = enemies.GetValueOrDefault(truck.Id) + TrucksOfARaid;
        return UnitMatchups.Choose(units, enemies);
    }

    private bool CanAfford(OwnedState owned, UnitDefinition unit) => Holds(owned, unit, SpecialReserve);

    /// <summary>Whether the stores hold this many times the price.</summary>
    private bool Holds(OwnedState owned, UnitDefinition unit, double times)
    {
        foreach (UnitResourceCost cost in unit.Costs)
        {
            double stored = 0;
            foreach (InventoryId inventory in owned.InventoryIds)
                if (_inventories.Contains(inventory)) stored += _inventories.GetAvailableQuantity(inventory, cost.ResourceId);
            if (stored < cost.Quantity * times) return false;
        }
        return true;
    }

    // The two vehicles that carry squads into the attack. Trucks and raiders have their own tasks.
    private UnitId SelectCarrier(SimulationContext context, OwnedState owned, in UnitProductionFacility facility)
    {
        UnitProductionFacility place = facility;
        return UnitMatchups.Choose(_units.Definitions.Where(unit => IsAssaultCarrier(unit.Roles) && place.Supports(unit.RequiredProductionCapability) &&
            TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, place.Owner, unit.RequiredTechnologyCapability)),
            owned.KnownEnemies.Units ?? [])?.Id ?? UnitId.None;
    }

    private static bool IsAssaultCarrier(UnitRole roles) => roles.Has(UnitRole.TroopCarrier) && !roles.Has(UnitRole.TroopTruck | UnitRole.Raider);

    private static int CountOf(OwnedState owned, UnitRole role) => CountOf(owned, roles => roles.Has(role));

    /// <summary>Units of the opponent and orders for them.</summary>
    private static int CountOf(OwnedState owned, Func<UnitRole, bool> matches)
    {
        int count = 0;
        foreach ((UnitId unit, int number) in owned.UnitCounts) if (matches(UnitRoles.Of(unit))) count += number;
        foreach ((UnitId unit, int number) in owned.PendingUnitCounts) if (matches(UnitRoles.Of(unit))) count += number;
        return count;
    }

    /// <summary>The expensive research is only worth it for an assault tank that is wanted now.</summary>
    private static bool NeedsHeavyArmour(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        configuration.Tools.HasFlag(OpponentTools.SpecialUnits) && HasLiveCoreAssaultForce(owned, configuration) &&
        (HasFullBattery(owned) || configuration.Commander.Favours.Has(UnitRole.Breacher)) &&
        SpecialTasks(owned, configuration).Any(static task => task.Role == UnitRole.Breacher) && CountOf(owned, UnitRole.Breacher) == 0;

    private static int LineInfantry(OwnedState owned) => owned.UnitCounts.Sum(static pair => UnitRoles.Is(pair.Key, UnitRole.LineInfantry) ? pair.Value : 0);

    private void RecordChoice(SimulationContext context, PlayerId player, UnitId unit, OpponentUnitReason reason)
    {
        if (reason == OpponentUnitReason.None) return;
        var key = (player.Value, unit.Value);
        _unitChoices[key] = new(player.Value, _units[unit].Key, reason, _unitChoices.GetValueOrDefault(key).Orders + 1, context.Tick.Value);
        Record(context, player, OpponentTools.SpecialUnits, OpponentToolReason.UnitForATask);
    }

    // Recon teams watch from ahead of the line and mark targets for the guns. Missile carriers fire from behind it and find their next place themselves.
    private void PlaceSpecialUnits(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        if (!configuration.Tools.HasFlag(OpponentTools.SpecialUnits)) return;
        EntityId[] observers = Take(UnitRole.Observer), hunters = Take(UnitRole.TankHunter);
        PlaceBehindTheLine(context, controller, owned, configuration, observers, -ObserverLeadMeters, ObserverHomeMeters, ObserverSpacingMeters);
        PlaceBehindTheLine(context, controller, owned, configuration, hunters, HunterLineMeters, HunterHomeMeters, HunterSpacingMeters);

        EntityId[] Take(UnitRole role)
        {
            EntityId[] units = [.. owned.CombatUnits.Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Is(type, role))];
            owned.CombatUnits.RemoveAll(units.Contains);
            return units;
        }
    }
}
