using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// Builds villages, towns, housing estates, factories, farms and fields around the roads of a qualified layout.
/// All decisions use integers and the map seed, so the same recipe always gives the same map.
/// </summary>
public static class SettlementGenerator
{
    public const int LowestDensityPermille = 250, HighestDensityPermille = 2000;
    public const string CountrysideProfile = "settlement.countryside.v1";
    public const string TownProfile = "settlement.town.v1";
    public const string IndustrialProfile = "settlement.industrial.v1";
    /// <summary>Walled yards, markets and palm gardens. Belongs to maps with the desert climate.</summary>
    public const string DesertProfile = "settlement.desert.v1", DesertTownProfile = "settlement.desert_town.v1";

    public static bool IsDesert(string? id) => id is DesertProfile or DesertTownProfile;
    /// <summary>A later attempt uses other places when the strategic audit rejects a plan. The last ones also move the towns away from the middle and build fewer.</summary>
    public const int MaximumAttempts = 8;

    public static bool IsProfile(string id) => id is CountrysideProfile or TownProfile or IndustrialProfile || IsDesert(id);

    public static SettlementPlan Generate(BattlefieldDefinition map, ITerrainQuery terrain, WorldGenerationRecipe recipe,
        string profile, int attempt = 0, int densityPermille = 1000, string? composition = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentOutOfRangeException.ThrowIfNegative(attempt);
        if (!IsProfile(profile)) throw new ArgumentException("Unknown settlement profile.", nameof(profile));
        if (!MapCompositionProfiles.IsKnown(composition)) throw new ArgumentException("Unknown composition profile.", nameof(composition));
        return new SettlementBuilder(map, terrain, recipe, attempt, cancellationToken).Build(profile, densityPermille, composition is not null);
    }

    /// <summary>Adds the places to a map: scenery, obstacles and cover.</summary>
    internal static BattlefieldDefinition Apply(BattlefieldDefinition map, SettlementPlan plan, int mapRevision)
    {
        // Infantry finds cover between houses. Farms are too small for an area of their own.
        var cover = plan.Places.Where(place => place.Kind != SettlementKind.Farm)
            .Take(TacticalAreaSet.MaximumAreas - map.TacticalAreas.Areas.Count)
            .Select((place, index) => new TacticalAreaDefinition(FormattableString.Invariant($"cover.settlement.{index:00}"),
                place.Kind + " cover", place.Bounds, .85, false));
        return new(map.Metadata, map.Starts.ToArray(), map.Resources.ToArray(), map.WorldObjects.ToArray(), map.Sites.ToArray(),
            map.RoadNodes.ToArray(), map.RoadEdges.ToArray(), map.Crossings.ToArray(), map.Objectives.ToArray(),
            [.. map.StaticNavigationObstacles, .. plan.Obstacles], map.TerrainVisual)
        { MapRevision = mapRevision, TacticalAreas = new([.. map.TacticalAreas.Areas, .. cover]), Settlement = plan, Rivers = map.Rivers, Coast = map.Coast };
    }
}

/// <summary>Bounded integer draws from one stream of the map seed.</summary>
internal sealed class SettlementDraw(WorldGenerationSequence sequence)
{
    /// <summary>From minimum up to and including maximum.</summary>
    internal int Range(int minimum, int maximum) => minimum + (int)(sequence.NextUInt64() % (ulong)(maximum - minimum + 1));
    internal bool Chance(int percent) => Range(0, 99) < percent;
    internal T Pick<T>(IReadOnlyList<T> items) => items[Range(0, items.Count - 1)];
}

internal sealed partial class SettlementBuilder
{
    private const int Meter = 1000;
    private const int QuarterTurn = SettlementFrame.Steps / 4, HalfTurn = SettlementFrame.Steps / 2;
    private const ulong Stream = 0x534554;
    // Distances from the centre of a road or street.
    private const int RoadHalfWidth = 15 * Meter, RoadsideHalfWidth = 22 * Meter, StreetHalfWidth = 8 * Meter;
    private const int TownStreet = 11 * Meter, LocalStreet = 8500, VillageLane = 6500;
    /// <summary>Two opposite fronts leave a complete 16 m navigation cell free between them.</summary>
    private const int FrontDistance = 17 * Meter;
    /// <summary>Links of generated roads are one navigation cell long.</summary>
    private const int LongestCellLink = 24 * Meter;
    private const int FieldTile = 8 * Meter, LargestFieldStep = 450, LargestEarthworkStep = 400;
    private const int BridgeBonus = 40;
    private const int SlopeCell = 16;
    private const float SteepestNormal = .9925f;
    private const SettlementUse Occupied = SettlementUse.Reserved | SettlementUse.Road | SettlementUse.Building | SettlementUse.Street | SettlementUse.Object;

    private static readonly string[] Houses = ["house_cottage", "house_farm", "house_village", "house_villa", "house_log", "house_blue", "house_village", "house_cottage"];
    private static readonly string[] Ruins = ["house_shell", "house_shell_low"];
    private static readonly string[] TownFronts = ["shop_corner", "shop_plaster", "shop_tall", "house_row", "apartment_brick", "shop_long", "house_row"];
    private static readonly string[] CityFronts = ["shop_tall", "shop_plaster", "apartment_brick", "shop_corner", "office", "apartment_mid"];
    private static readonly string[] Halls = ["hall_works", "hall_store", "hall_saw", "hall_store"];
    private static readonly string[] Cars = ["car_sedan", "car_hatch", "car_wagon", "car_sedan", "car_wagon", "van"];
    private static readonly string[] Trees = ["tree_autumn", "tree_summer", "tree_summer", "tree_autumn", "tree_poplar"];
    private static readonly string[] AvenueTrees = ["tree_autumn", "tree_poplar", "tree_summer"];
    private static readonly string[] Fences = ["fence_timber", "fence_stone", "fence_timber"];

    private readonly BattlefieldDefinition _map;
    private readonly ITerrainQuery _terrain;
    private readonly WorldGenerationRandom _random;
    private readonly int _attempt, _widthMeters, _heightMeters, _maximumObjects, _maximumObstacles;
    private readonly CancellationToken _cancellation;
    private readonly SettlementRaster _raster;
    private readonly bool[] _steep;
    private readonly List<RoadPoint[]> _roads;
    private readonly RoadPoint[] _roadPoints;
    // Both are empty on a map without a river, whose settlements stay where they always were.
    private readonly RoadPoint[] _bridgeRoads, _banks;
    private readonly List<SettlementObject> _objects = [];
    private readonly List<SettlementStreet> _streets = [];
    private readonly List<SettlementGround> _grounds = [];
    private readonly List<SettlementPlace> _places = [];
    private readonly List<AxisAlignedBounds> _obstacles = [];
    private readonly List<SettlementFrame> _farmland = [];

    private readonly record struct RoadPoint(long X, long Z, int Step);

