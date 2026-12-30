using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A squad on its way to a goal, for the most part in a vehicle. Whenever it is on foot and nobody waits for it, it walks there.</summary>
public readonly record struct RideOrder(PlayerId Issuer, Vector3 Goal, SimulationTick SubmittedAtTick);

public enum ShuttleStage : byte { Loading, Driving, Unloading, Returning }

/// <summary>A vehicle that brings squads to a goal and then goes back to where it waited.</summary>
/// <param name="Leg">Where it drives at the moment.</param>
/// <param name="LeavesAtTick">Until then it keeps free places for others with the same goal.</param>
public readonly record struct ShuttleOrder(PlayerId Issuer, Vector3 Goal, Vector3 Home, SimulationTick SubmittedAtTick, ShuttleStage Stage,
    Vector3 Leg = default, SimulationTick LeavesAtTick = default);

/// <summary>A vehicle that reaches its full speed only on roads.</summary>
/// <param name="OffRoadSpeed">Its speed beside the road as a share of the full one.</param>
public readonly record struct RoadVehicle(float OffRoadSpeed);

/// <summary>Brings squads to a goal with one order.</summary>
public static class ShuttleRules
{
    /// <summary>Squads from a barracks with a shorter way walk.</summary>
    public const float RallyMeters = 600;
    private const float ParkingGapMeters = 14;
    /// <summary>How long a truck at a barracks waits for more squads with the same goal.</summary>
    public const int RallyPatienceTicks = 20 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>A truck that waits or goes back empty. Others can have it.</summary>
    public static bool IsFree(EntityRegistry entities, EntityId vehicle)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!entities.TryGetComponent(vehicle, out UnitIdentity unit) || !unit.Roles.Has(UnitRole.TroopTruck) || !entities.TryGetComponent(vehicle, out TroopCarrier carrier) ||
            entities.HasComponent<CombatOrderState>(vehicle) || entities.HasComponent<UnloadOrder>(vehicle) || entities.HasComponent<QueuedUnitOrders>(vehicle) ||
            entities.HasComponent<ResupplyOrder>(vehicle) || TransportRules.FreePlaces(entities, vehicle) < carrier.Capacity) return false;
        return entities.TryGetComponent(vehicle, out ShuttleOrder order) ? order.Stage == ShuttleStage.Returning
            : !entities.HasComponent<MovementOrder>(vehicle) && !entities.HasComponent<MovementGroupMember>(vehicle);
    }

    /// <summary>
    /// Sends every squad that gets a place to its vehicle. Selected vehicles take part, and without one the free trucks nearby do.
    /// Everybody else walks.
    /// </summary>
    internal static HashSet<EntityId> Order(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, Vector3 goal, FormationTemplate formation, SimulationTick submittedAt)
    {
        EntityRegistry entities = context.Entities;
        var homes = new Dictionary<EntityId, Vector3>();
        IReadOnlyList<(EntityId Squad, EntityId Vehicle)> pairs = TransportRules.Assign(entities, owner, units, null, vehicle => IsFree(entities, vehicle));
        foreach ((_, EntityId vehicle) in pairs) homes.TryAdd(vehicle, HomeOf(entities, vehicle));
        HashSet<EntityId> taken = TransportRules.Board(context, owner, pairs, submittedAt);
        if (pairs.Count == 0) return taken;
        EntityId[] squads = [.. pairs.Select(static pair => pair.Squad)], vehicles = [.. homes.Keys];
        Vector3 start = default;
        foreach (EntityId vehicle in vehicles) start += homes[vehicle] / vehicles.Length;
        float heading = MoveShape.Heading(goal - start);
        Vector3[] walk = Spread(squads), park = Spread(vehicles);
        // The vehicles stop behind the places of the squads. Otherwise the squads would stand around them and block the way back.
        Vector3 back = MoveShape.Forward(heading) * -(Reach(walk) + Reach(park) + ParkingGapMeters);
        for (int i = 0; i < squads.Length; i++) VehicleDockingService.Put(entities, squads[i], new RideOrder(owner, walk[i], submittedAt));
        for (int i = 0; i < vehicles.Length; i++)
            VehicleDockingService.Put(entities, vehicles[i], new ShuttleOrder(owner, park[i] + back, homes[vehicles[i]], submittedAt, ShuttleStage.Loading));
        return taken;

        Vector3[] Spread(EntityId[] group)
        {
            if (group.Length == 1) return [goal];
            Vector3[] positions = Array.ConvertAll(group, unit => entities.GetComponent<WorldTransform>(unit).Position);
            MoveShapeState.Measure(context, group, out float radius, out float bodyRadius);
            return FormationLayout.Places(positions, formation, radius, bodyRadius, goal, heading, 0);
        }

        float Reach(Vector3[] places) => places.Max(place => ProtectRules.HorizontalDistance(place, goal));
    }

    /// <summary>A new squad with a long way takes a truck that waits at its barracks, together with others who have the same goal.</summary>
    /// <returns>Whether a truck takes it along.</returns>
    internal static bool TryRide(SimulationContext context, PlayerId owner, EntityId squad, Vector3 goal)
    {
        EntityRegistry entities = context.Entities;
        if (!GarrisonRules.IsInfantry(entities, squad)) return false;
        Vector3 position = entities.GetComponent<WorldTransform>(squad).Position;
        if (VehicleDockPose.HorizontalDistanceSquared(position, goal) <= RallyMeters * RallyMeters) return false;
        IReadOnlyList<(EntityId Squad, EntityId Vehicle)> pairs = TransportRules.Assign(entities, owner, [squad], null, vehicle => Waits(vehicle) && TransportRules.FreePlaces(entities, vehicle) > 0);
        if (pairs.Count == 0) pairs = TransportRules.Assign(entities, owner, [squad], null, vehicle => IsFree(entities, vehicle));
        if (pairs.Count == 0) return false;
        EntityId truck = pairs[0].Vehicle;
        bool begun = Waits(truck);
        ShuttleOrder order = begun ? entities.GetComponent<ShuttleOrder>(truck)
            : new(owner, goal, HomeOf(entities, truck), context.Tick, ShuttleStage.Loading, default, new(context.Tick.Value + RallyPatienceTicks));
        TransportRules.Board(context, owner, pairs, context.Tick);
        VehicleDockingService.Put(entities, truck, order);
        VehicleDockingService.Put(entities, squad, new RideOrder(owner, goal, context.Tick));
        return true;

        bool Waits(EntityId vehicle) => entities.TryGetComponent(vehicle, out ShuttleOrder other) && other.Stage == ShuttleStage.Loading && other.Goal == goal && other.LeavesAtTick > context.Tick;
    }

    /// <summary>Another order takes the place of the ride.</summary>
    internal static void Forget(SimulationContext context, EntityId unit)
    {
        TacticalCommandUtilities.RemoveIfPresent<RideOrder>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<ShuttleOrder>(context, unit);
    }

    private static Vector3 HomeOf(EntityRegistry entities, EntityId vehicle) =>
        entities.TryGetComponent(vehicle, out ShuttleOrder order) ? order.Home : entities.GetComponent<WorldTransform>(vehicle).Position;
}

