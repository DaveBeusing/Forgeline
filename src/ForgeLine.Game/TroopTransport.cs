using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What a move does with squads and the vehicles that carry them.</summary>
public enum TransportOrder : byte
{
    None, Board, Unload, UnloadUnderSmoke, BringTo,
    /// <summary>Helicopters land near the place and let their squads out.</summary>
    Land,
    /// <summary>Squads leave a hovering helicopter on ropes.</summary>
    Rope,
    /// <summary>Helicopters land near the place and take squads on board.</summary>
    PickUp,
    /// <summary>Helicopters carry a load from an own stock to the place.</summary>
    Deliver
}

/// <summary>A vehicle with room for squads. It opens its ramp whenever somebody comes or goes.</summary>
/// <param name="RampSince">When the ramp began to open or to close.</param>
/// <param name="LastUseTick">When it was needed for the last time.</param>
/// <param name="PassengerFire">How fast squads inside fire compared with squads outside, or 0 in a closed vehicle.</param>
/// <param name="SideDoors">Squads leave on the side away from the enemy, and the standing hull is cover.</param>
public readonly record struct TroopCarrier(int Capacity, bool RampOpen, SimulationTick RampSince, SimulationTick LastUseTick, float PassengerFire = 0, bool SideDoors = false);

/// <summary>A vehicle with side doors that leaves its squads behind and goes away from the enemy.</summary>
/// <param name="Place">Where it goes at the moment.</param>
/// <param name="Start">Where it let the squads out.</param>
public readonly record struct WithdrawOrder(Vector3 Threat, Vector3 Start, Vector3 Place, SimulationTick ChangedAt);

/// <summary>Queued orders of a vehicle wait until nobody is on the way to it any more.</summary>
public readonly record struct AwaitsPassengers(SimulationTick Since);

/// <summary>A squad on its way to a vehicle. It has not started yet while the tick is zero.</summary>
/// <param name="Meeting">Where it goes at the moment.</param>
/// <param name="VehicleAt">Where the vehicle was when it chose that place.</param>
/// <param name="Attempts">How often it got stuck on its way.</param>
public readonly record struct BoardOrder(EntityId Vehicle, PlayerId Issuer, SimulationTick SubmittedAtTick, Vector3 Meeting, Vector3 VehicleAt, SimulationTick StartedAtTick, int Attempts = 0);

/// <summary>A vehicle that lets everybody out at the end of its move.</summary>
/// <param name="NextTick">When the next squad gets out. Zero until the vehicle stands.</param>
/// <param name="Goal">Where it was sent.</param>
/// <param name="StandingSince">Since when it has stood on its way.</param>
public readonly record struct UnloadOrder(bool UnderSmoke, Vector3 Goal, SimulationTick NextTick = default, SimulationTick StandingSince = default)
{
    /// <summary>The squads go down on ropes while the helicopter hovers.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Ropes { get; init; }
}

/// <summary>A squad inside a vehicle. It stays the same unit, but takes no part in anything outside. Only from an open vehicle it fires.</summary>
/// <param name="Place">Its place inside, from 0 to the capacity.</param>
public readonly record struct Passenger(EntityId Vehicle, int Place, SimulationTick BoardedAtTick)
{
    /// <summary>Its vehicle flies.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ByAir { get; init; }
}

public static class TransportRules
{
    /// <summary>What the loss of the vehicle costs every squad inside, as a share of its full strength.</summary>
    public const double WreckDamage = .6;
    /// <summary>Squads without a vehicle in the same selection look for one within this distance.</summary>
    public const float SearchMeters = 120;
    public const int RampTicks = FixedTickClock.DefaultTicksPerSecond;

