using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The steps of a flight, in their order. The way back belongs to each aircraft again.</summary>
public enum FlightStage : byte
{
    /// <summary>Somebody is still served or on the ground.</summary>
    Preparing = 0,

    /// <summary>Whoever would be early flies circles.</summary>
    Forming = 1,
    Approach = 2,

    /// <summary>Somebody flies straight at the target or has just passed it.</summary>
    Attack = 3,

    /// <summary>It patrols or escorts.</summary>
    OnStation = 4
}

/// <summary>Up to four aircraft with one task.</summary>
/// <param name="Target">Whom it attacks or escorts. Invalid for a place.</param>
/// <param name="Place">Where it goes. For a target the place where its side last saw it.</param>
/// <param name="Heading">Direction of the attack.</param>
/// <param name="Due">When the first aircraft is over the target. Zero until everybody is ready to start.</param>
public readonly record struct AirFlight(PlayerId Owner, FlightOrderKind Kind, FlightStage Stage, EntityId Target, Vector3 Place, float Heading, SimulationTick Ordered, SimulationTick Due,
    EntityId First, EntityId Second, EntityId Third, EntityId Fourth)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAttack => Kind is FlightOrderKind.Strike or FlightOrderKind.AttackRun;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsScheduled => Due != SimulationTick.Zero;

    public EntityId Member(int index) => index switch { 0 => First, 1 => Second, 2 => Third, _ => Fourth };

    internal AirFlight With(int index, EntityId unit) => index switch { 0 => this with { First = unit }, 1 => this with { Second = unit }, 2 => this with { Third = unit }, _ => this with { Fourth = unit } };
}

public enum FlightMemberStep : byte
{
    /// <summary>It is on the ground or circles near its airfield.</summary>
    Waiting = 0,

    /// <summary>It flies along its path.</summary>
    Flying = 1,

    /// <summary>It has passed the target and flies home.</summary>
    Passed = 2
}

/// <summary>The part of one aircraft in a flight.</summary>
/// <param name="Due">When it is over the target.</param>
/// <param name="Attack">Metres on the path until then.</param>
/// <param name="Travelled">Metres on the path.</param>
/// <param name="NeedsService">It fills up before it can take part.</param>
/// <param name="MayStart">All others are ready too.</param>
public readonly record struct FlightMember(EntityId Flight, FlightMemberStep Step, SimulationTick Due, TurnPath Path, float Attack, float Travelled, bool NeedsService, bool MayStart);

/// <summary>The way of one aircraft before the player gives the order.</summary>
/// <param name="Way">To the target and past it, or to the circle.</param>
/// <param name="Back">Home after an attack.</param>
/// <param name="FillsUpFirst">It lands or stays on its stand before it can start.</param>
/// <param name="IsOutOfReach">Even with full tanks it does not come back.</param>
public readonly record struct AircraftForecast(EntityId Unit, Vector3[] Way, Vector3[] Back, bool FillsUpFirst, bool IsOutOfReach);

/// <summary>What one flight would do.</summary>
/// <param name="Orbit">Radius of the circle on which it stays, or zero for an attack.</param>
/// <param name="Seconds">Time until the first one is there. Unknown while somebody has to fill up.</param>
/// <param name="StationSeconds">How long it can stay.</param>
/// <param name="Threats">Known air defence that reaches the way.</param>
public sealed record FlightForecast(IReadOnlyList<AircraftForecast> Aircraft, Vector3 Center, float Orbit, float? Heading, float? Seconds, double? StationSeconds, IReadOnlyList<FlightThreat> Threats);

/// <summary>Leads an aircraft to a place at a speed, or around it on a circle. It replaces every other movement order.</summary>
public readonly record struct FlightCourse(Vector3 Target, float MetersPerSecond, bool Circles);

public static class AirFlightRules
{
    /// <summary>With less than this part of its ammunition or health an aircraft is served before an attack.</summary>
    public const double LeastAmmunition = 0.5, LeastHealth = 0.35;

    /// <summary>A patrol that could stay for less than this fills up first.</summary>
    public const double LeastStationSeconds = 60;

    /// <summary>Fighters hunt what flies and stay over everything else, because they carry nothing for the ground.</summary>
    internal static FlightOrderKind KindFor(EntityRegistry entities, EntityId unit, FlightOrderKind kind, EntityId target) =>
        kind is not (FlightOrderKind.Strike or FlightOrderKind.AttackRun) || !entities.HasComponent<AirFighter>(unit) ? kind : IsInTheAir(entities, target) ? FlightOrderKind.Intercept : FlightOrderKind.Patrol;

    internal static bool IsInTheAir(EntityRegistry entities, EntityId target) => target.IsValid && entities.IsAlive(target) && entities.TryGetComponent(target, out AirMovementState air) && air.IsAirborne;

