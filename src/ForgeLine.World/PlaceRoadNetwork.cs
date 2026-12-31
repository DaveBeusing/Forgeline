using System.Runtime.InteropServices;

namespace ForgeLine.World;

/// <summary>A point of the network in meters from the upper left corner of the map.</summary>
public readonly record struct PlacePoint(double X, double Z)
{
    internal double To(PlacePoint other) => Math.Sqrt((X - other.X) * (X - other.X) + (Z - other.Z) * (Z - other.Z));
    internal PlacePoint Toward(PlacePoint other, double share) => new(X + (other.X - X) * share, Z + (other.Z - Z) * share);
}

/// <summary>A road between two junctions, ends or bank heads. Main roads carry supply routes, the others are streets.</summary>
/// <param name="Bridge">Whether it is the straight deck from one bank to the other.</param>
/// <param name="Railway">Whether this bridge belongs to a railway in the real place.</param>
public sealed record PlaceRoad(PlacePoint[] Points, double WidthMeters, bool Main, bool Bridge = false, bool Railway = false)
{
    public double LengthMeters
    {
        get
        {
            double length = 0;
            for (int i = 1; i < Points.Length; i++) length += Points[i - 1].To(Points[i]);
            return length;
        }
    }
}

/// <summary>
/// The roads that the game uses from a real place: one line for both carriageways, junctions where lines meet, no footpaths, private drives,
/// stubs or lost pieces. It only adds, multiplies, divides and takes square roots, so every system gets the same network.
/// </summary>
public sealed class PlaceRoadNetwork
{
    /// <summary>Lines that run side by side this close become one road.</summary>
    private const double MainPairMeters = 30, StreetPairMeters = 14;
    private const double SampleMeters = 8, Parallel = .82, ShortestPiece = 40, LargestGap = 48, JoinMeters = 36, LongestMissingWay = 600, LongestTunnel = 320, Ahead = .75, NodeMeters = 12, Tolerance = 2;
    private const double MainStub = 90, StreetStub = 30, LostMeters = 1_500, Inset = 4;
    /// <summary>A road leads over narrower water on a culvert.</summary>
    internal const double SmallestSpan = 32;
    private const double BankHead = 10;