    /// <summary>
    /// Whether the squad can use its weapon in this vehicle. Weapons that have to be set up need firm ground.
    /// </summary>
    public static bool CanFireFrom(EntityRegistry entities, EntityId unit, EntityId vehicle)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(vehicle, out TroopCarrier carrier) && carrier.PassengerFire > 0 &&
            entities.HasComponent<WeaponState>(unit) && !entities.HasComponent<WeaponSetupState>(unit);
    }

    private const float DrivingSpeed = 1.0f;

    /// <summary>How much more time a unit needs between its shots, because it fires out of a vehicle or while it drives.</summary>
    public static double FireTime(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out Passenger passenger) && entities.TryGetComponent(passenger.Vehicle, out TroopCarrier carrier) &&
            carrier.PassengerFire > 0 ? 1.0 / carrier.PassengerFire :
            entities.TryGetComponent(unit, out DrivingGun gun) && entities.TryGetComponent(unit, out GroundMovementState movement) && movement.Velocity.LengthSquared() > DrivingSpeed * DrivingSpeed ? 1.0 / gun.FireShare : 1;
    }

    /// <summary>Whoever fires out of a vehicle cannot be hit. The answer goes to the vehicle.</summary>
    public static EntityId Outside(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.IsAlive(unit) && entities.TryGetComponent(unit, out Passenger passenger) ? passenger.Vehicle : unit;
    }

    public static int FreePlaces(EntityRegistry entities, EntityId vehicle, IReadOnlySet<EntityId>? leaving = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!entities.TryGetComponent(vehicle, out TroopCarrier carrier)) return 0;
        int free = carrier.Capacity;
        foreach (EntityId unit in entities.Query<Passenger>()) if (entities.GetComponent<Passenger>(unit).Vehicle == vehicle) free--;
        foreach (EntityId unit in entities.Query<BoardOrder>())
            if (entities.GetComponent<BoardOrder>(unit).Vehicle == vehicle && leaving?.Contains(unit) != true) free--;
        return Math.Max(0, free);
    }

    /// <summary>
    /// Gives every squad the nearest vehicle that still has a place. Squads and vehicles take their turns in a fixed order. Without a
    /// vehicle among the units, the own ones nearby count.
    /// </summary>
    /// <param name="nearby">Which of the own vehicles nearby count. All of them without it.</param>
    /// <returns>The squads that found a place.</returns>
    public static IReadOnlyList<(EntityId Squad, EntityId Vehicle)> Assign(EntityRegistry entities, PlayerId owner, ReadOnlySpan<EntityId> units, EntityId? only, Func<EntityId, bool>? nearby = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var squads = new SortedSet<EntityId>(ByIndex);
        var vehicles = new SortedDictionary<EntityId, int>(ByIndex);
        foreach (EntityId unit in units)
            if (Belongs(unit) && GarrisonRules.IsInfantry(entities, unit)) squads.Add(unit);
        if (only is { } vehicle) Add(vehicle);
        else foreach (EntityId unit in units) Add(unit);
        bool chosen = vehicles.Count > 0 || only.HasValue;
        if (!chosen) foreach (EntityId unit in entities.Query<TroopCarrier>(QueryIterationOrder.StableByEntityIndex)) if (nearby?.Invoke(unit) != false) Add(unit);
        var pairs = new List<(EntityId, EntityId)>();
        foreach (EntityId squad in squads)
        {
            Vector3 position = entities.GetComponent<WorldTransform>(squad).Position;
            EntityId best = EntityId.Invalid;
            float shortest = chosen ? float.MaxValue : SearchMeters * SearchMeters;
            foreach ((EntityId candidate, int free) in vehicles)
            {
                float distance = VehicleDockPose.HorizontalDistanceSquared(position, entities.GetComponent<WorldTransform>(candidate).Position);
                if (free > 0 && distance < shortest) (shortest, best) = (distance, candidate);
            }
            if (!best.IsValid) continue;
            vehicles[best]--;
            pairs.Add((squad, best));
        }
        return pairs;

        void Add(EntityId unit) { if (Belongs(unit) && entities.HasComponent<TroopCarrier>(unit)) vehicles.TryAdd(unit, FreePlaces(entities, unit, squads)); }
        bool Belongs(EntityId unit) => entities.IsAlive(unit) && entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner == owner &&
            (!entities.TryGetComponent(unit, out HealthState health) || !health.IsDepleted);
    }

    private static readonly Comparer<EntityId> ByIndex = Comparer<EntityId>.Create(static (left, right) =>
        left.Index != right.Index ? left.Index.CompareTo(right.Index) : left.Generation.CompareTo(right.Generation));

    /// <summary>Sends the squads to their vehicles, which stop for them.</summary>
    internal static HashSet<EntityId> Board(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, EntityId? only, SimulationTick submittedAt) =>
        Board(context, owner, Assign(context.Entities, owner, units, only), submittedAt);

    internal static HashSet<EntityId> Board(SimulationContext context, PlayerId owner, IReadOnlyList<(EntityId Squad, EntityId Vehicle)> pairs, SimulationTick submittedAt)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        foreach ((EntityId squad, EntityId vehicle) in pairs)
        {
            TacticalCommandUtilities.ClearMovementIntent(context, squad);
            VehicleDockingService.Put(entities, squad, new BoardOrder(vehicle, owner, submittedAt, default, default, default));
            taken.Add(squad);
            if (!taken.Add(vehicle)) continue;
            TacticalCommandUtilities.ClearMovementIntent(context, vehicle);
            TacticalCommandUtilities.RemoveIfPresent<UnloadOrder>(context, vehicle);
            VehicleDockingService.Put(entities, vehicle, new AwaitsPassengers(context.Tick));
        }
        return taken;
    }
}

