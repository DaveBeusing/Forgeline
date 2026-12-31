using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>
/// The places on an airfield. X goes across the runway, Z along it. Everybody lands and starts in the same direction and
/// rolls back on one taxiway, so nobody meets another aircraft head-on.
/// </summary>
public static class AirfieldGeometry
{
    public const float WidthMeters = 72;
    public const float LengthMeters = 224;
    public const float RunwayMeters = 220;
    public const float RunwayWidthMeters = 24;
    public const int Stands = 4;

    /// <summary>Middle of the runway, of the taxiway and of the stands.</summary>
    public const float RunwayX = -22, TaxiwayX = 0, StandX = 22;

    /// <summary>Where aircraft turn onto the runway and leave it again.</summary>
    public const float TurnZ = 100;

    /// <summary>The turn begins and ends this far along the runway.</summary>
    public const float TurnMeters = 12;

    /// <summary>Height of the runway above the ground.</summary>
    public const float DeckMeters = 0.3f;

    /// <summary>Straight flight before the runway, and height at its beginning.</summary>
    public const float FinalMeters = 300, GlideRatio = 0.13f;

    private const float CornerMeters = 11;

    public static float StandZ(int stand) => 63 - 42 * stand;

    /// <summary>The way from the end of the runway to a stand.</summary>
    public static readonly TaxiRoute[] In = [.. Enumerable.Range(0, Stands).Select(static stand =>
        new TaxiRoute(CornerMeters, new(RunwayX, TurnZ - TurnMeters), new(RunwayX, TurnZ), new(TaxiwayX, TurnZ), new(TaxiwayX, StandZ(stand)), new(StandX, StandZ(stand))))];

    /// <summary>The way from a stand to the beginning of the runway.</summary>
    public static readonly TaxiRoute[] Out = [.. Enumerable.Range(0, Stands).Select(static stand =>
        new TaxiRoute(CornerMeters, new(StandX, StandZ(stand)), new(TaxiwayX, StandZ(stand)), new(TaxiwayX, -TurnZ), new(RunwayX, -TurnZ), new(RunwayX, -TurnZ + TurnMeters)))];

    /// <summary>A place on the field in the world. A reversed field is used in the other direction.</summary>
    public static Vector3 ToWorld(in WorldTransform field, bool reversed, Vector2 place, float height)
    {
        Vector3 offset = Vector3.Transform(new Vector3(place.X, 0, reversed ? -place.Y : place.Y), field.Rotation);
        return new(field.Position.X + offset.X, height, field.Position.Z + offset.Z);
    }

    public static Vector2 ToField(in WorldTransform field, bool reversed, Vector3 place)
    {
        Vector3 offset = Vector3.Transform(place - field.Position, Quaternion.Inverse(field.Rotation));
        return new(offset.X, reversed ? -offset.Z : offset.Z);
    }

    /// <summary>The direction of a vector on the field, as the heading of an aircraft.</summary>
    public static float Heading(in WorldTransform field, bool reversed, Vector2 direction)
    {
        Vector3 way = Vector3.Transform(new Vector3(direction.X, 0, reversed ? -direction.Y : direction.Y), field.Rotation);
        return MathF.Atan2(way.X, way.Z);
    }
}

/// <summary>A way on the ground with round corners.</summary>
public sealed class TaxiRoute
{
    private readonly Vector2[] _points;
    private readonly float _corner;

    internal TaxiRoute(float corner, params Vector2[] points)
    {
        (_corner, _points) = (corner, points);
        float length = 0;
        for (int index = 1; index < points.Length; index++)
        {
            length += Vector2.Distance(points[index - 1], points[index]);
            if (index < points.Length - 1) length -= CornerOf(index) * (2 - MathF.PI / 2);
        }

        Length = length;
    }

    public float Length { get; }

    private float CornerOf(int index) => MathF.Min(_corner, MathF.Min(Vector2.Distance(_points[index - 1], _points[index]), Vector2.Distance(_points[index], _points[index + 1])) / 2);

