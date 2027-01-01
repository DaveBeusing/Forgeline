using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// Moves everything that flies. It follows the same movement orders as units on the ground, but flies straight,
/// needs no route and knows no obstacles except the ground below, other flying units and the border of the map.
/// </summary>
public sealed class AirMovementSystem : ISimulationSystem
{
    /// <summary>Height between two layers. It is more than any flying unit is high.</summary>
    public const float LayerMeters = 12.0f;

    private const int MaximumLayers = 24;
    private const float ConflictSeconds = 6.0f;
    private const float ReliefSeconds = 1.5f;
    private const float LayerMargin = 1.25f;
    private const float PushSeconds = 2.5f;
    private const float ArrivalMeters = 1.0f;
    private const float LandingMeters = 12.0f;
    private const double DamagedHealth = 1.0 / 3.0;
    private const float DamagedPace = 0.7f;
    private const float ReserveFactor = 1.3f;
    private const float ReserveSeconds = 15.0f;
    private const float GoldenAngle = 2.399963f;

    private readonly ITerrainQuery _terrain;
    private readonly InventoryStore? _inventories;
    private readonly IReadOnlyList<AxisAlignedBounds>? _buildings;
    private readonly List<Flyer> _flyers = new();
    private FlightSurface? _surface;

    /// <param name="buildings">The houses of the map. Units fly over those that are higher than the lowest flight.</param>
    public AirMovementSystem(ITerrainQuery terrain, InventoryStore? inventories = null, IReadOnlyList<AxisAlignedBounds>? buildings = null)
    {
        _buildings = buildings;
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _inventories = inventories;
    }

    public SimulationPhase Phase => SimulationPhase.Movement;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        float seconds = (float)context.TickDuration.TotalSeconds;
        if (seconds <= 0.0f || context.Entities.GetComponentCount<AirMovement>() == 0) return;

