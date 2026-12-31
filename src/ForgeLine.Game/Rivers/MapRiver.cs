using System.Numerics;
using System.Text.Json.Serialization;

namespace ForgeLine.Game;

/// <summary>One place in the middle of a river, with the depth of the water there.</summary>
public readonly record struct RiverPoint(float X, float Z, float WidthMeters, float DepthMeters);

/// <summary>
/// A river of a generated map, from the north to the south border. Its blockers are part of the static navigation
/// obstacles and its bridges and fords are crossings, so the simulation needs nothing else. The picture follows the points.
/// </summary>
public sealed class MapRiver
{
    public MapRiver(string key, IReadOnlyList<RiverPoint> points, float? levelMeters = null, float flow = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 2) throw new ArgumentException("A river needs at least two points.", nameof(points));
        for (int i = 1; i < points.Count; i++)
            if (!(points[i].Z > points[i - 1].Z)) throw new ArgumentException("The points of a river run from north to south.", nameof(points));
        if (levelMeters is { } level && !float.IsFinite(level) || !float.IsFinite(flow)) throw new ArgumentOutOfRangeException(nameof(levelMeters));
        Key = key;
        LevelMeters = levelMeters;
        Flow = flow;
        Points = Array.AsReadOnly(points.ToArray());
    }

    public string Key { get; }
    public IReadOnlyList<RiverPoint> Points { get; }

    /// <summary>
    /// The height of the water of a real river. Its bed is part of the ground, and bridges cross high above it. Null for generated rivers,
    /// whose picture cuts the bed into the ground.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? LevelMeters { get; }

    /// <summary>Speed of a real river in meters per second, positive toward the south border.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Flow { get; }

    /// <summary>Middle, width and depth at one line across the map.</summary>
    public RiverPoint At(float z)
    {
        int low = 0, high = Points.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (Points[middle].Z < z) low = middle + 1; else high = middle;
        }
        if (low == 0 || low == Points.Count) return Points[low == 0 ? 0 : ^1] with { Z = z };
        RiverPoint from = Points[low - 1], to = Points[low];
        float share = (z - from.Z) / (to.Z - from.Z);
        share = share * share * (3 - 2 * share);
        return new(float.Lerp(from.X, to.X, share), z, float.Lerp(from.WidthMeters, to.WidthMeters, share), float.Lerp(from.DepthMeters, to.DepthMeters, share));
    }
}