    internal SettlementBuilder(BattlefieldDefinition map, ITerrainQuery terrain, WorldGenerationRecipe recipe, int attempt,
        CancellationToken cancellation)
    {
        _map = map; _terrain = terrain; _attempt = attempt; _cancellation = cancellation;
        _random = new(recipe);
        _widthMeters = (int)map.Metadata.WidthMeters;
        _heightMeters = (int)map.Metadata.HeightMeters;
        _maximumObjects = SettlementPlan.MaximumFor(SettlementPlan.MaximumObjects, _widthMeters, _heightMeters);
        _maximumObstacles = SettlementPlan.MaximumFor(SettlementPlan.MaximumObstacles, _widthMeters, _heightMeters);
        _raster = new(_widthMeters, _heightMeters);
        _steep = Steepness();
        Reserve();
        _roads = TraceRoads(map);
        _roadPoints = [.. _roads.SelectMany(r => r)];
        var bridges = map.Rivers.Count == 0 ? [] : map.Crossings.Select(c => (X: Millimeters(c.Position.X), Z: Millimeters(c.Position.Z))).ToArray();
        _bridgeRoads = [.. _roadPoints.Where(p => bridges.Any(b => Length(p.X - b.X, p.Z - b.Z) is > 90 * Meter and < 420 * Meter))];
        _banks = [.. map.Rivers.SelectMany(river => Enumerable.Range(1, _heightMeters / 48 - 1).Select(i =>
        {
            RiverPoint before = river.At(i * 48 - 24), at = river.At(i * 48), after = river.At(i * 48 + 24);
            return new RoadPoint(Millimeters(at.X), Millimeters(at.Z), SettlementFrame.Along(Millimeters(after.X - before.X), Millimeters(after.Z - before.Z)));
        }))];
    }

    internal SettlementPlan Build(string profile, int densityPermille = 1000, bool composed = false)
    {
        if (SettlementGenerator.IsDesert(profile))
        {
            bool city = profile == SettlementGenerator.DesertTownProfile;
            Repeat(1, city ? 3 : 0, DesertTown, omitted: Math.Max(0, _attempt - SettlementGenerator.MaximumAttempts / 2));
            Repeat(2, city ? 3 : 8, DesertVillage);
            Repeat(5, city ? 8 : 18, DesertFarm);
            densityPermille = 1000;
            Repeat(6, 26, DesertGrove);
            Repeat(8, 220, DesertRocks);
            for (int road = 0; road < _roads.Count; road++) LineRoad(_roads[road], Draw(7, road), trees: false);
            if (composed) Compose(desert: true);
            return new([.. _objects], [.. _streets], [.. _grounds], [.. _places], [.. _obstacles], _raster);
        }
        // Numbers for a map of 3072 m; other sizes scale with the area.
        var (villages, towns, estates, factories, farms, fields) = profile switch
        {
            SettlementGenerator.TownProfile => (2, 3, 4, 2, 6, 30),
            SettlementGenerator.IndustrialProfile => (3, 0, 3, 7, 6, 30),
            _ => (6, 0, 1, 1, 14, 84)
        };
        // Towns are the only places large enough to make the way to a deposit much longer for one side.
        Repeat(1, towns, Town, omitted: Math.Max(0, _attempt - SettlementGenerator.MaximumAttempts / 2));
        Repeat(2, villages, Village);
        Repeat(3, factories, Factory);
        Repeat(4, estates, Estate);
        Repeat(5, farms, Farm);
        densityPermille = 1000;
        Repeat(6, fields, Field);
        for (int road = 0; road < _roads.Count; road++) LineRoad(_roads[road], Draw(7, road));
        if (composed) Compose(desert: false);
        return new([.. _objects], [.. _streets], [.. _grounds], [.. _places], [.. _obstacles], _raster);

        void Repeat(int feature, int count, Action<SettlementDraw> build, int omitted = 0)
        {
            long area = (long)_widthMeters * _heightMeters;
            const long reference = 3072L * 3072;
            count = count == 0 ? 0 : (int)Math.Max(1, (count * area * densityPermille / 1000 + reference / 2) / reference) - omitted;
            for (int index = 0; index < count; index++)
            {
                _cancellation.ThrowIfCancellationRequested();
                build(Draw(feature, index));
            }
        }
    }

    private SettlementDraw Draw(int feature, int index) =>
        new(_random.CreateStream(WorldGenerationDomain.Props, new(feature, index), Stream + (ulong)_attempt));

    // Preparation -----------------------------------------------------------------------------------------------------

    private bool[] Steepness()
    {
        int columns = _widthMeters / SlopeCell, rows = _heightMeters / SlopeCell;
        var result = new bool[columns * rows];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                result[row * columns + column] = IsSteep(_terrain, (column + .5f) * SlopeCell, (row + .5f) * SlopeCell);
        return result;
    }

    /// <summary>Nothing is built on ground like this.</summary>
    internal static bool IsSteep(ITerrainQuery terrain, float x, float z) => !terrain.TrySampleNormal(x, z, out var normal) || !(normal.Y >= SteepestNormal);

    private bool IsSteep(long x, long z)
    {
        long column = x / (SlopeCell * Meter), row = z / (SlopeCell * Meter);
        int columns = _widthMeters / SlopeCell;
        return x < 0 || z < 0 || column >= columns || row >= _heightMeters / SlopeCell || _steep[row * columns + column];
    }

    /// <summary>The base and its nearby deposits stay one open area for construction, conveyors and trucks.</summary>
    internal static (Vector3 Minimum, Vector3 Maximum) StartGround(BattlefieldDefinition map, BattlefieldStartPosition start)
    {
        var (minimum, maximum) = (start.BuildArea.Minimum, start.BuildArea.Maximum);
        foreach (var deposit in map.Resources)
        {
            if (deposit.Contested || Vector2.Distance(new(deposit.Center.X, deposit.Center.Z), new(start.Position.X, start.Position.Z)) > 512) continue;
            minimum = Vector3.Min(minimum, deposit.Center - new Vector3(60));
            maximum = Vector3.Max(maximum, deposit.Center + new Vector3(60));
        }
        return (minimum, maximum);
    }

