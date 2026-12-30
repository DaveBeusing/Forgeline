using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>How much cover the ground of one player offers. A point belongs to the player whose start is closer.</summary>
/// <param name="CoverDistanceMeters">Average way from a point to the nearest cover, at most 200 m.</param>
/// <param name="OpenShare">Share of the ground with no cover within 40 m.</param>
/// <param name="SightMeters">Average distance that a standing soldier sees, at most 600 m.</param>
public sealed record MapCompositionSide(ulong Player, double CoverDistanceMeters, double OpenShare, double SightMeters);

/// <summary>One side of a stronghold and the largest step between two pieces of cover on the best way to it.</summary>
/// <param name="ReservedShare">Share of the ground on this side where nothing can stand: bases, sites, deposits, crossings, obstacles of the map and steep slopes.</param>
public sealed record MapApproach(string Place, float X, float Z, string Side, float? LargestGapMeters, double ReservedShare)
{
    /// <summary>Nothing may stand on most of this side, so no covered way can lead over it.</summary>
    public bool IsReserved => ReservedShare > .4;
}

public sealed record MapCompositionReport(IReadOnlyList<MapCompositionSide> Sides, IReadOnlyList<MapApproach> Approaches,
    int Landmarks, double LandmarkDistanceMeters, int CoverSpots)
{
    /// <summary>The largest difference between the two sides in cover, open ground or sight, as a share of the larger value.</summary>
    public double LargestDifference => Sides.Count != 2 ? 0 : new[]
    {
        Difference(Sides[0].CoverDistanceMeters, Sides[1].CoverDistanceMeters),
        Difference(Sides[0].OpenShare, Sides[1].OpenShare),
        Difference(Sides[0].SightMeters, Sides[1].SightMeters)
    }.Max();

    /// <summary>Share of the sides with a covered way among those where cover may stand.</summary>
    public double CoveredApproachShare => Approaches.Count(a => !a.IsReserved) is > 0 and var count ?
        Approaches.Count(a => !a.IsReserved && a.LargestGapMeters <= MapComposition.LargestGapMeters) / (double)count : 1;

    private static double Difference(double a, double b) => Math.Max(a, b) is > 0 and var larger ? Math.Abs(a - b) / larger : 0;
}

/// <summary>Measures cover, open ground, lines of sight and landmarks of a map. Offline only, no match uses it.</summary>
public static class MapComposition
{
    /// <summary>A covered way never leaves a squad without cover for longer than this.</summary>
    public const float LargestGapMeters = 40;
    private const float SampleMeters = 32, LongestCoverWay = 200, LongestSight = 600, ApproachMeters = 160, EdgeMeters = 24;
    private const int Directions = 8, LandmarkHeight = 14_000;
    /// <summary>In the order of the quarter turns that the generator uses.</summary>
    internal static readonly string[] SideNames = ["south", "east", "north", "west"];

    internal static bool GivesCover(in SettlementObject item) => DerivedCover.TryKind(SettlementCatalog.Models[item.Model], out _);

    internal static bool IsLandmark(in SettlementObject item) => SettlementCatalog.Models[item.Model] is
        { Role: SettlementRole.Building, Height: >= LandmarkHeight, Name: "church" or "water_tower" or "smokestack" or "silo" or "desert_dome" or "desert_water_tower" };

    public static MapCompositionReport Measure(BattlefieldDefinition map, ITerrainQuery terrain, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        var houses = new SettlementBuildingState(map);
        var solid = new SolidObstacleSet();
        solid.SetFixed(SolidObstacles.OfMap(map, terrain, houses));
        var spots = new PointGrid(DerivedCover.OfMap(map, terrain, houses, solid).Select(s => new Vector2(s.Position.X, s.Position.Z)));
        Vector2[] landmarks = [.. map.Settlement.Objects.Where(o => IsLandmark(o)).Select(o => new Vector2(o.X, o.Z) * .001f)];
        var starts = map.Starts.OrderBy(s => s.Player.Value).ToArray();
        var sums = new (int Count, double Distance, int Open, double Sight)[starts.Length];
        double landmark = 0;
        int samples = 0;
        for (float z = SampleMeters / 2; z < map.Metadata.HeightMeters; z += SampleMeters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (float x = SampleMeters / 2; x < map.Metadata.WidthMeters; x += SampleMeters)
            {
                var point = new Vector2(x, z);
                if (!terrain.TrySampleHeight(x, z, out float ground) || solid.TryRoof(x, z, out _)) continue;
                int side = Enumerable.Range(0, starts.Length).MinBy(i => Vector2.DistanceSquared(point, new(starts[i].Position.X, starts[i].Position.Z)));
                float distance = spots.Nearest(point, LongestCoverWay);
                ref var sum = ref sums[side];
                sum.Count++;
                sum.Distance += distance;
                if (distance > LargestGapMeters) sum.Open++;
                // Every fourth point is enough for the lines of sight, which cost the most.
                sum.Sight += (int)(x / SampleMeters) % 2 == 0 && (int)(z / SampleMeters) % 2 == 0 ? Sight(new(x, ground + SolidObstacleSet.AimHeightMeters, z), terrain, solid) * 4 : 0;
                landmark += landmarks.Length == 0 ? float.NaN : landmarks.Min(l => Vector2.Distance(l, point));
                samples++;
            }
        }
        return new([.. starts.Select((s, i) => new MapCompositionSide(s.Player.Value, Round(sums[i].Distance / Math.Max(1, sums[i].Count)),
                Math.Round(sums[i].Open / (double)Math.Max(1, sums[i].Count), 4), Round(sums[i].Sight / Math.Max(1, sums[i].Count))))],
            Approaches(map, map.Settlement.Places, spots, terrain), landmarks.Length, landmarks.Length == 0 ? double.PositiveInfinity : Round(landmark / Math.Max(1, samples)), spots.Count);

        static double Round(double value) => Math.Round(value, 1);
    }

