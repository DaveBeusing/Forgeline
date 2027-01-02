using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>One place of a river. Depth is measured in the middle, where the water is deepest.</summary>
public readonly record struct WaterPoint(Vector2 Position, float WidthMeters, float DepthMeters);

/// <summary>
/// A river from the south to the north border of a map. It only changes the picture: blockers and crossings alone decide
/// where units can go. The height of the water and its flow follow from the ground.
/// </summary>
public sealed record WaterCourse(string Key, WaterPoint[] Points, Vector3 Color)
{
    /// <summary>The height of the water of a real river, whose bed is part of the ground. Null where the picture cuts the bed.</summary>
    public float? LevelMeters { get; init; }

    /// <summary>Speed of a real river in meters per second, positive toward the north border.</summary>
    public float Flow { get; init; }

    /// <summary>The waters of a place without a river from border to border. The course then only names them, and nothing runs along it.</summary>
    internal bool IsStill { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Key);
        ArgumentNullException.ThrowIfNull(Points);
        if (Points.Length < 2) throw new InvalidOperationException($"River '{Key}' needs at least two points.");
        for (int i = 0; i < Points.Length; i++)
        {
            WaterPoint point = Points[i];
            if (!float.IsFinite(point.Position.X) || !float.IsFinite(point.Position.Y) || !float.IsFinite(point.WidthMeters) || !float.IsFinite(point.DepthMeters) ||
                point.WidthMeters is < 4 or > 2_000 || point.DepthMeters is <= 0 or > 20)
                throw new InvalidOperationException($"River '{Key}' has an invalid point {i}.");
            if (i > 0 && point.Position.Y <= Points[i - 1].Position.Y)
                throw new InvalidOperationException($"The points of river '{Key}' must run from south to north.");
        }
        if (Vector3.Min(Color, Vector3.Zero) != Vector3.Zero || Vector3.Max(Color, Vector3.One) != Vector3.One)
            throw new InvalidOperationException($"River '{Key}' has an invalid color.");
    }

    /// <summary>Middle, width and depth of the river at one line across the map.</summary>
    internal WaterPoint At(float z)
    {
        int next = 0;
        for (int end = Points.Length; next < end;)
        {
            int half = (next + end) / 2;
            if (Points[half].Position.Y < z) next = half + 1; else end = half;
        }
        if (next == 0 || next == Points.Length)
        {
            WaterPoint end = Points[next == 0 ? 0 : ^1];
            return end with { Position = new(end.Position.X, z) };
        }
        WaterPoint from = Points[next - 1], to = Points[next];
        float share = (z - from.Position.Y) / (to.Position.Y - from.Position.Y);
        share = share * share * (3 - 2 * share);
        return new(new(float.Lerp(from.Position.X, to.Position.X, share), z),
            float.Lerp(from.WidthMeters, to.WidthMeters, share), float.Lerp(from.DepthMeters, to.DepthMeters, share));
    }
}

/// <summary>The rivers of generated and authored maps. Those of the authored maps fill the blocked divide and run through both crossings.</summary>
public static class AuthoredWater
{
    private const float GorgeWidth = 56, GorgeDepth = 3.2f, BridgeWidth = 30, BridgeDepth = .3f, FordWidth = 48, FordDepth = .4f;
    private static readonly Vector3 RiverColor = new(.040f, .092f, .080f);

    private static readonly Vector3 SeaColor = new(.022f, .074f, .094f);

    /// <summary>Every river of a map, or none.</summary>
    public static IEnumerable<WaterCourse> All(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Rivers.Count > 0)
            return map.Rivers.Select(river => new WaterCourse(river.Key, [.. river.Points.Select(p => new WaterPoint(new(p.X, p.Z), p.WidthMeters, p.DepthMeters))], RiverColor) { LevelMeters = river.LevelMeters, Flow = river.Flow });
        if (map.Waters.Count > 0)
        {
            float middle = map.Metadata.WidthMeters / 2;
            return [new("waters", [new(new(middle, 0), 4, 1), new(new(middle, map.Metadata.HeightMeters), 4, 1)], map.Coast is null ? RiverColor : SeaColor) { LevelMeters = map.Waters[0].LevelMeters, IsStill = true }];
        }
        return Find(map) is { } course ? [course] : [];
    }

    public static WaterCourse? Find(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.TerrainVisual.ProfileId switch
        {
            "central_divide.production" => new("central_divide.river",
            [
                Gorge(1_536, 0), Gorge(1_529, 260), Gorge(1_543, 560), Gorge(1_536, 790), Bridge(1_536, 836), Bridge(1_536, 1_004),
                Gorge(1_536, 1_050), Gorge(1_528, 1_320), Gorge(1_543, 1_620), Gorge(1_532, 1_900), Gorge(1_536, 2_050),
                Ford(1_536, 2_096), Ford(1_536, 2_304), Gorge(1_536, 2_350), Gorge(1_544, 2_640), Gorge(1_530, 2_900), Gorge(1_536, 3_072)
            ], RiverColor),
            "split_basin.production" => new("split_basin.river",
            [
                Gorge(1_024, 0), Gorge(1_031, 300), Gorge(1_018, 600), Gorge(1_024, 830), Bridge(1_024, 876), Bridge(1_024, 1_172),
                Gorge(1_024, 1_218), Gorge(1_029, 1_350), Gorge(1_024, 1_470), Ford(1_024, 1_516), Ford(1_024, 1_812), Gorge(1_024, 1_858), Gorge(1_020, 2_048)
            ], RiverColor),
            _ => null
        };
    }

    private static WaterPoint Gorge(float x, float z) => new(new(x, z), GorgeWidth, GorgeDepth);
    private static WaterPoint Bridge(float x, float z) => new(new(x, z), BridgeWidth, BridgeDepth);
    private static WaterPoint Ford(float x, float z) => new(new(x, z), FordWidth, FordDepth);
}