    private void Reserve()
    {
        void Area(float minX, float minZ, float maxX, float maxZ, int padding)
        {
            long x0 = Millimeters(minX) - padding, x1 = Millimeters(maxX) + padding, z0 = Millimeters(minZ) - padding, z1 = Millimeters(maxZ) + padding;
            _raster.Fill(new((x0 + x1) / 2, (z0 + z1) / 2, 0), (x1 - x0) / 2, (z1 - z0) / 2, SettlementUse.Reserved);
        }
        const float border = 24;
        Area(0, 0, _widthMeters, border, 0);
        Area(0, _heightMeters - border, _widthMeters, _heightMeters, 0);
        Area(0, 0, border, _heightMeters, 0);
        Area(_widthMeters - border, 0, _widthMeters, _heightMeters, 0);
        foreach (var start in _map.Starts)
        {
            var (minimum, maximum) = StartGround(_map, start);
            Area(minimum.X, minimum.Z, maximum.X, maximum.Z, 36 * Meter);
        }
        foreach (var site in _map.Sites)
            Area(site.BuildArea.Minimum.X, site.BuildArea.Minimum.Z, site.BuildArea.Maximum.X, site.BuildArea.Maximum.Z, 20 * Meter);
        foreach (var deposit in _map.Resources)
            Area(deposit.Center.X - 60, deposit.Center.Z - 60, deposit.Center.X + 60, deposit.Center.Z + 60, 16 * Meter);
        foreach (var crossing in _map.Crossings)
            Area(crossing.PassageBounds.Minimum.X, crossing.PassageBounds.Minimum.Z, crossing.PassageBounds.Maximum.X, crossing.PassageBounds.Maximum.Z, 60 * Meter);
        foreach (var obstacle in _map.StaticNavigationObstacles)
            Area(obstacle.Minimum.X, obstacle.Minimum.Z, obstacle.Maximum.X, obstacle.Maximum.Z, 20 * Meter);
        // Towns leave the shore to harbours and landings, and nobody lives on the island.
        if (_map.Coast is { } coast)
            for (int z = 8; z < _heightMeters; z += 16)
                for (int x = 8; x < _widthMeters; x += 16)
                    if (coast.Inland(x, z) < (coast.Share(CoastShore.Harbour, x) > 0 ? MapCoast.HarbourGroundMeters + 20 : 60) || coast.IsIsland(x, z)) Area(x - 8, z - 8, x + 8, z + 8, 0);
        foreach (var item in _map.WorldObjects)
        {
            if (item.Kind == WorldPresentationKind.Decal) continue;
            float half = new Vector2(item.Scale.X, item.Scale.Z).Length() * .5f;
            Area(item.Position.X - half, item.Position.Z - half, item.Position.X + half, item.Position.Z + half, Meter);
        }
        var nodes = _map.RoadNodes.ToDictionary(n => n.Key, n => n.Position, StringComparer.Ordinal);
        foreach (var edge in _map.RoadEdges)
        {
            Vector3 a = nodes[edge.SourceNodeKey], b = nodes[edge.DestinationNodeKey];
            long ax = Millimeters(a.X), az = Millimeters(a.Z), bx = Millimeters(b.X), bz = Millimeters(b.Z);
            var frame = new SettlementFrame((ax + bx) / 2, (az + bz) / 2, SettlementFrame.Along(bx - ax, bz - az));
            long half = Length(bx - ax, bz - az) / 2;
            _raster.Fill(frame, half + RoadHalfWidth, RoadHalfWidth, SettlementUse.Road);
            _raster.Fill(frame, half + RoadsideHalfWidth, RoadsideHalfWidth, SettlementUse.Roadside);
        }
    }

