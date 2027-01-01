using System.Numerics;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What a flight of aircraft does.</summary>
public enum FlightOrderKind : byte
{
    None = 0,

    /// <summary>It attacks a target or a place once. The crew chooses the direction.</summary>
    Strike = 1,

    /// <summary>It attacks once along a line that the player chose.</summary>
    AttackRun = 2,

    /// <summary>It stays over an area until the fuel runs low.</summary>
    Patrol = 3,

    /// <summary>It stays with another unit.</summary>
    Escort = 4,

    /// <summary>Fighters hunt one target in the air. A strike against it becomes this, the player never orders it.</summary>
    Intercept = 5
}

/// <summary>An enemy on the ground that can hit aircraft.</summary>
public readonly record struct FlightThreat(Vector3 Position, float Range);

/// <summary>An aircraft at the moment from which it can fly to its target.</summary>
/// <param name="Seconds">How long it needs until then.</param>
/// <param name="Speed">The speed it plans with. It can fly faster to make up for lost time.</param>
/// <param name="TurnRadius">Radius of its turns at the highest speed.</param>
public readonly record struct FlightStart(Vector2 Place, float Heading, float Seconds, float Speed, float TurnRadius);

/// <summary>The way of one aircraft to the attack and past the target.</summary>
/// <param name="Attack">Metres on the path until it is over the target.</param>
/// <param name="Inside">The whole way stays on the map.</param>
/// <param name="Exposed">Metres of it in the reach of known air defence.</param>
public readonly record struct FlightWay(TurnPath Path, float Attack, bool Inside, float Exposed);

/// <param name="Heading">Direction of the attack.</param>
/// <param name="Order">The aircraft in the order in which they attack.</param>
/// <param name="Seconds">Time until the first one is over the target.</param>
public readonly record struct FlightPlan(float Heading, int[] Order, FlightWay[] Ways, float Seconds, float Exposed);

/// <summary>
/// Plans the way of a flight. The simulation and the preview use the same rules, so the preview shows what will happen.
/// </summary>
public static class FlightPlanner
{
    /// <summary>More aircraft than this fly in several flights.</summary>
    public const int MaximumAircraft = 4;

    /// <summary>Time between two aircraft over the target.</summary>
    public const float IntervalSeconds = 2.5f;

    /// <summary>The planned part of the highest speed. The rest makes up for lost time.</summary>
    public const float PlannedPace = 0.85f;

    /// <summary>Straight flight before the target and behind it.</summary>
    public const float RunInSeconds = 5, RunOutSeconds = 3;

    /// <summary>Turns are planned wider than the tightest one, so that an aircraft can stay on its way.</summary>
    public const float TurnReserve = 1.1f;

    public const float PatrolMeters = 400, EscortMeters = 220;

    /// <summary>No way comes closer to the border than this.</summary>
    public const float BorderMeters = 20;

    private const int Directions = 16;
    private const float StepMeters = 25, ExposedCost = 4, OutsideCost = 1e6f;

    public static FlightStart Start(in AirMovement movement, float fastest, Vector3 place, float heading, float seconds) =>
        new(new(place.X, place.Z), heading, seconds, MathF.Max(fastest * PlannedPace, movement.MinimumSpeed), fastest / movement.TurnRateRadiansPerSecond * TurnReserve);

    /// <summary>The best plan for an attack. Without a heading it looks for a short way that keeps away from known air defence.</summary>
    public static FlightPlan Attack(ReadOnlySpan<FlightStart> starts, Vector2 target, float? heading, in AxisAlignedBounds map, ReadOnlySpan<FlightThreat> threats)
    {
        if (heading is { } wanted) return Along(starts, target, wanted, map, threats, out _);
        FlightPlan best = default;
        float least = float.PositiveInfinity;
        for (int index = 0; index < Directions; index++)
        {
            FlightPlan plan = Along(starts, target, GroundMovementState.NormalizeAngle(index * MathF.Tau / Directions), map, threats, out float cost);
            if (cost < least) (best, least) = (plan, cost);
        }

        return best;
    }

    private static FlightPlan Along(ReadOnlySpan<FlightStart> starts, Vector2 target, float heading, in AxisAlignedBounds map, ReadOnlySpan<FlightThreat> threats, out float cost)
    {
        var ways = new FlightWay[starts.Length];
        var times = new float[starts.Length];
        cost = 0;
        float exposed = 0;
        for (int index = 0; index < starts.Length; index++)
        {
            FlightWay way = ways[index] = Way(starts[index], target, heading, map, threats);
            times[index] = starts[index].Seconds + way.Attack / starts[index].Speed;
            exposed += way.Exposed;
            cost += way.Path.Length + way.Exposed * ExposedCost + (way.Inside ? 0 : OutsideCost);
        }

        int[] order = [.. Enumerable.Range(0, starts.Length)];
        Array.Sort(order, (left, right) => times[left] != times[right] ? times[left].CompareTo(times[right]) : left.CompareTo(right));
        float first = 0;
        for (int slot = 0; slot < order.Length; slot++) first = MathF.Max(first, times[order[slot]] - slot * IntervalSeconds);
        return new(heading, order, ways, first, exposed);
    }

