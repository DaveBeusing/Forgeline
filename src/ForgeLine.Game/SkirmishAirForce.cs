using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public enum OpponentAirTaskKind : byte
{
    None = 0,
    /// <summary>Gunships attack what has been identified on the ground.</summary>
    Gunships = 1,
    /// <summary>Aircraft drop bombs or fire rockets once.</summary>
    Strike = 2,
    /// <summary>Aircraft and gunships watch over a place.</summary>
    Patrol = 3,
    /// <summary>Fighters fly with a strike.</summary>
    Escort = 4,
    /// <summary>A transport helicopter brings squads behind the front.</summary>
    Landing = 5,
    /// <summary>A transport helicopter brings a load to units without a depot nearby.</summary>
    Supply = 6
}

/// <summary>What a few units of a computer opponent do together from the air.</summary>
/// <param name="Target">The contact that they attack. For a place without one it has no value.</param>
/// <param name="Way">Where gunships turn, so that they fly around known air defence.</param>
/// <param name="Value">What a success is worth.</param>
/// <param name="Price">What the units were worth when they started.</param>
/// <param name="Landed">The squads are outside and attack on foot.</param>
public readonly record struct OpponentAirTask(PlayerId Owner, OpponentAirTaskKind Kind, IntelligenceContactKey? Target, Vector3 Place, Vector3? Way, SimulationTick Since,
    double Value, double Price, bool Landed, EntityId First, EntityId Second, EntityId Third, EntityId Fourth)
{
    public const int MaximumUnits = 4;

    public bool Contains(EntityId unit) => unit.IsValid && (First == unit || Second == unit || Third == unit || Fourth == unit);

    public EntityId Unit(int index) => index switch { 0 => First, 1 => Second, 2 => Third, _ => Fourth };
}

/// <summary>An attack at this place cost more than it was worth. The same kind of attack does not come back for a while.</summary>
public readonly record struct OpponentAirWarning(PlayerId Owner, OpponentAirTaskKind Kind, Vector3 Place, SimulationTick Until);

/// <summary>When an air unit of a computer opponent was needed for the last time.</summary>
public readonly record struct OpponentAirDuty(SimulationTick Last);

/// <summary>Whether the base has room for an airfield, and when somebody looks again.</summary>
public readonly record struct OpponentAirfieldSite(bool Found, SimulationTick Until);

/// <summary>Air units and buildings: what the opponent researches, builds and orders for them. How they fight is in <c>SkirmishAirTasks.cs</c>.</summary>
public sealed partial class SkirmishOpponentSystem
{
    /// <summary>The army still has to win on the ground. At most this share of its value flies.</summary>
    public const double HighestAirShare = .4;
    private const OpponentTools AirTools = OpponentTools.Drones | OpponentTools.AirLift | OpponentTools.AirAttacks;
    private const int DroneTeams = 2, TransportHelicopters = 2, Gunships = 4, AircraftOfAKind = 3;
    // Trucks bring the material for everything else. An opponent that buys aircraft before them has less of both later.
    private const int TrucksForDrones = 4, TrucksForAircraft = 6;
    private const ulong AirfieldSearchTicks = 2_400;

    internal AirLiftSystem? AirLift { get; set; }

