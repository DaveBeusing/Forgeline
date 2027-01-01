using System.Globalization;
using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// The ground, roads, waters and bridges of a real place in the terms of the game. Starts, deposits and houses are not part of it.
/// </summary>
public sealed record PlaceInfrastructure(
    PlaceTerrainOutput Ground,
    BattlefieldRoadNodeDefinition[] RoadNodes,
    BattlefieldRoadEdgeDefinition[] RoadEdges,
    BattlefieldCrossingDefinition[] Crossings,
    SettlementStreet[] Streets,
    MapRiver[] Rivers,
    MapWaterArea[] Waters,
    AxisAlignedBounds[] WaterBlockers,
    SettlementObject[] Tracks)
{
    private const int Cell = 16;
    /// <summary>A long bridge consists of parts of about this length. Each one breaks and is repaired on its own.</summary>
    private const double SectionMeters = 64;
    /// <summary>Cells whose middle lies this close to the axis of a deck are open. Even a diagonal deck has a way without corners.</summary>
    private const double DeckWay = 14;
    private const float Inset = 1, RiverSpeed = 1.2f;
    /// <summary>Vehicles can drive through water up to this depth.</summary>
    private const float FordableMeters = .6f;
    private const int WetSamples = 4;
    private const double SmallestWater = 100, PierReach = 40;

    public static PlaceInfrastructure Create(PlaceSource source, PlaceTerrainRecipe? recipe = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        PlaceRoadNetwork network = PlaceRoadNetwork.Create(source);
        PlaceTerrainOutput ground = PlaceTerrainFactory.Create(source, (recipe ?? new()) with { Network = network });
        var graph = new Graph(ground);
        var streets = new List<SettlementStreet>();
        var crossings = new List<BattlefieldCrossingDefinition>();
        var decks = new List<(PlacePoint A, PlacePoint B)>();
        var arches = new List<SettlementObject>();
        SettlementFootprint[] landmarks = PlaceLandmarks.Walls(source, ground);
        PlaceRoad[] bridges = [.. network.Roads.Where(static road => road.Bridge)];
        foreach (PlaceRoad road in network.Roads)
        {
            if (road.Bridge)
            {
                AddBridge(road, Array.IndexOf(bridges, road));
                continue;
            }
            for (int i = 1; i < road.Points.Length; i++)
            {
                if (road.Main) graph.Link(road.Points[i - 1], road.Points[i], null, Capacity(road));
                else foreach ((PlacePoint a, PlacePoint b) in PlaceLandmarks.Outside(landmarks, road.Points[i - 1], road.Points[i]))
                    streets.Add(new(Millimeters(a.X), Millimeters(a.Z), Millimeters(b.X), Millimeters(b.Z), Millimeters(road.WidthMeters)));
            }
        }
        MapRiver[] rivers = FindRivers(source, ground);
        return new(ground, graph.Nodes, graph.Edges, [.. crossings], [.. streets], rivers, FindWaters(source, ground, decks), Blockers(source, ground, decks),
            [.. PlaceRailways.Create(source, ground, landmarks, network.Roads.SelectMany(static road => road.Points.Zip(road.Points.Skip(1), (a, b) => (a, b, road.WidthMeters))), source.EdgeMeters), .. arches]);

        void AddBridge(PlaceRoad road, int bridge)
        {
            PlacePoint start = road.Points[0], end = road.Points[^1];
            decks.Add((start, end));
            int sections = Math.Max(1, (int)Math.Round(road.LengthMeters / SectionMeters));
            PlacePoint[] joints = [.. Enumerable.Range(0, sections + 1).Select(joint => new PlacePoint(start.X + (end.X - start.X) * joint / sections, start.Z + (end.Z - start.Z) * joint / sections))];
            if (road.Railway) arches.AddRange(PlaceRailways.Arches(joints, ground));
            for (int section = 0; section < sections; section++)
            {
                string part = string.Create(CultureInfo.InvariantCulture, $"bridge{bridge}.section{section}");
                string edge = graph.Link(joints[section], joints[section + 1], part, Capacity(road));
                float x = (float)(joints[section].X + joints[section + 1].X) / 2, z = (float)(joints[section].Z + joints[section + 1].Z) / 2;
                crossings.Add(new("crossing." + part, string.Create(CultureInfo.InvariantCulture, $"Bridge {bridge + 1} Section {section + 1}"), new(x, ground.Height(x, z), z),
                    Passage(joints[section], joints[section + 1]), edge, true, true, 80));
            }
        }
    }

    /// <summary>A map with this ground, for places of the starts and deposits that somebody else chose.</summary>
    /// <remarks>A map with houses needs navigation cells of <see cref="PlaceBuildings.NavigationCellMeters"/>, or its narrow streets are closed.</remarks>
    public BattlefieldDefinition CreateMap(BattlefieldMapMetadata metadata, BattlefieldStartPosition[] starts, BattlefieldResourceDepositDefinition[] deposits, BattlefieldSiteDefinition[] sites,
        PlaceBuildings? houses = null, PlaceScenery? scenery = null, string? biomeProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(starts);
        var visual = new BattlefieldTerrainVisualDefinition("place.production.v1", BattlefieldTerrainControlEncoding.RgbaFourLayer, 4, 33,
            ["material.world.terrain.grass_ground", "material.world.terrain.dirt", "material.world.terrain.rock", "material.world.terrain.gravel"]) { BiomeProfileId = biomeProfileId };
        return new(metadata, starts, deposits, [], sites, RoadNodes, RoadEdges, Crossings,
            [.. starts.Select(static start => new BattlefieldObjectiveDefinition(string.Create(CultureInfo.InvariantCulture, $"objective.{start.Player.Value}"), start.Player, start.CommandCorePosition))], [.. WaterBlockers, .. houses?.Obstacles ?? [], .. deposits.Select(static deposit => ProceduralStrategicLayoutGenerator.DepositObstacle(deposit))], visual)
        {
            Rivers = Rivers, Waters = Waters, TacticalAreas = new([], Ground.LandUse.Woods), Settlement = new([.. Tracks, .. houses?.Objects ?? [], .. scenery?.Objects ?? []], Streets, scenery?.Fields ?? [], [], houses?.Obstacles ?? [], null) { ExactObstacles = true }
        };
    }

    private static double Capacity(PlaceRoad road) => road.WidthMeters >= 14 ? 160 : road.WidthMeters >= 12 ? 120 : 80;

    private static int Millimeters(double meters) => (int)Math.Round(meters * 1000);

    /// <summary>The cells of one part of a deck.</summary>
    private static AxisAlignedBounds Passage(PlacePoint a, PlacePoint b)
    {
        int left = int.MaxValue, right = int.MinValue, top = int.MaxValue, bottom = int.MinValue;
        for (int row = CellOf(Math.Min(a.Z, b.Z) - DeckWay); row <= CellOf(Math.Max(a.Z, b.Z) + DeckWay); row++)
            for (int column = CellOf(Math.Min(a.X, b.X) - DeckWay); column <= CellOf(Math.Max(a.X, b.X) + DeckWay); column++)
            {
                if (Distance(a, b, column * Cell + Cell / 2, row * Cell + Cell / 2, true) > DeckWay) continue;
                (left, right, top, bottom) = (Math.Min(left, column), Math.Max(right, column), Math.Min(top, row), Math.Max(bottom, row));
            }
        return new(new(left * Cell + Inset, -64, top * Cell + Inset), new((right + 1) * Cell - Inset, 256, (bottom + 1) * Cell - Inset));

        static int CellOf(double meters) => (int)Math.Floor(meters / Cell);
    }

    /// <summary>Distance of a point from the axis. With <paramref name="within"/> it has to lie between both ends.</summary>
    private static double Distance(PlacePoint a, PlacePoint b, double x, double z, bool within)
    {
        double alongX = b.X - a.X, alongZ = b.Z - a.Z, length = alongX * alongX + alongZ * alongZ, share = ((x - a.X) * alongX + (z - a.Z) * alongZ) / length;
        if (within && share is < 0 or > 1) return double.PositiveInfinity;
        double offX = x - a.X - alongX * share, offZ = z - a.Z - alongZ * share;
        return Math.Sqrt(offX * offX + offZ * offZ);
    }

    /// <summary>Every cell with deep water, except on the way over a deck. Equal rows are joined.</summary>
    private static AxisAlignedBounds[] Blockers(PlaceSource source, PlaceTerrainOutput ground, List<(PlacePoint A, PlacePoint B)> decks)
    {
        int cells = source.EdgeMeters / Cell;
        var open = new Dictionary<(int From, int To), int>();
        var result = new List<AxisAlignedBounds>();
        for (int row = 0; row <= cells; row++)
        {
            var now = new HashSet<(int, int)>();
            for (int from = 0; row < cells && from < cells; from++)
            {
                if (!IsBlocked(from, row)) continue;
                int to = from + 1;
                while (to < cells && IsBlocked(to, row)) to++;
                now.Add((from, to));
                from = to;
            }
            foreach (((int from, int to), int top) in open.Where(run => !now.Contains(run.Key)).OrderBy(static run => run.Key).ToArray())
            {
                // Obstacles keep half a meter of clearance. The inset keeps the cells beside them open.
                result.Add(new(new(from * Cell + Inset, -64, top * Cell + Inset), new(to * Cell - Inset, 256, row * Cell - Inset)));
                open.Remove((from, to));
            }
            foreach ((int, int) run in now) open.TryAdd(run, row);
        }
        return [.. result];

        bool IsBlocked(int column, int row)
        {
            int wet = 0;
            for (int z = 0; z < 4; z++)
                for (int x = 0; x < 4; x++)
                    if (ground.WaterDepth(column * Cell + x * 4 + 2, row * Cell + z * 4 + 2) > FordableMeters) wet++;
            return wet >= WetSamples && !decks.Exists(deck => Distance(deck.A, deck.B, column * Cell + Cell / 2, row * Cell + Cell / 2, true) <= DeckWay);
        }
    }

    /// <summary>
    /// Middle and width of the river on lines across the map and its margin. The survey cuts it into several areas, and harbours open into
    /// it, so every line continues with the stretch of water that shares the most with the line before.
    /// </summary>
    private static MapRiver[] FindRivers(PlaceSource source, PlaceTerrainOutput ground)
    {
        int[] areas = [.. Enumerable.Range(0, source.Waters.Count).Where(area => source.Waters[area].Class == "river")];
        if (areas.Length == 0) return [];
        int low = -source.MarginMeters / Cell, high = (source.EdgeMeters + source.MarginMeters) / Cell;
        var lines = new List<(double From, double To)>[high - low + 1];
        for (int line = 0; line < lines.Length; line++)
        {
            var found = new List<(double From, double To)>();
            foreach (int area in areas)
            {
                double[] sides = Sides(source.Waters[area].Outline, (low + line) * Cell * 10 + 1);
                for (int i = 0; i + 1 < sides.Length; i += 2) found.Add((sides[i] / 10, sides[i + 1] / 10));
            }
            lines[line] = [];
            foreach ((double from, double to) in found.Order())
                if (lines[line].Count > 0 && from - lines[line][^1].To < PlaceSource.SpacingMeters) lines[line][^1] = (lines[line][^1].From, Math.Max(to, lines[line][^1].To));
                else lines[line].Add((from, to));
        }
        // The widest water on the middle line of the map.
        int start = source.EdgeMeters / 2 / Cell - low;
        if (lines[start].Count == 0) return [];
        var way = new (double From, double To)?[lines.Length];
        way[start] = lines[start].MaxBy(static stretch => stretch.To - stretch.From);
        foreach (int step in (ReadOnlySpan<int>)[-1, 1])
            for (int line = start + step; line >= 0 && line < lines.Length && way[line - step] is { } last; line += step)
                foreach ((double From, double To) stretch in lines[line])
                    if (Shared(stretch, last) > (way[line] is { } best ? Shared(best, last) : 0)) way[line] = stretch;
        var points = new List<RiverPoint>();
        for (int line = 0; line < way.Length; line++)
            if (way[line] is { } stretch) points.Add(new((float)(stretch.From + stretch.To) / 2, (low + line) * Cell, (float)(stretch.To - stretch.From), 5));
        // A river that ends on the map divides nothing.
        if (points[0].Z > 0 || points[^1].Z < source.EdgeMeters) return [];
        float level = areas.Select(area => ground.Waters.First(water => water.Area == area)).MaxBy(water => source.Waters[water.Area].Outline.Length).LevelMillimeters / 1000f;
        return [new("river.0", points, level, Flow(source))];

        static double Shared((double From, double To) a, (double From, double To) b) => Math.Min(a.To, b.To) - Math.Max(a.From, b.From);
    }

    // The line of a river in the source follows the water.
    private static float Flow(PlaceSource source) =>
        source.Watercourses.Where(static line => line.Class == "river").OrderByDescending(static line => Math.Abs(line.Points[^1] - line.Points[1])).FirstOrDefault() is { } river && river.Points[^1] < river.Points[1]
            ? -RiverSpeed : RiverSpeed;

    private static double[] Sides(int[] outline, double z)
    {
        var sides = new List<double>();
        for (int i = 0, j = outline.Length - 2; i < outline.Length; j = i, i += 2)
            if (outline[i + 1] <= z != outline[j + 1] <= z) sides.Add(outline[i] + (z - outline[i + 1]) * (outline[j] - outline[i]) / (outline[j + 1] - (double)outline[i + 1]));
        sides.Sort();
        return [.. sides];
    }

    private static MapWaterArea[] FindWaters(PlaceSource source, PlaceTerrainOutput ground, List<(PlacePoint A, PlacePoint B)> decks)
    {
        return [.. Enumerable.Range(0, source.Waters.Count).Where(area => Size(source.Waters[area].Outline) >= SmallestWater)
            .Select(area => new MapWaterArea(string.Create(CultureInfo.InvariantCulture, $"water.{area}"), ground.Waters.First(water => water.Area == area).LevelMillimeters / 1000f,
                source.Waters[area].Class == "river", source.Waters[area].Outline, [.. source.Waters[area].Holes.Where(hole => !decks.Exists(deck => IsPier(hole, deck)))]))];

        // The bridges bring their own piers.
        static bool IsPier(int[] hole, (PlacePoint A, PlacePoint B) deck)
        {
            for (int i = 0; i < hole.Length; i += 2) if (Distance(deck.A, deck.B, hole[i] / 10d, hole[i + 1] / 10d, false) > PierReach) return false;
            return true;
        }

        static double Size(int[] outline)
        {
            double size = 0;
            for (int i = 0, j = outline.Length - 2; i < outline.Length; j = i, i += 2) size += (double)outline[j] * outline[i + 1] - (double)outline[i] * outline[j + 1];
            return Math.Abs(size) / 200;
        }
    }

    private sealed class Graph(PlaceTerrainOutput ground)
    {
        private readonly Dictionary<PlacePoint, string> _keys = [];
        private readonly List<BattlefieldRoadNodeDefinition> _nodes = [];
        private readonly Dictionary<string, BattlefieldRoadEdgeDefinition> _edges = [];

        internal BattlefieldRoadNodeDefinition[] Nodes => [.. _nodes];
        internal BattlefieldRoadEdgeDefinition[] Edges => [.. _edges.Values];

        internal string Link(PlacePoint a, PlacePoint b, string? key, double capacity)
        {
            string from = Node(a), to = Node(b);
            key ??= string.CompareOrdinal(from, to) < 0 ? from + ".to." + to : to + ".to." + from;
            double x = b.X - a.X, z = b.Z - a.Z;
            _edges.TryAdd(key, new(key, from, to, Math.Sqrt(x * x + z * z), capacity));
            return key;
        }

        private string Node(PlacePoint point)
        {
            if (_keys.TryGetValue(point, out string? key)) return key;
            _keys.Add(point, key = string.Create(CultureInfo.InvariantCulture, $"road.{_nodes.Count}"));
            _nodes.Add(new(key, new((float)point.X, ground.Height((float)point.X, (float)point.Z), (float)point.Z)));
            return key;
        }
    }
}