    /// <summary>The way over a target in a direction. It stays on the map when that is possible.</summary>
    /// <param name="left">Seconds until it has to be there. Whoever is early flies full circles first.</param>
    public static FlightWay Way(in FlightStart start, Vector2 target, float heading, in AxisAlignedBounds map, ReadOnlySpan<FlightThreat> threats, float left = 0)
    {
        Vector2 ahead = new(MathF.Sin(heading), MathF.Cos(heading));
        float before = start.Speed * RunInSeconds, after = Room(target, ahead, start.Speed * RunOutSeconds, map);
        FlightWay best = default;
        float least = float.PositiveInfinity;
        foreach (TurnPath candidate in TurnPath.Between(start.Place, start.Heading, target - ahead * before, heading, start.TurnRadius))
        {
            TurnPath path = candidate with { Final = before + after };
            // Without the waiting time, so that it takes the way that the player saw.
            float circle = MathF.Tau * start.TurnRadius, early = left * start.Speed - (path.Length - after), direct = path.Length;
            // The speed makes up for what is less than half a circle.
            if (early > circle * 0.5f) path = path with { First = path.First + (path.First < 0 ? -MathF.Tau : MathF.Tau) * MathF.Round(early / circle) };
            (bool inside, float exposed) = Check(path, map, threats);
            float cost = direct + exposed * ExposedCost + (inside ? 0 : OutsideCost);
            if (cost < least) (best, least) = (new(path, path.Length - after, inside, exposed), cost);
        }

        return best;
    }

    private static float Room(Vector2 from, Vector2 ahead, float wanted, in AxisAlignedBounds map)
    {
        while (wanted > 0 && !IsInside(from + ahead * wanted, map)) wanted -= StepMeters;
        return MathF.Max(wanted, 0);
    }

    private static (bool Inside, float Exposed) Check(in TurnPath path, in AxisAlignedBounds map, ReadOnlySpan<FlightThreat> threats)
    {
        bool inside = true;
        float exposed = 0, length = path.Length;
        // The start may be next to the border, because aircraft take off there.
        for (float way = StepMeters; way < length; way += StepMeters)
        {
            Vector2 place = path.At(way).Place;
            inside &= IsInside(place, map);
            foreach (FlightThreat threat in threats)
            {
                if (Vector2.DistanceSquared(place, new(threat.Position.X, threat.Position.Z)) > threat.Range * threat.Range) continue;
                exposed += StepMeters;
                break;
            }
        }

        return (inside, exposed);
    }

    public static bool IsInside(Vector2 place, in AxisAlignedBounds map) =>
        place.X >= map.Minimum.X + BorderMeters && place.X <= map.Maximum.X - BorderMeters && place.Y >= map.Minimum.Z + BorderMeters && place.Y <= map.Maximum.Z - BorderMeters;

    /// <summary>A place that leaves room for a circle around it.</summary>
    public static Vector2 KeepRoom(Vector2 place, float radius, in AxisAlignedBounds map) => new(
        Inside(place.X, map.Minimum.X, map.Maximum.X, radius + BorderMeters), Inside(place.Y, map.Minimum.Z, map.Maximum.Z, radius + BorderMeters));

    /// <summary>Radius of the circle on which aircraft stay over a place.</summary>
    public static float OrbitMeters(in AirMovement movement, FlightOrderKind kind) =>
        MathF.Max(kind == FlightOrderKind.Escort ? EscortMeters : PatrolMeters, movement.TurningRadiusMeters * 1.3f);

    /// <summary>Seconds from now until each aircraft on the ground flies, when they use one runway after the other.</summary>
    /// <param name="taxi">Seconds that each needs to the runway, sorted so that the nearest one comes first.</param>
    /// <param name="free">Seconds until the runway is free.</param>
    public static float[] TakeOffSeconds(ReadOnlySpan<float> taxi, float free, in AirMovement movement)
    {
        var seconds = new float[taxi.Length];
        for (int index = 0; index < taxi.Length; index++)
            seconds[index] = free = MathF.Max(taxi[index], free > 0 ? free + AirfieldSystem.LineUpSeconds : 0) + AirfieldSystem.StartSeconds(movement);

        return seconds;
    }

    private static float Inside(float value, float least, float most, float margin) =>
        most - least <= 2 * margin ? (least + most) * 0.5f : Math.Clamp(value, least + margin, most - margin);
}
