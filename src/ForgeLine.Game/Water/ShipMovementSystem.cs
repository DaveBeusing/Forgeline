using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// Moves everything that swims. It follows the same movement orders as units on the ground, but finds its own ways on the water
/// and keeps ships apart. Two hulls never touch, because a step that would bring them together is not made.
/// </summary>
public sealed class ShipMovementSystem : ISimulationSystem
{
    /// <summary>Ships leave at least this much water between two hulls.</summary>
    public const float HullGapMeters = .5f;

    private const float WishedGapMeters = 5, ArrivalMeters = 4, CornerMeters = 5, LaneMeters = 10, WaitingAtGoalMeters = 200, GiveWayRoomMeters = 30;
    private const float LookAheadSeconds = 9, LookStepSeconds = 1, SternShare = .25f, SlowTurnShare = .3f, FullTurnSpeedShare = .4f, BrakeFactor = 1.5f;
    private const float ThinkMeters = 220;
    private const int ThinkTicks = 4, SearchesPerTick = 4, GiveWayTicks = 120, GiveWayCycleTicks = 240;
    /// <summary>Right turns come first, so that two ships that meet pass each other on the same side.</summary>
    private static readonly float[] s_turns = [0, .25f, -.25f, .5f, -.5f, .9f, -.9f, 1.4f, -1.4f, 2.1f, -2.1f, MathF.PI];
    private static readonly float[] s_sternTurns = [0, .6f, -.6f, 1.2f, -1.2f];
    private static readonly float[] s_slides = [.35f, -.35f, 1, -1];
    private static readonly float[] s_paces = [1, .5f, .2f, 0];

    private readonly WaterMap? _map;
    private readonly Dictionary<(float Clearance, float Draft, bool Low), WaterLayer> _layers = [];
    private readonly List<Ship> _ships = [];
    private readonly List<int> _near = [];
    private readonly HashSet<string> _fallen = new(StringComparer.Ordinal);
    private int _revision, _searches;

    public ShipMovementSystem(WaterMap? map) => _map = map;