/// <summary>
/// Brings squads into vehicles and out again. A squad inside keeps its entity, its health and its supplies, but loses everything
/// with which it moves, sees, fires or can be hit. It gets that back from its definition when it leaves.
/// </summary>
public sealed class TroopTransportSystem : ISimulationSystem
{
    private const float ReachMeters = 3, CrowdedReachMeters = 9, FollowMeters = 4, RampMeters = 1.5f, StandingSpeed = .3f, OpenRampMeters = 14, ExitSpreadMeters = 2.2f, SideExitSpreadMeters = 3.05f, NearGoalMeters = 25, LandedMeters = 4;
    private const int RetryTicks = 40, MaximumAttempts = 8, LeaveIntervalTicks = 16, SideDoorIntervalTicks = 10, SmokeTicks = 30, CloseTicks = 30, PatienceTicks = 30, BlockedTicks = 200;
    private readonly HierarchicalNavigationSystem _navigation;
    private readonly ITerrainQuery _terrain;
    private readonly CombatRuntime _combat;
    private readonly UnitDefinitionCatalog _definitions;
    private readonly CarrierConduct _conduct;
    private readonly List<EntityId> _units = [];
    private readonly List<Vector2> _exits = [];
    private readonly HashSet<EntityId> _expected = [];
    private readonly Dictionary<EntityId, List<EntityId>> _inside = [];

