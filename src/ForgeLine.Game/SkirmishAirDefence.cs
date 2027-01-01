using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    /// <summary>Without any contact in the air, at most this share of the value of the army goes into air defence.</summary>
    public const double QuietAirDefenceShare = .12;
    /// <summary>The army still has to win on the ground, however many aircraft are known.</summary>
    public const double HighestAirDefenceShare = .4;
    /// <summary>An enemy that is known to have more aircraft than ground troops has to be beaten in the air first.</summary>
    public const double AirborneEnemyShare = .6;
    /// <summary>From here on aircraft are possible in a normal match. The time is the same for everybody and depends on no enemy.</summary>
    public const ulong AircraftPossibleTick = 12_000;
    /// <summary>An aircraft that has flown away comes back. So long it still counts.</summary>
    private const ulong AirThreatTicks = 6_000;
    private const int HighestAirDefenceCount = 9, TeamsWithoutVehicles = 3, FlakBeforeMoreTeams = 2, AirDefencePositions = 2;
    /// <summary>Aircraft shoot trucks, and the army needs more material than usual. Nobody attacks on the ground meanwhile.</summary>
    private const int TrucksAgainstAircraft = 2;
    /// <summary>Without the air defence that goes along.</summary>
    private const int SmallestAttackAgainstAircraft = 2;
    private const float GuardPostMeters = 45, ForwardPostMeters = 120, PostToleranceMeters = 90, InterceptFromMeters = 800, InterceptToMeters = 170, InterceptHomeMeters = 500, NewPostMeters = 110, FlakBehindLineMeters = 30, FlakSpacingMeters = 70, JammerBehindLineMeters = 90, NearAircraftMeters = 1_200;
    /// <summary>A launcher that has been located leaves its place, but not more often than this.</summary>
    private const ulong RelocationTicks = 900, RecentlySeenTicks = 200;

    /// <summary>What is known about the air: how heavy the threat is, how many drones there are, and where the last aircraft was.</summary>
    private readonly record struct AirThreat(int Weight, int Drones, Vector3 Place, SimulationTick LastSeen)
    {
        public bool IsKnown => Weight > 0;
    }

    // An identified helicopter or plane counts three, a drone one, and a contact that was only heard or seen by radar two.
    private AirThreat AssessAirThreat(SimulationContext context, FactionIntelligenceSnapshot intelligence)
    {
        int weight = 0, drones = 0;
        Vector3 place = default;
        SimulationTick last = default;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            TargetClass? kind = contact.IsIdentified ? ClassOf(contact.IdentityKey) : null;
            if (!contact.IsAir && !(kind is { } known && TargetClassRules.IsAir(known)) || contact.LastSeenTick.Value + AirThreatTicks < context.Tick.Value) continue;
            if (kind == TargetClass.Drone) drones++;
            weight += kind switch { null => 2, TargetClass.Drone => 1, _ => 3 };
            if (contact.LastSeenTick < last) continue;
            (place, last) = (contact.LastKnownPosition, contact.LastSeenTick);
        }
        return new(weight, drones, place, last);
    }

    /// <summary>How many units against aircraft the opponent wants: one early on, and with known aircraft enough to meet all of them.</summary>
    private static int AirDefenceTarget(SimulationContext context, OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        !configuration.Tools.HasFlag(OpponentTools.AirDefence) ? 0 :
        owned.AirThreat.IsKnown ? Math.Min(HighestAirDefenceCount, 1 + (owned.AirThreat.Weight + 1) / 2) :
        configuration.Tools.HasFlag(OpponentTools.EarlyAirDefence) && context.Tick.Value >= AircraftPossibleTick && HasLiveCoreAssaultForce(owned, configuration) && HasFullBattery(owned) ? 1 : 0;

    // Known aircraft are more urgent than every other unit except the trucks that keep the economy alive.
    private bool TryOrderAirDefence(SimulationContext context, OwnedState owned, EntityId facilityEntity, in UnitProductionFacility facility, SkirmishOpponentConfiguration configuration)
    {
        if (!owned.AirThreat.IsKnown || SelectAirDefence(context, owned, facility, configuration, out OpponentUnitReason reason) is not { IsSpecified: true } unit) return false;
        // The last steel belongs to the next truck. Without trucks no more would arrive.
        if (!HasLogisticsReplacementReserve(facility, unit) && RequiresCargoReplacementReserve(owned, configuration)) return false;
        int queued = owned.PendingRequestsPerFacility.GetValueOrDefault(facilityEntity);
        // One in the queue is enough. The next one follows when this one drives out.
        if (queued > configuration.MaximumQueuedUnitsPerFacility || HasPendingAirDefence(context, facilityEntity)) return false;
        QueueUnitProduction(context, owned, facilityEntity, facility.Owner, unit, ProductionPriority.High, queued);
        RecordChoice(context, facility.Owner, unit, reason);
        return true;
    }

    private static bool HasPendingAirDefence(SimulationContext context, EntityId facility)
    {
        foreach (EntityId request in context.Entities.Query<UnitProductionRequest>(QueryIterationOrder.StableByEntityIndex))
            if (context.Entities.GetComponent<UnitProductionRequest>(request) is var order && order.Facility == facility && UnitRoles.Is(order.UnitId, UnitRole.AirDefence)) return true;
        return false;
    }

    private UnitId SelectAirDefence(SimulationContext context, OwnedState owned, in UnitProductionFacility facility, SkirmishOpponentConfiguration configuration, out OpponentUnitReason reason)
    {
        reason = owned.AirThreat.IsKnown ? OpponentUnitReason.KnownAircraft : OpponentUnitReason.AircraftPossible;
        if (CountOf(owned, UnitRole.AirDefence) >= AirDefenceTarget(context, owned, configuration)) return UnitId.None;
        UnitProductionFacility place = facility;
        UnitDefinition? best = null;
        foreach (UnitDefinition unit in _units.Definitions)
        {
            if (!unit.Roles.Has(UnitRole.AirDefence) || !place.Supports(unit.RequiredProductionCapability) || !FitsAirDefenceShare(context, owned, unit) ||
                !TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, place.Owner, unit.RequiredTechnologyCapability) || !Holds(owned, unit, owned.AirThreat.IsKnown ? 1 : SpecialReserve)) continue;
            // Radar vehicles reach far, but two others have to protect each of them.
            if (unit.LauncherRadar is not null && (!owned.AirThreat.IsKnown || CountOf(owned, UnitRole.AirDefence) < 2 * (Number(owned, unit.Id) + 1))) continue;
            // Teams see only what is close. After the first few, the money is better kept for flak, which flares do not fool, and for the radar vehicle.
            if (unit.Roles.Has(UnitRole.Infantry) && Number(owned, unit.Id) >= TeamsWithoutVehicles && VehiclesMissing(context, owned, place.Owner)) continue;
            if (best is null || Number(owned, unit.Id) < Number(owned, best.Id)) best = unit;
        }
        return best?.Id ?? UnitId.None;

        static int Number(OwnedState owned, UnitId unit) => GetUnitCount(owned, unit) + GetPendingUnitCount(owned, unit);
    }

    // Only as long as a factory can build one.
    private bool VehiclesMissing(SimulationContext context, OwnedState owned, PlayerId player) =>
        owned.UnitProductionFacilities.Exists(facility => context.Entities.GetComponent<UnitProductionFacility>(facility).Supports(UnitProductionCapability.Vehicle)) &&
        _units.Definitions.Any(unit => unit.Roles.Has(UnitRole.AirDefence) && !unit.Roles.Has(UnitRole.Infantry) &&
            GetUnitCount(owned, unit.Id) < (unit.LauncherRadar is null ? FlakBeforeMoreTeams : 1) &&
            TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, player, unit.RequiredTechnologyCapability));

    // Trucks are no army. Air-defence positions count like units.
    private bool FitsAirDefenceShare(SimulationContext context, OwnedState owned, UnitDefinition? next)
    {
        double army = 0, defence = next is null ? 0 : Price(next);
        foreach (var counts in new[] { owned.UnitCounts, owned.PendingUnitCounts })
            foreach ((UnitId unit, int number) in counts)
            {
                if (!_units.TryGet(unit, out UnitDefinition? definition) || definition!.Roles.Has(UnitRole.Truck) || definition.Roles.Has(UnitRole.Drone)) continue;
                double value = number * Price(definition);
                army += value;
                if (definition.Roles.Has(UnitRole.AirDefence)) defence += value;
            }
        double position = _buildings[BuildingIds.AirDefencePosition].Costs.Sum(static cost => cost.Quantity);
        double positions = position * (CountAirDefencePositions(context.Entities, owned.Player) + (next is null ? 1 : 0));
        army += positions + (next is null ? 0 : Price(next));
        return defence + positions <= army * (!owned.AirThreat.IsKnown ? QuietAirDefenceShare : IsMostlyAirborne(owned) ? AirborneEnemyShare : HighestAirDefenceShare);

        static double Price(UnitDefinition unit) => unit.Costs.Sum(static cost => cost.Quantity);
    }

    // Aircraft hold no ground. Every minute of waiting only gives them more trucks and extractors to destroy,
    // so the army then also leaves without the usual tanks and the forward supply.
    private static bool IsMostlyAirborne(OwnedState owned) =>
        owned.AirThreat.IsKnown && owned.AirThreat.Weight > 3 * (owned.KnownEnemies.Infantry + owned.KnownEnemies.Armor);

    // The way to a depot far in front is long, and aircraft wait along it. The attack needs the fuel of one of them, the one closest to its way.
    // Instead of supplying the others the trucks carry ore and steel for the factories.
    private bool IsTooFarUnderAircraft(EntityRegistry entities, SkirmishOpponentController controller, OwnedState owned, EntityId depot)
    {
        if (!IsMostlyAirborne(owned) || !IsFar(depot)) return false;
        Vector3 way = SelectDeepOffensiveWaypoint(controller);
        return depot != owned.SupplyDepots.Select(static other => other.Entity).Where(IsFar)
            .OrderBy(other => HorizontalDistanceSquared(PositionOf(entities, other), way)).ThenBy(static other => other).First();

        bool IsFar(EntityId other) => HorizontalDistanceSquared(PositionOf(entities, other), controller.HomePosition) > InterceptHomeMeters * InterceptHomeMeters;
    }

    private static int SmallestAttack(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        IsMostlyAirborne(owned) ? Math.Min(SmallestAttackAgainstAircraft, configuration.MinimumAttackUnits) : configuration.MinimumAttackUnits;

    private static int CountAirDefencePositions(EntityRegistry entities, PlayerId player)
    {
        int count = 0;
        foreach (EntityId piece in entities.Query<Fortification>(QueryIterationOrder.StableByEntityIndex))
            if (FieldWork.IsOwn(entities, piece, player) && (entities.TryGetComponent(piece, out CompletedBuilding done) ? done.BuildingId :
                entities.TryGetComponent(piece, out ConstructionSite site) ? site.BuildingId : default) == BuildingIds.AirDefencePosition) count++;
        return count;
    }

    private static bool NeedsUnmannedSystems(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        configuration.Tools.HasFlag(OpponentTools.AirDefence) && owned.AirThreat.Drones >= 2 && CountOf(owned, UnitRole.Jammer) == 0;

    // Teams and radar vehicles guard what the opponent cannot do without. Flak tanks drive with the line, and every second one stays at the base.
    private void PlaceAirDefence(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        if (!configuration.Tools.HasFlag(OpponentTools.AirDefence)) return;
        var guards = new List<EntityId>();
        var escorts = new List<EntityId>();
        var jammers = new List<EntityId>();
        foreach (EntityId unit in owned.CombatUnits.Order())
        {
            if (!owned.UnitByEntity.TryGetValue(unit, out UnitId type)) continue;
            if (UnitRoles.Is(type, UnitRole.Jammer)) jammers.Add(unit);
            else if (UnitRoles.Is(type, UnitRole.AirDefence))
                (UnitRoles.Is(type, UnitRole.Infantry) || context.Entities.HasComponent<LauncherRadar>(unit) || escorts.Count > guards.Count ? guards : escorts).Add(unit);
        }
        if (guards.Count + escorts.Count + jammers.Count == 0) return;
        // Without protection the helicopters destroy every attack on its way. So half of the teams walk with it, and the others stay.
        if (IsMostlyAirborne(owned))
            foreach (EntityId team in guards.Where(unit => !context.Entities.HasComponent<LauncherRadar>(unit)).ToArray())
                if (guards.Count > escorts.Count) { guards.Remove(team); escorts.Add(team); }
        owned.CombatUnits.RemoveAll(unit => guards.Contains(unit) || escorts.Contains(unit) || jammers.Contains(unit));
        guards.RemoveAll(unit => !context.Entities.HasComponent<LauncherRadar>(unit) && Intercept(context, controller, intelligence, unit));
        escorts.RemoveAll(unit => Intercept(context, controller, intelligence, unit));
        PlaceBehindTheLine(context, controller, owned, configuration, escorts, FlakBehindLineMeters, SupportHomeDistanceMeters, FlakSpacingMeters);
        PlaceBehindTheLine(context, controller, owned, configuration, jammers, JammerBehindLineMeters, SupportHomeDistanceMeters, FlakSpacingMeters);
        foreach (EntityId jammer in jammers)
            if (context.Entities.TryGetComponent(jammer, out Jammer state) && state.Wanted != owned.AirThreat.Drones > 0)
                new SwitchJammerCommand(controller.Player, [jammer], owned.AirThreat.Drones > 0, context.Tick).Execute(context);

        Vector3[] places = [.. PlacesToGuard(context.Entities, controller, owned)];
        for (int index = 0; index < guards.Count; index++)
            Guard(context, controller, owned, intelligence, guards[index], places[index % places.Length], index / places.Length);
    }

    // Factories first, then the extractors, which lie apart and feed everything else, then depots, the industry and the headquarters.
    private static IEnumerable<Vector3> PlacesToGuard(EntityRegistry entities, SkirmishOpponentController controller, OwnedState owned) =>
        owned.Buildings.Where(building => entities.HasComponent<WorldTransform>(building) && entities.TryGetComponent(building, out CompletedBuilding done) && !entities.HasComponent<Fortification>(building))
            .OrderBy(building => entities.HasComponent<UnitProductionFacility>(building) ? 0 : entities.HasComponent<ResourceExtractor>(building) ? 1 :
                owned.SupplyDepots.Exists(depot => depot.Entity == building) ? 2 : entities.HasComponent<ProductionFacility>(building) ? 3 : 4)
            .ThenBy(static building => building).Select(building => PositionOf(entities, building)).DefaultIfEmpty(controller.HomePosition);

    // Helicopters fire from farther away than most guards reach. So whoever is near drives toward an aircraft that is in sight,
    // but not far from the base. Otherwise it would follow a fast aircraft across the map.
    private bool Intercept(SimulationContext context, SkirmishOpponentController controller, FactionIntelligenceSnapshot intelligence, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (entities.HasComponent<ResupplyOrder>(unit)) return false;
        Vector3 position = PositionOf(entities, unit);
        IntelligenceContact? aircraft = null;
        foreach (IntelligenceContact contact in intelligence.Contacts)
            if (contact.IsAir && contact.IsCurrent && (aircraft is null ||
                HorizontalDistanceSquared(contact.LastKnownPosition, position) < HorizontalDistanceSquared(aircraft.Value.LastKnownPosition, position))) aircraft = contact;
        if (aircraft is not { } target || HorizontalDistanceSquared(target.LastKnownPosition, position) > InterceptFromMeters * InterceptFromMeters) return false;
        if (entities.TryGetComponent(unit, out WeaponState weapon) && weapon.Target.IsValid && entities.IsAlive(weapon.Target)) return true;
        Vector3 back = (position - target.LastKnownPosition) with { Y = 0 };
        if (back.LengthSquared() <= InterceptToMeters * InterceptToMeters) return true;
        Vector3 place = target.LastKnownPosition with { Y = position.Y } + Vector3.Normalize(back) * InterceptToMeters;
        if (HorizontalDistanceSquared(place, controller.HomePosition) > InterceptHomeMeters * InterceptHomeMeters) return false;
        if (_docking is not null && _docking.TryFindGuardPlace(entities, unit, place, out Vector3 free)) place = free;
        if (entities.TryGetComponent(unit, out CombatOrderState order) && order.HasDestination &&
            HorizontalDistanceSquared(order.Destination, place) <= SupportFollowMeters * SupportFollowMeters) return true;
        new AttackMoveCommand(controller.Player, [unit], place, context.Tick).Execute(context);
        Record(context, controller.Player, OpponentTools.AirDefence, OpponentToolReason.GuardThePlace);
        return true;
    }

    private void Guard(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, EntityId unit, Vector3 place, int row)
    {
        EntityRegistry entities = context.Entities;
        if (entities.HasComponent<ResupplyOrder>(unit) || entities.TryGetComponent(unit, out WeaponState weapon) && weapon.Target.IsValid && entities.IsAlive(weapon.Target)) return;
        Vector3 position = PositionOf(entities, unit);
        // Near the base the guards stand on the side from which the aircraft last came.
        bool attacked = owned.AirThreat.IsKnown && HorizontalDistanceSquared(owned.AirThreat.Place, controller.HomePosition) <= NearAircraftMeters * NearAircraftMeters;
        Vector3 way = attacked ? owned.AirThreat.Place - controller.HomePosition : SelectDeepOffensiveWaypoint(controller) - place;
        way.Y = 0;
        if (way.LengthSquared() < 1) way = Vector3.UnitZ;
        way = Vector3.Normalize(way);
        Vector3 post = place + way * ((attacked ? ForwardPostMeters : GuardPostMeters) + row * SupportSpacingMeters);
        bool located = IsLocated(context, intelligence, unit, position);
        if (located)
        {
            // The two places lie to the left and the right. It takes the one that is farther away.
            Vector3 side = new Vector3(way.Z, 0, -way.X) * NewPostMeters;
            post = HorizontalDistanceSquared(position, post + side) >= HorizontalDistanceSquared(position, post - side) ? post + side : post - side;
        }
        // Between the buildings it must not stand in a loading dock. A vehicle there stops every truck.
        if (_docking is not null && _docking.TryFindGuardPlace(entities, unit, post, out Vector3 free)) post = free;
        float tolerance = located ? SupportFollowMeters : attacked ? PostToleranceMeters : NewPostMeters + 2 * GuardPostMeters;
        if (!located && HorizontalDistanceSquared(position, post) <= tolerance * tolerance ||
            entities.TryGetComponent(unit, out CombatOrderState order) && order.HasDestination && HorizontalDistanceSquared(order.Destination, post) <= tolerance * tolerance) return;
        new AttackMoveCommand(controller.Player, [unit], post, context.Tick).Execute(context);
        Record(context, controller.Player, OpponentTools.AirDefence, located ? OpponentToolReason.Located : OpponentToolReason.GuardThePlace);
    }

    // The radar gives a launcher away to aircraft nearby. The opponent knows of them only what it has seen or heard itself.
    private static bool IsLocated(SimulationContext context, FactionIntelligenceSnapshot intelligence, EntityId unit, Vector3 position)
    {
        if (!context.Entities.TryGetComponent(unit, out LauncherRadar radar) || !LauncherRadar.Works(context.Entities, unit) ||
            !context.Entities.TryGetComponent(unit, out WeaponSetupState setup) || context.Tick.Value < setup.ReadyAt.Value + RelocationTicks) return false;
        float range = MathF.Min(NearAircraftMeters, radar.Setup.LocatedFromMeters);
        return intelligence.Contacts.Any(contact => contact.IsAir && contact.LastSeenTick.Value + RecentlySeenTicks >= context.Tick.Value &&
            HorizontalDistanceSquared(contact.LastKnownPosition, position) <= range * range);
    }

    // Positions need nobody and see aircraft themselves, but they stay where they are. So they stand at the base.
    private void BuildAirDefencePosition(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        if (!owned.AirThreat.IsKnown || !configuration.Tools.HasFlag(OpponentTools.AirDefence | OpponentTools.FieldDefences) || owned.FieldSites.Count >= UnfinishedDefences || !HasEngineer(context.Entities, owned) ||
            HasPendingBuildRequest(context, controller.Player, fieldDefences: true)) return;
        int built = CountAirDefencePositions(context.Entities, controller.Player);
        if (built >= Math.Min(AirDefencePositions, 1 + owned.AirThreat.Weight / 6) || !FitsAirDefenceShare(context, owned, next: null)) return;
        BuildingDefinition definition = _buildings[BuildingIds.AirDefencePosition];
        if (!TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, controller.Player, definition.RequiredTechnologyCapability)) return;
        Vector3 place = PlacesToGuard(context.Entities, controller, owned).Skip(built).FirstOrDefault(controller.HomePosition);
        Vector3 way = (owned.AirThreat.Place - place) with { Y = 0 };
        if (way.LengthSquared() > 1) place += Vector3.Normalize(way) * GuardPostMeters;
        if (!TryFindPlacement(context, controller, definition.Id, place, out Vector3 free, out BuildingOrientation orientation) ||
            !TrySelectConstructionSource(context, controller, owned, definition, out EntityId source)) return;
        var command = new BuildCommand(controller.Player, definition.Id, free, orientation, source, context.Tick);
        command.Execute(context);
        if (command.RequestEntity.IsValid) Record(context, controller.Player, OpponentTools.AirDefence, OpponentToolReason.GuardThePlace);
    }
}