    public SimulationPhase Phase => SimulationPhase.Movement;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        float seconds = (float)context.TickDuration.TotalSeconds;
        if (_map is null || seconds <= 0 || context.Entities.GetComponentCount<ShipMovement>() == 0) return;
        WatchBridges(context.Entities);
        _ships.Clear();
        _searches = 0;
        foreach (EntityId entity in context.Entities.Query<ShipMovement, ShipMovementState>(QueryIterationOrder.StableByEntityIndex))
            if (context.Entities.TryGetComponent(entity, out WorldTransform transform))
                _ships.Add(new(entity, context.Entities.GetComponent<ShipMovement>(entity), context.Entities.GetComponent<ShipMovementState>(entity), transform.Position,
                    context.Entities.HasComponent<MovementOrder>(entity), context.Entities.TryGetComponent(entity, out ShipRoute route) ? route.Goal : null));
        // One after another. Each ship sees where those before it already are.
        for (int index = 0; index < _ships.Count; index++) Advance(context, index, seconds);
    }

    /// <summary>The layer for ships of this size. All ships of a kind share one.</summary>
    public WaterLayer LayerOf(in ShipMovement ship)
    {
        if (_map is null) throw new InvalidOperationException("This map has no water.");
        var key = (ship.ClearanceMeters, ship.DraftMeters, ship.HeightMeters <= WaterMap.BridgeClearanceMeters);
        if (_layers.TryGetValue(key, out WaterLayer? layer)) return layer;
        layer = new(_map, ship);
        if (_fallen.Count > 0) layer.Close(_fallen);
        _layers.Add(key, layer);
        return layer;
    }

    private void WatchBridges(EntityRegistry entities)
    {
        bool changed = false;
        foreach (EntityId bridge in entities.Query<StrategicInfrastructure, StrategicInfrastructureState>(QueryIterationOrder.StableByEntityIndex))
        {
            string key = entities.GetComponent<StrategicInfrastructure>(bridge).Key;
            if (!_map!.Bridges.ContainsKey(key)) continue;
            changed |= entities.GetComponent<StrategicInfrastructureState>(bridge).IsOperational ? _fallen.Remove(key) : _fallen.Add(key);
        }
        if (!changed) return;
        _revision++;
        foreach (WaterLayer layer in _layers.Values) layer.Close(_fallen);
    }

    private void Advance(SimulationContext context, int index, float seconds)
    {
        Ship ship = _ships[index];
        EntityRegistry entities = context.Entities;
        WaterLayer layer = LayerOf(ship.Movement);
        ShipMovementState state = ship.State;
        bool ordered = entities.TryGetComponent(ship.Entity, out MovementOrder order);
        bool fueled = !entities.TryGetComponent(ship.Entity, out SupplyMovementConstraint supply) || supply.CanMove;
        bool free = !entities.TryGetComponent(ship.Entity, out TacticalMovementConstraint constraint) || constraint.CanMove;
        ShipRoute route = default;
        bool routed = false;
        if (ordered) routed = TryRoute(context, index, layer, order, out route);
        else if (entities.HasComponent<ShipRoute>(ship.Entity)) entities.RemoveComponent<ShipRoute>(ship.Entity);

        ship = _ships[index];
        if (routed && Arrived(ship, route))
        {
            entities.RemoveComponent<MovementOrder>(ship.Entity);
            entities.RemoveComponent<ShipRoute>(ship.Entity);
            TacticalCommandUtilities.RemoveIfPresent<FlightPace>(context, ship.Entity);
            (ordered, routed) = (false, false);
            _ships[index] = ship = ship with { HasOrder = false, Goal = null };
        }

        float pace = PaceOf(entities, ship, ship.Movement.MaximumSpeed * (supply == default ? 1 : supply.MaximumSpeedScale));
        bool sails = routed && fueled && free;
        if (!fueled) state = state with { CourseSpeed = 0, CourseRadians = state.HeadingRadians };
        else if ((context.Tick.Value + (ulong)ship.Entity.Index) % ThinkTicks == 0 || state.Status == ShipStatus.Holding && sails)
        {
            if (sails)
            {
                Vector3 mark = NextMark(ship, layer, ref route);
                entities.SetComponent(ship.Entity, route);
                state = Choose(ship with { State = state }, index, layer, mark, route, pace, context.Tick.Value);
            }
            else state = GiveWay(ship with { State = state }, index, layer);
        }

        float speed = state.Speed, target = SpeedInTurn(state.CourseSpeed, state.HeadingRadians, state.CourseRadians);
        float change = ship.Movement.Acceleration * (MathF.Abs(target) < MathF.Abs(speed) || target * speed < 0 ? BrakeFactor : 1) * seconds;
        speed += Math.Clamp(target - speed, -change, change);
        float heading = Turn(state.HeadingRadians, state.CourseRadians, TurnRate(ship.Movement, speed) * seconds);
        Vector3 position = ship.Position;
        if (speed != 0 || heading != state.HeadingRadians) (position, heading, speed) = Step(ship, index, layer, heading, speed, seconds);

        Vector3 velocity = (position - ship.Position) / seconds;
        position.Y = _map!.CellAt(position.X, position.Z) is { } cell && _map.Surface(cell) is not 0 and var surface ? surface : position.Y;
        bool slow = sails && new Vector2(velocity.X, velocity.Z).Length() < pace * .1f;
        state = state with
        {
            Velocity = velocity with { Y = 0 },
            HeadingRadians = heading,
            Speed = speed,
            StalledTicks = slow ? state.StalledTicks + 1 : sails ? Math.Max(0, state.StalledTicks - 3) : 0,
            Status = !fueled ? ShipStatus.OutOfFuel : sails ? ShipStatus.Moving : ordered && free ? ShipStatus.Blocked : ShipStatus.Holding
        };
        entities.SetComponent(ship.Entity, entities.GetComponent<WorldTransform>(ship.Entity) with { Position = position, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
        entities.SetComponent(ship.Entity, state);
        _ships[index] = ship with { Position = position, State = state };
    }

    private static float PaceOf(EntityRegistry entities, in Ship ship, float fastest) =>
        entities.TryGetComponent(ship.Entity, out FlightPace group) ? Math.Clamp(group.MetersPerSecond, .1f, fastest) : fastest;

    private bool TryRoute(SimulationContext context, int index, WaterLayer layer, in MovementOrder order, out ShipRoute route)
    {
        Ship ship = _ships[index];
        EntityRegistry entities = context.Entities;
        bool known = entities.TryGetComponent(ship.Entity, out route) && route.Target == order.WorldTarget;
        // Somebody else may have taken the place in the meantime.
        bool taken = known && route.Points.Count > 0 && Flat(route.Goal - ship.Position).Length() < WaitingAtGoalMeters &&
            (context.Tick.Value + (ulong)ship.Entity.Index) % 20 == 0 && IsTaken(index, route.Goal);
        // It gave way to somebody and no longer sees the next corner.
        bool lost = known && route.Points.Count > 0 && (context.Tick.Value + (ulong)ship.Entity.Index) % 20 == 10 && !layer.IsClear(ship.Position, route.Points[route.Next]);
        if (known && route.Revision == _revision && !taken && !lost) return route.Points.Count > 0;
        if (_searches >= SearchesPerTick) return known && route.Revision == _revision && route.Points.Count > 0;
        _searches++;
        Vector3? wanted = layer.NearestReachable(order.WorldTarget, ship.Position);
        Vector3 goal = wanted is { } place ? FreePlace(index, layer, place) : ship.Position;
        IReadOnlyList<Vector3> points = wanted is null ? [] : layer.FindWay(ship.Position, goal) ?? [];
        route = new(order.WorldTarget, goal, points, 0, _revision);
        _ships[index] = ship with { Goal = goal };
        if (entities.HasComponent<ShipRoute>(ship.Entity)) entities.SetComponent(ship.Entity, route);
        else entities.AddComponent(ship.Entity, route);
        return points.Count > 0;
    }

    private bool IsTaken(int index, Vector3 goal)
    {
        float room = _ships[index].Movement.BeamMeters;
        for (int other = 0; other < _ships.Count; other++)
            if (other != index && !_ships[other].HasOrder && Gap(_ships[index].Movement, goal, _ships[index].State.HeadingRadians, _ships[other].Movement, _ships[other].Position, _ships[other].State.HeadingRadians) < room) return true;
        return false;
    }

    /// <summary>Whether another ship is on its way to this place.</summary>
    private bool IsWanted(int index, Vector3 goal)
    {
        for (int other = 0; other < _ships.Count; other++)
            if (other != index && _ships[other] is { HasOrder: true, Goal: { } wanted } && Flat(wanted - goal).Length() < (_ships[index].Movement.SpacingMeters + _ships[other].Movement.SpacingMeters) * .49f) return true;
        return false;
    }

    // The nearest place around the target that no waiting ship takes.
    private Vector3 FreePlace(int index, WaterLayer layer, Vector3 goal)
    {
        if (!IsTaken(index, goal) && !IsWanted(index, goal)) return goal;
        float spacing = _ships[index].Movement.SpacingMeters;
        for (int ring = 1; ring <= 12; ring++)
            for (int step = 0; step < ring * 6; step++)
            {
                float angle = step * MathF.Tau / (ring * 6);
                Vector3 place = goal + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * (ring * spacing);
                if (layer.IsOpen(place.X, place.Z) && layer.FindWay(goal, place) is { Count: < 4 } && !IsTaken(index, place) && !IsWanted(index, place)) return place;
            }
        return goal;
    }

    private static bool Arrived(in Ship ship, in ShipRoute route) => Flat(route.Goal - ship.Position).Length() is var distance &&
        (distance <= ArrivalMeters || distance <= ship.Movement.LengthMeters && ship.State.StalledTicks > 60);

    /// <summary>The farthest corner in sight. In narrow water the ship keeps to the right of the middle.</summary>
    private static Vector3 NextMark(in Ship ship, WaterLayer layer, ref ShipRoute route)
    {
        int next = route.Next;
        while (next < route.Points.Count - 1 && (Flat(route.Points[next] - ship.Position).Length() < CornerMeters || layer.IsClear(ship.Position, route.Points[next + 1]))) next++;
        route = route with { Next = next };
        Vector3 mark = route.Points[next];
        Vector2 way = Flat(mark - ship.Position);
        float distance = way.Length(), reach = MathF.Max(40, ship.Movement.LengthMeters * 2);
        if (distance <= reach) return mark;
        way /= distance;
        Vector3 ahead = ship.Position + new Vector3(way.X, 0, way.Y) * reach;
        float needed = ship.Movement.ClearanceMeters;
        if (layer.Clearance(ahead.X, ahead.Z) > needed + LaneMeters * 4) return mark;
        for (float aside = LaneMeters; aside > 2; aside /= 2)
        {
            Vector3 lane = ahead + new Vector3(way.Y, 0, -way.X) * aside;
            if (layer.Clearance(lane.X, lane.Z) >= needed + 2 && layer.IsClear(ship.Position, lane)) return lane;
        }
        return mark;
    }

    private ShipMovementState Choose(in Ship ship, int index, WaterLayer layer, Vector3 mark, in ShipRoute route, float pace, ulong tick)
    {
        ShipMovementState state = ship.State;
        ShipMovement movement = ship.Movement;
        Vector2 way = Flat(mark - ship.Position);
        float bearing = way.LengthSquared() > .01f ? MathF.Atan2(way.X, way.Y) : state.HeadingRadians;
        float off = MathF.Abs(GroundMovementState.NormalizeAngle(bearing - state.HeadingRadians));
        float rest = route.Next >= route.Points.Count - 1 ? Flat(route.Goal - ship.Position).Length() : float.PositiveInfinity;
        float wanted = MathF.Min(pace, MathF.Max(1, MathF.Sqrt(2 * movement.Acceleration * MathF.Max(0, rest - ArrivalMeters / 2))));
        // Who has waited for long lets the others pass for a while. Ships take turns, so that not all of them do it at once.
        FindNear(index, GiveWayRoomMeters);
        if (_near.Count > 0 && state.StalledTicks > GiveWayTicks && (tick + (ulong)ship.Entity.Index * 97) % GiveWayCycleTicks < GiveWayTicks) return GiveWay(ship, index, layer, true);
        FindNear(index, ThinkMeters);
        // A long ship in a narrow channel cannot turn around there. It goes astern to wider water.
        if (off > 1.8f && !CanTurn(ship, layer)) return state with { CourseRadians = GroundMovementState.NormalizeAngle(bearing + MathF.PI), CourseSpeed = -pace * SternShare };
        if (_near.Count == 0 && off < .5f && layer.IsClear(ship.Position, mark)) return state with { CourseRadians = bearing, CourseSpeed = wanted };

        float best = float.PositiveInfinity, course = state.HeadingRadians, speed = 0;
        wanted = MathF.Min(wanted, InLine(ship, layer));
        foreach (float turn in s_turns)
            foreach (float share in s_paces)
            {
                float heading = GroundMovementState.NormalizeAngle(bearing + turn);
                float cost = Cost(ship, layer, heading, wanted * share, way, wanted) + (turn < 0 ? .06f : 0) + (state.CourseSpeed < 0 ? .2f : 0) + .05f * MathF.Abs(GroundMovementState.NormalizeAngle(heading - state.CourseRadians));
                if (cost < best - .0001f) (best, course, speed) = (cost, heading, wanted * share);
            }
        float wait = Cost(ship, layer, state.HeadingRadians, 0, way, wanted);
        if (wait < best - .0001f) (best, course, speed) = (wait, state.HeadingRadians, 0);
        foreach (float turn in s_sternTurns)
        {
            float heading = GroundMovementState.NormalizeAngle(state.HeadingRadians + turn), cost = Cost(ship, layer, heading, -pace * SternShare, way, wanted) + .1f + (state.CourseSpeed < 0 ? 0 : .2f);
            if (cost < best - .0001f) (best, course, speed) = (cost, heading, -pace * SternShare);
        }
        return state with { CourseRadians = course, CourseSpeed = speed };
    }

    /// <summary>In narrow water nobody sails beside another ship on the same course. The one behind falls back.</summary>
    private float InLine(in Ship ship, WaterLayer layer)
    {
        if (layer.Clearance(ship.Position.X, ship.Position.Z) > ship.Movement.ClearanceMeters + LaneMeters * 2) return float.PositiveInfinity;
        float fastest = float.PositiveInfinity;
        Vector2 ahead = Flat(Forward(ship.State.HeadingRadians));
        foreach (int other in _near)
        {
            Ship near = _ships[other];
            if (near.State.Speed < 2 || MathF.Abs(GroundMovementState.NormalizeAngle(near.State.HeadingRadians - ship.State.HeadingRadians)) > .5f) continue;
            float along = Vector2.Dot(Flat(near.Position - ship.Position), ahead);
            if ((along > 0 || along == 0 && near.Entity.Index < ship.Entity.Index) && along < (ship.Movement.LengthMeters + near.Movement.LengthMeters) / 2 + WishedGapMeters) fastest = MathF.Min(fastest, near.State.Speed * .7f);
        }
        return fastest;
    }

    private static bool CanTurn(in Ship ship, WaterLayer layer)
    {
        float needed = ship.Movement.TurningClearanceMeters;
        if (layer.Clearance(ship.Position.X, ship.Position.Z) >= needed) return true;
        // Also if it only lies close to the shore of wide water.
        for (int step = 0; step < 8; step++)
        {
            Vector3 near = ship.Position + Forward(step * MathF.PI / 4) * (ship.Movement.LengthMeters / 2);
            if (layer.Clearance(near.X, near.Z) >= needed) return true;
        }
        return false;
    }

    /// <summary>A ship that waits stays where it is, but it moves aside when another one comes close.</summary>
    private ShipMovementState GiveWay(in Ship ship, int index, WaterLayer layer, bool pressed = false)
    {
        ShipMovementState state = ship.State;
        ShipMovementState still = state with { CourseRadians = state.HeadingRadians, CourseSpeed = 0 };
        FindNear(index, 60 + ship.Movement.LengthMeters);
        foreach (int other in _near) pressed |= _ships[other].HasOrder && GapTo(ship, other) < WishedGapMeters * 2;
        if (!pressed) return still;
        float best = Cost(ship, layer, state.HeadingRadians, 0, default, ship.Movement.MaximumSpeed), course = state.HeadingRadians, speed = 0;
        float slow = ship.Movement.MaximumSpeed * .3f;
        for (int step = 0; step < 8; step++)
        {
            float heading = GroundMovementState.NormalizeAngle(state.HeadingRadians + step * MathF.PI / 4);
            float cost = Cost(ship, layer, heading, slow, default, slow) + .1f;
            if (cost < best - .0001f) (best, course, speed) = (cost, heading, slow);
        }
        foreach (float turn in s_sternTurns)
        {
            float heading = GroundMovementState.NormalizeAngle(state.HeadingRadians + turn), cost = Cost(ship, layer, heading, -slow, default, slow) + .1f;
            if (cost < best - .0001f) (best, course, speed) = (cost, heading, -slow);
        }
        return state with { CourseRadians = course, CourseSpeed = speed };
    }

    /// <summary>Follows the ship for some seconds and counts what it would meet and how far it would come.</summary>
    private float Cost(in Ship ship, WaterLayer layer, float course, float speed, Vector2 way, float pace)
    {
        ShipMovement movement = ship.Movement;
        Vector3 position = ship.Position;
        float heading = ship.State.HeadingRadians, now = ship.State.Speed, cost = 0, worst = 0, room = GiveWayRoomMeters;
        Vector3 from = position;
        float before = way.Length(), reach = MathF.Max(MathF.Min(pace * LookAheadSeconds, before), 1), gain = way == default ? 0 : Gain(0);
        bool inside = layer.CanFloat(position.X, position.Z);
        for (float time = LookStepSeconds; time <= LookAheadSeconds; time += LookStepSeconds)
        {
            float change = movement.Acceleration * LookStepSeconds;
            now += Math.Clamp(SpeedInTurn(speed, heading, course) - now, -change * BrakeFactor, change);
            heading = Turn(heading, course, TurnRate(movement, now) * LookStepSeconds);
            position += Forward(heading) * (now * LookStepSeconds);
            float weight = 1 - time / (LookAheadSeconds + LookStepSeconds);
            if (!layer.CanFloat(position.X, position.Z))
            {
                // It can still turn or stop before a shore that is farther away.
                if (inside)
                {
                    if (time <= MathF.Abs(now) / (movement.Acceleration * BrakeFactor) + LookStepSeconds) cost += 6 * weight * weight;
                    break;
                }
            }
            else inside = true;
            // Close to the shore it has no room to turn.
            float shore = layer.Clearance(position.X, position.Z);
            if (shore < movement.ClearanceMeters) cost += .08f * weight;
            if (time + LookStepSeconds > LookAheadSeconds) room = MathF.Min(room, shore);
            if (way != default) gain = MathF.Max(gain, Gain(time));
            foreach (int other in _near)
            {
                Ship near = _ships[other];
                float gap = Gap(movement, position, heading, near.Movement, near.Position + near.State.Velocity * time, near.State.HeadingRadians);
                if (time + LookStepSeconds > LookAheadSeconds) room = MathF.Min(room, gap);
                if (gap < WishedGapMeters) worst = MathF.Max(worst, gap < HullGapMeters * 2 ? .5f + 6 * weight : (1 - gap / WishedGapMeters) * weight);
            }
        }
        cost += worst;
        // Who gives way looks for room.
        return way == default ? cost - MathF.Min(room, GiveWayRoomMeters) / GiveWayRoomMeters : cost + 1 - gain;

        // How much nearer it comes to the mark until then, and how far it still has to turn.
        float Gain(float time)
        {
            Vector2 left = way - Flat(position - from);
            float off = left.LengthSquared() > 1 ? MathF.Abs(GroundMovementState.NormalizeAngle(MathF.Atan2(left.X, left.Y) - heading)) : 0;
            return (before - left.Length()) / reach - .15f * off - .01f * time;
        }
    }

    /// <summary>Makes the step, or as much of it as keeps the hull away from others and the ship on its water.</summary>
    private (Vector3 Position, float Heading, float Speed) Step(in Ship ship, int index, WaterLayer layer, float heading, float speed, float seconds)
    {
        FindNear(index, 0);
        Vector3 ahead = ship.Position + Forward(heading) * (speed * seconds), straight = ship.Position + Forward(ship.State.HeadingRadians) * (speed * seconds);
        if (Fits(ship, layer, ahead, heading)) return (ahead, heading, speed);
        if (Fits(ship, layer, straight, ship.State.HeadingRadians)) return (straight, ship.State.HeadingRadians, speed);
        // It slides along a shore that it touches at a flat angle.
        Vector3 aside = new Vector3(MathF.Cos(heading), 0, -MathF.Sin(heading)) * (speed * seconds);
        foreach (float share in s_slides)
            if (Fits(ship, layer, ahead + aside * share, heading)) return (ahead + aside * share, heading, speed);
        return (ship.Position, Fits(ship, layer, ship.Position, heading) ? heading : ship.State.HeadingRadians, 0);
    }

    private bool Fits(in Ship ship, WaterLayer layer, Vector3 position, float heading)
    {
        // Who is outside of its water, for example below a bridge that fell, may still leave.
        if (!layer.CanFloat(position.X, position.Z) && layer.CanFloat(ship.Position.X, ship.Position.Z)) return false;
        foreach (int other in _near)
        {
            Ship near = _ships[other];
            float gap = Gap(ship.Movement, position, heading, near.Movement, near.Position, near.State.HeadingRadians);
            if (gap < HullGapMeters && gap < GapTo(ship, other)) return false;
        }
        return true;
    }

    /// <summary>Ships whose hulls could be closer than <paramref name="gap"/>.</summary>
    private void FindNear(int index, float gap)
    {
        _near.Clear();
        Ship ship = _ships[index];
        for (int other = 0; other < _ships.Count; other++)
        {
            if (other == index) continue;
            float reach = gap + (ship.Movement.LengthMeters + _ships[other].Movement.LengthMeters) / 2 + 2;
            if (Flat(_ships[other].Position - ship.Position).LengthSquared() < reach * reach) _near.Add(other);
        }
    }

    private float GapTo(in Ship ship, int other) =>
        Gap(ship.Movement, ship.Position, ship.State.HeadingRadians, _ships[other].Movement, _ships[other].Position, _ships[other].State.HeadingRadians);

    /// <summary>Water between two hulls. Each hull is a line along its keel with round sides. Negative when they overlap.</summary>
    public static float Gap(in ShipMovement a, Vector3 placeA, float headingA, in ShipMovement b, Vector3 placeB, float headingB)
    {
        float beams = (a.BeamMeters + b.BeamMeters) / 2, halfA = (a.LengthMeters - a.BeamMeters) / 2, halfB = (b.LengthMeters - b.BeamMeters) / 2;
        Vector2 between = Flat(placeB - placeA);
        float distance = between.Length();
        if (distance > halfA + halfB + beams + WishedGapMeters * 2) return distance - halfA - halfB - beams;
        Vector2 alongA = new(MathF.Sin(headingA), MathF.Cos(headingA)), alongB = new(MathF.Sin(headingB), MathF.Cos(headingB));
        float cross = alongA.X * alongB.Y - alongA.Y * alongB.X;
        if (MathF.Abs(cross) > .0001f)
        {
            float atA = (between.X * alongB.Y - between.Y * alongB.X) / cross, atB = (between.X * alongA.Y - between.Y * alongA.X) / cross;
            if (MathF.Abs(atA) <= halfA && MathF.Abs(atB) <= halfB) return -beams;
        }
        float nearest = MathF.Min(
            MathF.Min(ToLine(between + alongB * halfB, alongA, halfA), ToLine(between - alongB * halfB, alongA, halfA)),
            MathF.Min(ToLine(alongA * halfA - between, alongB, halfB), ToLine(-alongA * halfA - between, alongB, halfB)));
        return nearest - beams;

        static float ToLine(Vector2 point, Vector2 along, float half) => (point - along * Math.Clamp(Vector2.Dot(point, along), -half, half)).Length();
    }

    /// <summary>It slows down for a turn instead of sailing a wide circle.</summary>
    private static float SpeedInTurn(float speed, float heading, float course) =>
        speed <= 0 ? speed : speed * MathF.Max(.2f, MathF.Cos(MathF.Min(MathF.Abs(GroundMovementState.NormalizeAngle(course - heading)), MathF.PI / 2)));

    private static float TurnRate(in ShipMovement movement, float speed) =>
        movement.TurnRateRadiansPerSecond * Math.Clamp(MathF.Abs(speed) / (movement.MaximumSpeed * FullTurnSpeedShare), SlowTurnShare, 1);

    private static float Turn(float heading, float wanted, float limit) =>
        GroundMovementState.NormalizeAngle(heading + Math.Clamp(GroundMovementState.NormalizeAngle(wanted - heading), -limit, limit));

    private static Vector3 Forward(float heading) => new(MathF.Sin(heading), 0, MathF.Cos(heading));

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    private readonly record struct Ship(EntityId Entity, ShipMovement Movement, ShipMovementState State, Vector3 Position, bool HasOrder, Vector3? Goal);
}