    public TroopTransportSystem(HierarchicalNavigationSystem navigation, ITerrainQuery terrain, CombatRuntime combat, UnitDefinitionCatalog definitions, FactionIntelligenceStore intelligence)
    {
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _combat = combat ?? throw new ArgumentNullException(nameof(combat));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _conduct = new(navigation, terrain, intelligence ?? throw new ArgumentNullException(nameof(intelligence)));
    }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<TroopCarrier>() + entities.GetComponentCount<Passenger>() + entities.GetComponentCount<BoardOrder>() == 0) return;
        _exits.Clear();
        _inside.Clear();
        _expected.Clear();
        Collect<Passenger>(entities);
        foreach (EntityId unit in _units)
        {
            Passenger passenger = entities.GetComponent<Passenger>(unit);
            if (!Works(entities, passenger.Vehicle)) { ThrowOut(context, unit); continue; }
            WorldTransform vehicle = entities.GetComponent<WorldTransform>(passenger.Vehicle);
            entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Position = vehicle.Position, Rotation = vehicle.Rotation });
            if (!_inside.TryGetValue(passenger.Vehicle, out List<EntityId>? squads)) _inside.Add(passenger.Vehicle, squads = []);
            squads.Add(unit);
        }
        Collect<BoardOrder>(entities);
        foreach (EntityId unit in _units) Approach(context, unit);
        Collect<UnloadOrder>(entities);
        foreach (EntityId vehicle in _units) Unload(context, vehicle);
        Collect<WithdrawOrder>(entities);
        foreach (EntityId vehicle in _units) _conduct.Withdraw(context, vehicle);
        Collect<AwaitsPassengers>(entities);
        foreach (EntityId vehicle in _units) if (!_expected.Contains(vehicle)) entities.RemoveComponent<AwaitsPassengers>(vehicle);
        Collect<TroopCarrier>(entities);
        foreach (EntityId vehicle in _units)
        {
            TroopCarrier carrier = entities.GetComponent<TroopCarrier>(vehicle);
            if (carrier.RampOpen && (context.Tick.Value > carrier.LastUseTick.Value + CloseTicks || !Stands(entities, vehicle)))
                entities.SetComponent(vehicle, carrier with { RampOpen = false, RampSince = context.Tick });
        }
    }

    private void Collect<T>(EntityRegistry entities) where T : unmanaged
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }

    private static bool Works(EntityRegistry entities, EntityId vehicle) => entities.IsAlive(vehicle) && entities.HasComponent<TroopCarrier>(vehicle) &&
        entities.HasComponent<WorldTransform>(vehicle) && (!entities.TryGetComponent(vehicle, out HealthState health) || !health.IsDepleted);

    private static bool Stands(EntityRegistry entities, EntityId vehicle) => entities.TryGetComponent(vehicle, out AirMovementState flight)
        ? flight.Status == FlightStatus.Down || entities.TryGetComponent(vehicle, out UnloadOrder order) && order.Ropes :
        !entities.TryGetComponent(vehicle, out GroundMovementState state) || state.Velocity.LengthSquared() < StandingSpeed * StandingSpeed;

    /// <summary>The ramp is down when it began to open a second ago.</summary>
    private static bool OpenRamp(SimulationContext context, EntityId vehicle)
    {
        TroopCarrier carrier = context.Entities.GetComponent<TroopCarrier>(vehicle);
        context.Entities.SetComponent(vehicle, carrier with { RampOpen = true, RampSince = carrier.RampOpen ? carrier.RampSince : context.Tick, LastUseTick = context.Tick });
        return carrier.RampOpen && context.Tick.Value >= carrier.RampSince.Value + TransportRules.RampTicks;
    }

    // The ramp is at the rear.
    private static (Vector2 Ramp, Vector2 Outward, Vector3 Position) RampOf(EntityRegistry entities, EntityId vehicle, Vector2? from = null)
    {
        WorldTransform pose = entities.GetComponent<WorldTransform>(vehicle);
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, pose.Rotation);
        Vector2 outward = -Vector2.Normalize(new(ahead.X, ahead.Z));
        // Helicopters have their doors at the sides, away from the rotor at the tail.
        if (entities.HasComponent<AirMovementState>(vehicle))
        {
            Vector2 side = new(-outward.Y, outward.X);
            // Who boards takes the nearer door. The hull stands in the way to the other one.
            if (from is { } squad && Vector2.Dot(squad - new Vector2(pose.Position.X, pose.Position.Z), side) < 0) side = -side;
            return (new Vector2(pose.Position.X, pose.Position.Z) + side * (pose.Scale.X * .5f + RampMeters), side, pose.Position);
        }
        return (new Vector2(pose.Position.X, pose.Position.Z) + outward * (pose.Scale.Z * .5f + RampMeters), outward, pose.Position);
    }

    private void Approach(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        BoardOrder order = entities.GetComponent<BoardOrder>(unit);
        bool begun = order.StartedAtTick != default;
        bool superseded = begun && (entities.HasComponent<MovementGroupMember>(unit) ||
            TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder other) && (other.SubmittedAtTick != order.SubmittedAtTick || other.WorldTarget != order.Meeting));
        if (!Works(entities, order.Vehicle) || entities.HasComponent<CombatOrderState>(unit) || superseded || Full(entities, order.Vehicle) || order.Attempts > MaximumAttempts)
        {
            if (begun && !superseded) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<BoardOrder>(unit);
            return;
        }
        _expected.Add(order.Vehicle);
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        var from = new Vector2(position.X, position.Z);
        (Vector2 ramp, _, Vector3 vehicleAt) = RampOf(entities, order.Vehicle, from);
        if (!begun) { Go(order); return; }
        // Where a wall is behind the vehicle, the meeting place next to it counts as the ramp.
        bool near = Vector3.Distance(order.VehicleAt, vehicleAt) <= FollowMeters;
        float distance = Math.Min(Vector2.Distance(from, ramp), near ? Vector2.Distance(from, new(order.Meeting.X, order.Meeting.Z)) : float.MaxValue);
        // A helicopter comes down right beside its squads. Who is already below the rotor stands at the door.
        if (entities.HasComponent<AirMovementState>(order.Vehicle) && Vector2.Distance(from, new(vehicleAt.X, vehicleAt.Z)) <= Vector2.Distance(ramp, new(vehicleAt.X, vehicleAt.Z))) distance = 0;
        bool travels = TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _), stands = Stands(entities, order.Vehicle);
        bool down = distance <= OpenRampMeters && stands && OpenRamp(context, order.Vehicle);
        // Others who wait at the ramp may keep a squad from reaching it exactly.
        if (distance <= ReachMeters || !travels && distance <= CrowdedReachMeters)
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            if (down) Enter(context, unit, order.Vehicle);
            return;
        }
        if ((!near || !travels) && context.Tick.Value >= order.StartedAtTick.Value + RetryTicks) Go(order with { Attempts = near ? order.Attempts + 1 : order.Attempts });

        void Go(BoardOrder next)
        {
            Vector3 meeting = FindExit(entities, order.Vehicle, null, from);
            VehicleDockingService.Put(entities, unit, new MovementOrder(next.Issuer, meeting, next.SubmittedAtTick, context.Tick));
            entities.SetComponent(unit, next with { Meeting = meeting, VehicleAt = vehicleAt, StartedAtTick = context.Tick });
        }
    }

    private bool Full(EntityRegistry entities, EntityId vehicle) =>
        _inside.TryGetValue(vehicle, out List<EntityId>? squads) && squads.Count >= entities.GetComponent<TroopCarrier>(vehicle).Capacity;

    private void Enter(SimulationContext context, EntityId unit, EntityId vehicle)
    {
        EntityRegistry entities = context.Entities;
        if (!_inside.TryGetValue(vehicle, out List<EntityId>? squads)) _inside.Add(vehicle, squads = []);
        int place = 0;
        while (squads.Exists(other => entities.GetComponent<Passenger>(other).Place == place)) place++;
        squads.Add(unit);
        ForgetOrders(context, unit);
        entities.RemoveComponent<BoardOrder>(unit);
        Remove<GroundMovement>(); Remove<NavigationAgent>(); Remove<SpatialPresence>(); Remove<Targetable>(); Remove<CombatHitbox>();
        Remove<VisualSensorState>(); Remove<IntelligenceSignature>(); Remove<ArtilleryCapability>();
        if (TransportRules.CanFireFrom(entities, unit, vehicle)) entities.SetComponent(unit, entities.GetComponent<WeaponState>(unit) with { Target = EntityId.Invalid });
        else { Remove<WeaponState>(); Remove<AutoTargetState>(); }
        Remove<FireMissionRequest>(); Remove<FireMissionState>(); Remove<CoverReaction>();
        entities.SetComponent(unit, GroundMovementState.Stationary());
        entities.AddComponent(unit, new Passenger(vehicle, place, context.Tick) { ByAir = entities.HasComponent<AirMovementState>(vehicle) });

        void Remove<T>() where T : unmanaged => TacticalCommandUtilities.RemoveIfPresent<T>(context, unit);
    }

    private static void ForgetOrders(SimulationContext context, EntityId unit)
    {
        TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<ResupplyOrder>(context, unit);
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<MovementGroupMember>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<FormationMovementConstraint>(context, unit);
        MoveShapeState.Clear(context, unit);
        MoveEntitiesCommand.ClearCombatIntent(context, unit);
    }

    private void Unload(SimulationContext context, EntityId vehicle)
    {
        EntityRegistry entities = context.Entities;
        UnloadOrder order = entities.GetComponent<UnloadOrder>(vehicle);
        if (entities.HasComponent<CombatOrderState>(vehicle) || !Works(entities, vehicle)) { entities.RemoveComponent<UnloadOrder>(vehicle); return; }
        // A vehicle that cannot get any farther for some time lets the squads walk the rest.
        bool blocked = entities.HasComponent<NavigationFailureState>(vehicle) || entities.TryGetComponent(vehicle, out GroundMovementState drive) && drive.Status == GroundMovementStatus.OutOfFuel;
        bool stands = Stands(entities, vehicle);
        bool travels = TacticalCommandUtilities.TryGetMovementIntent(context, vehicle, out _);
        if (order.NextTick == default && (blocked || travels || entities.HasComponent<MovementGroupMember>(vehicle)))
        {
            SimulationTick since = !stands ? default : order.StandingSince == default ? context.Tick : order.StandingSince;
            if (since != order.StandingSince) entities.SetComponent(vehicle, order = order with { StandingSince = since });
            // Vehicles with the same goal block each other there. Close to it, that is near enough.
            Vector3 position = entities.GetComponent<WorldTransform>(vehicle).Position;
            if (since == default || context.Tick.Value < since.Value + (ulong)(blocked ? BlockedTicks : PatienceTicks) || !blocked &&
                (!travels || VehicleDockPose.HorizontalDistanceSquared(position, order.Goal) > NearGoalMeters * NearGoalMeters)) return;
            TacticalCommandUtilities.ClearMovementIntent(context, vehicle);
            TacticalCommandUtilities.RemoveIfPresent<MovementGroupMember>(context, vehicle);
            TacticalCommandUtilities.RemoveIfPresent<FormationMovementConstraint>(context, vehicle);
        }
        if (!stands) return;
        if (!_inside.TryGetValue(vehicle, out List<EntityId>? squads) || squads.Count == 0)
        {
            entities.RemoveComponent<UnloadOrder>(vehicle);
            if (order.NextTick != default && !entities.HasComponent<AirMovementState>(vehicle) && entities.GetComponent<TroopCarrier>(vehicle).SideDoors) _conduct.Begin(context, vehicle);
            return;
        }
        bool down = OpenRamp(context, vehicle);
        if (order.NextTick == default)
        {
            bool smoke = order.UnderSmoke && SmokeLauncher.TryLaunch(context, vehicle, Vector3.Transform(Vector3.UnitZ, entities.GetComponent<WorldTransform>(vehicle).Rotation));
            entities.SetComponent(vehicle, order with { NextTick = new(context.Tick.Value + (ulong)(smoke ? SmokeTicks : TransportRules.RampTicks)) });
            return;
        }
        if (!down || context.Tick < order.NextTick) return;
        EntityId next = squads.MinBy(squad => entities.GetComponent<Passenger>(squad).Place);
        squads.Remove(next);
        Leave(context, next, FindExit(entities, vehicle, entities.GetComponent<Passenger>(next).Place));
        entities.SetComponent(vehicle, order with { NextTick = new(context.Tick.Value + (ulong)(order.Ropes ? AirLiftRules.RopeTicks : entities.GetComponent<TroopCarrier>(vehicle).SideDoors ? SideDoorIntervalTicks : LeaveIntervalTicks)) });
    }

    private void Leave(SimulationContext context, EntityId unit, Vector3 exit)
    {
        EntityRegistry entities = context.Entities;
        UnitDefinition definition = _definitions[entities.GetComponent<UnitIdentity>(unit).UnitId];
        PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
        ForgetOrders(context, unit);
        entities.RemoveComponent<Passenger>(unit);
        TacticalCommandUtilities.RemoveIfPresent<WeaponState>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<AutoTargetState>(context, unit);
        exit.Y += definition.Movement.HeightOffset;
        entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Position = exit });
        UnitFactory.AttachPresence(entities, unit, definition, owner);
        if (entities.TryGetComponent(unit, out WeaponSetupState setup)) entities.SetComponent(unit, setup with { Status = WeaponSetupStatus.Packed });
        ReconnaissanceSystem.Restart(entities, unit, context.Tick);
    }

    // Whoever survives lies next to the wreck.
    private void ThrowOut(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        double share = TransportRules.WreckDamage;
        if (entities.GetComponent<Passenger>(unit).ByAir)
        {
            // It is still where the helicopter was hit.
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            float fall = _terrain.TrySampleHeight(position.X, position.Z, out float ground) ? position.Y - ground : 0;
            if (fall >= AirLiftRules.DeadlyFallMeters)
            {
                if (entities.TryGetComponent(unit, out HealthState full))
                    _combat.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, default, position, -Vector3.UnitY, new DamagePayload(full.Maximum * 10));
                return;
            }
            if (fall >= LandedMeters) share = AirLiftRules.CrashDamage;
        }
        // The squad followed the vehicle until the last tick.
        Leave(context, unit, FindExit(entities, unit, entities.GetComponent<Passenger>(unit).Place));
        if (entities.TryGetComponent(unit, out HealthState health))
            _combat.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, default, entities.GetComponent<WorldTransform>(unit).Position,
                -Vector3.UnitY, new DamagePayload(health.Maximum * share));
        if (entities.TryGetComponent(unit, out SuppressionState suppression) && suppression.Level != SuppressionLevel.Pinned)
            entities.SetComponent(unit, new SuppressionState(1, SuppressionLevel.Pinned, context.Tick, context.Tick));
    }

    private Vector3 FindExit(EntityRegistry entities, EntityId vehicle, int? place, Vector2? from = null)
    {
        (Vector2 ramp, Vector2 outward, Vector3 position) = RampOf(entities, vehicle, from);
        bool flies = entities.HasComponent<AirMovementState>(vehicle), ropes = place.HasValue && entities.TryGetComponent(vehicle, out UnloadOrder order) && order.Ropes;
        // They use both doors in turn. Below the ropes everybody comes down close together.
        if (flies && place is { } door && door % 2 == 1) (ramp, outward) = (new Vector2(position.X, position.Z) * 2 - ramp, -outward);
        if (ropes) ramp = new(position.X, position.Z);
        bool sheltered = !flies && place.HasValue && entities.TryGetComponent(vehicle, out TroopCarrier carrier) && carrier.SideDoors;
        if (sheltered)
        {
            (ramp, outward) = _conduct.ShelteredDoor(entities, vehicle, RampMeters);
            // All of them stay behind the hull.
            ramp += new Vector2(-outward.Y, outward.X) * ((place!.Value % 3) switch { 0 => 0, 1 => SideExitSpreadMeters, _ => -SideExitSpreadMeters });
        }
        // Squads that leave one after the other turn to different sides, because the first may still stand there.
        else if (place is { } side) ramp += new Vector2(-outward.Y, outward.X) * ((flies ? side / 2 : side) % 2 == 0 ? ExitSpreadMeters : -ExitSpreadMeters);
        // The vehicle got here, so its own place is always legal.
        Vector3 ground = _terrain.TrySampleHeight(position.X, position.Z, out float height) ? position with { Y = height } : position;
        if (!ExitSearch.TryFind(_navigation.World.Grid, _terrain, ramp, outward, null, _exits, out Vector3 exit, ground) &&
            !ExitSearch.TryFind(_navigation.World.Grid, _terrain, ramp, outward, null, _exits, out exit)) exit = ground;
        if (place.HasValue) _exits.Add(new(exit.X, exit.Z));
        return exit;
    }
}

