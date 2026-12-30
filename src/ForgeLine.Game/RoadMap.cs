using System.Numerics;

namespace ForgeLine.Game;

/// <summary>The roads of a battlefield as straight pieces between their nodes, and the streets of its towns.</summary>
public sealed class RoadMap
{
    /// <summary>Everything within this distance of the middle of a road counts as road.</summary>
    public const float HalfWidthMeters = 8;
    private const float ShortestLegMeters = 30, SquareMeters = 32, DetourFactor = 1.4f;
    private const int NoNode = -1;
    private readonly Vector2[] _nodes;
    private readonly (int From, int To, string Key)[] _edges;
    private readonly List<int>[] _edgesOf;
    private readonly Dictionary<(int X, int Z), List<(Vector2 Start, Vector2 End, float HalfWidth)>> _pavedAt = [];

    public RoadMap(BattlefieldDefinition battlefield)
    {
        ArgumentNullException.ThrowIfNull(battlefield);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        _nodes = [.. battlefield.RoadNodes.Select(static node => new Vector2(node.Position.X, node.Position.Z))];
        foreach (BattlefieldRoadNodeDefinition node in battlefield.RoadNodes) index.Add(node.Key, index.Count);
        _edges = [.. battlefield.RoadEdges.Select(edge => (index[edge.SourceNodeKey], index[edge.DestinationNodeKey], edge.Key))];
        _edgesOf = Array.ConvertAll(_nodes, static _ => new List<int>());
        for (int edge = 0; edge < _edges.Length; edge++)
        {
            _edgesOf[_edges[edge].From].Add(edge);
            _edgesOf[_edges[edge].To].Add(edge);
            Pave(_nodes[_edges[edge].From], _nodes[_edges[edge].To], HalfWidthMeters);
        }
        foreach (SettlementStreet street in battlefield.Settlement?.Streets ?? []) Pave(street.Start, street.End, street.WidthMeters / 2 + 1);
    }

