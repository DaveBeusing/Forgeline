using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>
/// Smooth centre lines for road graphs that follow navigation cells. Their links are one cell long and turn by 90 degrees,
/// so a diagonal road is a staircase. The graph, vehicle movement and saves keep the original links.
/// </summary>
internal sealed class RoadVisualNetwork
{
    /// <summary>No smooth line is farther than this from an original link. Scenery keeps 28 m distance from the links.</summary>
    internal const float LargestShiftMeters = 12;
    private const float LongestCellLink = 24;
    private const float StraightenTolerance = 4;
    private const float LargestCornerCut = 20;
    private const int CornerSteps = 4;
    private const float LongestSpur = 33;

    private RoadVisualNetwork(Vector2[][] lines, Vector2[][] roads) { Lines = lines; Roads = roads; }

    /// <summary>One line for each road between two junctions or ends, with sharp corners.</summary>
    internal IReadOnlyList<Vector2[]> Lines { get; }
    /// <summary>The same lines with rounded corners.</summary>
    internal IReadOnlyList<Vector2[]> Roads { get; }

    /// <summary>Returns null for authored graphs, whose links are complete road sections.</summary>
    internal static RoadVisualNetwork? Create(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        // The roads of a generated map end at its bridges and fords, which are drawn on their own.
        if (map.RoadEdges.Count == 0 || map.Crossings.Count > 0 && map.Rivers.Count == 0 && !IsPlace(map)) return null;
        var crossed = map.Crossings.Select(c => c.LogisticsEdgeKey).ToHashSet(StringComparer.Ordinal);
        var positions = map.RoadNodes.ToDictionary(n => n.Key, n => new Vector2(n.Position.X, n.Position.Z), StringComparer.Ordinal);
        var links = map.RoadEdges.Where(e => !crossed.Contains(e.Key)).Select(e => (positions[e.SourceNodeKey], positions[e.DestinationNodeKey])).ToArray();
        if (IsPlace(map)) return CreateExact(links);
        return links.Any(l => Vector2.Distance(l.Item1, l.Item2) > LongestCellLink) ? null : Create(links);
    }

    /// <summary>Whether the roads and rivers of the map come from the survey of a real place.</summary>
    internal static bool IsPlace(BattlefieldDefinition map) => map.IsRealPlace || map.Rivers.Any(static river => river.LevelMeters is not null);

    /// <summary>Roads whose links already follow the real road. Only their corners become round.</summary>
    internal static RoadVisualNetwork CreateExact(IEnumerable<(Vector2 Start, Vector2 End)> links)
    {
        Vector2[][] lines = [.. Trace(Join(links)).Select(static line => line.ToArray())];
        return new(lines, [.. lines.Select(Round)]);
    }

    internal static RoadVisualNetwork Create(IEnumerable<(Vector2 Start, Vector2 End)> links)
    {
        var neighbors = Join(links);
        RemoveDoubledStairs(neighbors);
        var lines = Trace(neighbors).Select(Straighten).ToArray();
        return new(lines, lines.Select(Round).ToArray());
    }

    /// <summary>Without roads that stop after one or two cells. They led nowhere and looked like a broken junction.</summary>
    internal RoadVisualNetwork WithoutSpurs()
    {
        var ends = Roads.SelectMany(static road => new[] { road[0], road[^1] }).CountBy(static point => point).ToDictionary();
        int[] kept = [.. Enumerable.Range(0, Roads.Count).Where(i =>
            (ends[Roads[i][0]] > 1) == (ends[Roads[i][^1]] > 1) || Vector2.Distance(Roads[i][0], Roads[i][^1]) > LongestSpur)];
        return kept.Length == Roads.Count ? this : new([.. kept.Select(i => Lines[i])], [.. kept.Select(i => Roads[i])]);
    }

    private static SortedDictionary<Vector2, SortedSet<Vector2>> Join(IEnumerable<(Vector2 Start, Vector2 End)> links)
    {
        var neighbors = new SortedDictionary<Vector2, SortedSet<Vector2>>(PointOrder.Instance);
        foreach (var (start, end) in links)
        {
            if (start == end) continue;
            Neighbors(start).Add(end);
            Neighbors(end).Add(start);
        }
        return neighbors;

        SortedSet<Vector2> Neighbors(Vector2 point)
        {
            if (!neighbors.TryGetValue(point, out var set)) neighbors.Add(point, set = new(PointOrder.Instance));
            return set;
        }
    }