/// <summary>Looks for a place from which infantry can walk on, beginning at a door.</summary>
internal static class ExitSearch
{
    private const float SpacingSquared = 9;

    /// <param name="walls">Places inside are left out.</param>
    /// <param name="taken">Places of others who leave at the same time. They are only used again if there is no other one.</param>
    /// <param name="from">Only places count that can be reached from here in a straight line.</param>
    public static bool TryFind(NavigationGrid grid, ITerrainQuery terrain, Vector2 door, Vector2 outward, SolidBox? walls, List<Vector2> taken, out Vector3 exit, Vector3? from = null)
    {
        NavigationCapabilities foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
        Vector3? second = null;
        for (int ring = 0; ring < 24; ring++)
        {
            float away = ring * 2;
            for (int step = 0; step < (ring == 0 ? 1 : 16); step++)
            {
                // Turns to both sides, beginning in front of the door.
                float turn = (step % 2 == 0 ? step / 2 : -(step + 1) / 2) * (MathF.Tau / 16);
                (float sine, float cosine) = MathF.SinCos(turn);
                Vector2 way = outward * cosine + new Vector2(-outward.Y, outward.X) * sine, place = door + way * away;
                if (walls?.Covers(place.X, place.Y) == true || !terrain.TrySampleHeight(place.X, place.Y, out float height)) continue;
                var spot = new Vector3(place.X, height, place.Y);
                if (!grid.IsOpenGround(spot, foot) || !LeadsOn(grid, spot, foot) || from is { } origin && !grid.IsOpenLine(origin, spot)) continue;
                if (taken.TrueForAll(other => Vector2.DistanceSquared(other, place) > SpacingSquared)) { exit = spot; return true; }
                second ??= spot;
            }
        }
        exit = second ?? default;
        return second.HasValue;
    }

    private static bool LeadsOn(NavigationGrid grid, Vector3 spot, in NavigationCapabilities foot)
    {
        if (!grid.TryWorldToCell(spot, out NavigationCellCoordinate cell)) return false;
        for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                var next = new NavigationCellCoordinate(cell.X + x, cell.Z + z);
                if (grid.IsTraversable(next, foot) && grid.IsOpenLine(spot, grid.GetCellCenter(next))) return true;
            }
        return false;
    }
}