        _surface ??= new FlightSurface(_terrain, _buildings);
        _flyers.Clear();
        foreach (EntityId entity in context.Entities.Query<AirMovement, AirMovementState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!context.Entities.TryGetComponent(entity, out WorldTransform transform)) continue;
            AirMovement movement = context.Entities.GetComponent<AirMovement>(entity);
            AirMovementState state = context.Entities.GetComponent<AirMovementState>(entity);
            _flyers.Add(Measure(new Flyer(entity, movement, state, transform.Position, 0.0f, 0.0f) { IsLed = context.Entities.TryGetComponent(entity, out Aircraft aircraft) && aircraft.IsLed }));
        }

        // Whoever lands or starts keeps its way. Then come those that climb slowly, because the others get out of the way more easily.
        _flyers.Sort(static (left, right) =>
        {
            int order = right.IsLed.CompareTo(left.IsLed);
            if (order == 0) order = left.Movement.ClimbRate.CompareTo(right.Movement.ClimbRate);
            return order != 0 ? order : left.Entity.Index.CompareTo(right.Entity.Index);
        });

        // Each unit gives way to those before it, which have already moved in this tick.
        for (int index = 0; index < _flyers.Count; index++) Advance(context, index, seconds);
    }

    /// <summary>The highest speed in the present condition.</summary>
    internal static float PaceOf(EntityRegistry entities, EntityId entity, in AirMovement movement) =>
        entities.TryGetComponent(entity, out HealthState health) && health.Fraction <= DamagedHealth
            ? MathF.Max(movement.MaximumSpeed * DamagedPace, movement.MinimumSpeed)
            : movement.MaximumSpeed;

    private void Advance(SimulationContext context, int index, float seconds)
    {
        Flyer flyer = _flyers[index];
        EntityId entity = flyer.Entity;
        if (flyer.IsLed || context.Entities.HasComponent<Diving>(entity)) return;
        AirMovement movement = flyer.Movement;
        AirMovementState state = flyer.State;
        Vector3 position = flyer.Position;
        bool fueled = Burn(context, entity, movement, state, seconds, out double fuelSeconds);
        bool hasOrder = context.Entities.TryGetComponent(entity, out MovementOrder order);

        if (state.Status == FlightStatus.Down && (!fueled || !hasOrder)) return;

        if (!fueled)
        {
            Sink(context, index, seconds);
            return;
        }

        if (movement.Hovers && context.Entities.TryGetComponent(entity, out LandingOrder landing))
        {
            if (state.Status != FlightStatus.Down) Land(context, index, landing, seconds);
            return;
        }

        float fastest = PaceOf(context.Entities, entity, movement);
        FlightCourse course = default;
        bool led = !movement.Hovers && context.Entities.TryGetComponent(entity, out course);
        bool returning = NeedsReturn(context, entity, movement, state, position, fastest, fuelSeconds, out Vector3 home);
        if (returning && (!hasOrder || state.Status != FlightStatus.Returning || order.WorldTarget != home))
        {
            led = false;
            hasOrder = OrderHome(context, entity, movement, position, home, state.Status == FlightStatus.Returning, out order);
        }

        if (led) hasOrder = false;

        // An order that ended without an arrival leaves the unit where it is.
        if (!hasOrder && state.ObservedOrderTick != SimulationTick.Zero)
        {
            state = state with { HoldPoint = position, ObservedOrderTick = SimulationTick.Zero };
        }

        bool mayMove = !context.Entities.TryGetComponent(entity, out TacticalMovementConstraint constraint) || constraint.CanMove;
        bool moves = hasOrder && mayMove;
        if (hasOrder && !mayMove && state.Status != FlightStatus.Holding) state = state with { HoldPoint = position };
        Vector3 target = KeepInside(moves ? order.WorldTarget : state.HoldPoint, movement);
        float pace = fastest;
        if (moves && !returning && context.Entities.TryGetComponent(entity, out FlightPace group))
        {
            pace = Math.Clamp(group.MetersPerSecond, MathF.Max(movement.MinimumSpeed, 0.1f), fastest);
        }

        float heading = state.HeadingRadians;
        Vector2 velocity = Horizontal(state.Velocity);
        bool arrived;
        Vector2 push = Push(index, position, velocity, out bool crowded, out float relief);
        if (movement.Hovers)
        {
            velocity = Hover(movement, position, target, pace, push, crowded, seconds, ref heading, velocity, out arrived);
            if (!moves && context.Entities.TryGetComponent(entity, out NosePoint nose) && Horizontal(nose.Position - position) is var aim && aim.LengthSquared() > 1.0f)
                heading = Turn(state.HeadingRadians, MathF.Atan2(aim.X, aim.Y), movement.TurnRateRadiansPerSecond * seconds);
            // Units that wait give way for good. Otherwise two of them would fight for one place.
            if (!moves && crowded) state = state with { HoldPoint = position };
        }
        else
        {
            velocity = led && !course.Circles
                ? Follow(movement, position, course.Target, Math.Clamp(course.MetersPerSecond, movement.MinimumSpeed, fastest), seconds, ref heading, velocity.Length(), out arrived)
                : led
                ? Circle(movement, position, course.Target, seconds, ref heading, velocity.Length(), out arrived)
                : moves
                ? FlyThrough(movement, position, target, pace, seconds, ref heading, velocity.Length(), out arrived)
                : Circle(movement, position, target, seconds, ref heading, velocity.Length(), out arrived);
            if (push != Vector2.Zero)
            {
                // It cannot slip sideways, so it turns away.
                heading = Turn(state.HeadingRadians, MathF.Atan2(push.X, push.Y), movement.TurnRateRadiansPerSecond * seconds);
                velocity = Direction(heading) * velocity.Length();
            }
        }

        if (movement.Hovers && IsBelowFloor(position)) velocity = Vector2.Zero;

        int layer = ChooseLayer(index, position, velocity);
        float height = movement.HeightOf(state.Height) + layer * LayerMeters;
        float vertical = Climb(movement, position, velocity, height, state.Velocity.Y, seconds);
        // Two that climb side by side would stay side by side. So the one behind in the list takes the other direction.
        if (relief != 0.0f) vertical = Approach(state.Velocity.Y, relief * movement.ClimbRate, movement.ClimbRate * 2.0f * seconds);
        Vector3 next = position + new Vector3(velocity.X, vertical, velocity.Y) * seconds;
        next = StayAbove(position, ClampToMap(next, movement.Radius), movement.ClimbRate * seconds);

        if (moves && arrived)
        {
            context.Entities.RemoveComponent<MovementOrder>(entity);
            TacticalCommandUtilities.RemoveIfPresent<FlightPace>(context, entity);
        }

        Store(context, index, next, state with
        {
            Velocity = new Vector3(velocity.X, (next.Y - position.Y) / seconds, velocity.Y),
            HeadingRadians = heading,
            Status = returning ? FlightStatus.Returning : led || moves && !arrived ? FlightStatus.Moving : FlightStatus.Holding,
            Layer = layer,
            HoldPoint = moves && arrived ? target : state.HoldPoint,
            ObservedOrderTick = led ? context.Tick : hasOrder && !(moves && arrived) ? order.AcceptedAtTick : SimulationTick.Zero
        });
    }

    private void Store(SimulationContext context, int index, Vector3 position, in AirMovementState state)
    {
        Flyer flyer = _flyers[index];
        WorldTransform transform = context.Entities.GetComponent<WorldTransform>(flyer.Entity);
        context.Entities.SetComponent(flyer.Entity, transform with
        {
            Position = position,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, state.HeadingRadians)
        });
        context.Entities.SetComponent(flyer.Entity, state);
        _flyers[index] = Measure(flyer with { Position = position, State = state });
    }

    // Fuel burns by time in the air, not by distance.
    private bool Burn(SimulationContext context, EntityId entity, in AirMovement movement, in AirMovementState state,
        float seconds, out double fuelSeconds)
    {
        fuelSeconds = double.PositiveInfinity;
        if (_inventories is null || movement.FuelPerSecond <= 0.0 ||
            !context.Entities.TryGetComponent(entity, out UnitFuelState fuel) || !_inventories.Contains(fuel.InventoryId))
        {
            return true;
        }

        double available = _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel);
        if (state.IsAirborne && available > 0.0)
        {
            double burned = Math.Min(available, movement.FuelPerSecond * seconds);
            EngineInvariant.Require(_inventories.Remove(fuel.InventoryId, ResourceIds.Fuel, burned).Succeeded,
                DiagnosticCategory.Simulation, "FLIGHT_FUEL_CONSUMPTION_FAILED",
                $"Validated fuel consumption failed for entity {entity}.");
            available -= burned;
        }

        fuelSeconds = available / movement.FuelPerSecond;
        return fuelSeconds > 0.0;
    }

    private bool NeedsReturn(SimulationContext context, EntityId entity, in AirMovement movement, in AirMovementState state,
        Vector3 position, float pace, double fuelSeconds, out Vector3 home)
    {
        home = default;
        if (!double.IsFinite(fuelSeconds) || !context.Entities.TryGetComponent(entity, out AirHome station)) return false;
        // It already has a pad or waits for one.
        bool usesPads = context.Entities.TryGetComponent(entity, out Helicopter helicopter);
        if (usesPads && helicopter.Step != HelicopterStep.Free) return false;
        bool usesRunways = context.Entities.TryGetComponent(entity, out Aircraft aircraft);
        if (usesRunways && aircraft.Step != AircraftStep.Free) return false;
        home = KeepInside(station.Position, movement);
        // The turn and the first acceleration cost time as well.
        float turn = MathF.PI / movement.TurnRateRadiansPerSecond + movement.MaximumSpeed / movement.Acceleration;
        double needed = Vector2.Distance(Horizontal(position), Horizontal(home)) / pace * ReserveFactor +
            turn + ReserveSeconds + (usesPads ? HelicopterRules.HopSeconds : usesRunways ? AirfieldRules.ReserveSeconds : 0.0);
        return fuelSeconds <= (state.Status == FlightStatus.Returning ? needed * 2.0 : needed);
    }

    // The way home replaces every other intent, also one that the player gives on the way.
    private static bool OrderHome(SimulationContext context, EntityId entity, in AirMovement movement,
        Vector3 position, Vector3 home, bool already, out MovementOrder order)
    {
        order = default;
        if (already && Vector2.Distance(Horizontal(position), Horizontal(home)) < movement.BorderMeters + 4.0f * movement.SeparationMeters &&
            !context.Entities.HasComponent<MovementOrder>(entity)) return false;
        AirFlightRules.Leave(context.Entities, entity);
        TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, entity);
        TacticalCommandUtilities.ClearMovementIntent(context, entity);
        MoveEntitiesCommand.ClearCombatIntent(context, entity);
        PlayerId owner = context.Entities.TryGetComponent(entity, out ControllableEntity control) ? control.Owner : default;
        order = new MovementOrder(owner, home, context.Tick, context.Tick);
        context.Entities.AddComponent(entity, order);
        return true;
    }

    private void Sink(SimulationContext context, int index, float seconds)
    {
        Flyer flyer = _flyers[index];
        AirMovement movement = flyer.Movement;
        Vector2 velocity = Horizontal(flyer.State.Velocity);
        float speed = MathF.Max(0.0f, velocity.Length() - movement.Acceleration * 0.5f * seconds);
        velocity = velocity == Vector2.Zero ? Vector2.Zero : Vector2.Normalize(velocity) * speed;
        Vector3 next = ClampToMap(flyer.Position +
            new Vector3(velocity.X, -movement.ClimbRate, velocity.Y) * seconds, movement.Radius);
        float height = StandingHeight(context.Entities, flyer.Entity, movement);
        bool down = _terrain.TrySampleHeight(next.X, next.Z, out float ground) && next.Y <= ground + height;
        if (down)
        {
            next.Y = ground + height;
            TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, flyer.Entity);
            TacticalCommandUtilities.ClearMovementIntent(context, flyer.Entity);
        }

        Store(context, index, next, flyer.State with
        {
            Velocity = down ? Vector3.Zero : new Vector3(velocity.X, -movement.ClimbRate, velocity.Y),
            Status = down ? FlightStatus.Down : FlightStatus.Sinking,
            HoldPoint = next,
            Layer = 0,
            ObservedOrderTick = SimulationTick.Zero
        });
    }

    // It first comes above the place and then goes straight down. A place that moves away is followed at the same height.
    private void Land(SimulationContext context, int index, in LandingOrder order, float seconds)
    {
        Flyer flyer = _flyers[index];
        AirMovement movement = flyer.Movement;
        Vector3 position = flyer.Position;
        float heading = flyer.State.HeadingRadians;
        Vector3 place = KeepInside(order.Place, movement);
        Vector2 velocity = Hover(movement, position, place, PaceOf(context.Entities, flyer.Entity, movement), Vector2.Zero, false, seconds,
            ref heading, Horizontal(flyer.State.Velocity), out _);
        bool above = Vector2.Distance(Horizontal(position), Horizontal(place)) <= LandingMeters;
        if (above && order.Heading is { } wanted) heading = Turn(flyer.State.HeadingRadians, wanted, movement.TurnRateRadiansPerSecond * seconds);
        float height = StandingHeight(context.Entities, flyer.Entity, movement);
        bool known = _terrain.TrySampleHeight(position.X, position.Z, out float ground);
        float fall = movement.ClimbRate;
        // Something heavy slows down before it touches the ground.
        if (known && context.Entities.HasComponent<Helicopter>(flyer.Entity))
            fall = MathF.Min(fall, 1.0f + 0.5f * MathF.Max(0.0f, position.Y - height - (order.OnDeck ? MathF.Max(ground, order.Place.Y) : ground)));
        // It slows down for the height at which it stays, and rises to it if it is lower.
        if (order.HoverHeight is { } stop) fall = Math.Clamp(position.Y - stop, -movement.ClimbRate, movement.ClimbRate);
        float vertical = Approach(flyer.State.Velocity.Y, above ? -fall : 0.0f, movement.ClimbRate * 2.0f * seconds);
        Vector3 next = ClampToMap(position + new Vector3(velocity.X, vertical, velocity.Y) * seconds, movement.Radius);
        bool down = false;
        known = _terrain.TrySampleHeight(next.X, next.Z, out ground);
        if (order.OnDeck && above) ground = MathF.Max(ground, order.Place.Y);
        if (known && next.Y <= ground + height)
        {
            next.Y = ground + height;
            down = above;
        }

        Store(context, index, next, flyer.State with
        {
            Velocity = down ? Vector3.Zero : new Vector3(velocity.X, (next.Y - position.Y) / seconds, velocity.Y),
            HeadingRadians = heading,
            Status = down ? FlightStatus.Down : FlightStatus.Landing,
            HoldPoint = next,
            Layer = 0,
            ObservedOrderTick = SimulationTick.Zero
        });
    }

    /// <summary>Height of its middle above the ground after a landing.</summary>
    private static float StandingHeight(EntityRegistry entities, EntityId entity, in AirMovement movement) =>
        entities.HasComponent<Helicopter>(entity) ? MathF.Abs(entities.GetComponent<WorldTransform>(entity).Scale.Y) * 0.5f : movement.Radius;

    private static Vector2 Hover(in AirMovement movement, Vector3 position, Vector3 target, float pace, Vector2 push, bool crowded, float seconds,
        ref float heading, Vector2 velocity, out bool arrived)
    {
        Vector2 way = Horizontal(target - position);
        float distance = way.Length();
        Vector2 wanted = Vector2.Zero;
        if (distance > ArrivalMeters)
        {
            float bearing = MathF.Atan2(way.X, way.Y);
            float off = MathF.Abs(GroundMovementState.NormalizeAngle(bearing - heading));
            if (distance > movement.Radius * 2.0f)
                heading = Turn(heading, bearing, movement.TurnRateRadiansPerSecond * seconds);
            // It can fly sideways, but only slowly until the nose points the right way.
            float speed = MathF.Min(pace, MathF.Sqrt(1.6f * movement.Acceleration * distance)) * MathF.Max(0.25f, MathF.Cos(MathF.Min(off, MathF.PI / 2)));
            wanted = way / distance * speed;
        }

        wanted += push * (movement.MaximumSpeed * (crowded ? 0.3f : 0.8f));
        Vector2 change = wanted - velocity;
        float limit = movement.Acceleration * seconds;
        velocity = change.LengthSquared() > limit * limit ? velocity + Vector2.Normalize(change) * limit : wanted;
        // A place that others keep taken counts as reached next to them.
        arrived = distance <= ArrivalMeters && velocity.LengthSquared() < 1.0f ||
            crowded && distance <= movement.SeparationMeters * 3.0f;
        return velocity;
    }

    private static Vector2 FlyThrough(in AirMovement movement, Vector3 position, Vector3 target, float pace, float seconds,
        ref float heading, float speed, out bool arrived)
    {
        speed = Approach(MathF.Max(speed, movement.MinimumSpeed), pace, movement.Acceleration * seconds);
        Vector2 way = Horizontal(target - position);
        float distance = way.Length();
        float step = speed * seconds;
        float turn = movement.TurnRateRadiansPerSecond * seconds;
        float bearing = distance > 0.001f ? MathF.Atan2(way.X, way.Y) : heading;
        float sign = GroundMovementState.NormalizeAngle(bearing - heading) >= 0.0f ? 1.0f : -1.0f;
        // A target inside the turning circle can only be reached by flying on first. This is the exact circle of the
        // steps to come. The target keeps its place in it during the turn, so the unit never circles around it.
        float radius = step / (2.0f * MathF.Sin(MathF.Min(turn, 1.0f) * 0.5f));
        float normal = heading + sign * turn * 0.5f;
        Vector2 center = new Vector2(MathF.Cos(normal), -MathF.Sin(normal)) * (sign * radius);
        if (Vector2.DistanceSquared(way, center) >= radius * radius || distance <= step * 2.0f) heading = Turn(heading, bearing, turn);
        arrived = distance <= MathF.Max(step, ArrivalMeters);
        return Direction(heading) * speed;
    }

    // The place moves on in front of it, so it only has to keep its nose on it.
    private static Vector2 Follow(in AirMovement movement, Vector3 position, Vector3 target, float pace, float seconds, ref float heading, float speed, out bool arrived)
    {
        arrived = false;
        speed = Approach(MathF.Max(speed, movement.MinimumSpeed), pace, movement.Acceleration * seconds);
        Vector2 way = Horizontal(target - position);
        if (way.LengthSquared() > 0.01f) heading = Turn(heading, MathF.Atan2(way.X, way.Y), movement.TurnRateRadiansPerSecond * seconds);
        return Direction(heading) * speed;
    }

    private static Vector2 Circle(in AirMovement movement, Vector3 position, Vector3 center, float seconds,
        ref float heading, float speed, out bool arrived)
    {
        arrived = false;
        float cruise = MathF.Max(movement.MinimumSpeed, movement.MaximumSpeed * 0.7f);
        speed = Approach(MathF.Max(speed, movement.MinimumSpeed), cruise, movement.Acceleration * seconds);
        float radius = 1.4f * cruise / movement.TurnRateRadiansPerSecond;
        Vector2 outward = Horizontal(position - center);
        float distance = outward.Length();
        // Straight out from the middle, along the circle on it, and back in from outside.
        float bearing = distance > 0.001f ? MathF.Atan2(outward.X, outward.Y) : heading;
        float inward = Math.Clamp((distance - radius) / radius * 1.5f, -1.0f, 1.0f) * (MathF.PI / 2);
        heading = Turn(heading, bearing + MathF.PI / 2 + inward, movement.TurnRateRadiansPerSecond * seconds);
        return Direction(heading) * speed;
    }

    /// <summary>
    /// The lowest layer in which nobody comes too close within the next seconds. A unit gives way to those before
    /// it in the list, and it never passes through a layer that somebody else uses to reach another one.
    /// </summary>
    private int ChooseLayer(int index, Vector3 position, Vector2 velocity)
    {
        Flyer self = _flyers[index];
        float ordered = self.Movement.HeightOf(self.State.Height);
        uint blocked = 0;
        uint avoided = 0;
        Span<Flyer> flyers = CollectionsMarshal.AsSpan(_flyers);
        for (int other = 0; other < flyers.Length; other++)
        {
            ref readonly Flyer flyer = ref flyers[other];
            if (other == index || !flyer.State.IsAirborne) continue;
            // Wider than the push to the side, so that a unit that was pushed keeps its layer until the other is gone.
            float distance = LayerMargin * MathF.Max(self.Movement.SeparationMeters, flyer.Movement.SeparationMeters);
            Vector2 between = Horizontal(flyer.Position - position);
            float reach = distance + (velocity.Length() + Horizontal(flyer.State.Velocity).Length()) * ConflictSeconds;
            if (between.LengthSquared() > reach * reach || !Meets(between, Horizontal(flyer.State.Velocity) - velocity, distance, out float time)) continue;
            // Everything it passes on its way to its own layer until the two meet.
            float going = flyer.Movement.HeightOf(flyer.State.Height) + flyer.State.Layer * LayerMeters;
            float present = flyer.Above;
            float climb = flyer.Movement.ClimbRate * (time + 1.0f);
            going = Math.Clamp(going, present - climb, present + climb);
            float lowest = (MathF.Min(going, present) - ordered) / LayerMeters - 0.95f;
            float highest = (MathF.Max(going, present) - ordered) / LayerMeters + 0.95f;
            uint layers = 0;
            for (int layer = Math.Max(0, (int)MathF.Ceiling(lowest)); layer <= highest && layer < MaximumLayers; layer++) layers |= 1u << layer;
            if (other < index) blocked |= layers;
            else avoided |= layers;
        }

        uint all = (1u << MaximumLayers) - 1;
        int current = Math.Clamp((int)MathF.Round((self.Above - ordered) / LayerMeters), 0, MaximumLayers - 1);
        // Those behind it in the list make room themselves where it already is.
        avoided &= ~(1u << current);
        uint free = ~(blocked | avoided) & all;
        if (free == 0) free = ~blocked & all;
        if (free == 0) return self.State.Layer;
        if ((free & (1u << current)) != 0)
        {
            int layer = current;
            while (layer > 0 && (free & (1u << (layer - 1))) != 0) layer--;
            return layer;
        }

        for (int step = 1; ; step++)
        {
            if (current + step < MaximumLayers && (free & (1u << (current + step))) != 0) return current + step;
            if (current - step >= 0 && (free & (1u << (current - step))) != 0) return current - step;
        }
    }

    // Height and climb are compared above the surface, because the rise of a hill is the same for all at one place.
    private Flyer Measure(in Flyer flyer)
    {
        Vector3 ahead = flyer.Position + flyer.State.Velocity * 0.5f;
        float above = flyer.Position.Y - _surface!.HeightAt(flyer.Position.X, flyer.Position.Z);
        return flyer with { Above = above, Rise = (ahead.Y - _surface.HeightAt(ahead.X, ahead.Z) - above) * 2.0f };
    }

    private static bool Meets(Vector2 between, Vector2 relative, float distance, out float time)
    {
        float speed = relative.LengthSquared();
        time = speed < 0.0001f ? 0.0f : Math.Clamp(-Vector2.Dot(between, relative) / speed, 0.0f, ConflictSeconds);
        return (between + relative * time).LengthSquared() < distance * distance;
    }

    /// <summary>
    /// Direction away from units before this one in the list that are or will be too close, at most of length one.
    /// Crowded means that one of them waits here, so that the two have to share the place. Relief is the way up or down out of a meeting that is close.
    /// </summary>
    private Vector2 Push(int index, Vector3 position, Vector2 velocity, out bool crowded, out float relief)
    {
        relief = 0.0f;
        float soonest = ReliefSeconds;
        crowded = false;
        Vector2 push = Vector2.Zero;
        Span<Flyer> flyers = CollectionsMarshal.AsSpan(_flyers);
        float own = flyers[index].Movement.SeparationMeters;
        for (int other = 0; other < index; other++)
        {
            ref readonly Flyer flyer = ref flyers[other];
            if (!flyer.State.IsAirborne) continue;
            float distance = MathF.Max(own, flyer.Movement.SeparationMeters);
            Vector2 away = Horizontal(position - flyer.Position);
            Vector2 passing = Horizontal(flyer.State.Velocity);
            float reach = distance + (velocity.Length() + passing.Length()) * PushSeconds;
            if (away.LengthSquared() >= reach * reach) continue;
            bool waits = flyer.Movement.Hovers && flyer.State.Status == FlightStatus.Holding && away.LengthSquared() < distance * distance;
            if (!waits)
            {
                // Those that pass by in another layer do not matter. The others do before they are here.
                if (!Meets(away, velocity - passing, distance, out float time) || time > PushSeconds) continue;
                float above = flyers[index].Above - flyer.Above;
                float later = above + (flyers[index].Rise - flyer.Rise) * time;
                if (above * later > 0.0f && MathF.Min(MathF.Abs(above), MathF.Abs(later)) >= LayerMeters * 0.8f ||
                    MathF.Abs(later) >= LayerMeters * 0.9f) continue;
                away += (velocity - passing) * time;
                if (time < soonest)
                {
                    soonest = time;
                    relief = above >= 0.0f ? 1.0f : -1.0f;
                }
            }

            crowded |= waits;
            float length = away.Length();
            float angle = index * GoldenAngle;
            Vector2 direction = length > 0.01f ? away / length : new Vector2(MathF.Sin(angle), MathF.Cos(angle));
            push += direction * (1.0f - length / distance + 0.1f);
        }

        return push.LengthSquared() > 1.0f ? Vector2.Normalize(push) : push;
    }

    // Follows the flight surface, which rises early enough before each hill, at the height of the layer.
    private float Climb(in AirMovement movement, Vector3 position, Vector2 velocity, float height, float vertical, float seconds)
    {
        float surface = _surface!.HeightAt(position.X, position.Z);
        float rise = (_surface.HeightAt(position.X + velocity.X * seconds, position.Z + velocity.Y * seconds) - surface) / seconds;
        float wanted = Math.Clamp(rise + (surface + height - position.Y) * 1.5f, -movement.ClimbRate, movement.ClimbRate);
        return Approach(vertical, wanted, movement.ClimbRate * 2.0f * seconds);
    }

    // The floor is hard for everything in flight. Only a unit that starts from the ground rises through the air below it.
    private Vector3 StayAbove(Vector3 from, Vector3 position, float climb)
    {
        if (!_terrain.TrySampleHeight(position.X, position.Z, out float ground)) return position;
        float floor = ground + AirMovement.MinimumClearanceMeters;
        if (IsBelowFloor(from)) floor = MathF.Min(floor, from.Y + climb);
        return position.Y >= floor ? position : position with { Y = floor };
    }

    private bool IsBelowFloor(Vector3 position) =>
        _terrain.TrySampleHeight(position.X, position.Z, out float ground) &&
        position.Y < ground + AirMovement.MinimumClearanceMeters - 0.01f;

    private Vector3 KeepInside(Vector3 target, in AirMovement movement)
    {
        AxisAlignedBounds map = _terrain.WorldBounds;
        return new Vector3(
            Inside(target.X, map.Minimum.X, map.Maximum.X, movement.BorderMeters),
            target.Y,
            Inside(target.Z, map.Minimum.Z, map.Maximum.Z, movement.BorderMeters));
    }

    private Vector3 ClampToMap(Vector3 position, float margin)
    {
        AxisAlignedBounds map = _terrain.WorldBounds;
        return position with
        {
            X = Inside(position.X, map.Minimum.X, map.Maximum.X, margin),
            Z = Inside(position.Z, map.Minimum.Z, map.Maximum.Z, margin)
        };
    }

    private static float Inside(float value, float minimum, float maximum, float margin) =>
        maximum - minimum <= margin * 2.0f ? (minimum + maximum) * 0.5f : Math.Clamp(value, minimum + margin, maximum - margin);

    private static float Approach(float value, float target, float limit) =>
        value + Math.Clamp(target - value, -limit, limit);

    private static float Turn(float heading, float target, float limit) =>
        GroundMovementState.NormalizeAngle(heading +
            Math.Clamp(GroundMovementState.NormalizeAngle(target - heading), -limit, limit));

    private static Vector2 Direction(float heading) => new(MathF.Sin(heading), MathF.Cos(heading));

    private static Vector2 Horizontal(Vector3 value) => new(value.X, value.Z);

    private readonly record struct Flyer(EntityId Entity, AirMovement Movement, AirMovementState State, Vector3 Position,
        float Above, float Rise)
    {
        /// <summary>An airfield leads it.</summary>
        public bool IsLed { get; init; }
    }
}