    // Large maps have thousands of roads, so each one is listed in the squares that it touches.
    private void Pave(Vector2 start, Vector2 end, float halfWidth)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(start, end) / (SquareMeters / 2)));
        for (int step = 0; step <= steps; step++)
        {
            Vector2 place = Vector2.Lerp(start, end, step / (float)steps);
            for (int z = -1; z <= 1; z++)
                for (int x = -1; x <= 1; x++)
                {
                    (int X, int Z) square = SquareOf(place + new Vector2(x, z) * (SquareMeters / 2));
                    if (!_pavedAt.TryGetValue(square, out List<(Vector2, Vector2, float)>? pieces)) _pavedAt.Add(square, pieces = []);
                    if (!pieces.Contains((start, end, halfWidth))) pieces.Add((start, end, halfWidth));
                }
        }
    }

    public bool IsOnRoad(Vector3 position)
    {
        var place = new Vector2(position.X, position.Z);
        if (!_pavedAt.TryGetValue(SquareOf(place), out List<(Vector2 Start, Vector2 End, float HalfWidth)>? pieces)) return false;
        foreach ((Vector2 start, Vector2 end, float halfWidth) in pieces)
            if (Vector2.DistanceSquared(Nearest(place, start, end), place) <= halfWidth * halfWidth) return true;
        return false;
    }

    private static (int X, int Z) SquareOf(Vector2 place) => ((int)MathF.Floor(place.X / SquareMeters), (int)MathF.Floor(place.Y / SquareMeters));

    /// <summary>
    /// Places to drive to one after the other, so that a vehicle that is slower beside the road saves time. The goal itself is not
    /// among them. Empty when the straight way is faster.
    /// </summary>
    /// <param name="offRoadSpeed">Speed beside the road as a share of the speed on it.</param>
    /// <param name="isOpen">Whether nothing is in the way on a straight line. Otherwise a detour is expected.</param>
    /// <param name="closed">Roads that cannot be used at the moment, such as one over a broken bridge.</param>
    public IReadOnlyList<Vector3> Route(Vector3 from, Vector3 to, float offRoadSpeed, Func<Vector3, Vector3, bool> isOpen, IReadOnlySet<string>? closed = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(offRoadSpeed);
        ArgumentNullException.ThrowIfNull(isOpen);
        if (_edges.Length == 0) return [];
        Vector2 start = new(from.X, from.Z), end = new(to.X, to.Z);
        float slow = 1 / offRoadSpeed, best = Beside(start, end);
        var times = new float[_nodes.Length];
        var before = new int[_nodes.Length];
        var entry = new Vector2[_nodes.Length];
        var reached = new PriorityQueue<int, (float Time, int Node)>();
        var way = new List<Vector2>();
        int last = NoNode;
        Vector2 leave = default;
        Array.Fill(times, float.PositiveInfinity);

        // A road is entered at the point next to the start and left at the one next to the goal.
        for (int edge = 0; edge < _edges.Length; edge++)
        {
            (int a, int b, string key) = _edges[edge];
            if (closed?.Contains(key) == true) continue;
            Vector2 on = Nearest(start, _nodes[a], _nodes[b]), off = Nearest(end, _nodes[a], _nodes[b]);
            if (Vector2.Distance(start, on) * slow + Vector2.Distance(on, end) >= best) continue;
            float join = Beside(start, on);
            Reach(a, join + Vector2.Distance(on, _nodes[a]), NoNode, on);
            Reach(b, join + Vector2.Distance(on, _nodes[b]), NoNode, on);
            if (Leave(join + Vector2.Distance(on, off), off)) way = [on, off];
        }
        while (reached.TryDequeue(out int node, out (float Time, int Node) at))
        {
            if (at.Time > times[node] || at.Time >= best) continue;
            foreach (int edge in _edgesOf[node])
            {
                (int a, int b, string key) = _edges[edge];
                if (closed?.Contains(key) == true) continue;
                int other = a == node ? b : a;
                Reach(other, at.Time + Vector2.Distance(_nodes[node], _nodes[other]), node, default);
                Vector2 off = Nearest(end, _nodes[a], _nodes[b]);
                if (Leave(at.Time + Vector2.Distance(_nodes[node], off), off)) (last, leave) = (node, off);
            }
        }
        if (last != NoNode)
        {
            way = [leave];
            for (int node = last; ; node = before[node])
            {
                way.Add(_nodes[node]);
                if (before[node] != NoNode) continue;
                way.Add(entry[node]);
                break;
            }
            way.Reverse();
        }

        var places = new List<Vector3>();
        Vector2 previous = start;
        foreach (Vector2 place in way)
        {
            if (Vector2.Distance(previous, place) < ShortestLegMeters) continue;
            places.Add(new(place.X, 0, place.Y));
            previous = place;
        }
        if (places.Count > 0 && Vector2.Distance(previous, end) < ShortestLegMeters) places.RemoveAt(places.Count - 1);
        return places;

        float Beside(Vector2 a, Vector2 b) => Vector2.Distance(a, b) * slow * (isOpen(new(a.X, 0, a.Y), new(b.X, 0, b.Y)) ? 1 : DetourFactor);

        bool Leave(float time, Vector2 off)
        {
            if (time + Vector2.Distance(off, end) * slow >= best || time + Beside(off, end) is var whole && whole >= best) return false;
            best = whole;
            return true;
        }

        void Reach(int node, float time, int from, Vector2 on)
        {
            if (time >= times[node]) return;
            (times[node], before[node], entry[node]) = (time, from, on);
            reached.Enqueue(node, (time, node));
        }
    }

    private static Vector2 Nearest(Vector2 place, Vector2 start, Vector2 end)
    {
        Vector2 way = end - start;
        return start + way * Math.Clamp(Vector2.Dot(place - start, way) / MathF.Max(way.LengthSquared(), .01f), 0, 1);
    }
}