    /// <summary>Follows every road between two junctions. The average of neighbouring cells removes the steps of a diagonal road.</summary>
    private static List<RoadPoint[]> TraceRoads(BattlefieldDefinition map)
    {
        var positions = map.RoadNodes.ToDictionary(n => n.Key, n => (X: Millimeters(n.Position.X), Z: Millimeters(n.Position.Z)), StringComparer.Ordinal);
        // Authored maps draw each link as one straight road between its nodes.
        var crossed = map.Crossings.Select(c => c.LogisticsEdgeKey).ToHashSet(StringComparer.Ordinal);
        if (map.RoadEdges.Any(e => (map.Rivers.Count == 0 || !crossed.Contains(e.Key)) && Length(positions[e.DestinationNodeKey].X - positions[e.SourceNodeKey].X,
            positions[e.DestinationNodeKey].Z - positions[e.SourceNodeKey].Z) > LongestCellLink))
            return [.. map.RoadEdges.Where(e => map.Crossings.All(c => c.LogisticsEdgeKey != e.Key))
                .Select(e => Straight(positions[e.SourceNodeKey], positions[e.DestinationNodeKey]))];
        var neighbors = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (string key in positions.Keys) neighbors.Add(key, new(StringComparer.Ordinal));
        foreach (var edge in map.RoadEdges)
        {
            if (crossed.Contains(edge.Key)) continue;
            neighbors[edge.SourceNodeKey].Add(edge.DestinationNodeKey);
            neighbors[edge.DestinationNodeKey].Add(edge.SourceNodeKey);
        }
        var used = new HashSet<(string, string)>();
        var result = new List<RoadPoint[]>();
        foreach (var (start, ends) in neighbors)
        {
            if (ends.Count == 2) continue;
            foreach (string next in ends)
            {
                if (!Use(start, next)) continue;
                var line = new List<string> { start, next };
                while (neighbors[line[^1]].Count == 2)
                {
                    string onward = neighbors[line[^1]].First(k => k != line[^2]);
                    if (!Use(line[^1], onward)) break;
                    line.Add(onward);
                }
                if (line.Count >= 4) result.Add(Smooth([.. line.Select(k => positions[k])]));
            }
        }
        return result;

        bool Use(string a, string b) => used.Add(string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a));
    }

    private static RoadPoint[] Straight((long X, long Z) start, (long X, long Z) end)
    {
        long x = end.X - start.X, z = end.Z - start.Z, count = Math.Max(1, Length(x, z) / (16 * Meter));
        int step = SettlementFrame.Along(x, z);
        return [.. Enumerable.Range(0, (int)count + 1).Select(i => new RoadPoint(start.X + x * i / count, start.Z + z * i / count, step))];
    }

    private static RoadPoint[] Smooth((long X, long Z)[] line)
    {
        const int reach = 3;
        var points = new (long X, long Z)[line.Length];
        for (int i = 0; i < line.Length; i++)
        {
            int span = Math.Min(reach, Math.Min(i, line.Length - 1 - i));
            for (int k = i - span; k <= i + span; k++) points[i] = (points[i].X + line[k].X, points[i].Z + line[k].Z);
            points[i] = (points[i].X / (span * 2 + 1), points[i].Z / (span * 2 + 1));
        }
        return [.. points.Select((p, i) =>
        {
            var (before, after) = (points[Math.Max(0, i - reach)], points[Math.Min(points.Length - 1, i + reach)]);
            return new RoadPoint(p.X, p.Z, SettlementFrame.Along(after.X - before.X, after.Z - before.Z));
        })];
    }

    // Placement -------------------------------------------------------------------------------------------------------

    /// <summary>Places one model with its centre at a local position, if the ground is free and level enough.</summary>
    private bool Place(string name, SettlementFrame frame, long u, long v, int turn, SettlementDraw draw, int margin = 500,
        SettlementUse blocked = Occupied, int scale = 1000)
    {
        ushort index = SettlementCatalog.IndexOf(name);
        var model = SettlementCatalog.Models[index];
        bool building = model.Role == SettlementRole.Building;
        if (_objects.Count >= _maximumObjects) return false;
        var pose = frame.At(u, v, turn);
        long halfU = (long)model.Width * scale / 2000, halfV = (long)model.Depth * scale / 2000;
        if (building) blocked |= SettlementUse.Roadside | SettlementUse.Field;
        if (_raster.Touches(pose, halfU + margin, halfV + margin, blocked)) return false;
        // Trees and poles stand on one point. Everything else follows the ground under its corners.
        bool single = model.Role == SettlementRole.Tree || name is "power_pole" or "street_lamp";
        if (!TryHeight(pose, single ? 0 : halfU, single ? 0 : halfV, out int lowest, out int highest)) return false;
        int limit = model.Role switch { SettlementRole.Building => 2200, SettlementRole.Crop => LargestFieldStep, SettlementRole.Hedge => 1400, _ => name.StartsWith("old_", StringComparison.Ordinal) ? LargestEarthworkStep : 800 };
        if (highest - lowest > limit) return false;
        int height = model.Role switch
        {
            SettlementRole.Building => lowest + (highest - lowest) * 3 / 5 - SettlementCatalog.FoundationMillimeters * scale / 1000,
            SettlementRole.Tree or SettlementRole.Hedge => lowest - 100,
            // The banks go a little into the ground, so that no gap shows below them.
            _ when name.StartsWith("old_", StringComparison.Ordinal) => lowest - 120,
            _ => (lowest + highest) / 2
        };
        AxisAlignedBounds[] walls = building ? Walls(pose, halfU, halfV, lowest, model.Height) : [];
        if (_obstacles.Count + walls.Length > _maximumObstacles) return false;
        _obstacles.AddRange(walls);
        _objects.Add(new(index, checked((int)pose.X), height, checked((int)pose.Z), pose.YawCentidegrees, (ushort)scale, (byte)draw.Range(212, 255)));
        _raster.Fill(pose, halfU, halfV, model.Role switch
        {
            SettlementRole.Building => SettlementUse.Building,
            SettlementRole.Crop => SettlementUse.Field,
            _ => SettlementUse.Object
        });
        return true;
    }

    private bool TryHeight(SettlementFrame pose, long halfU, long halfV, out int lowest, out int highest)
    {
        lowest = int.MaxValue; highest = int.MinValue;
        foreach (var (u, v) in new (int U, int V)[] { (0, 0), (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            var (x, z) = pose.ToWorld(u * halfU, v * halfV);
            if (!_terrain.TrySampleHeight(x / 1000f, z / 1000f, out float height)) return false;
            int value = (int)MathF.Round(height * 1000);
            lowest = Math.Min(lowest, value); highest = Math.Max(highest, value);
        }
        return true;
    }

    /// <summary>Axis-aligned boxes around a building. A turned building is cut into short pieces, so that its corners stay free.</summary>
    private static AxisAlignedBounds[] Walls(SettlementFrame pose, long halfU, long halfV, int ground, int height)
    {
        const long piece = 8 * Meter;
        bool alongU = halfU >= halfV;
        int count = pose.Step % QuarterTurn == 0 ? 1 : (int)((Math.Max(halfU, halfV) * 2 + piece - 1) / piece);
        var result = new AxisAlignedBounds[count];
        for (int i = 0; i < count; i++)
        {
            long half = (alongU ? halfU : halfV) / count, offset = (2 * i + 1 - count) * half;
            var (x, z) = pose.ToWorld(alongU ? offset : 0, alongU ? 0 : offset);
            var (extentX, extentZ) = pose.Extent(alongU ? half : halfU, alongU ? halfV : half);
            result[i] = new(new((x - extentX) / 1000f, (ground - 1000) / 1000f, (z - extentZ) / 1000f),
                new((x + extentX) / 1000f, (ground + height) / 1000f, (z + extentZ) / 1000f));
        }
        return result;
    }

    private bool Street(SettlementFrame frame, long u0, long v0, long u1, long v1, int width)
    {
        long length = Length(u1 - u0, v1 - v0);
        for (long at = 0; at <= length; at += 8 * Meter)
        {
            var (x, z) = frame.ToWorld(u0 + (u1 - u0) * at / length, v0 + (v1 - v0) * at / length);
            if (IsSteep(x, z) || (_raster.At(x, z) & (SettlementUse.Reserved | SettlementUse.Building | SettlementUse.Field)) != 0) return false;
        }
        var (startX, startZ) = frame.ToWorld(u0, v0);
        var (endX, endZ) = frame.ToWorld(u1, v1);
        _streets.Add(new((int)startX, (int)startZ, (int)endX, (int)endZ, width));
        var middle = new SettlementFrame((startX + endX) / 2, (startZ + endZ) / 2, frame.Step + (u0 == u1 ? QuarterTurn : 0));
        _raster.Fill(middle, length / 2 + StreetHalfWidth, StreetHalfWidth, SettlementUse.Street);
        return true;
    }

    private void Ground(SettlementGroundKind kind, SettlementFrame frame, long u, long v, int halfU, int halfV)
    {
        var (x, z) = frame.ToWorld(u, v);
        _grounds.Add(new(kind, (int)x, (int)z, halfU, halfV, frame.YawCentidegrees));
    }

    /// <summary>
    /// The best of several places for a rectangle. Its negative V side faces the road from which it was found.
    /// </summary>
    private SettlementFrame? FindPlace(SettlementDraw draw, long halfU, long halfV, bool onRoad, int minimumDistance = 34, int maximumDistance = 110,
        int required = 82, int remote = 1, bool central = false, bool crossing = false)
    {
        // Towns grow where a road reaches a bridge or a ford.
        crossing = crossing && _bridgeRoads.Length > 0 && (central || draw.Chance(65));
        SettlementFrame? best = null;
        int bestScore = required - 1;
        for (int candidate = 0; candidate < 64 && (central || bestScore < 98); candidate++)
        {
            var road = draw.Pick(crossing && candidate < 48 ? _bridgeRoads : _roadPoints);
            var frame = new SettlementFrame(road.X, road.Z, road.Step + (draw.Chance(50) ? HalfTurn : 0));
            // The roads of a map leave its middle and its corners empty. Some places lie there on their own.
            if (!onRoad) frame = candidate % 5 < remote && !(crossing && candidate < 48)
                ? new(draw.Range(0, _widthMeters) * (long)Meter, draw.Range(0, _heightMeters) * (long)Meter, frame.Step)
                : frame.At(0, halfV + draw.Range(minimumDistance, maximumDistance) * Meter);
            int score = Score(frame, halfU, halfV, onRoad);
            if (score < required) continue;
            // The largest places belong between the two sides, where the fighting is.
            if (central) score += (int)(60 - Length(frame.X - _widthMeters * 500L, frame.Z - Front(frame.Z)) * 60 / (_widthMeters * 700L));
            if (central && crossing && candidate < 48) score += BridgeBonus;
            if (score > bestScore) (bestScore, best) = (score, frame);
        }
        return best;
    }

    /// <summary>The middle of the map, or on a large map the closest of its three fronts, in millimeters.</summary>
    private long Front(long z)
    {
        if (_heightMeters <= 4096) return _heightMeters * 500L;
        long third = _heightMeters * 300L;
        return _heightMeters * 500L + Math.Clamp((long)Math.Round((z - _heightMeters * 500L) / (double)third), -1, 1) * third;
    }

    /// <summary>Share of free, level ground in percent.</summary>
    private int Score(SettlementFrame frame, long halfU, long halfV, bool onRoad)
    {
        const int step = 12 * Meter;
        var blocked = SettlementUse.Reserved | SettlementUse.Building | SettlementUse.Street | SettlementUse.Field | SettlementUse.Place |
            (onRoad ? SettlementUse.None : SettlementUse.Road);
        int good = 0, total = 0;
        for (long v = -halfV; v <= halfV; v += step)
            for (long u = -halfU; u <= halfU; u += step)
            {
                var (x, z) = frame.ToWorld(u, v);
                total++;
                if ((_raster.At(x, z) & blocked) == 0 && !IsSteep(x, z)) good++;
            }
        return good * 100 / total;
    }

    private void Claim(SettlementKind kind, SettlementFrame frame, long halfU, long halfV)
    {
        _raster.Fill(frame, halfU, halfV, SettlementUse.Place);
        var (x, z) = frame.Extent(halfU, halfV);
        _places.Add(new(kind, (int)frame.X, (int)frame.Z, new(
            new((frame.X - x) / 1000f, -128, (frame.Z - z) / 1000f), new((frame.X + x) / 1000f, 256, (frame.Z + z) / 1000f))));
        if (kind is SettlementKind.Village or SettlementKind.Farm) _farmland.Add(frame);
    }

    /// <summary>Fights leave most ruins between the two sides.</summary>
    private int RuinChance(SettlementFrame frame)
    {
        long distance = Math.Abs(frame.X - _widthMeters * 500L);
        return distance < _widthMeters * 120L ? 38 : distance < _widthMeters * 220L ? 18 : 5;
    }

    // Settlements -----------------------------------------------------------------------------------------------------

    private void Village(SettlementDraw draw)
    {
        const int halfU = 140 * Meter, halfV = 104 * Meter;
        if (FindPlace(draw, halfU, halfV, onRoad: true, required: 70, crossing: true) is not { } frame) return;
        Claim(SettlementKind.Village, frame, halfU, halfV);
        int ruins = RuinChance(frame);
        foreach (int side in new[] { 0, HalfTurn })
        {
            var half = frame.At(0, 0, side);
            // Lanes leave the main road between its houses.
            foreach (int lane in new[] { -72, 72 })
            {
                if (!draw.Chance(75)) continue;
                long u = (lane + draw.Range(-12, 12)) * Meter, end = draw.Range(78, 100) * Meter;
                if (!Street(half, u, 0, u, end, VillageLane)) continue;
                foreach (int across in new[] { QuarterTurn, -QuarterTurn })
                    Row(half.At(u, (end + 42 * Meter) / 2, across), end - 38 * Meter, 11 * Meter, Houses, 3, 8, draw, ruins, gardens: true);
                Lamps(half.At(u, end / 2, QuarterTurn), end - 44 * Meter, 44, draw);
            }
            if (side == 0) Place("church", half, draw.Range(-14, 14) * Meter, 36 * Meter, HalfTurn, draw, 2000);
            else Place(draw.Pick(["shop_corner", "shop_long"]), half, draw.Range(-20, 20) * Meter, 33 * Meter, HalfTurn, draw, 1500);
            Ground(SettlementGroundKind.Yard, half, 0, 36 * Meter, halfU - 14 * Meter, 14 * Meter);
        }
        MainRoad(frame, halfU, draw, ruins);
        Scatter(frame, halfU, halfV, Trees, 34, draw, 2500);
    }

    /// <summary>Houses on both sides of the road through a village. They follow its bends.</summary>
    private void MainRoad(SettlementFrame village, long reach, SettlementDraw draw, int ruins)
    {
        var road = _roads.First(r => r.Any(p => p.X == village.X && p.Z == village.Z));
        int center = Array.FindIndex(road, p => p.X == village.X && p.Z == village.Z);
        foreach (int side in new[] { 0, HalfTurn })
            foreach (int direction in new[] { 1, -1 })
            {
                long along = 0, next = direction > 0 ? 0 : 20 * Meter;
                string fence = draw.Pick(Fences);
                for (int i = center + direction; i >= 0 && i < road.Length && along < reach; i += direction)
                {
                    along += Length(road[i].X - road[i - direction].X, road[i].Z - road[i - direction].Z);
                    if (along < next) continue;
                    var row = new SettlementFrame(road[i].X, road[i].Z, road[i].Step + side);
                    if (House(row, 0, 23 * Meter, Houses, draw.Range(3, 9) * Meter, fence, draw, ruins) is { } width) next = along + width;
                }
            }
    }

    private void Town(SettlementDraw draw)
    {
        const int pitchU = 116 * Meter, pitchV = 104 * Meter;
        SettlementFrame? found = null;
        int columns = 3, rows = 3;
        foreach (var (c, r) in new[] { (3, 3), (3, 2), (2, 2) })
        {
            (columns, rows) = (c, r);
            found = FindPlace(draw, columns * pitchU / 2 + 10 * Meter, rows * pitchV / 2 + 10 * Meter, onRoad: false, 26, 200, 80, central: _attempt < SettlementGenerator.MaximumAttempts / 2, crossing: true);
            if (found is not null) break;
        }
        if (found is not { } frame) return;
        long halfU = columns * pitchU / 2, halfV = rows * pitchV / 2;
        Claim(SettlementKind.Town, frame, halfU + 14 * Meter, halfV + 14 * Meter);
        int ruins = RuinChance(frame) * 2 / 3;
        var avenues = new List<SettlementFrame>();
        for (int c = 0; c <= columns; c++)
            for (int r = 0; r < rows; r++)
                if (Street(frame, c * pitchU - halfU, r * pitchV - halfV, c * pitchU - halfU, (r + 1) * pitchV - halfV, TownStreet))
                    avenues.Add(frame.At(c * pitchU - halfU, r * pitchV - halfV + pitchV / 2, QuarterTurn));
        for (int r = 0; r <= rows; r++)
            for (int c = 0; c < columns; c++)
                if (Street(frame, c * pitchU - halfU, r * pitchV - halfV, (c + 1) * pitchU - halfU, r * pitchV - halfV, TownStreet))
                    avenues.Add(frame.At(c * pitchU - halfU + pitchU / 2, r * pitchV - halfV));
        Connect(frame, columns % 2 == 0 ? 0 : -pitchU / 2, -halfV, TownStreet);

        int park = draw.Range(0, columns * rows - 1);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                var block = frame.At(c * pitchU - halfU + pitchU / 2, r * pitchV - halfV + pitchV / 2);
                if (r * columns + c == park)
                {
                    Park(block, pitchU / 2 - FrontDistance, pitchV / 2 - FrontDistance, draw);
                    continue;
                }
                bool center = columns == 3 ? c == 1 : r == 0;
                Block(block, pitchU / 2, pitchV / 2, center ? CityFronts : TownFronts, draw, ruins);
            }
        foreach (var avenue in avenues)
        {
            long length = avenue.Step % HalfTurn == frame.Step % HalfTurn ? pitchU : pitchV;
            Avenue(avenue, length - 26 * Meter, draw);
        }
    }

    /// <summary>Houses on all four sides of a block, with a courtyard behind them.</summary>
    private void Block(SettlementFrame block, long halfU, long halfV, string[] fronts, SettlementDraw draw, int ruins)
    {
        foreach (int turn in new[] { 0, HalfTurn, QuarterTurn, -QuarterTurn })
        {
            bool across = turn is 0 or HalfTurn;
            long depth = across ? halfV : halfU, length = (across ? halfU : halfV) - FrontDistance;
            // Row coordinates start at the street and count into the block.
            Row(block.At(0, 0, turn).At(0, -depth), length * 2, FrontDistance, fronts, 1, 5, draw, ruins, gardens: false);
        }
        Ground(SettlementGroundKind.Yard, block, 0, 0, (int)(halfU - 12 * Meter), (int)(halfV - 12 * Meter));
        for (int i = 0; i < 3; i++)
            Place("garage_row", block, draw.Range(-22, 22) * Meter, draw.Range(-16, 16) * Meter, draw.Range(0, 1) * QuarterTurn, draw, 2500);
        for (int i = 0; i < 14; i++)
            Place(draw.Pick(Cars), block, draw.Range(-34, 34) * Meter, draw.Range(-28, 28) * Meter, draw.Range(0, 3) * QuarterTurn, draw, 800);
        Scatter(block, halfU - 30 * Meter, halfV - 30 * Meter, Trees, 7, draw, 1500);
    }

    private void Park(SettlementFrame frame, long halfU, long halfV, SettlementDraw draw)
    {
        for (long u = -halfU; u <= halfU; u += 8 * Meter)
        {
            Place("hedge", frame, u, -halfV, QuarterTurn, draw, 0);
            Place("hedge", frame, u, halfV, QuarterTurn, draw, 0);
        }
        Scatter(frame, halfU - 4 * Meter, halfV - 4 * Meter, Trees, 34, draw, 1200);
    }

    private void Estate(SettlementDraw draw)
    {
        const int halfU = 92 * Meter, halfV = 82 * Meter;
        if (FindPlace(draw, halfU, halfV, onRoad: false) is not { } frame) return;
        Claim(SettlementKind.Estate, frame, halfU, halfV);
        int ruins = RuinChance(frame);
        bool street = Street(frame, 0, -halfV, 0, halfV, LocalStreet);
        Connect(frame, 0, -halfV, LocalStreet);
        foreach (int column in new[] { -1, 1 })
        {
            bool tower = draw.Chance(35);
            for (int row = 0; row < 4; row++)
            {
                long v = (row * 42 - 63) * Meter;
                string model = draw.Chance(ruins) ? "apartment_hit" : tower ? "apartment_tower" : draw.Pick(["apartment_long", "apartment_mid", "apartment_brick", "apartment_long"]);
                Place(model, frame, column * 50 * Meter, v, 0, draw, 2000);
                for (int i = 0; i < 4; i++)
                    Place(draw.Pick(Cars), frame, column * (28 + i * 6) * Meter, v + 15 * Meter, draw.Range(0, 1) * HalfTurn, draw, 600);
            }
            Place("garage_row", frame, column * 78 * Meter, draw.Range(-50, 50) * Meter, -column * QuarterTurn, draw, 1500);
        }
        if (street) Avenue(frame.At(0, 0, QuarterTurn), halfV * 2 - 10 * Meter, draw);
        Ground(SettlementGroundKind.Yard, frame, 0, 0, 74 * Meter, 70 * Meter);
        Scatter(frame, halfU, halfV, Trees, 40, draw, 2500);
    }

    private void Factory(SettlementDraw draw)
    {
        const int halfU = 92 * Meter, halfV = 68 * Meter;
        if (FindPlace(draw, halfU, halfV, onRoad: false, 28, 80) is not { } frame) return;
        Claim(SettlementKind.Industry, frame, halfU + 4 * Meter, halfV + 4 * Meter);
        int ruins = RuinChance(frame);
        long gate = draw.Range(-20, 20) * Meter;
        if (Street(frame, gate, -halfV, gate, halfV - 34 * Meter, LocalStreet)) Lamps(frame.At(gate, -10 * Meter, QuarterTurn), 90 * Meter, 30, draw);
        Connect(frame, gate, -halfV, LocalStreet);
        Ground(SettlementGroundKind.Yard, frame, 0, 0, halfU - 6 * Meter, halfV - 6 * Meter);
        foreach (int side in new[] { -1, 1 })
        {
            long center = (gate + side * halfU) / 2;
            for (int row = 0; row < 3; row++)
                Place(draw.Chance(ruins) ? "hall_hit" : draw.Pick(Halls), frame, center + side * draw.Range(2, 8) * Meter, (row * 42 - 44) * Meter,
                    draw.Chance(50) ? 0 : HalfTurn, draw, 2500);
        }
        Place("smokestack", frame, gate + draw.Range(-8, 8) * Meter, halfV - 16 * Meter, 0, draw, 1500);
        Place(draw.Pick(["water_tower", "silo"]), frame, gate + 24 * Meter, halfV - 14 * Meter, 0, draw, 1500);
        for (int i = 0; i < 10; i++)
            Place(draw.Pick(["tank", "silo", "tank"]), frame, draw.Range(-82, 82) * Meter, draw.Range(-58, 58) * Meter, 0, draw, 2500);
        for (int stack = 0; stack < 10; stack++)
        {
            long u = draw.Range(-80, 70) * Meter, v = draw.Range(-60, 60) * Meter;
            int turn = draw.Range(0, 1) * QuarterTurn;
            for (int i = 0; i < 4; i++) Place("container", frame.At(u, v, turn), i * 2700, 0, 0, draw, 0);
        }
        for (int i = 0; i < 14; i++)
            Place(draw.Pick(["lorry", "lorry", "van", "car_sedan", "car_burnt"]), frame, draw.Range(-84, 84) * Meter, draw.Range(-60, 60) * Meter,
                draw.Range(0, 3) * QuarterTurn, draw, 1000);
        for (long u = -halfU; u <= halfU; u += 6200)
        {
            if (Math.Abs(u - gate) > 11 * Meter && !draw.Chance(8)) Place("fence_concrete", frame, u, -halfV, 0, draw, 0);
            if (!draw.Chance(8)) Place("fence_concrete", frame, u, halfV, 0, draw, 0);
        }
        for (long v = -halfV + 3100; v < halfV; v += 6200)
            foreach (int side in new[] { -1, 1 })
                if (!draw.Chance(8)) Place("fence_concrete", frame, side * (halfU + 3 * Meter), v, QuarterTurn, draw, 0);
        Scatter(frame, halfU + 12 * Meter, halfV + 12 * Meter, Trees, 12, draw, 2000);
    }

    private void Farm(SettlementDraw draw)
    {
        const int halfU = 46 * Meter, halfV = 36 * Meter;
        if (FindPlace(draw, halfU, halfV, onRoad: false, 30, 190, remote: 3) is not { } frame) return;
        Claim(SettlementKind.Farm, frame, halfU, halfV);
        bool ruined = draw.Chance(RuinChance(frame));
        Place(ruined ? "house_shell" : draw.Pick(["house_farm", "house_log", "house_farm", "house_blue"]), frame, -22 * Meter, -14 * Meter, HalfTurn, draw, 1500);
        Place(draw.Pick(["barn_red", "barn_dark"]), frame, 18 * Meter, 14 * Meter, HalfTurn, draw, 1500);
        Place("barn_dark", frame, -22 * Meter, 19 * Meter, HalfTurn, draw, 1500);
        if (draw.Chance(60)) Place("silo", frame, 37 * Meter, 14 * Meter, 0, draw, 1000);
        Place("shed_wood", frame, 34 * Meter, -12 * Meter, QuarterTurn, draw, 1000);
        Place(draw.Pick(["lorry", "van", "car_burnt"]), frame, 6 * Meter, -6 * Meter, draw.Range(0, 3) * QuarterTurn, draw, 1000);
        for (int i = 0; i < 9; i++)
            Place("hay_bale", frame, draw.Range(4, 34) * Meter, draw.Range(-4, 4) * Meter + 27 * Meter, draw.Range(0, 11), draw, 300);
        string fence = draw.Pick(Fences);
        for (long u = -halfU + 3 * Meter; u < halfU; u += 6200)
            if (Math.Abs(u - 6 * Meter) > 6 * Meter) Place(fence, frame, u, -halfV + 4 * Meter, 0, draw, 0);
        for (long v = -halfV + 7 * Meter; v < halfV; v += 6200)
            foreach (int side in new[] { -1, 1 })
                if (!draw.Chance(15)) Place(fence, frame, side * (halfU - 2 * Meter), v, QuarterTurn, draw, 0);
        Ground(SettlementGroundKind.Yard, frame, 0, 2 * Meter, halfU - 10 * Meter, halfV - 8 * Meter);
        Track(frame, 6 * Meter, -halfV + 10 * Meter);
        Scatter(frame, halfU + 6 * Meter, halfV + 6 * Meter, Trees, 10, draw, 2500);
    }

    private void Field(SettlementDraw draw)
    {
        const int tile = FieldTile;
        SettlementFrame? best = null;
        int bestScore = 89, columns = 0, rows = 0;
        for (int candidate = 0; candidate < 40 && bestScore < 98; candidate++)
        {
            int c = draw.Range(7, 15), r = draw.Range(5, 10);
            SettlementFrame frame;
            if (_banks.Length > 0 && draw.Chance(35))
            {
                // Long fields follow the banks, where the valley is level.
                c += 4;
                var bank = draw.Pick(_banks);
                frame = new SettlementFrame(bank.X, bank.Z, bank.Step).At(0, (draw.Chance(50) ? 1 : -1) * ((r * tile / 2) + draw.Range(56, 90) * Meter));
            }
            else if (_farmland.Count > 0 && draw.Chance(80))
            {
                // Fields share the direction of their village and lie next to it.
                var home = draw.Pick(_farmland);
                frame = home.At(draw.Range(-240, 240) * Meter, draw.Range(-230, 230) * Meter, draw.Range(0, 1) * QuarterTurn);
            }
            else
            {
                var road = draw.Pick(_roadPoints);
                frame = new SettlementFrame(road.X, road.Z, road.Step).At(0, (draw.Chance(50) ? 1 : -1) * draw.Range(70, 200) * Meter);
            }
            int score = Score(frame, (c * tile / 2) + 5 * Meter, (r * tile / 2) + 5 * Meter, onRoad: false);
            if (score > bestScore && IsTillable(frame, c, r)) (bestScore, best, columns, rows) = (score, frame, c, r);
        }
        if (best is not { } field) return;
        long halfU = columns * tile / 2, halfV = rows * tile / 2;
        int kind = draw.Range(0, 9);
        string? crop = kind switch { < 4 => "field_wheat", < 7 => "field_crop", < 9 => "field_furrow", _ => null };
        // The border keeps its place even where the ground is too steep for a crop.
        string? border = draw.Range(0, 5) switch { 0 or 1 => "hedge", 2 => "fence_timber", 3 => "tree", 4 => "fence_stone", _ => null };
        if (crop is not null)
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++)
                    Place(crop, field, c * tile + tile / 2 - halfU, r * tile + tile / 2 - halfV, 0, draw, -1000);
        else
            for (int i = 0; i < columns * rows / 5; i++)
                Place("hay_bale", field, draw.Range(-(int)halfU, (int)halfU), draw.Range(-(int)halfV, (int)halfV), draw.Range(0, 23), draw, 1500);
        _raster.Fill(field, halfU, halfV, SettlementUse.Field);
        Ground(SettlementGroundKind.Field, field, 0, 0, (int)halfU, (int)halfV);
        if (border is null) return;
        foreach (int turn in draw.Chance(50) ? new[] { 0, QuarterTurn } : [0, HalfTurn])
        {
            var side = field.At(0, 0, turn);
            long depth = (turn == QuarterTurn ? halfU : halfV) + 3 * Meter, half = turn == QuarterTurn ? halfV : halfU;
            int step = border == "tree" ? 9 * Meter : border == "hedge" ? 7000 : 6200;
            for (long u = -half; u <= half; u += step)
            {
                if (draw.Chance(12)) continue;
                if (border == "tree") Tree(side, u + draw.Range(-1500, 1500), depth + draw.Range(0, 2000), draw, 1000);
                else Place(border, side, u, depth, border == "hedge" ? QuarterTurn : 0, draw, 0);
            }
        }
    }

    /// <summary>Level tiles would form steps on a slope.</summary>
    private bool IsTillable(SettlementFrame field, int columns, int rows)
    {
        int rejected = 0;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                var tile = field.At((c * 2 + 1 - columns) * FieldTile / 2, (r * 2 + 1 - rows) * FieldTile / 2);
                if ((!TryHeight(tile, FieldTile / 2, FieldTile / 2, out int lowest, out int highest) || highest - lowest > LargestFieldStep) &&
                    ++rejected * 16 > columns * rows) return false;
            }
        return true;
    }

    // Parts -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A row of buildings along U. The street lies at V = 0 and the buildings face it from the given distance.
    /// </summary>
    private void Row(SettlementFrame row, long length, int distance, string[] pool, int smallestGap, int largestGap, SettlementDraw draw, int ruins, bool gardens)
    {
        string fence = draw.Pick(Fences);
        for (long at = -length / 2; at < length / 2;)
        {
            int gap = draw.Range(smallestGap, largestGap) * Meter;
            if (gardens)
            {
                at += House(row, at + 6 * Meter, distance, pool, gap, fence, draw, ruins) ?? 6 * Meter;
                continue;
            }
            string name = draw.Chance(ruins) ? draw.Pick(["apartment_hit", "house_shell"]) : draw.Pick(pool);
            var model = SettlementCatalog.Models[SettlementCatalog.IndexOf(name)];
            // The last gap takes a narrow building, if one still fits.
            if (at + model.Width > length / 2) at += 4 * Meter;
            else if (Place(name, row, at + model.Width / 2, distance + model.Depth / 2, HalfTurn, draw, 700)) at += model.Width + gap;
            else at += 6 * Meter;
        }
    }

    /// <summary>One house with its garden, shed, fence and car. Returns the width of the plot, or null if the ground is not free.</summary>
    private long? House(SettlementFrame row, long u, int distance, string[] pool, int gap, string fence, SettlementDraw draw, int ruins)
    {
        string name = draw.Chance(ruins) ? draw.Pick(Ruins) : draw.Pick(pool);
        var model = SettlementCatalog.Models[SettlementCatalog.IndexOf(name)];
        long front = distance + draw.Range(0, 5) * Meter;
        if (!Place(name, row, u, front + model.Depth / 2, HalfTurn + draw.Range(-1, 1), draw, 700, scale: draw.Range(950, 1050))) return null;
        long start = u - model.Width / 2, end = u + model.Width / 2 + gap, back = front + model.Depth;
        if (draw.Chance(45)) Place("shed_wood", row, u + draw.Range(-5, 5) * Meter, back + draw.Range(7, 12) * Meter, draw.Range(0, 3) * QuarterTurn, draw, 800);
        if (draw.Chance(35)) Place(draw.Chance(ruins) ? "car_burnt" : draw.Pick(Cars), row, end - gap / 2, front + 3 * Meter, draw.Range(0, 1) * HalfTurn, draw, 500);
        if (draw.Chance(55)) Tree(row, u + draw.Range(-8, 8) * Meter, back + draw.Range(5, 14) * Meter, draw, 1500);
        if (draw.Chance(60))
            for (long f = start + 3 * Meter; f < end - 2 * Meter; f += 6200) Place(fence, row, f, distance - 3 * Meter, 0, draw, 0);
        if (draw.Chance(50))
            for (long f = front + 3 * Meter; f < back + 14 * Meter; f += 6200) Place(fence, row, end - 1 * Meter, f, QuarterTurn, draw, 0);
        else if (draw.Chance(40))
            for (long f = front + 4 * Meter; f < back + 14 * Meter; f += 7 * Meter) Place("hedge", row, end - 1 * Meter, f, 0, draw, 0);
        return model.Width + gap;
    }

    /// <summary>Lamps, trees and parked cars along a street whose centre is V = 0.</summary>
    private void Avenue(SettlementFrame street, long length, SettlementDraw draw)
    {
        Lamps(street, length, 28, draw);
        string tree = draw.Pick(AvenueTrees);
        bool planted = draw.Chance(65);
        const SettlementUse blocked = Occupied & ~SettlementUse.Street;
        foreach (int side in new[] { 0, HalfTurn })
        {
            var half = street.At(0, 0, side);
            for (long u = -length / 2; u <= length / 2; u += 7 * Meter)
            {
                if (draw.Chance(30))
                    Place(draw.Chance(4) ? "bus" : draw.Chance(6) ? "car_burnt" : draw.Pick(Cars), half, u, 7600, QuarterTurn + draw.Range(0, 1) * HalfTurn, draw, 200, blocked);
                if (planted && u / (7 * Meter) % 2 == 0) Place(tree, half, u, 12 * Meter, draw.Range(0, 47), draw, -3500, scale: draw.Range(600, 760));
            }
        }
    }

    private void Lamps(SettlementFrame street, long length, int spacing, SettlementDraw draw)
    {
        int index = 0;
        for (long u = -length / 2; u <= length / 2; u += spacing * Meter)
            // The arm of the lamp reaches over the street.
            Place("street_lamp", street.At(0, 0, index++ % 2 * HalfTurn), index % 2 == 1 ? u : -u, 9 * Meter, HalfTurn, draw, -900);
    }

    private void Tree(SettlementFrame frame, long u, long v, SettlementDraw draw, int margin) =>
        Place(draw.Pick(Trees), frame, u, v, draw.Range(0, SettlementFrame.Steps - 1), draw, margin - 3000, scale: draw.Range(750, 1150));

    private void Scatter(SettlementFrame frame, long halfU, long halfV, string[] trees, int count, SettlementDraw draw, int margin)
    {
        for (int i = 0; i < count; i++)
            Place(draw.Pick(trees), frame, draw.Range(-(int)halfU, (int)halfU), draw.Range(-(int)halfV, (int)halfV),
                draw.Range(0, SettlementFrame.Steps - 1), draw, margin - 3000, scale: draw.Range(750, 1150));
    }

    /// <summary>A paved link from the edge of a settlement to the road in front of it.</summary>
    private void Connect(SettlementFrame frame, long u, long v, int width)
    {
        if (RoadInFront(frame, u, v) is { } road) Street(frame, u, road, u, v, width);
    }

    private void Track(SettlementFrame frame, long u, long v)
    {
        if (RoadInFront(frame, u, v, 700 * Meter) is { } road) Ground(SettlementGroundKind.Track, frame, u, (road + v) / 2, 2500, (int)((v - road) / 2));
    }

    private long? RoadInFront(SettlementFrame frame, long u, long v, int reach = 360 * Meter)
    {
        long? entered = null;
        for (long at = v; at > v - reach; at -= 2 * Meter)
        {
            var (x, z) = frame.ToWorld(u, at);
            bool road = (_raster.At(x, z) & SettlementUse.Road) != 0;
            if (road) entered ??= at;
            // The middle between both edges is the centre of the road.
            else if (entered is { } edge) return (edge + at) / 2;
        }
        return null;
    }

    private void LineRoad(RoadPoint[] road, SettlementDraw draw, bool trees = true)
    {
        const SettlementUse open = Occupied | SettlementUse.Field | SettlementUse.Place;
        const int poleSpacing = 46 * Meter, treeSpacing = 12 * Meter, section = 170 * Meter;
        int side = draw.Chance(50) ? 1 : -1;
        bool poles = draw.Chance(70);
        string tree = draw.Pick(AvenueTrees);
        long sinceTree = 0, sincePole = 0, sinceSection = 0;
        bool avenue = draw.Chance(35);
        for (int i = 1; i < road.Length; i++)
        {
            long length = Length(road[i].X - road[i - 1].X, road[i].Z - road[i - 1].Z);
            sinceTree += length; sincePole += length; sinceSection += length;
            var frame = new SettlementFrame(road[i].X, road[i].Z, road[i].Step);
            if (sinceSection > section) { sinceSection = 0; avenue = draw.Chance(35); tree = draw.Pick(AvenueTrees); }
            if (poles && sincePole >= poleSpacing)
            {
                sincePole = 0;
                Place("power_pole", frame, 0, side * 20 * Meter, QuarterTurn, draw, 0, Occupied);
            }
            if (trees && avenue && sinceTree >= treeSpacing)
            {
                sinceTree = 0;
                foreach (int edge in new[] { -1, 1 })
                    if (!draw.Chance(12)) Place(tree, frame, 0, edge * 21 * Meter, draw.Range(0, 47), draw, -3500, open, draw.Range(800, 1100));
            }
            if (draw.Chance(3))
                Place(draw.Chance(60) ? "car_burnt" : draw.Pick(Cars), frame, 0, (draw.Chance(50) ? 1 : -1) * 18 * Meter, QuarterTurn + draw.Range(-3, 3), draw, 0);
        }
    }

    private static long Millimeters(float meters) => (long)Math.Round(meters * 1000.0);

    private static long Length(long x, long z) => (long)Math.Sqrt((double)x * x + (double)z * z);
}