    /// <summary>The place after a distance, and the direction there.</summary>
    public (Vector2 Place, Vector2 Direction) At(float distance)
    {
        float before = 0;
        for (int index = 1; ; index++)
        {
            Vector2 from = _points[index - 1], to = _points[index], way = Vector2.Normalize(to - from);
            float after = index < _points.Length - 1 ? CornerOf(index) : 0, straight = Vector2.Distance(from, to) - before - after;
            if (distance <= straight || index == _points.Length - 1) return (from + way * (before + MathF.Min(MathF.Max(distance, 0), straight)), way);
            distance -= straight;
            float arc = after * MathF.PI / 2;
            Vector2 next = Vector2.Normalize(_points[index + 1] - to);
            if (distance <= arc)
            {
                (float sine, float cosine) = MathF.SinCos(distance / after);
                return (to - way * after + next * after - next * (after * cosine) + way * (after * sine), way * cosine + next * sine);
            }

            distance -= arc;
            before = after;
        }
    }
}

/// <summary>
/// The shortest flight from one place and heading to another one: a turn, a straight line and another turn.
/// Angles are headings, so zero is north (+Z) and a quarter turn to the right is east (+X).
/// </summary>
/// <param name="First">Angle of the first turn. Positive to the right.</param>
/// <param name="Last">Angle of the second turn.</param>
public readonly record struct TurnPath(Vector2 Start, float Heading, float Radius, float First, float Straight, float Last)
{
    /// <summary>A straight line after the second turn.</summary>
    public float Final { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public float Length => (MathF.Abs(First) + MathF.Abs(Last)) * Radius + Straight + Final;

    public (Vector2 Place, float Heading) At(float distance)
    {
        Vector2 place = Start;
        float heading = Heading, turn = MathF.Abs(First) * Radius;
        (place, heading) = Turn(place, heading, First, MathF.Min(distance, turn));
        distance -= turn;
        if (distance <= 0) return (place, heading);
        place += Way(heading) * MathF.Min(distance, Straight);
        distance -= Straight;
        if (distance <= 0) return (place, heading);
        turn = MathF.Abs(Last) * Radius;
        (place, heading) = Turn(place, heading, Last, MathF.Min(distance, turn));
        return (place + Way(heading) * MathF.Max(0, distance - turn), heading);
    }

    /// <summary>All paths with two turns, the shortest one first.</summary>
    public static TurnPath[] Between(Vector2 start, float heading, Vector2 goal, float goalHeading, float radius)
    {
        var paths = new List<TurnPath>(4);
        foreach (int first in (ReadOnlySpan<int>)[1, -1])
            foreach (int last in (ReadOnlySpan<int>)[1, -1])
            {
                Vector2 from = start + Right(heading) * (radius * first), to = goal + Right(goalHeading) * (radius * last), way = to - from;
                float distance = way.Length(), course = MathF.Atan2(way.X, way.Y), straight = distance;
                if (first != last)
                {
                    // The straight line crosses between the two circles.
                    if (distance < 2 * radius) continue;
                    straight = MathF.Sqrt(distance * distance - 4 * radius * radius);
                    course += first * MathF.Asin(2 * radius / distance);
                }

                float one = Angle(course - heading, first), two = Angle(goalHeading - course, last);
                paths.Add(new(start, heading, radius, one * first, straight, two * last));
            }

        paths.Sort(static (left, right) => left.Length.CompareTo(right.Length));
        return [.. paths];

        static float Angle(float turn, int side)
        {
            float angle = turn * side % MathF.Tau;
            if (angle < 0) angle += MathF.Tau;
            // Almost a full circle is only a rounding error.
            return angle > MathF.Tau - 1e-3f ? 0 : angle;
        }
    }

    private (Vector2, float) Turn(Vector2 place, float heading, float angle, float distance)
    {
        if (angle == 0 || distance <= 0) return (place, heading);
        int side = MathF.Sign(angle);
        Vector2 center = place + Right(heading) * (Radius * side);
        float after = heading + side * distance / Radius;
        return (center - Right(after) * (Radius * side), GroundMovementState.NormalizeAngle(after));
    }

    private static Vector2 Way(float heading) => new(MathF.Sin(heading), MathF.Cos(heading));

    private static Vector2 Right(float heading) => new(MathF.Cos(heading), -MathF.Sin(heading));
}