    private static readonly string[] Ranks = ["motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "pedestrian"];
    private const int MainRanks = 5;

    private PlaceRoadNetwork(PlaceRoad[] roads) => Roads = Array.AsReadOnly(roads);

    public IReadOnlyList<PlaceRoad> Roads { get; }

    public static PlaceRoadNetwork Create(PlaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var waters = new WaterAreas(source);
        var kept = new Lines();
        Stroke[] strokes = [.. Strokes(source)];
        foreach (Stroke stroke in strokes) if (stroke.Rank < MainRanks) Keep(kept, stroke);
        foreach (Stroke stroke in MissingWays(source, kept, waters)) kept.Add(stroke.Points, stroke.Rank, stroke.Width, false);
        foreach (Stroke stroke in strokes) if (stroke.Rank >= MainRanks) Keep(kept, stroke);
        if (source.RailwayBridgesCarryVehicles) foreach (Stroke stroke in RailwayBridges(source, kept, waters)) kept.Add(stroke.Points, stroke.Rank, stroke.Width, true);
        List<Edge> edges = Clean(kept, source.EdgeMeters);
        return new([.. Finish(edges, waters, source.EdgeMeters)]);
    }

    private static List<Edge> Clean(Lines kept, double edgeMeters)
    {
        List<Edge> edges = Contract(Planar(kept, edgeMeters));
        Prune(edges);
        return edges;
    }

    /// <summary>
    /// Main roads that end in the middle of the map, because the next piece is a tunnel, has a lower class or belongs to the other
    /// carriageway. Two ends that point at each other are joined. Otherwise the shortest way over all roads of the source leads on to the
    /// next main road.
    /// </summary>
    private static List<Stroke> MissingWays(PlaceSource source, Lines kept, WaterAreas waters)
    {
        var links = new Dictionary<PlacePoint, List<PlacePoint>>();
        foreach (PlaceLine road in source.Roads)
        {
            if (road.Class == "track") continue;
            foreach (PlacePoint[] part in Clip(road.Points, source.EdgeMeters))
                for (int i = 1; i < part.Length; i++)
                {
                    Link(part[i - 1], part[i]);
                    Link(part[i], part[i - 1]);
                }
        }
        List<Edge> edges = Clean(kept, source.EdgeMeters);
        var mains = new Lines();
        foreach (Edge edge in edges) mains.Add([.. edge.Points], edge.Rank, edge.Width, false);
        var ends = Ends(edges);
        var ways = new List<Stroke>();
        var free = new List<(PlacePoint End, PlacePoint Inner, int Line)>();
        for (int line = 0; line < edges.Count; line++)
        {
            List<PlacePoint> points = edges[line].Points;
            if (IsFree(points[0])) free.Add((points[0], points[1], line));
            if (IsFree(points[^1])) free.Add((points[^1], points[^2], line));
        }
        var pairs = new List<(double Length, int A, int B)>();
        for (int a = 0; a < free.Count; a++)
            for (int b = a + 1; b < free.Count; b++)
                if (free[a].End.To(free[b].End) is var length && length < LongestTunnel && free[a].Line != free[b].Line && Leads(free[a], free[b].End) && Leads(free[b], free[a].End) &&
                    !(waters.Span([free[a].End, free[b].End]) is { } water && water.Start.To(water.End) >= SmallestSpan)) pairs.Add((length, a, b));
        pairs.Sort();
        var joined = new HashSet<int>();
        foreach ((_, int a, int b) in pairs)
        {
            if (joined.Contains(a) || joined.Contains(b)) continue;
            joined.UnionWith([a, b]);
            ways.Add(new([free[a].End, free[b].End], MainRanks - 1, 10));
        }
        for (int item = 0; item < free.Count; item++)
        {
            if (joined.Contains(item)) continue;
            PlacePoint end = free[item].End;
            PlacePoint first = links.Keys.Where(point => point.To(end) < JoinMeters).OrderBy(point => point.To(end)).ThenBy(static point => point, PointOrder.Instance).FirstOrDefault(end);
            if (Way(first, free[item].Line) is { } way) ways.Add(new(Simplify([end, .. way.Where(point => point != end)]), MainRanks - 1, 10));
        }
        return ways;

        bool IsFree(PlacePoint end) => ends[end].Count == 1 && !IsBorder(end, source.EdgeMeters);

        static bool Leads((PlacePoint End, PlacePoint Inner, int) from, PlacePoint to) =>
            (from.End.X - from.Inner.X) * (to.X - from.End.X) + (from.End.Z - from.Inner.Z) * (to.Z - from.End.Z) > Ahead * from.End.To(from.Inner) * from.End.To(to);

        List<PlacePoint>? Way(PlacePoint start, int own)
        {
            var before = new Dictionary<PlacePoint, PlacePoint>();
            var open = new PriorityQueue<(PlacePoint At, PlacePoint From), (double, PlacePoint)>(Comparer<(double Way, PlacePoint At)>.Create(static (a, b) =>
                a.Way != b.Way ? a.Way.CompareTo(b.Way) : PointOrder.Instance.Compare(a.At, b.At)));
            open.Enqueue((start, start), (0, start));
            while (open.TryDequeue(out (PlacePoint At, PlacePoint From) step, out (double Way, PlacePoint) so))
            {
                if (so.Way > LongestMissingWay) return null;
                if (!before.TryAdd(step.At, step.From)) continue;
                if (mains.Nearest(step.At, MainPairMeters, MainRanks, own) is { } goal)
                {
                    var way = new List<PlacePoint> { goal.Point };
                    for (PlacePoint at = step.At; ; at = before[at]) { way.Add(at); if (at == start) break; }
                    way.Reverse();
                    return way;
                }
                foreach (PlacePoint next in links.GetValueOrDefault(step.At) ?? [])
                    if (!before.ContainsKey(next)) open.Enqueue((next, step.At), (so.Way + step.At.To(next), next));
            }
            return null;
        }

        void Link(PlacePoint from, PlacePoint to)
        {
            if (!links.TryGetValue(from, out List<PlacePoint>? here)) links.Add(from, here = []);
            here.Add(to);
        }
    }

    private readonly record struct Stroke(PlacePoint[] Points, int Rank, double Width);
    private readonly record struct Piece(PlacePoint A, PlacePoint B, int Rank, double Width, bool Railway, int Line);

    /// <summary>Joins the pieces of the source to long lines of one class, so that a whole carriageway is kept or left out.</summary>
    private static IEnumerable<Stroke> Strokes(PlaceSource source)
    {
        double edge = source.EdgeMeters;
        for (int rank = 0; rank < Ranks.Length; rank++)
        {
            var lines = new List<(PlacePoint[] Points, double Width)>();
            foreach (PlaceLine road in source.Roads)
            {
                if (road.Class != Ranks[rank]) continue;
                double width = Math.Clamp(PlaceTerrainFactory.RoadWidth(road) / 10.0, 5, 24);
                foreach (PlacePoint[] part in Clip(road.Points, edge)) lines.Add((part, width));
            }

            // Both ends of every line look for the straightest way on.
            var ends = new SortedDictionary<PlacePoint, List<int>>(PointOrder.Instance);
            for (int line = 0; line < lines.Count; line++)
                foreach (int end in (ReadOnlySpan<int>)[line * 2, line * 2 + 1])
                {
                    PlacePoint at = At(end);
                    if (!ends.TryGetValue(at, out List<int>? here)) ends.Add(at, here = []);
                    here.Add(end);
                }
            var next = new int[lines.Count * 2];
            Array.Fill(next, -1);
            foreach (List<int> here in ends.Values)
            {
                var pairs = new List<(double Bend, int A, int B)>();
                for (int a = 0; a < here.Count; a++)
                    for (int b = a + 1; b < here.Count; b++)
                        if (here[a] / 2 != here[b] / 2 && Bend(here[a], here[b]) is var bend && bend < -.7) pairs.Add((bend, here[a], here[b]));
                pairs.Sort();
                foreach ((_, int a, int b) in pairs) if (next[a] < 0 && next[b] < 0) (next[a], next[b]) = (b, a);
            }

            var used = new bool[lines.Count];
            var strokes = new List<Stroke>();
            foreach (bool closed in (ReadOnlySpan<bool>)[false, true])
                for (int end = 0; end < next.Length; end++)
                {
                    if (used[end / 2] || !closed && next[end] >= 0) continue;
                    var points = new List<PlacePoint>();
                    double width = 0;
                    for (int at = end; at >= 0 && !used[at / 2]; at = next[at ^ 1])
                    {
                        used[at / 2] = true;
                        (PlacePoint[] part, double partWidth) = lines[at / 2];
                        width = Math.Max(width, partWidth);
                        for (int i = 0; i < part.Length; i++)
                            if (part[at % 2 == 0 ? i : part.Length - 1 - i] is var point && (points.Count == 0 || points[^1] != point)) points.Add(point);
                    }
                    if (points.Count > 1) strokes.Add(new([.. points], rank, width));
                }
            foreach (Stroke stroke in strokes.OrderByDescending(static stroke => Length(stroke.Points)).ThenBy(static stroke => stroke.Points[0], PointOrder.Instance)
                .ThenBy(static stroke => stroke.Points[^1], PointOrder.Instance)) yield return stroke;

            PlacePoint At(int end) => lines[end / 2].Points[end % 2 == 0 ? 0 : ^1];
            PlacePoint Inner(int end) => lines[end / 2].Points[end % 2 == 0 ? 1 : ^2];
            double Bend(int a, int b)
            {
                PlacePoint at = At(a), left = Inner(a), right = Inner(b);
                return ((left.X - at.X) * (right.X - at.X) + (left.Z - at.Z) * (right.Z - at.Z)) / (at.To(left) * at.To(right));
            }
        }
    }

    /// <summary>The parts inside of the map.</summary>
    private static IEnumerable<PlacePoint[]> Clip(int[] points, double edge)
    {
        double low = Inset, high = edge - Inset;
        var part = new List<PlacePoint>();
        for (int i = 0; i + 3 < points.Length; i += 2)
        {
            PlacePoint a = new(points[i] / 10.0, points[i + 1] / 10.0), b = new(points[i + 2] / 10.0, points[i + 3] / 10.0);
            double from = 0, to = 1;
            bool outside = Cut(b.X - a.X, a.X) | Cut(b.Z - a.Z, a.Z) | from >= to;
            if (outside || from > 0) { if (part.Count > 1) yield return [.. part]; part.Clear(); }
            if (outside) continue;
            if (part.Count == 0) part.Add(from == 0 ? a : a.Toward(b, from));
            PlacePoint end = to == 1 ? b : a.Toward(b, to);
            if (end != part[^1]) part.Add(end);
            if (to == 1) continue;
            if (part.Count > 1) yield return [.. part];
            part.Clear();

            bool Cut(double along, double start)
            {
                if (along == 0) return start <= low || start >= high;
                double first = (low - start) / along, second = (high - start) / along;
                from = Math.Max(from, Math.Min(first, second));
                to = Math.Min(to, Math.Max(first, second));
                return false;
            }
        }
        if (part.Count > 1) yield return [.. part];
    }

    /// <summary>Adds what does not run beside a road that is already there. The cut ends lead over to that road.</summary>
    private static void Keep(Lines kept, Stroke stroke)
    {
        PlacePoint[] points = Resample(stroke.Points);
        double reach = stroke.Rank < MainRanks ? MainPairMeters : StreetPairMeters;
        var covered = new bool[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            PlacePoint before = points[Math.Max(0, i - 1)], after = points[Math.Min(points.Length - 1, i + 1)];
            covered[i] = kept.Beside(points[i], before, after, reach);
        }
        // A road that only comes close for a moment stays whole.
        Flip(true, LargestGap);
        Flip(false, ShortestPiece);
        for (int from = 0; from < points.Length;)
        {
            if (covered[from]) { from++; continue; }
            int to = from;
            while (to + 1 < points.Length && !covered[to + 1]) to++;
            var part = new List<PlacePoint>();
            if (from > 0 && kept.Nearest(points[from], JoinMeters * 1.5) is { } start) part.Add(start.Point);
            part.AddRange(points[from..(to + 1)]);
            if (to < points.Length - 1 && kept.Nearest(points[to], JoinMeters * 1.5) is { } end) part.Add(end.Point);
            if (part.Count > 1) kept.Add(Simplify(part), stroke.Rank, stroke.Width, false);
            from = to + 1;
        }

        void Flip(bool value, double shortest)
        {
            for (int from = 0; from < points.Length;)
            {
                int to = from;
                while (to + 1 < points.Length && covered[to + 1] == covered[from]) to++;
                bool whole = from == 0 && to == points.Length - 1, inside = from > 0 && to < points.Length - 1;
                if (covered[from] == value && !whole && (inside || !value) && Length(points.AsSpan(from, to - from + 1)) < shortest) Array.Fill(covered, !value, from, to - from + 1);
                from = to + 1;
            }
        }
    }

    /// <summary>One road over every railway bridge that has no road bridge beside it, with ways to the next main road on both banks.</summary>
    private static List<Stroke> RailwayBridges(PlaceSource source, Lines kept, WaterAreas waters)
    {
        var result = new List<Stroke>();
        var spans = new List<(PlacePoint A, PlacePoint B, double Length)>();
        foreach (PlaceLine rail in source.Rails)
        {
            if (!rail.Bridge) continue;
            foreach (PlacePoint[] part in Clip(rail.Points, source.EdgeMeters))
                if (waters.Span(part) is { } span && span.Start.To(span.End) >= SmallestSpan) spans.Add((span.Start, span.End, span.Start.To(span.End)));
        }
        foreach ((PlacePoint a, PlacePoint b, _) in spans.OrderByDescending(static span => span.Length).ThenBy(static span => span.A, PointOrder.Instance))
        {
            PlacePoint middle = a.Toward(b, .5);
            if (kept.Nearest(middle, 120) is not null || result.Any(stroke => stroke.Points[1].Toward(stroke.Points[2], .5).To(middle) < 120)) continue;
            PlacePoint start = Out(b, a), end = Out(a, b);
            if (kept.Nearest(start, 400, MainRanks) is not { } first || kept.Nearest(end, 400, MainRanks) is not { } last) continue;
            result.Add(new([first.Point, start, end, last.Point], MainRanks - 1, 12));
        }
        return result;

        static PlacePoint Out(PlacePoint from, PlacePoint to) => from.Toward(to, 1 + BankHead / from.To(to));
    }

    private sealed class Edge(List<PlacePoint> points, int rank, double width, bool railway)
    {
        internal List<PlacePoint> Points { get; set; } = points;
        internal int Rank { get; } = rank;
        internal double Width { get; } = width;
        internal bool Railway { get; } = railway;
    }

    /// <summary>Cuts all lines where they meet. Free ends close to another road lead on to it.</summary>
    private static List<Edge> Planar(Lines kept, double edgeMeters)
    {
        Piece[] pieces = [.. kept.Pieces];
        var cuts = new List<double>[pieces.Length];
        for (int i = 0; i < pieces.Length; i++) cuts[i] = [];
        var joins = new List<Edge>();
        for (int i = 0; i < pieces.Length; i++)
        {
            Piece piece = pieces[i];
            foreach (int other in kept.Around(piece.A, piece.B, 1))
            {
                if (other <= i || pieces[other].Line == piece.Line && other == i + 1) continue;
                Piece b = pieces[other];
                double ax = piece.B.X - piece.A.X, az = piece.B.Z - piece.A.Z, bx = b.B.X - b.A.X, bz = b.B.Z - b.A.Z, cross = ax * bz - az * bx;
                if (cross == 0) continue;
                double t = ((b.A.X - piece.A.X) * bz - (b.A.Z - piece.A.Z) * bx) / cross, u = ((b.A.X - piece.A.X) * az - (b.A.Z - piece.A.Z) * ax) / cross;
                if (t is < 0 or > 1 || u is < 0 or > 1) continue;
                cuts[i].Add(t);
                cuts[other].Add(u);
            }
        }
        // The first and the last point of every line.
        for (int i = 0; i < pieces.Length; i++)
            foreach (bool first in (ReadOnlySpan<bool>)[true, false])
            {
                if (first ? i > 0 && pieces[i - 1].Line == pieces[i].Line : i + 1 < pieces.Length && pieces[i + 1].Line == pieces[i].Line) continue;
                PlacePoint end = first ? pieces[i].A : pieces[i].B;
                if (IsBorder(end, edgeMeters)) continue;
                if (kept.Nearest(end, JoinMeters, pieces[i].Rank < MainRanks ? MainRanks : Ranks.Length, pieces[i].Line) is not { } near) continue;
                cuts[near.Piece].Add(near.Share);
                if (near.Point.To(end) > .01) joins.Add(new([end, near.Point], pieces[i].Rank, pieces[i].Width, false));
            }
        var edges = new List<Edge>();
        for (int i = 0; i < pieces.Length; i++)
        {
            Piece piece = pieces[i];
            var points = new List<PlacePoint> { piece.A };
            foreach (double share in cuts[i].Order())
                if (piece.A.Toward(piece.B, share) is var point && point.To(points[^1]) > .01) points.Add(point);
            if (piece.B.To(points[^1]) > .01) points.Add(piece.B); else points[^1] = piece.B;
            for (int k = 1; k < points.Count; k++) edges.Add(new([points[k - 1], points[k]], piece.Rank, piece.Width, piece.Railway));
        }
        edges.AddRange(joins);
        return edges;
    }

    /// <summary>Points that lie close together become one junction, and pieces between two junctions one road.</summary>
    private static List<Edge> Contract(List<Edge> edges)
    {
        // Junctions first, so that a bend beside one moves and not the junction.
        var degree = new SortedDictionary<PlacePoint, (int Count, int Rank)>(PointOrder.Instance);
        foreach (Edge edge in edges)
            foreach (PlacePoint end in (ReadOnlySpan<PlacePoint>)[edge.Points[0], edge.Points[^1]])
            {
                PlacePoint key = Rounded(end);
                (int count, int rank) = degree.GetValueOrDefault(key, (0, int.MaxValue));
                degree[key] = (count + 1, Math.Min(rank, edge.Rank));
            }
        var squares = new Dictionary<(int, int), List<PlacePoint>>();
        var place = new Dictionary<PlacePoint, PlacePoint>();
        foreach (PlacePoint point in degree.OrderBy(static item => item.Value.Count > 2 ? 0 : 1).ThenBy(static item => item.Value.Rank).ThenBy(static item => item.Key, PointOrder.Instance).Select(static item => item.Key))
        {
            (int x, int z) = ((int)Math.Floor(point.X / NodeMeters), (int)Math.Floor(point.Z / NodeMeters));
            PlacePoint? nearest = null;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    foreach (PlacePoint other in squares.GetValueOrDefault((x + dx, z + dz)) ?? [])
                        if (other.To(point) < (nearest is { } best ? best.To(point) : degree[point].Count == 2 ? NodeMeters / 2 : NodeMeters)) nearest = other;
            place[point] = nearest ?? point;
            if (nearest is not null) continue;
            if (!squares.TryGetValue((x, z), out List<PlacePoint>? here)) squares.Add((x, z), here = []);
            here.Add(point);
        }
        var links = new SortedDictionary<(PlacePoint A, PlacePoint B), Edge>(PairOrder.Instance);
        foreach (Edge edge in edges)
        {
            PlacePoint a = place[Rounded(edge.Points[0])], b = place[Rounded(edge.Points[^1])];
            if (a == b) continue;
            if (PointOrder.Instance.Compare(a, b) > 0) (a, b) = (b, a);
            if (!links.TryGetValue((a, b), out Edge? other) || edge.Rank < other.Rank) links[(a, b)] = new([a, b], edge.Rank, edge.Width, edge.Railway);
        }
        return [.. links.Values];
    }

    private static PlacePoint Rounded(PlacePoint point) => new(Math.Round(point.X * 10) / 10, Math.Round(point.Z * 10) / 10);

    /// <summary>Joins pieces to roads and removes stubs, side pieces without a connection and twice the same way.</summary>
    private static void Prune(List<Edge> edges)
    {
        for (int round = 0; round < 8; round++)
        {
            Join(edges, static (a, b) => a.Rank < MainRanks == b.Rank < MainRanks && a.Railway == b.Railway);
            var ends = Ends(edges);
            int before = edges.Count;
            edges.RemoveAll(edge => !edge.Railway && Length(CollectionsMarshal.AsSpan(edge.Points)) < (edge.Rank < MainRanks ? MainStub : StreetStub) &&
                (Free(edge.Points[0]) || Free(edge.Points[^1])));
            edges.RemoveAll(edge => edge.Points[0] == edge.Points[^1] && Length(CollectionsMarshal.AsSpan(edge.Points)) < 60);
            if (edges.Count == before) break;

            bool Free(PlacePoint point) => ends[point].Count == 1;
        }
        // Pieces that the clean-up or the border cut off.
        foreach (List<Edge> part in Parts(edges).Skip(1))
            if (part.Sum(static edge => Length(CollectionsMarshal.AsSpan(edge.Points))) < LostMeters) edges.RemoveAll(part.Contains);
    }

    private static SortedDictionary<PlacePoint, List<Edge>> Ends(List<Edge> edges)
    {
        var ends = new SortedDictionary<PlacePoint, List<Edge>>(PointOrder.Instance);
        foreach (Edge edge in edges)
            foreach (PlacePoint end in (ReadOnlySpan<PlacePoint>)[edge.Points[0], edge.Points[^1]])
            {
                if (!ends.TryGetValue(end, out List<Edge>? here)) ends.Add(end, here = []);
                here.Add(edge);
            }
        return ends;
    }

    private static void Join(List<Edge> edges, Func<Edge, Edge, bool> same)
    {
        var gone = new HashSet<Edge>();
        var grown = new Dictionary<Edge, Edge>();
        foreach ((PlacePoint point, List<Edge> here) in Ends(edges))
        {
            // Lists hold the edges as they were, so an edge that grew is looked up by its own ends.
            if (here.Count != 2 || here[0] == here[1] || !same(here[0], here[1])) continue;
            Edge a = Current(here[0]), b = Current(here[1]);
            if (a == b) continue;
            if (a.Points[0] == point) a.Points.Reverse();
            if (b.Points[^1] == point) b.Points.Reverse();
            a.Points.AddRange(b.Points.Skip(1));
            gone.Add(b);
            grown[b] = a;
        }
        edges.RemoveAll(gone.Contains);

        Edge Current(Edge edge) { while (grown.TryGetValue(edge, out Edge? into)) edge = into; return edge; }
    }

    /// <summary>The connected parts, the longest first.</summary>
    private static List<List<Edge>> Parts(List<Edge> edges)
    {
        var ends = Ends(edges);
        var seen = new HashSet<Edge>();
        var parts = new List<List<Edge>>();
        foreach (Edge first in edges)
        {
            if (!seen.Add(first)) continue;
            var part = new List<Edge> { first };
            for (int i = 0; i < part.Count; i++)
                foreach (PlacePoint end in (ReadOnlySpan<PlacePoint>)[part[i].Points[0], part[i].Points[^1]])
                    foreach (Edge other in ends[end]) if (seen.Add(other)) part.Add(other);
            parts.Add(part);
        }
        return [.. parts.OrderByDescending(static part => part.Sum(static edge => Length(CollectionsMarshal.AsSpan(edge.Points))))];
    }

    /// <summary>Straightens the roads and lays a deck over every water that is too wide for a culvert.</summary>
    private static IEnumerable<PlaceRoad> Finish(List<Edge> edges, WaterAreas waters, double edgeMeters)
    {
        foreach (Edge edge in edges.OrderBy(static edge => edge.Rank).ThenBy(static edge => edge.Points[0], PointOrder.Instance).ThenBy(static edge => edge.Points[^1], PointOrder.Instance)
            .ThenBy(static edge => edge.Points.Count).ThenBy(static edge => edge.Points[1], PointOrder.Instance))
        {
            bool main = edge.Rank < MainRanks;
            double width = edge.Rank switch { 0 or 1 => 16, 2 => 14, 3 => 12, 4 => 10, _ => Math.Min(edge.Width, 9) };
            List<PlacePoint> rest = edge.Points;
            while (waters.Span(rest) is { } span && span.Start.To(span.End) >= SmallestSpan)
            {
                double length = span.Start.To(span.End);
                PlacePoint start = span.End.Toward(span.Start, 1 + BankHead / length), end = span.Start.Toward(span.End, 1 + BankHead / length);
                // A junction right at the bank is the bank head itself.
                start = rest[0].To(span.Start) <= 2.5 * BankHead ? rest[0] : Inside(start);
                end = rest[^1].To(span.End) <= 2.5 * BankHead ? rest[^1] : Inside(end);
                List<PlacePoint> before = [.. rest.Take(span.Before + 1).Where((point, i) => point != start && (i == 0 || point.To(start) > BankHead && point.To(end) > start.To(end))), start];
                if (before.Count > 1) yield return new(Simplify(before), width, main);
                yield return new([start, end], width, main, true, edge.Railway);
                PlacePoint last = rest[^1];
                rest = [end, .. rest.Skip(span.After).Where(point => point != end && (point == last || point.To(end) > BankHead && point.To(start) > start.To(end)))];
                if (rest.Count < 2) break;
            }
            if (rest.Count > 1) yield return new(Simplify(rest), width, main);
        }

        PlacePoint Inside(PlacePoint point) => new(Math.Clamp(point.X, Inset, edgeMeters - Inset), Math.Clamp(point.Z, Inset, edgeMeters - Inset));
    }

    private static bool IsBorder(PlacePoint point, double edge) => point.X <= Inset + 1 || point.Z <= Inset + 1 || point.X >= edge - Inset - 1 || point.Z >= edge - Inset - 1;

    private static double Length(ReadOnlySpan<PlacePoint> points)
    {
        double length = 0;
        for (int i = 1; i < points.Length; i++) length += points[i - 1].To(points[i]);
        return length;
    }

    private static PlacePoint[] Resample(PlacePoint[] points)
    {
        var result = new List<PlacePoint> { points[0] };
        for (int i = 1; i < points.Length; i++)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(points[i - 1].To(points[i]) / SampleMeters));
            for (int step = 1; step <= steps; step++) result.Add(step == steps ? points[i] : points[i - 1].Toward(points[i], step / (double)steps));
        }
        return [.. result];
    }

    /// <summary>Leaves out points that lie almost on the line between their neighbours.</summary>
    private static PlacePoint[] Simplify(List<PlacePoint> points)
    {
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var open = new Stack<(int, int)>([(0, points.Count - 1)]);
        while (open.TryPop(out (int First, int Last) part))
        {
            int farthest = -1;
            double distance = Tolerance;
            for (int i = part.First + 1; i < part.Last; i++)
                if (OnLine(points[i], points[part.First], points[part.Last]).Point.To(points[i]) is var off && off > distance) (farthest, distance) = (i, off);
            if (farthest < 0) continue;
            keep[farthest] = true;
            open.Push((part.First, farthest));
            open.Push((farthest, part.Last));
        }
        return [.. points.Where((_, i) => keep[i])];
    }

    private static (PlacePoint Point, double Share) OnLine(PlacePoint point, PlacePoint a, PlacePoint b)
    {
        double x = b.X - a.X, z = b.Z - a.Z, length = x * x + z * z;
        double share = length == 0 ? 0 : Math.Clamp(((point.X - a.X) * x + (point.Z - a.Z) * z) / length, 0, 1);
        return (a.Toward(b, share), share);
    }

    /// <summary>The kept lines, listed in the squares that they touch.</summary>
    private sealed class Lines
    {
        private const double Square = 64;
        private readonly Dictionary<(int X, int Z), List<int>> _squares = [];
        private int _lines;

        internal List<Piece> Pieces { get; } = [];

        internal void Add(PlacePoint[] points, int rank, double width, bool railway)
        {
            for (int i = 1; i < points.Length; i++)
            {
                if (points[i - 1] == points[i]) continue;
                foreach ((int, int) square in Squares(points[i - 1], points[i], 0))
                {
                    if (!_squares.TryGetValue(square, out List<int>? here)) _squares.Add(square, here = []);
                    here.Add(Pieces.Count);
                }
                Pieces.Add(new(points[i - 1], points[i], rank, width, railway, _lines));
            }
            _lines++;
        }

        internal SortedSet<int> Around(PlacePoint a, PlacePoint b, double reach)
        {
            var result = new SortedSet<int>();
            foreach ((int, int) square in Squares(a, b, reach)) if (_squares.TryGetValue(square, out List<int>? here)) result.UnionWith(here);
            return result;
        }

        internal bool Beside(PlacePoint point, PlacePoint before, PlacePoint after, double reach)
        {
            double x = after.X - before.X, z = after.Z - before.Z, length = before.To(after);
            foreach (int index in Around(point, point, reach))
            {
                Piece piece = Pieces[index];
                if (OnLine(point, piece.A, piece.B).Point.To(point) > reach) continue;
                double along = Math.Abs(x * (piece.B.X - piece.A.X) + z * (piece.B.Z - piece.A.Z));
                if (along >= Parallel * length * piece.A.To(piece.B)) return true;
            }
            return false;
        }

        internal (PlacePoint Point, int Piece, double Share)? Nearest(PlacePoint point, double reach, int ranks = int.MaxValue, int except = -1)
        {
            (PlacePoint, int, double)? best = null;
            double distance = reach;
            foreach (int index in Around(point, point, reach))
            {
                if (Pieces[index].Rank >= ranks || Pieces[index].Line == except) continue;
                (PlacePoint on, double share) = OnLine(point, Pieces[index].A, Pieces[index].B);
                if (on.To(point) >= distance) continue;
                (best, distance) = ((on, index, share), on.To(point));
            }
            return best;
        }

        private static IEnumerable<(int, int)> Squares(PlacePoint a, PlacePoint b, double reach)
        {
            for (int z = Of(Math.Min(a.Z, b.Z) - reach); z <= Of(Math.Max(a.Z, b.Z) + reach); z++)
                for (int x = Of(Math.Min(a.X, b.X) - reach); x <= Of(Math.Max(a.X, b.X) + reach); x++) yield return (x, z);
            static int Of(double value) => (int)Math.Floor(value / Square);
        }
    }

    private sealed class PointOrder : IComparer<PlacePoint>
    {
        internal static readonly PointOrder Instance = new();
        public int Compare(PlacePoint a, PlacePoint b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z);
    }

    private sealed class PairOrder : IComparer<(PlacePoint A, PlacePoint B)>
    {
        internal static readonly PairOrder Instance = new();
        public int Compare((PlacePoint A, PlacePoint B) a, (PlacePoint A, PlacePoint B) b) =>
            PointOrder.Instance.Compare(a.A, b.A) is var first && first != 0 ? first : PointOrder.Instance.Compare(a.B, b.B);
    }

    /// <summary>The surfaces of all waters of a place.</summary>
    private sealed class WaterAreas(PlaceSource source)
    {
        private const double Step = 2, LargestPier = 24;
        private readonly (double Left, double Right, double Top, double Bottom, PlaceArea Area)[] _areas = [.. source.Waters.Select(static area =>
        {
            IEnumerable<int> x = area.Outline.Where(static (_, i) => i % 2 == 0), z = area.Outline.Where(static (_, i) => i % 2 == 1);
            return (x.Min() / 10.0, x.Max() / 10.0, z.Min() / 10.0, z.Max() / 10.0, area);
        })];

        private bool IsWet(PlacePoint point) => Array.Exists(_areas, item => point.X >= item.Left && point.X <= item.Right && point.Z >= item.Top && point.Z <= item.Bottom &&
            Contains(item.Area.Outline, point) && !Array.Exists(item.Area.Holes, hole => Contains(hole, point)));

        /// <summary>The widest water under a line, with the last point before it and the first one behind it.</summary>
        internal (PlacePoint Start, PlacePoint End, int Before, int After)? Span(IReadOnlyList<PlacePoint> line)
        {
            (PlacePoint Start, PlacePoint End, int Before, int After)? best = null, now = null;
            for (int i = 1; i < line.Count; i++)
            {
                int steps = Math.Max(1, (int)Math.Ceiling(line[i - 1].To(line[i]) / Step));
                for (int step = 0; step <= steps; step++)
                {
                    PlacePoint point = line[i - 1].Toward(line[i], step / (double)steps);
                    if (!IsWet(point)) continue;
                    now = now is { } open && open.End.To(point) <= LargestPier ? open with { End = point, After = i } : (point, point, i - 1, i);
                    if (best is not { } widest || now.Value.Start.To(point) > widest.Start.To(widest.End)) best = now;
                }
            }
            return best;
        }

        private static bool Contains(int[] outline, PlacePoint point)
        {
            bool inside = false;
            double x = point.X * 10, z = point.Z * 10;
            for (int i = 0, j = outline.Length - 2; i < outline.Length; j = i, i += 2)
                if (outline[i + 1] > z != outline[j + 1] > z && x < (outline[j] - (double)outline[i]) * (z - outline[i + 1]) / (outline[j + 1] - (double)outline[i + 1]) + outline[i]) inside = !inside;
            return inside;
        }
    }
}