/// <summary>
/// Drives loaded trucks to their goal, by road where that is faster, lets everybody out before a known enemy could fire at them, and
/// sends the empty trucks back.
/// </summary>
public sealed class TroopShuttleSystem : ISimulationSystem
{
    private const float NextLegMeters = 35, ArrivedMeters = 60, SafetyMeters = 60, UnknownEnemyMeters = 260, LookMeters = 8;
    private const int LookIntervalTicks = 10;
    private const ulong StuckTicks = 40;
    private static readonly NavigationCapabilities Wheels = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
    private readonly RoadMap _roads;
    private readonly HierarchicalNavigationSystem _navigation;
    private readonly ITerrainQuery _terrain;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly BattlefieldRuntime _battlefield;
    private readonly IReadOnlyDictionary<string, string> _crossingOfRoad;
    private readonly Dictionary<uint, float> _reach;
    private readonly List<EntityId> _units = [];
    private readonly HashSet<string> _closed = new(StringComparer.Ordinal);
    private readonly Dictionary<FactionId, (Vector3 Position, float Reach)[]> _threats = [];

    public TroopShuttleSystem(BattlefieldDefinition battlefield, BattlefieldRuntime runtime, RoadMap roads, HierarchicalNavigationSystem navigation, ITerrainQuery terrain,
        FactionIntelligenceStore intelligence, UnitDefinitionCatalog units, WeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(battlefield);
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(weapons);
        _battlefield = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _roads = roads ?? throw new ArgumentNullException(nameof(roads));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _intelligence = intelligence ?? throw new ArgumentNullException(nameof(intelligence));
        _crossingOfRoad = battlefield.Crossings.ToDictionary(static crossing => crossing.LogisticsEdgeKey, static crossing => crossing.Key, StringComparer.Ordinal);
        _reach = units.Definitions.ToDictionary(static unit => (uint)unit.Id.Value, unit => unit.HasDirectWeapon ? weapons.GetRequired(unit.WeaponId).RangeMeters + SafetyMeters : 0);
    }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<ShuttleOrder>() + entities.GetComponentCount<RideOrder>() == 0) return;
        _threats.Clear();
        _closed.Clear();
        foreach ((string road, string crossing) in _crossingOfRoad)
            if (_battlefield.CrossingEntities.TryGetValue(crossing, out EntityId bridge) && entities.TryGetComponent(bridge, out StrategicInfrastructureState state) && !state.IsOperational)
                _closed.Add(road);
        Collect<ShuttleOrder>(entities);
        foreach (EntityId vehicle in _units) Drive(context, vehicle, entities.GetComponent<ShuttleOrder>(vehicle));
        Collect<RideOrder>(entities);
        foreach (EntityId squad in _units) Walk(context, squad, entities.GetComponent<RideOrder>(squad));
    }

    private void Collect<T>(EntityRegistry entities) where T : unmanaged
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }

    // On foot again, because it has arrived, lost its vehicle or never found a place.
    private void Walk(SimulationContext context, EntityId squad, RideOrder order)
    {
        EntityRegistry entities = context.Entities;
        if (entities.HasComponent<Passenger>(squad) || entities.HasComponent<BoardOrder>(squad)) return;
        entities.RemoveComponent<RideOrder>(squad);
        if (entities.HasComponent<CombatOrderState>(squad) || entities.HasComponent<MovementGroupMember>(squad) || TacticalCommandUtilities.TryGetMovementIntent(context, squad, out _)) return;
        VehicleDockingService.Put(entities, squad, new MovementOrder(order.Issuer, OpenPlace(order.Goal, NavigationMovementClass.Infantry), order.SubmittedAtTick, context.Tick));
    }

    private void Drive(SimulationContext context, EntityId vehicle, ShuttleOrder order)
    {
        EntityRegistry entities = context.Entities;
        bool travels = TacticalCommandUtilities.TryGetMovementIntent(context, vehicle, out MovementOrder move);
        // Another order counts more.
        if (entities.HasComponent<CombatOrderState>(vehicle) || entities.HasComponent<MovementGroupMember>(vehicle) || entities.HasComponent<ResupplyOrder>(vehicle) || travels && move.WorldTarget != order.Leg)
        {
            entities.RemoveComponent<ShuttleOrder>(vehicle);
            return;
        }
        int capacity = entities.GetComponent<TroopCarrier>(vehicle).Capacity;
        Vector3 position = entities.GetComponent<WorldTransform>(vehicle).Position;
        switch (order.Stage)
        {
            case ShuttleStage.Loading:
                int free = TransportRules.FreePlaces(entities, vehicle);
                if (entities.HasComponent<AwaitsPassengers>(vehicle) || free > 0 && context.Tick < order.LeavesAtTick) return;
                if (free == capacity) entities.RemoveComponent<ShuttleOrder>(vehicle);
                else SetOut(order with { Stage = ShuttleStage.Driving, Goal = OpenPlace(order.Goal, NavigationMovementClass.Wheeled) });
                return;
            case ShuttleStage.Returning:
            case ShuttleStage.Driving:
                bool loaded = order.Stage == ShuttleStage.Driving;
                if (loaded && (entities.HasComponent<NavigationFailureState>(vehicle) || IsDangerous(context, vehicle, order))) { LetOut(); return; }
                float left = ProtectRules.HorizontalDistance(position, order.Leg);
                if (travels && move.Kind == MovementOrderKind.LocalApproach && IsStuck(move))
                {
                    VehicleDockingService.Put(entities, vehicle, new MovementOrder(order.Issuer, order.Leg, order.SubmittedAtTick, context.Tick));
                    return;
                }
                if (travels && (left > NextLegMeters || order.Leg == order.Home)) return;
                // It is back, or somebody stopped it on the way.
                if (!travels && (left > ArrivedMeters || order.Leg == order.Home)) entities.RemoveComponent<ShuttleOrder>(vehicle);
                else SetOut(order);
                return;
            case ShuttleStage.Unloading:
                if (entities.HasComponent<UnloadOrder>(vehicle))
                {
                    if (travels && IsDangerous(context, vehicle, order)) LetOut();
                }
                else if (TransportRules.FreePlaces(entities, vehicle) == capacity) SetOut(order with { Stage = ShuttleStage.Returning });
                else entities.RemoveComponent<ShuttleOrder>(vehicle);
                return;
        }

        bool IsStuck(MovementOrder straight) => context.Tick.Value >= straight.AcceptedAtTick.Value + StuckTicks &&
            entities.GetComponent<GroundMovementState>(vehicle).Velocity.LengthSquared() < .25f;

        // The squads walk the rest.
        void LetOut()
        {
            TacticalCommandUtilities.ClearMovementIntent(context, vehicle);
            VehicleDockingService.Put(entities, vehicle, new UnloadOrder(false, position));
            entities.SetComponent(vehicle, order with { Stage = ShuttleStage.Unloading, Leg = default });
        }

        void SetOut(ShuttleOrder next)
        {
            Vector3 goal = next.Stage == ShuttleStage.Returning ? next.Home : next.Goal;
            Vector3 leg = goal;
            if (entities.TryGetComponent(vehicle, out RoadVehicle wheels) && _roads.Route(position, goal, wheels.OffRoadSpeed, IsClear, _closed) is { Count: > 0 } way)
                leg = OpenPlace(way[0], NavigationMovementClass.Wheeled);
            else if (next.Stage == ShuttleStage.Driving)
            {
                next = next with { Stage = ShuttleStage.Unloading };
                VehicleDockingService.Put(entities, vehicle, new UnloadOrder(false, goal));
            }
            entities.SetComponent(vehicle, next with { Leg = leg });
            // Computed paths lead diagonally from square to square and would leave the road.
            VehicleDockingService.Put(entities, vehicle, new MovementOrder(next.Issuer, leg, next.SubmittedAtTick, context.Tick,
                IsClear(position, leg) ? MovementOrderKind.LocalApproach : MovementOrderKind.Strategic));
        }
    }

    /// <summary>Whether an enemy that the side knows of could soon fire at the vehicle if it drove on.</summary>
    private bool IsDangerous(SimulationContext context, EntityId vehicle, ShuttleOrder order)
    {
        if ((context.Tick.Value + (ulong)vehicle.Index) % LookIntervalTicks != 0) return false;
        var faction = new FactionId((uint)order.Issuer.Value);
        if (!_threats.TryGetValue(faction, out (Vector3 Position, float Reach)[]? threats))
            _threats.Add(faction, threats = [.. _intelligence.CaptureContacts(faction).Where(static contact => !contact.IsAir)
                .Select(contact => (contact.LastKnownPosition, contact.IsIdentified ? _reach.GetValueOrDefault(contact.IdentityKey) : UnknownEnemyMeters)).Where(static threat => threat.Item2 > 0)]);
        Vector3 position = context.Entities.GetComponent<WorldTransform>(vehicle).Position;
        var ahead = new Vector2(order.Leg.X - position.X, order.Leg.Z - position.Z);
        foreach ((Vector3 enemy, float reach) in threats)
        {
            var towards = new Vector2(enemy.X - position.X, enemy.Z - position.Z);
            // Whoever is left behind does not stop it.
            if (towards.LengthSquared() <= reach * reach && Vector2.Dot(towards, ahead) > 0) return true;
        }
        return false;
    }

    /// <summary>Whether a vehicle can simply drive straight ahead.</summary>
    private bool IsClear(Vector3 from, Vector3 to)
    {
        NavigationGrid grid = _navigation.World.Grid;
        if (!grid.IsOpenLine(from, to, vehicle: true)) return false;
        int steps = Math.Max(1, (int)(ProtectRules.HorizontalDistance(from, to) / LookMeters));
        for (int step = 0; step <= steps; step++)
            if (!grid.TryWorldToCell(Vector3.Lerp(from, to, step / (float)steps), out NavigationCellCoordinate cell) || !grid.IsTraversable(cell, Wheels)) return false;
        return true;
    }

    private Vector3 OpenPlace(Vector3 place, NavigationMovementClass kind)
    {
        NavigationCapabilities capabilities = NavigationCapabilities.For(kind);
        for (int ring = 0; ring < 12; ring++)
            for (int step = 0; step < (ring == 0 ? 1 : 8); step++)
            {
                (float sine, float cosine) = MathF.SinCos(step * (MathF.Tau / 8));
                Vector3 spot = place + new Vector3(sine, 0, cosine) * (ring * 4);
                if (!_terrain.TrySampleHeight(spot.X, spot.Z, out float height)) continue;
                spot.Y = height;
                if (_navigation.World.Grid.IsOpenGround(spot, capabilities)) return spot;
            }
        return place;
    }
}