    // Two routes along the same diagonal can step in a different order. Together they form a row of closed squares.
    private static void RemoveDoubledStairs(SortedDictionary<Vector2, SortedSet<Vector2>> neighbors)
    {
        foreach (var (corner, ends) in neighbors)
        {
            if (ends.Count != 2) continue;
            Vector2 a = ends.Min, b = ends.Max;
            // Where both routes start or end, the corner between them is the tip of the row and stays.
            if (neighbors[a].Count == 2 && neighbors[b].Count == 2) continue;
            if (a.X == b.X || a.Y == b.Y || !neighbors[a].Any(p => p != corner && neighbors[b].Contains(p))) continue;
            neighbors[a].Remove(corner);
            neighbors[b].Remove(corner);
            ends.Clear();
        }
    }

    private static List<List<Vector2>> Trace(SortedDictionary<Vector2, SortedSet<Vector2>> neighbors)
    {
        var used = new HashSet<(Vector2, Vector2)>();
        var result = new List<List<Vector2>>();
        // Closed loops without a junction have no natural start. They come last and may start anywhere.
        foreach (bool loops in new[] { false, true })
            foreach (var (start, ends) in neighbors)
            {
                if (!loops && ends.Count == 2) continue;
                foreach (var next in ends)
                {
                    if (!Use(start, next)) continue;
                    var line = new List<Vector2> { start, next };
                    while (line[^1] != start && neighbors[line[^1]].Count == 2)
                    {
                        var pair = neighbors[line[^1]];
                        Vector2 onward = pair.Min == line[^2] ? pair.Max : pair.Min;
                        if (!Use(line[^1], onward)) break;
                        line.Add(onward);
                    }
                    result.Add(line);
                }
            }
        return result;

        bool Use(Vector2 a, Vector2 b) => used.Add(PointOrder.Instance.Compare(a, b) < 0 ? (a, b) : (b, a));
    }

    // The middles of the steps of a staircase lie on one straight line.
    private static Vector2[] Straighten(List<Vector2> line)
    {
        var middles = new Vector2[line.Count - 1];
        for (int i = 0; i < middles.Length; i++) middles[i] = (line[i] + line[i + 1]) * .5f;
        var result = new List<Vector2> { line[0], middles[0] };
        Simplify(middles, 0, middles.Length - 1, result);
        result.Add(line[^1]);
        for (int i = result.Count - 2; i > 0; i--)
        {
            Vector2 before = Vector2.Normalize(result[i] - result[i - 1]), after = Vector2.Normalize(result[i + 1] - result[i]);
            if (Vector2.Dot(before, after) > .99999f) result.RemoveAt(i);
        }
        return [.. result];
    }

    // Adds every point after the first one that is needed to stay within the tolerance.
    private static void Simplify(Vector2[] points, int first, int last, List<Vector2> result)
    {
        if (last <= first) return;
        int farthest = first;
        float distance = StraightenTolerance;
        for (int i = first + 1; i < last; i++)
        {
            float candidate = DistanceToSegment(points[i], points[first], points[last]);
            if (candidate > distance) { distance = candidate; farthest = i; }
        }
        if (farthest == first) { result.Add(points[last]); return; }
        Simplify(points, first, farthest, result);
        Simplify(points, farthest, last, result);
    }

    private static Vector2[] Round(Vector2[] line)
    {
        var result = new List<Vector2> { line[0] };
        for (int i = 1; i < line.Length - 1; i++)
        {
            Vector2 before = line[i - 1] - line[i], after = line[i + 1] - line[i];
            float cut = Math.Min(LargestCornerCut, Math.Min(before.Length(), after.Length()) * .45f);
            Vector2 from = line[i] + Vector2.Normalize(before) * cut, to = line[i] + Vector2.Normalize(after) * cut;
            for (int step = 0; step <= CornerSteps; step++)
            {
                float t = (float)step / CornerSteps;
                result.Add(Vector2.Lerp(Vector2.Lerp(from, line[i], t), Vector2.Lerp(line[i], to, t), t));
            }
        }
        result.Add(line[^1]);
        return [.. result];
    }

    internal static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 span = b - a;
        float length = span.LengthSquared();
        float t = length == 0 ? 0 : Math.Clamp(Vector2.Dot(point - a, span) / length, 0, 1);
        return Vector2.Distance(point, a + span * t);
    }

    private sealed class PointOrder : IComparer<Vector2>
    {
        internal static readonly PointOrder Instance = new();
        public int Compare(Vector2 a, Vector2 b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y);
    }
}