    /// <summary>Gives aircraft a common task. Returns how many of them take part.</summary>
    internal static int Order(SimulationContext context, PlayerId issuer, ReadOnlySpan<EntityId> units, FlightOrderKind kind, EntityId target, Vector3 place, float? heading)
    {
        EntityRegistry entities = context.Entities;
        if (kind == FlightOrderKind.Escort && !(entities.IsAlive(target) && entities.TryGetComponent(target, out ControllableEntity friend) && friend.Owner == issuer && entities.HasComponent<WorldTransform>(target))) return 0;
        int accepted = 0;
        foreach (EntityId unit in units)
        {
            FlightOrderKind own = KindFor(entities, unit, kind, target);
            EntityId aim = own == FlightOrderKind.Patrol ? default : target;
            if (unit == target || !entities.IsAlive(unit) || !entities.HasComponent<Aircraft>(unit) || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != issuer || !control.IsControllable ||
                entities.TryGetComponent(unit, out FlightMember already) && entities.IsAlive(already.Flight) && entities.GetComponent<AirFlight>(already.Flight) is var same && same.Ordered == context.Tick && IsSame(same, own, aim)) continue;
            TacticalCommandUtilities.RemoveIfPresent<FlightPace>(context, unit);
            AirfieldRules.ClearOrders(context, unit);
            AirfieldRules.Interrupt(context, unit);
            entities.AddComponent(unit, new FlightMember(Join(unit, own, aim), FlightMemberStep.Waiting, SimulationTick.Zero, default, 0, 0, false, false));
            accepted++;
        }

        return accepted;

        bool IsSame(in AirFlight flight, FlightOrderKind own, EntityId aim) => flight.Owner == issuer && flight.Kind == own && flight.Target == aim && flight.Place == place && (heading is null || flight.Heading == heading.Value);

        // Orders from a queue reach every aircraft on its own.
        EntityId Join(EntityId unit, FlightOrderKind own, EntityId aim)
        {
            foreach (EntityId other in entities.Query<AirFlight>(QueryIterationOrder.StableByEntityIndex))
            {
                AirFlight flight = entities.GetComponent<AirFlight>(other);
                if (flight.Ordered != context.Tick || !IsSame(flight, own, aim)) continue;
                for (int index = 1; index < FlightPlanner.MaximumAircraft; index++)
                {
                    if (flight.Member(index).IsValid) continue;
                    entities.SetComponent(other, flight.With(index, unit));
                    return other;
                }
            }

            EntityId created = entities.CreateEntity();
            entities.AddComponent(created, new AirFlight(issuer, own, FlightStage.Preparing, aim, place, heading ?? 0, context.Tick, SimulationTick.Zero, unit, default, default, default));
            return created;
        }
    }

    /// <summary>Takes the aircraft out of a group that attacks, because they do it in a flight.</summary>
    internal static int Take(SimulationContext context, PlayerId issuer, List<EntityId> units, FlightOrderKind kind, EntityId target, Vector3 place)
    {
        EntityId[] aircraft = [.. units.Where(context.Entities.HasComponent<Aircraft>)];
        if (aircraft.Length == 0) return 0;
        units.RemoveAll(context.Entities.HasComponent<Aircraft>);
        return Order(context, issuer, aircraft, kind, target, place, null);
    }

    /// <summary>The aircraft has no part in a flight any more.</summary>
    internal static void Leave(EntityRegistry entities, EntityId unit)
    {
        if (entities.HasComponent<FlightMember>(unit)) entities.RemoveComponent<FlightMember>(unit);
        if (entities.HasComponent<FlightCourse>(unit)) entities.RemoveComponent<FlightCourse>(unit);
    }

    /// <summary>It lands first, although it already has an order.</summary>
    internal static bool FillsUpFirst(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out FlightMember member) && member.NeedsService;

    /// <summary>It is ready and stays on its stand until the others are too.</summary>
    internal static bool WaitsForOthers(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out FlightMember member) && !member.MayStart;
}

/// <summary>
/// Leads flights: who fills up first, when everybody starts, the way to the target and the speed that brings each aircraft there on time.
/// It runs before the airfields, which bring the aircraft to the runway and back.
/// </summary>
public sealed class AirFlightSystem(InventoryStore inventories, FactionIntelligenceStore intelligence, AirLiftSystem? lift, ITerrainQuery terrain) : ISimulationSystem
{
    private const int TicksPerSecond = FixedTickClock.DefaultTicksPerSecond, CheckTicks = 10, StuckTicks = 60 * TicksPerSecond;
    private const float SlackSeconds = 1, LookAheadSeconds = 0.8f, LookAheadMeters = 25, NewWayMeters = 8, AimRadians = 0.35f, ClimbOutMeters = 150;
    private const float RunwaySeconds = 12, BesideMeters = 90, BehindMeters = 50, NearMeters = 300, PreviewStepMeters = 20;