    private bool MayBuildAirForce(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        (configuration.Tools & (OpponentTools.AirLift | OpponentTools.AirAttacks)) != 0 && HasLiveCoreAssaultForce(owned, configuration) && HasEnoughTroops(owned, configuration) &&
        GetUnitCount(owned, UnitIds.CargoTruck) >= (Flies(owned) ? TrucksForDrones : TrucksForAircraft);

    // One gunship costs as much as fourteen squads. An opponent that saves on troops for it loses its base on the ground.
    private bool HasEnoughTroops(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        owned.UnitCounts.Sum(pair => _units.TryGet(pair.Key, out UnitDefinition? unit) && !IsSupport(unit!) && !unit!.IsHelicopter && !unit.IsAircraft ? pair.Value : 0) >= configuration.MinimumAttackUnits + 1;

    private static bool IsSupport(UnitDefinition unit) => unit.Roles.Has(UnitRole.Truck | UnitRole.Drone) || unit.Roles.Has(UnitRole.Engineer);

    // They wait for the second gun or the second logistics hub. Before that they would take the steel for both.
    private static bool MayBuildDrones(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        configuration.Tools.HasFlag(OpponentTools.Drones) && HasLiveCoreAssaultForce(owned, configuration) &&
        (HasFullBattery(owned) || GetBuildingCount(owned, BuildingIds.LogisticsHub) >= 2) &&
        GetUnitCount(owned, UnitIds.CargoTruck) >= TrucksForDrones;

    /// <summary>Drones first, then helicopters, gunships and at last jets. Each step waits until the one before is in use.</summary>
    private TechnologyId[] AirResearch(SimulationContext context, EntityId controllerEntity, OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        var needed = new List<TechnologyId>();
        if (MayBuildDrones(owned, configuration)) needed.Add(TechnologyIds.UnmannedSystems);
        if (!MayBuildAirForce(owned, configuration)) return [.. needed];
        needed.Add(TechnologyIds.RotorFlight);
        if (configuration.Tools.HasFlag(OpponentTools.AirAttacks) && GetBuildingCount(owned, BuildingIds.Helipad) > 0)
        {
            needed.Add(TechnologyIds.AirAssault);
            if (Ordered(owned, UnitIds.Gunship) > 0 && HasAirfieldSite(context, controllerEntity, owned.Player)) needed.Add(TechnologyIds.JetPower);
        }
        return [.. needed];
    }

    private static bool WantsAircraft(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        (configuration.Tools & (OpponentTools.AirLift | OpponentTools.AirAttacks)) != 0 && HasLiveCoreAssaultForce(owned, configuration) && owned.CombatUnits.Count > configuration.MinimumAttackUnits;

    private static bool Flies(OwnedState owned) => GetUnitCount(owned, UnitIds.TransportHelicopter) + GetUnitCount(owned, UnitIds.Gunship) + GetUnitCount(owned, UnitIds.GroundAttackAircraft) + GetUnitCount(owned, UnitIds.Fighter) > 0;

    private static int Ordered(OwnedState owned, UnitId unit) => GetUnitCount(owned, unit) + GetPendingUnitCount(owned, unit);

    // The search looks at many places, so it does not repeat itself in every decision.
    private bool HasAirfieldSite(SimulationContext context, EntityId controllerEntity, PlayerId player)
    {
        EntityRegistry entities = context.Entities;
        bool known = entities.TryGetComponent(controllerEntity, out OpponentAirfieldSite site);
        if (known && site.Until > context.Tick) return site.Found;
        site = new(AirfieldSites.Find(_placement, entities, player, 1).Count > 0, new(context.Tick.Value + AirfieldSearchTicks));
        if (known) entities.SetComponent(controllerEntity, site);
        else entities.AddComponent(controllerEntity, site);
        return site.Found;
    }

    private BuildingId? NextAirBase(SimulationContext context, EntityId controllerEntity, OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        if (!MayBuildAirForce(owned, configuration) || !IsBootstrapComplete(owned) || RequiresCargoReplacementReserve(owned, configuration)) return null;
        // Two empty bases would share the few deliveries, so the airfield follows the first helicopter.
        return Lacks(BuildingIds.Helipad, OpponentTools.AirLift | OpponentTools.AirAttacks) ? BuildingIds.Helipad :
            Flies(owned) && Lacks(BuildingIds.Airfield, OpponentTools.AirAttacks) && HasAirfieldSite(context, controllerEntity, owned.Player) ? BuildingIds.Airfield : null;

        bool Lacks(BuildingId building, OpponentTools tools) => (configuration.Tools & tools) != 0 && GetBuildingCount(owned, building) == 0 && !HasPendingBuilding(owned, building) &&
            TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, owned.Player, _buildings[building].RequiredTechnologyCapability);
    }

    private void BuildAirBase(SimulationContext context, EntityId controllerEntity, SkirmishOpponentController controller, OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        if (NextAirBase(context, controllerEntity, owned, configuration) is { } building) TryIssueBuilding(context, controller, owned, building, null);
    }

    private bool TryPlaceAirfield(SimulationContext context, PlayerId player, out Vector3 placement, out BuildingOrientation orientation)
    {
        IReadOnlyList<BuildingPlacementResult> places = AirfieldSites.Find(_placement, context.Entities, player, 4);
        // A field that stands in the way of trucks is still better than none.
        int best = 0;
        while (best < places.Count && TakesNeededRoom(context, player, BuildingIds.Airfield, places[best])) best++;
        if (best == places.Count) best = 0;
        (placement, orientation) = places.Count == 0 ? (default, BuildingOrientation.North) : (places[best].GroundPosition, places[best].Orientation);
        return places.Count > 0;
    }

    private static bool IsAirBase(in UnitProductionFacility facility) => facility.Supports(UnitProductionCapability.Air) || facility.Supports(UnitProductionCapability.Runway);

    // Fuel and ammunition for the flights, and the price of the next unit when there is one.
    private void SupplyAirBase(SimulationContext context, OwnedState owned, EntityId facilityEntity, in UnitProductionFacility facility, SkirmishOpponentConfiguration configuration)
    {
        UnitId next = facility.ActiveUnit.IsSpecified ? facility.ActiveUnit : PendingUnitOf(context, facilityEntity) is { IsSpecified: true } pending ? pending : SelectAircraft(context, owned, facility, configuration);
        // An empty air base would wait behind every depot for good, so the material for its next unit comes first. The stock for
        // refuelling and rearming follows once something flies from here.
        bool waits = next.IsSpecified && facility.Status == UnitProductionStatus.NoInput;
        bool flies = Flies(owned);
        // The steel is for repairs. A damaged aircraft never flies again without it.
        foreach ((ResourceId resource, double least, double full) in new[] { (ResourceIds.Fuel, 220.0, 500.0), (ResourceIds.Ammunition, 160.0, 400.0), (ResourceIds.Steel, 40.0, 120.0), (ResourceIds.Electronics, 0.0, 0.0) })
        {
            double price = next.IsSpecified ? UnitCost(next, resource) : 0;
            double minimum = price + (flies ? least : 0), desired = minimum + (flies ? full - least : price > 0 ? 60 : 0);
            SetStockPolicy(context, owned.Player, facilityEntity, resource, minimum, desired, (full + price) * 1.5 + 60,
                // With an empty store the aircraft on the ground are worth nothing.
                waits && price > 0 || flies && least > 0 && Stored(resource) < least / 2 ? LogisticsStockPriority.Critical : LogisticsStockPriority.High);
        }

        double Stored(ResourceId resource) =>
            context.Entities.TryGetComponent(facilityEntity, out InventoryStorage storage) && _inventories.Contains(storage.InventoryId) ? _inventories.GetAvailableQuantity(storage.InventoryId, resource) : 0;
    }

    private static UnitId PendingUnitOf(SimulationContext context, EntityId facility)
    {
        foreach (EntityId request in context.Entities.Query<UnitProductionRequest>(QueryIterationOrder.StableByEntityIndex))
            if (context.Entities.GetComponent<UnitProductionRequest>(request) is var order && order.Facility == facility) return order.UnitId;
        return UnitId.None;
    }

    private void OrderAircraft(SimulationContext context, OwnedState owned, EntityId facilityEntity, in UnitProductionFacility facility, SkirmishOpponentConfiguration configuration)
    {
        if (SelectAircraft(context, owned, facility, configuration) is not { IsSpecified: true } unit) return;
        int queued = owned.PendingRequestsPerFacility.GetValueOrDefault(facilityEntity);
        if (queued > 0 || !Holds(owned, _units[unit], 1)) return;
        QueueUnitProduction(context, owned, facilityEntity, facility.Owner, unit, ProductionPriority.Normal, queued);
        RecordChoice(context, facility.Owner, unit, OpponentUnitReason.AttackFromTheAir);
    }

    /// <summary>The next air unit of a facility: of two kinds always the one with fewer.</summary>
    private UnitId SelectAircraft(SimulationContext context, OwnedState owned, in UnitProductionFacility facility, SkirmishOpponentConfiguration configuration)
    {
        if (facility.Supports(UnitProductionCapability.Infantry) ? !MayBuildDrones(owned, configuration) : !MayBuildAirForce(owned, configuration)) return UnitId.None;
        bool attacks = configuration.Tools.HasFlag(OpponentTools.AirAttacks);
        UnitId next = UnitId.None;
        if (facility.Supports(UnitProductionCapability.Infantry))
        {
            if (Ordered(owned, UnitIds.DroneTeam) < DroneTeams + (owned.KnownEnemies.Armor >= 4 ? 1 : 0)) next = UnitIds.DroneTeam;
        }
        else if (facility.Supports(UnitProductionCapability.Air))
        {
            int transports = Ordered(owned, UnitIds.TransportHelicopter), gunships = Ordered(owned, UnitIds.Gunship);
            bool gunship = attacks && gunships < Gunships && IsUnlocked(UnitIds.Gunship);
            // A gunship first, then two gunships for each transport helicopter.
            next = configuration.Tools.HasFlag(OpponentTools.AirLift) && transports < TransportHelicopters && (!gunship || transports * 2 < gunships) ? UnitIds.TransportHelicopter : gunship ? UnitIds.Gunship : next;
        }
        else if (facility.Supports(UnitProductionCapability.Runway) && attacks)
        {
            int bombers = Ordered(owned, UnitIds.GroundAttackAircraft), fighters = Ordered(owned, UnitIds.Fighter);
            next = fighters < bombers || IsContested(owned) && fighters <= bombers ? UnitIds.Fighter : UnitIds.GroundAttackAircraft;
            if (Ordered(owned, next) >= AircraftOfAKind) next = UnitId.None;
        }
        return next.IsSpecified && IsUnlocked(next) && FitsAirShare(owned, next) ? next : UnitId.None;

        bool IsUnlocked(UnitId unit) => TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, owned.Player, _units[unit].RequiredTechnologyCapability);
    }

    private static bool Lifts(UnitDefinition unit) => unit.IsHelicopter && unit.PassengerCapacity > 0;

    // Transport helicopters bring supplies and squads, so they do not count.
    private bool FitsAirShare(OwnedState owned, UnitId next)
    {
        if (Lifts(_units[next])) return true;
        double army = PriceOf(next), air = army;
        foreach (var counts in new[] { owned.UnitCounts, owned.PendingUnitCounts })
            foreach ((UnitId unit, int number) in counts)
            {
                if (!_units.TryGet(unit, out UnitDefinition? definition) || IsSupport(definition!) || Lifts(definition!)) continue;
                double value = number * PriceOf(unit);
                army += value;
                if (definition!.IsHelicopter || definition.IsAircraft) air += value;
            }
        return air <= army * HighestAirShare;
    }

    private double PriceOf(UnitId unit) => _units.TryGet(unit, out UnitDefinition? definition) ? definition!.Costs.Sum(static cost => cost.Quantity) : 0;

    /// <summary>More than drones is in the air, so aircraft need the protection of fighters.</summary>
    private static bool IsContested(OwnedState owned) => owned.AirThreat.Weight > owned.AirThreat.Drones;
}