    /// <summary>The sides of all places that still have no covered way, while a map is made.</summary>
    internal static MapApproach[] FindUncovered(BattlefieldDefinition map, IReadOnlyList<SettlementObject> objects, IEnumerable<SettlementPlace> places, ITerrainQuery terrain)
    {
        var spots = Enumerable.Range(0, objects.Count).Where(i => GivesCover(objects[i])).SelectMany(i =>
        {
            DerivedCover.TryKind(SettlementCatalog.Models[objects[i].Model], out CoverKind kind);
            return DerivedCover.Of(objects, i, kind, terrain, null, null).Select(s => new Vector2(s.Position.X, s.Position.Z));
        });
        return [.. Approaches(map, places, new(spots), terrain).Where(a => !a.IsReserved && !(a.LargestGapMeters <= LargestGapMeters - 2))];
    }

    /// <summary>The average length of eight lines that end at a building, a hill or the border.</summary>
    private static double Sight(Vector3 eye, ITerrainQuery terrain, SolidObstacleSet solid)
    {
        double sum = 0;
        for (int i = 0; i < Directions; i++)
        {
            float angle = i * MathF.Tau / Directions, reached = LongestSight;
            var direction = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
            for (float at = 12; at <= LongestSight; at += 12)
            {
                Vector2 place = new Vector2(eye.X, eye.Z) + direction * at;
                if (terrain.TrySampleHeight(place.X, place.Y, out float ground) && ground <= eye.Y) continue;
                reached = at;
                break;
            }
            var end = new Vector3(eye.X + direction.X * reached, eye.Y, eye.Z + direction.Y * reached);
            sum += solid.TryHit(eye, end, out float part) ? reached * part : reached;
        }
        return sum / Directions;
    }

    // The best way uses the shortest possible steps from cover to cover, so it is found like a spanning tree.
    private static MapApproach[] Approaches(BattlefieldDefinition map, IEnumerable<SettlementPlace> places, PointGrid spots, ITerrainQuery terrain)
    {
        float width = map.Metadata.WidthMeters, height = map.Metadata.HeightMeters;
        var reserved = Reserved(map);
        var result = new List<MapApproach>();
        foreach (var place in places.Where(p => p.Kind != SettlementKind.Farm))
            for (int side = 0; side < 4; side++)
            {
                Vector2 middle = new Vector2(place.X, place.Z) * .001f, half = new Vector2(place.Bounds.Maximum.X - place.Bounds.Minimum.X,
                    place.Bounds.Maximum.Z - place.Bounds.Minimum.Z) * .5f;
                Vector2 outward = side switch { 0 => Vector2.UnitY, 1 => Vector2.UnitX, 2 => -Vector2.UnitY, _ => -Vector2.UnitX };
                float edge = side % 2 == 0 ? half.Y : half.X;
                Vector2 far = middle + outward * (edge + ApproachMeters);
                // No attack comes from outside the map.
                if (far.X < 32 || far.Y < 32 || far.X > width - 32 || far.Y > height - 32) continue;
                var ahead = spots.Within(middle, edge + ApproachMeters + LargestGapMeters + half.Length())
                    .Where(s => Vector2.Dot(s - middle, outward) is var along && along > edge - EdgeMeters &&
                        MathF.Abs(Vector2.Dot(s - middle, new(outward.Y, -outward.X))) <= MathF.Max(along, half.Length())).ToArray();
                result.Add(new(place.Kind.ToString(), middle.X, middle.Y, SideNames[side], LargestGap(ahead, middle, outward, edge),
                    ReservedShare(reserved, terrain, middle, outward, edge, side % 2 == 0 ? half.X : half.Y)));
            }
        return [.. result];
    }