    private readonly List<EntityId> _flights = [];
    private readonly List<EntityId> _members = [];
    private readonly List<FlightThreat> _threats = [];

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<AirFlight>() == 0) return;
        _flights.Clear();
        foreach (EntityId flight in entities.Query<AirFlight>(QueryIterationOrder.StableByEntityIndex)) _flights.Add(flight);
        foreach (EntityId flight in _flights) Lead(context, flight);
    }

    private void Lead(SimulationContext context, EntityId id)
    {
        EntityRegistry entities = context.Entities;
        AirFlight before = entities.GetComponent<AirFlight>(id), flight = before;
        _members.Clear();
        for (int index = 0; index < FlightPlanner.MaximumAircraft; index++)
        {
            EntityId unit = flight.Member(index);
            if (!unit.IsValid || !entities.IsAlive(unit) || !entities.TryGetComponent(unit, out FlightMember member) || member.Flight != id) continue;
            if (entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) continue;
            _members.Add(unit);
        }

        if (_members.Count == 0) { entities.DestroyEntity(id); return; }
        if (!Follow(entities, ref flight)) { Release(context); entities.DestroyEntity(id); return; }

        bool ready = Prepare(context);
        if (_members.Count == 0) { entities.DestroyEntity(id); return; }
        if (!flight.IsScheduled && ready) Schedule(context, ref flight);
        if (flight.IsScheduled)
        {
            if (flight.IsAttack)
            {
                if ((context.Tick.Value + id.Index) % CheckTicks == 0) Postpone(context, ref flight);
                LeadAttack(context, ref flight);
                if (_members.TrueForAll(unit => entities.GetComponent<FlightMember>(unit).Step == FlightMemberStep.Passed)) { Release(context); entities.DestroyEntity(id); return; }
            }
            else
            {
                Stay(context, ref flight);
            }
        }

        flight = flight with { Stage = StageOf(entities, flight) };
        if (flight != before) entities.SetComponent(id, flight);
    }

    /// <summary>Keeps the place of the target up to date. False when the flight has lost its purpose.</summary>
    private bool Follow(EntityRegistry entities, ref AirFlight flight)
    {
        if (!flight.Target.IsValid) return true;
        if (flight.Kind == FlightOrderKind.Escort)
        {
            if (!entities.IsAlive(flight.Target) || !entities.TryGetComponent(flight.Target, out WorldTransform friend) || entities.TryGetComponent(flight.Target, out HealthState health) && health.IsDepleted) return false;
            // An aircraft that lands without another task needs nobody any more.
            if (flight.Stage == FlightStage.OnStation && entities.TryGetComponent(flight.Target, out Aircraft landed) && landed.Step != AircraftStep.Free && !entities.HasComponent<FlightMember>(flight.Target)) return false;
            flight = flight with { Place = friend.Position };
            return true;
        }

        bool known = intelligence.TryGetLastIdentifiedPosition(entities.GetComponent<Combatant>(_members[0]).Faction, flight.Target, out Vector3 place);
        if (known) flight = flight with { Place = place };
        if (flight.Kind == FlightOrderKind.Intercept)
            return known && AirFlightRules.IsInTheAir(entities, flight.Target) && !(entities.TryGetComponent(flight.Target, out HealthState hunted) && hunted.IsDepleted);
        // Nobody starts for a target that does not exist any more. Later the flight hits the place where it was.
        return flight.IsScheduled || known && entities.IsAlive(flight.Target);
    }

    /// <summary>Sends aircraft to their stand that have to fill up. True when all others are ready to start or fly.</summary>
    private bool Prepare(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        int ready = 0;
        foreach (EntityId unit in _members)
        {
            FlightMember member = entities.GetComponent<FlightMember>(unit);
            Aircraft state = entities.GetComponent<Aircraft>(unit);
            AirFlight flight = entities.GetComponent<AirFlight>(member.Flight);
            if (!flight.IsScheduled && !member.MayStart)
            {
                bool needs = state.Step != AircraftStep.Ready && (state.Step is AircraftStep.Landing or AircraftStep.TaxiIn or AircraftStep.Service || NeedsService(entities, unit, flight));
                if (needs != member.NeedsService) entities.SetComponent(unit, member = member with { NeedsService = needs });
                if (needs && state.Step == AircraftStep.Free) entities.SetComponent(unit, state = state with { Step = AircraftStep.Queued, WantsService = true, Called = false, Since = context.Tick });
            }

            if (!member.NeedsService && state.Step is AircraftStep.Free or AircraftStep.Ready or AircraftStep.TaxiOut or AircraftStep.TakeOff) ready++;
        }

        if (ready == _members.Count) return true;
        // Nobody waits forever for somebody who gets no fuel.
        for (int index = _members.Count - 1; index >= 0 && ready > 0; index--)
        {
            Aircraft state = entities.GetComponent<Aircraft>(_members[index]);
            if (state.Wait is not (AircraftWait.Fuel or AircraftWait.Power or AircraftWait.NoField) || context.Tick.Value < state.Since.Value + StuckTicks) continue;
            AirFlightRules.Leave(entities, _members[index]);
            _members.RemoveAt(index);
        }

        return ready > 0 && ready == _members.Count;
    }

    private bool NeedsService(EntityRegistry entities, EntityId unit, in AirFlight flight)
    {
        HealthState health = entities.GetComponent<HealthState>(unit);
        if (health.Fraction < AirFlightRules.LeastHealth) return true;
        if ((flight.IsAttack || entities.HasComponent<AirFighter>(unit)) && entities.TryGetComponent(unit, out AmmunitionState ammunition) && ammunition.Capacity > 0 && inventories.Contains(ammunition.InventoryId) &&
            inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition) < ammunition.Capacity * AirFlightRules.LeastAmmunition) return true;
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        if (movement.FuelPerSecond <= 0 || !entities.TryGetComponent(unit, out UnitFuelState fuel) || !inventories.Contains(fuel.InventoryId)) return false;
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position, home = entities.TryGetComponent(unit, out AirHome station) ? station.Position : position;
        return inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / movement.FuelPerSecond < NeededSeconds(movement, flight.Kind, position, flight.Place, home);
    }

    /// <summary>Fuel for the way there, the task and the way home.</summary>
    public static double NeededSeconds(in AirMovement movement, FlightOrderKind kind, Vector3 from, Vector3 place, Vector3 home)
    {
        double pace = movement.MaximumSpeed * FlightPlanner.PlannedPace, turn = Math.PI / movement.TurnRateRadiansPerSecond;
        return (Flat(from, place) + Flat(place, home) * 1.3) / pace + turn * 3 + AirfieldRules.ReserveSeconds + 15 +
            (kind is FlightOrderKind.Patrol or FlightOrderKind.Escort or FlightOrderKind.Intercept ? AirFlightRules.LeastStationSeconds : FlightPlanner.RunInSeconds);
    }

    /// <summary>Everybody is ready, so the time of the attack is known from now on.</summary>
    private void Schedule(SimulationContext context, ref AirFlight flight)
    {
        EntityRegistry entities = context.Entities;
        FlightStart[] starts = Starts(entities);
        AxisAlignedBounds map = terrain.WorldBounds;
        Vector2 place = new(flight.Place.X, flight.Place.Z);
        AirMovement movement = entities.GetComponent<AirMovement>(_members[0]);
        if (flight.IsAttack)
        {
            FindThreats(entities);
            FlightPlan plan = FlightPlanner.Attack(starts, place, flight.Kind == FlightOrderKind.AttackRun ? flight.Heading : null, map, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_threats));
            flight = flight with { Heading = plan.Heading, Due = After(context.Tick, plan.Seconds + SlackSeconds) };
            for (int slot = 0; slot < plan.Order.Length; slot++)
            {
                EntityId unit = _members[plan.Order[slot]];
                entities.SetComponent(unit, entities.GetComponent<FlightMember>(unit) with { Due = After(flight.Due, slot * FlightPlanner.IntervalSeconds), MayStart = true });
            }
        }
        else
        {
            float first = float.PositiveInfinity, orbit = FlightPlanner.OrbitMeters(movement, flight.Kind);
            foreach (FlightStart start in starts) first = MathF.Min(first, start.Seconds + MathF.Max(0, Vector2.Distance(start.Place, place) - orbit) / start.Speed);
            flight = flight with { Due = After(context.Tick, first + SlackSeconds) };
            foreach (EntityId unit in _members) entities.SetComponent(unit, entities.GetComponent<FlightMember>(unit) with { MayStart = true });
        }
    }

    /// <summary>Where and when every aircraft can begin its way to the target.</summary>
    /// <param name="served">They have to fill up first and then start from their airfield.</param>
    private FlightStart[] Starts(EntityRegistry entities, ReadOnlySpan<bool> served = default)
    {
        var starts = new FlightStart[_members.Count];
        var ground = new List<(int Index, float Left, EntityId Field)>();
        for (int index = 0; index < starts.Length; index++)
        {
            EntityId unit = _members[index];
            AirMovement movement = entities.GetComponent<AirMovement>(unit);
            float fastest = AirMovementSystem.PaceOf(entities, unit, movement);
            Aircraft state = entities.GetComponent<Aircraft>(unit);
            AirMovementState air = entities.GetComponent<AirMovementState>(unit);
            starts[index] = FlightPlanner.Start(movement, fastest, entities.GetComponent<WorldTransform>(unit).Position, air.HeadingRadians, 0);
            bool later = !served.IsEmpty && served[index];
            if (later) state = state with { Field = FieldOf(entities, unit, state) };
            if (!later && state.Step is not (AircraftStep.Ready or AircraftStep.TaxiOut or AircraftStep.TakeOff) || !entities.TryGetComponent(state.Field, out Airfield field)) continue;
            WorldTransform place = entities.GetComponent<WorldTransform>(state.Field);
            starts[index] = FlightPlanner.Start(movement, fastest, AirfieldGeometry.ToWorld(place, field.Reversed, new(AirfieldGeometry.RunwayX, ClimbOutMeters), 0), AirfieldGeometry.Heading(place, field.Reversed, Vector2.UnitY), 0);
            if (later) continue;
            if (state.Step == AircraftStep.TakeOff) { starts[index] = starts[index] with { Seconds = MathF.Max(0.05f, AirfieldSystem.StartSeconds(movement, state)) }; continue; }
            bool rolls = state.Step == AircraftStep.TaxiOut;
            float left = AirfieldGeometry.Out[state.Stand].Length - (rolls ? state.Travelled : 0);
            ground.Add((index, (rolls ? 0 : AirfieldSystem.BlockedSeconds(entities, unit, state, field)) + AirfieldSystem.TaxiSeconds(left, rolls ? state.Speed : 0), state.Field));
        }

        ground.Sort(static (left, right) => left.Left != right.Left ? left.Left.CompareTo(right.Left) : left.Index.CompareTo(right.Index));
        foreach (IGrouping<EntityId, (int Index, float Left, EntityId Field)> group in ground.GroupBy(static item => item.Field))
        {
            (int Index, float Left, EntityId Field)[] there = [.. group];
            EntityId runway = entities.GetComponent<Airfield>(group.Key).Runway;
            // Somebody else lands or starts first.
            int starting = _members.IndexOf(runway);
            float free = !runway.IsValid ? 0 : starting < 0 ? RunwaySeconds : entities.GetComponent<Aircraft>(runway).Step == AircraftStep.TakeOff ? starts[starting].Seconds : 0;
            float[] seconds = FlightPlanner.TakeOffSeconds([.. there.Select(static item => item.Left)], free, entities.GetComponent<AirMovement>(_members[there[0].Index]));
            for (int index = 0; index < there.Length; index++) starts[there[index].Index] = starts[there[index].Index] with { Seconds = seconds[index] };
        }

        return starts;
    }

    private static EntityId FieldOf(EntityRegistry entities, EntityId unit, in Aircraft state)
    {
        if (entities.IsAlive(state.Field) && entities.HasComponent<Airfield>(state.Field)) return state.Field;
        EntityId nearest = EntityId.Invalid;
        float least = float.PositiveInfinity;
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
        foreach (EntityId field in entities.Query<Airfield>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<Airfield>(field).Owner != owner) continue;
            float distance = Flat(position, entities.GetComponent<WorldTransform>(field).Position);
            if (distance < least) (nearest, least) = (field, distance);
        }

        return nearest;
    }

    /// <summary>
    /// What the selected aircraft would do with this order. It uses the same planner as the flight itself.
    /// </summary>
    public FlightForecast[] Preview(EntityRegistry entities, IReadOnlyList<EntityId> units, FlightOrderKind kind, EntityId target, Vector3 place, float? heading)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(units);
        var flights = new List<FlightForecast>();
        // Fighters fly in flights of their own when their task differs from the one of the others.
        foreach ((FlightOrderKind own, EntityId[] group) in units.Where(unit => unit != target && entities.IsAlive(unit) && entities.HasComponent<Aircraft>(unit)).Distinct()
            .GroupBy(unit => AirFlightRules.KindFor(entities, unit, kind, target)).SelectMany(static group => group.Chunk(FlightPlanner.MaximumAircraft).Select(part => (group.Key, part))))
        {
            _members.Clear();
            _members.AddRange(group);
            flights.Add(Forecast(entities, new AirFlight(default, own, FlightStage.Preparing, target, place, heading ?? 0, default, default, default, default, default, default), heading));
        }

        _members.Clear();
        return [.. flights];
    }

    private FlightForecast Forecast(EntityRegistry entities, in AirFlight flight, float? heading)
    {
        var served = new bool[_members.Count];
        for (int index = 0; index < served.Length; index++)
            served[index] = entities.GetComponent<Aircraft>(_members[index]).Step is AircraftStep.Landing or AircraftStep.TaxiIn or AircraftStep.Service or AircraftStep.Leaving or AircraftStep.Away ||
                entities.GetComponent<Aircraft>(_members[index]).Step != AircraftStep.Ready && NeedsService(entities, _members[index], flight);
        FlightStart[] starts = Starts(entities, served);
        AxisAlignedBounds map = terrain.WorldBounds;
        Vector2 goal = new(flight.Place.X, flight.Place.Z);
        FindThreats(entities);
        Span<FlightThreat> threats = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_threats);
        var aircraft = new AircraftForecast[starts.Length];
        AirMovement first = entities.GetComponent<AirMovement>(_members[0]);
        float orbit = flight.IsAttack ? 0 : FlightPlanner.OrbitMeters(first, flight.Kind), seconds = float.PositiveInfinity;
        Vector2 center = flight.IsAttack ? goal : FlightPlanner.KeepRoom(goal, orbit, map);
        FlightPlan plan = flight.IsAttack ? FlightPlanner.Attack(starts, goal, heading, map, threats) : default;
        double station = double.PositiveInfinity;
        for (int index = 0; index < starts.Length; index++)
        {
            EntityId unit = _members[index];
            AirMovement movement = entities.GetComponent<AirMovement>(unit);
            FlightStart start = starts[index];
            EntityId field = FieldOf(entities, unit, entities.GetComponent<Aircraft>(unit));
            Vector3 position = new(start.Place.X, 0, start.Place.Y);
            Vector3 home = field.IsValid ? entities.GetComponent<WorldTransform>(field).Position : entities.TryGetComponent(unit, out AirHome at) ? at.Position : position;
            float height = movement.HeightOf(entities.GetComponent<AirMovementState>(unit).Height);
            Vector2 back = new(home.X, home.Z), end = center;
            TurnPath path;
            float attack;
            if (flight.IsAttack)
            {
                (path, attack) = (plan.Ways[index].Path, plan.Ways[index].Attack);
                float direction;
                (end, direction) = path.At(path.Length);
                // It turns towards the airfield on the shorter side.
                Vector2 way = back - end;
                TurnPath turned = TurnPath.Between(end, direction, back, MathF.Atan2(way.X, way.Y), start.TurnRadius)[0];
                aircraft[index] = new(unit, Points(path, height), Points(turned, height), served[index], false);
            }
            else
            {
                // Straight to the circle.
                Vector2 way = center - start.Place;
                float distance = MathF.Max(0, way.Length() - orbit);
                attack = distance;
                seconds = MathF.Min(seconds, start.Seconds + distance / start.Speed);
                path = new(start.Place, way == Vector2.Zero ? start.Heading : MathF.Atan2(way.X, way.Y), start.TurnRadius, 0, distance, 0);
                aircraft[index] = new(unit, Points(path, height), [], served[index], false);
            }

            if (movement.FuelPerSecond <= 0 || !entities.TryGetComponent(unit, out UnitFuelState tank)) continue;
            Vector3 from = served[index] ? home : entities.GetComponent<WorldTransform>(unit).Position;
            double needed = NeededSeconds(movement, flight.Kind, from, flight.Place, home), most = tank.Capacity / movement.FuelPerSecond;
            double left = served[index] || !inventories.Contains(tank.InventoryId) ? most : inventories.GetQuantity(tank.InventoryId, ResourceIds.Fuel) / movement.FuelPerSecond;
            aircraft[index] = aircraft[index] with { IsOutOfReach = most < needed };
            station = Math.Min(station, Math.Max(0, left - needed + AirFlightRules.LeastStationSeconds));
        }

        // Only what the ways touch is worth a warning.
        var touched = new List<FlightThreat>();
        foreach (FlightThreat threat in threats)
        {
            bool near = !flight.IsAttack && Vector2.Distance(center, new(threat.Position.X, threat.Position.Z)) < orbit + threat.Range;
            foreach (AircraftForecast one in aircraft) near |= one.Way.Any(point => Flat(point, threat.Position) <= threat.Range) || one.Back.Any(point => Flat(point, threat.Position) <= threat.Range);
            if (near) touched.Add(threat);
        }

        return new(aircraft, Ground(center), orbit, flight.IsAttack ? plan.Heading : null, Array.Exists(served, static later => later) ? null : flight.IsAttack ? plan.Seconds : seconds,
            flight.IsAttack || !double.IsFinite(station) ? null : station, [.. touched]);
    }

    private Vector3[] Points(in TurnPath path, float height)
    {
        int count = Math.Max(1, (int)MathF.Ceiling(path.Length / PreviewStepMeters));
        var points = new Vector3[count + 1];
        for (int index = 0; index <= count; index++) points[index] = Ground(path.At(path.Length * index / count).Place) + Vector3.UnitY * height;
        return points;
    }

    private Vector3 Ground(Vector2 place)
    {
        AxisAlignedBounds map = terrain.WorldBounds;
        return new(place.X, terrain.TrySampleHeight(Math.Clamp(place.X, map.Minimum.X, map.Maximum.X), Math.Clamp(place.Y, map.Minimum.Z, map.Maximum.Z), out float height) ? height : 0, place.Y);
    }

    /// <summary>Moves the attack of the whole flight when somebody on the ground cannot be there in time. In the air they hurry instead.</summary>
    private void Postpone(SimulationContext context, ref AirFlight flight)
    {
        EntityRegistry entities = context.Entities;
        if (_members.TrueForAll(unit => entities.GetComponent<Aircraft>(unit).Step == AircraftStep.Free)) return;
        FlightStart[] starts = Starts(entities);
        AxisAlignedBounds map = terrain.WorldBounds;
        float late = 0;
        for (int index = 0; index < starts.Length; index++)
        {
            if (starts[index].Seconds <= 0) continue;
            float needed = starts[index].Seconds + FlightPlanner.Way(starts[index], new(flight.Place.X, flight.Place.Z), flight.Heading, map, []).Attack / starts[index].Speed;
            late = MathF.Max(late, needed - Left(context.Tick, entities.GetComponent<FlightMember>(_members[index]).Due));
        }

        // A higher speed makes up for less.
        if (late <= SlackSeconds * 2) return;
        flight = flight with { Due = After(flight.Due, late) };
        foreach (EntityId unit in _members)
        {
            FlightMember member = entities.GetComponent<FlightMember>(unit);
            entities.SetComponent(unit, member with { Due = After(member.Due, late), Step = FlightMemberStep.Waiting });
        }
    }

    private void LeadAttack(SimulationContext context, ref AirFlight flight)
    {
        EntityRegistry entities = context.Entities;
        AxisAlignedBounds map = terrain.WorldBounds;
        Vector2 target = new(flight.Place.X, flight.Place.Z);
        foreach (EntityId unit in _members)
        {
            if (entities.GetComponent<Aircraft>(unit).Step != AircraftStep.Free) continue;
            FlightMember member = entities.GetComponent<FlightMember>(unit);
            AirMovement movement = entities.GetComponent<AirMovement>(unit);
            AirMovementState air = entities.GetComponent<AirMovementState>(unit);
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            float fastest = AirMovementSystem.PaceOf(entities, unit, movement), left = Left(context.Tick, member.Due);
            FlightStart start = FlightPlanner.Start(movement, fastest, position, air.HeadingRadians, 0);
            if (member.Step == FlightMemberStep.Waiting)
            {
                FlightWay way = FlightPlanner.Way(start, target, flight.Heading, map, [], left);
                member = member with { Step = FlightMemberStep.Flying, Path = way.Path, Attack = way.Attack, Travelled = 0 };
            }

            // Whoever is badly hit breaks off and keeps what it carries.
            if (member.Step == FlightMemberStep.Flying && entities.TryGetComponent(unit, out HealthState health) && health.Fraction < AirFlightRules.LeastHealth) member = member with { Step = FlightMemberStep.Passed };
            if (member.Step == FlightMemberStep.Flying) member = Fly(entities, unit, member, start, position, target, flight.Heading, fastest, left, map);
            if (member.Step == FlightMemberStep.Passed)
            {
                Vector3 home = entities.TryGetComponent(unit, out AirHome station) ? station.Position : position;
                Steer(entities, unit, new(home, fastest, Flat(position, home) < movement.TurningRadiusMeters * 2));
            }

            entities.SetComponent(unit, member);
        }
    }

    private static FlightMember Fly(EntityRegistry entities, EntityId unit, FlightMember member, in FlightStart start, Vector3 position, Vector2 target, float heading, float fastest, float left, in AxisAlignedBounds map)
    {
        Vector2 place = new(position.X, position.Z);
        member = member with { Travelled = Advance(member, place, fastest) };
        float ahead = member.Attack - member.Travelled, straight = start.Speed * FlightPlanner.RunInSeconds;
        if (ahead > 0 && Vector2.Distance(member.Path.At(member.Attack).Place, target) > NewWayMeters)
        {
            // The target has moved. Before the straight part it plans again, on it the crew turns the nose a little.
            if (ahead > straight + start.TurnRadius)
            {
                FlightWay way = FlightPlanner.Way(start, target, heading, map, [], left);
                member = member with { Path = way.Path, Attack = way.Attack, Travelled = 0 };
            }
            else
            {
                Vector2 way = target - place;
                float bearing = MathF.Atan2(way.X, way.Y);
                if (MathF.Abs(GroundMovementState.NormalizeAngle(bearing - start.Heading)) < AimRadians)
                    member = member with { Path = new TurnPath(place, bearing, start.TurnRadius, 0, 0, 0) { Final = way.Length() + member.Path.Length - member.Attack }, Attack = way.Length(), Travelled = 0 };
            }

            ahead = member.Attack - member.Travelled;
        }

        if (member.Travelled >= member.Path.Length - 1) return member with { Step = FlightMemberStep.Passed };
        // The speed brings it to the target on time.
        float pace = ahead > 1 ? ahead / MathF.Max(left, 0.05f) : fastest;
        float reach = MathF.Max(LookAheadMeters, start.Speed * LookAheadSeconds);
        Vector2 carrot = member.Path.At(MathF.Min(member.Travelled + reach, member.Path.Length)).Place;
        if (member.Travelled + reach > member.Path.Length) carrot += new Vector2(MathF.Sin(start.Heading), MathF.Cos(start.Heading)) * (member.Travelled + reach - member.Path.Length);
        Steer(entities, unit, new(new(carrot.X, position.Y, carrot.Y), pace, false));
        return member;
    }

    /// <summary>The place on the path that is next to the aircraft.</summary>
    private static float Advance(in FlightMember member, Vector2 place, float fastest)
    {
        float best = member.Travelled, nearest = float.PositiveInfinity, end = MathF.Min(member.Path.Length, member.Travelled + fastest / TicksPerSecond * 2);
        for (float way = member.Travelled; way <= end; way += 0.5f)
        {
            float distance = Vector2.DistanceSquared(member.Path.At(way).Place, place);
            if (distance < nearest) (best, nearest) = (way, distance);
        }

        return best;
    }

    /// <summary>Everybody flies on one circle, at equal distances. A fast aircraft is escorted on both sides instead.</summary>
    private void Stay(SimulationContext context, ref AirFlight flight)
    {
        EntityRegistry entities = context.Entities;
        AxisAlignedBounds map = terrain.WorldBounds;
        float? lead = null;
        Vector3 along = flight.Kind == FlightOrderKind.Escort && entities.TryGetComponent(flight.Target, out AirMovementState friend) && friend.IsAirborne ? friend.Velocity with { Y = 0 } : default;
        for (int slot = 0; slot < _members.Count; slot++)
        {
            EntityId unit = _members[slot];
            if (entities.GetComponent<Aircraft>(unit).Step != AircraftStep.Free) continue;
            // In a fight it leads itself.
            if (entities.TryGetComponent(unit, out AirFighter fighter) && fighter.Step != AirCombatStep.Free) continue;
            AirMovement movement = entities.GetComponent<AirMovement>(unit);
            float radius = FlightPlanner.OrbitMeters(movement, flight.Kind), fastest = AirMovementSystem.PaceOf(entities, unit, movement);
            if (along.Length() >= movement.MinimumSpeed)
            {
                Accompany(entities, unit, slot, flight.Place, along, fastest);
                continue;
            }

            Vector2 center = FlightPlanner.KeepRoom(new(flight.Place.X, flight.Place.Z), radius, map);
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            Vector2 outward = new Vector2(position.X, position.Z) - center;
            float distance = outward.Length(), angle = distance > 1 ? MathF.Atan2(outward.X, outward.Y) : 0, ahead = Math.Clamp(movement.MaximumSpeed * 1.5f / radius, 0.2f, 0.8f);
            FlightMember member = entities.GetComponent<FlightMember>(unit);
            bool there = distance < radius * 1.3f;
            if (there != (member.Step == FlightMemberStep.Flying)) entities.SetComponent(unit, member with { Step = there ? FlightMemberStep.Flying : FlightMemberStep.Waiting });
            float pace = fastest * FlightPlanner.PlannedPace;
            if (there)
            {
                lead ??= angle - slot * MathF.Tau / _members.Count;
                float behind = GroundMovementState.NormalizeAngle(lead.Value + slot * MathF.Tau / _members.Count - angle);
                pace = fastest * (0.7f + 0.2f * Math.Clamp(behind, -1, 1));
            }

            Vector2 next = center + new Vector2(MathF.Sin(angle + ahead), MathF.Cos(angle + ahead)) * radius;
            Steer(entities, unit, new(new(next.X, position.Y, next.Y), pace, false));
        }
    }

    /// <summary>Keeps it next to another aircraft and a little behind.</summary>
    private static void Accompany(EntityRegistry entities, EntityId unit, int slot, Vector3 friend, Vector3 velocity, float fastest)
    {
        float speed = velocity.Length();
        Vector3 ahead = velocity / speed, side = new(ahead.Z, 0, -ahead.X), position = entities.GetComponent<WorldTransform>(unit).Position;
        Vector3 place = friend + side * ((slot % 2 == 0 ? 1 : -1) * BesideMeters * (slot / 2 + 1)) - ahead * BehindMeters, way = (place - position) with { Y = 0 };
        FlightMember member = entities.GetComponent<FlightMember>(unit);
        bool there = way.Length() < NearMeters;
        if (there != (member.Step == FlightMemberStep.Flying)) entities.SetComponent(unit, member with { Step = there ? FlightMemberStep.Flying : FlightMemberStep.Waiting });
        // From far away it flies to where the other one will be.
        float seconds = MathF.Max(LookAheadSeconds * 2, way.Length() / fastest);
        Vector3 next = place + velocity * MathF.Min(seconds, 20);
        Steer(entities, unit, new(next with { Y = position.Y }, there ? speed + Vector3.Dot(way, ahead) * 0.3f : fastest, false));
    }

    private static FlightStage StageOf(EntityRegistry entities, List<EntityId> members, in AirFlight flight)
    {
        bool flying = false, waiting = false, attacks = false, circling = false;
        foreach (EntityId unit in members)
        {
            FlightMember member = entities.GetComponent<FlightMember>(unit);
            if (entities.GetComponent<Aircraft>(unit).Step != AircraftStep.Free) { waiting = true; continue; }
            flying |= member.Step != FlightMemberStep.Waiting;
            // Full circles at the beginning only pass the time.
            circling |= flight.IsAttack && member.Step == FlightMemberStep.Flying && member.Travelled < MathF.Floor(MathF.Abs(member.Path.First) / MathF.Tau) * MathF.Tau * member.Path.Radius;
            attacks |= member.Step == FlightMemberStep.Passed || member.Step == FlightMemberStep.Flying && member.Travelled >= member.Attack - entities.GetComponent<AirMovement>(unit).MaximumSpeed * FlightPlanner.PlannedPace * FlightPlanner.RunInSeconds;
        }

        if (!flight.IsScheduled) return FlightStage.Preparing;
        if (!flight.IsAttack) return flying ? FlightStage.OnStation : waiting ? FlightStage.Preparing : FlightStage.Approach;
        return attacks ? FlightStage.Attack : circling ? FlightStage.Forming : flying ? FlightStage.Approach : waiting ? FlightStage.Preparing : FlightStage.Forming;
    }

    private FlightStage StageOf(EntityRegistry entities, in AirFlight flight) => StageOf(entities, _members, flight);

    /// <summary>The task is over. Whoever has no other order flies home.</summary>
    private void Release(SimulationContext context)
    {
        foreach (EntityId unit in _members)
        {
            AirFlightRules.Leave(context.Entities, unit);
            if (!context.Entities.HasComponent<QueuedUnitOrders>(unit) && context.Entities.GetComponent<Aircraft>(unit).Step is AircraftStep.Free or AircraftStep.TakeOff) AirfieldRules.RequestService(context, unit);
        }
    }

    private void FindThreats(EntityRegistry entities)
    {
        _threats.Clear();
        if (lift is null) return;
        foreach ((Vector3 enemy, _, float range, bool airDefence) in lift.KnownThreats(entities, _members[0])) if (airDefence) _threats.Add(new(enemy, range));
    }

    private static void Steer(EntityRegistry entities, EntityId unit, in FlightCourse course)
    {
        if (entities.HasComponent<FlightCourse>(unit)) entities.SetComponent(unit, course);
        else entities.AddComponent(unit, course);
    }

    private static SimulationTick After(SimulationTick tick, float seconds) => new(tick.Value + (ulong)MathF.Ceiling(MathF.Max(seconds, 0) * TicksPerSecond));

    private static float Left(SimulationTick now, SimulationTick due) => ((float)due.Value - now.Value) / TicksPerSecond;

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