    private static (Vector2 Minimum, Vector2 Maximum)[] Reserved(BattlefieldDefinition map)
    {
        const float margin = 20, deposit = 76, start = 36, crossing = 60;
        var houses = map.Settlement.Obstacles.ToHashSet();
        return [
            .. map.Sites.Select(s => Area(s.BuildArea, margin)), .. map.Starts.Select(s => SettlementBuilder.StartGround(map, s)).Select(g => Area(new(g.Minimum, g.Maximum), start)),
            .. map.Resources.Select(r => (new Vector2(r.Center.X, r.Center.Z) - new Vector2(deposit), new Vector2(r.Center.X, r.Center.Z) + new Vector2(deposit))),
            .. map.Crossings.Select(c => Area(c.PassageBounds, crossing)), .. map.StaticNavigationObstacles.Where(o => !houses.Contains(o)).Select(o => Area(o, margin))];

        static (Vector2, Vector2) Area(AxisAlignedBounds box, float margin) =>
            (new Vector2(box.Minimum.X, box.Minimum.Z) - new Vector2(margin), new Vector2(box.Maximum.X, box.Maximum.Z) + new Vector2(margin));
    }

    private static double ReservedShare((Vector2 Minimum, Vector2 Maximum)[] reserved, ITerrainQuery terrain, Vector2 middle, Vector2 outward, float edge, float halfWidth)
    {
        const float step = 16;
        var along = new Vector2(outward.Y, -outward.X);
        int count = 0, inside = 0;
        for (float v = step / 2; v < ApproachMeters; v += step)
            for (float u = -halfWidth + step / 2; u < halfWidth; u += step)
            {
                Vector2 at = middle + outward * (edge + v) + along * u;
                count++;
                if (SettlementBuilder.IsSteep(terrain, at.X, at.Y)) { inside++; continue; }
                foreach (var (minimum, maximum) in reserved)
                    if (at.X >= minimum.X && at.X <= maximum.X && at.Y >= minimum.Y && at.Y <= maximum.Y) { inside++; break; }
            }
        return count == 0 ? 0 : Math.Round(inside / (double)count, 3);
    }

    private static float? LargestGap(Vector2[] spots, Vector2 middle, Vector2 outward, float edge)
    {
        var gap = new float[spots.Length];
        var done = new bool[spots.Length];
        for (int i = 0; i < spots.Length; i++)
        {
            float from = Vector2.Dot(spots[i] - middle, outward) - edge;
            gap[i] = MathF.Max(0, from);
        }
        while (true)
        {
            int next = -1;
            for (int i = 0; i < spots.Length; i++) if (!done[i] && (next < 0 || gap[i] < gap[next])) next = i;
            if (next < 0) return null;
            done[next] = true;
            // The last step from the open ground to the first cover counts as well.
            if (Vector2.Dot(spots[next] - middle, outward) >= edge + ApproachMeters - LargestGapMeters) return MathF.Round(gap[next], 1);
            for (int i = 0; i < spots.Length; i++)
                if (!done[i]) gap[i] = MathF.Min(gap[i], MathF.Max(gap[next], Vector2.Distance(spots[i], spots[next])));
        }
    }

    private sealed class PointGrid
    {
        private const float Cell = 32;
        private readonly Dictionary<(int X, int Z), List<Vector2>> _cells = [];

        internal PointGrid(IEnumerable<Vector2> points)
        {
            foreach (Vector2 point in points)
            {
                var key = Key(point);
                if (!_cells.TryGetValue(key, out var list)) _cells.Add(key, list = []);
                list.Add(point);
                Count++;
            }
        }

        internal int Count { get; }

        internal float Nearest(Vector2 at, float limit)
        {
            var (x, z) = Key(at);
            float best = limit;
            for (int ring = 0; (ring - 1) * Cell < best; ring++)
                for (int dz = -ring; dz <= ring; dz++)
                    for (int dx = -ring; dx <= ring; dx += Math.Abs(dz) == ring || ring == 0 ? 1 : ring * 2)
                        if (_cells.TryGetValue((x + dx, z + dz), out var list))
                            foreach (Vector2 point in list) best = MathF.Min(best, Vector2.Distance(point, at));
            return best;
        }

        internal IEnumerable<Vector2> Within(Vector2 at, float radius)
        {
            var (minX, minZ) = Key(at - new Vector2(radius));
            var (maxX, maxZ) = Key(at + new Vector2(radius));
            for (int z = minZ; z <= maxZ; z++)
                for (int x = minX; x <= maxX; x++)
                    if (_cells.TryGetValue((x, z), out var list))
                        foreach (Vector2 point in list) if (Vector2.DistanceSquared(point, at) <= radius * radius) yield return point;
        }

        private static (int X, int Z) Key(Vector2 point) => ((int)MathF.Floor(point.X / Cell), (int)MathF.Floor(point.Y / Cell));
    }
}
