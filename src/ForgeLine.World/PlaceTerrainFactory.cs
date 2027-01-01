using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace ForgeLine.World;

/// <summary>Ground that a base needs. It becomes level and passes into the surroundings.</summary>
public readonly record struct PlaceLevelArea(int XMeters, int ZMeters, int RadiusMeters);

public sealed record PlaceTerrainRecipe
{
    public const uint CurrentVersion = 1;
    public const string ProfileId = "terrain.place.v1";

    /// <summary>
    /// Heights above and below the middle height, in percent of the real ones. Flat cities look flat from above.
    /// Without a value the place itself decides.
    /// </summary>
    public int? HeightPercent { get; init; }

    public IReadOnlyList<PlaceLevelArea> StartAreas { get; init; } = [];

    /// <summary>The roads of the game. Their decks carry the ground of the simulation from bank to bank.</summary>
    public PlaceRoadNetwork? Network { get; init; }

    public void Validate(PlaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if ((HeightPercent ?? source.HeightPercent) is < 50 or > 200) throw new InvalidOperationException("Heights of a place take 50 to 200 percent.");
        if (StartAreas is null || StartAreas.Count > 64 || StartAreas.Any(area => area.RadiusMeters is < 1 or > 512 ||
                area.XMeters < 0 || area.ZMeters < 0 || area.XMeters > source.EdgeMeters || area.ZMeters > source.EdgeMeters))
            throw new InvalidOperationException("A start area lies outside the place.");
    }
}

/// <param name="Class">River, basin, pond and others, as in the place source.</param>
/// <param name="Area">Index in <see cref="PlaceSource.Waters"/>.</param>
public readonly record struct PlaceWaterLevel(string Class, int Area, int LevelMillimeters);

/// <param name="RoadSamples">Samples under roads and railways, which stay below the limit of the slope.</param>
/// <param name="SteepRoadEdges">Neighbours under roads that still differ too much. Zero in a valid terrain.</param>
/// <param name="ClearedSamples">Single spikes and holes that were removed.</param>
/// <param name="UnbridgedMeters">Roads that cross water without a bridge in the data. The water stays there.</param>
public sealed record PlaceTerrainDiagnostics(int ChunkCount, float MinimumHeightMeters, float MaximumHeightMeters, int RoadSamples, int SteepRoadEdges,
    int ClearedSamples, int UnbridgedMeters, double GenerationMilliseconds, string TerrainSha256);

/// <summary>The ground of a real place on the lattice of the terrain, with the margin around the map.</summary>
public sealed class PlaceTerrainOutput
{
    private readonly int[] _heights;
    private readonly byte[] _water;
    private readonly int _edge, _margin;
    private readonly Lazy<PlaceLandUse> _landUse;

    internal PlaceTerrainOutput(PlaceSource source, int[] heights, byte[] water, TerrainWorld terrain, PlaceWaterLevel[] waters, PlaceTerrainDiagnostics diagnostics)
    {
        (_edge, _margin, _heights, _water, Terrain, Waters, Diagnostics) = (source.EdgeMeters, source.MarginMeters, heights, water, terrain, waters, diagnostics);
        _landUse = new(() => PlaceLandUse.Create(source));
    }

    private PlaceTerrainOutput(int edge, int margin, int[] heights, byte[] water, PlaceWaterLevel[] waters, TerrainWorld terrain, PlaceTerrainDiagnostics diagnostics, PlaceLandUse land) =>
        (_edge, _margin, _heights, _water, Waters, Terrain, Diagnostics, _landUse) = (edge, margin, heights, water, waters, terrain, diagnostics, new(land));

    public TerrainWorld Terrain { get; }
    public IReadOnlyList<PlaceWaterLevel> Waters { get; }
    public PlaceTerrainDiagnostics Diagnostics { get; }

    /// <summary>What covers the ground of the map and its margin.</summary>
    public PlaceLandUse LandUse => _landUse.Value;

    /// <summary>How far the real ground continues beyond the border of the map.</summary>
    public float MarginMeters => _margin;

    private int SamplesPerSide => (_edge + 2 * _margin) / PlaceSource.SpacingMeters + 1;

    /// <summary>How deep the water is at the nearest sample. Zero on land and under roads and decks.</summary>
    public float WaterDepth(float x, float z)
    {
        int side = SamplesPerSide, column = (int)MathF.Round((x + _margin) / PlaceSource.SpacingMeters), row = (int)MathF.Round((z + _margin) / PlaceSource.SpacingMeters);
        if (column < 0 || row < 0 || column >= side || row >= side || _water[row * side + column] is not (> 0 and var area)) return 0;
        return MathF.Max(0, (Waters[area - 1].LevelMillimeters - _heights[row * side + column]) / 1000f);
    }

    /// <summary>The height at a point of the map or of its margin. Points farther out take the height of the outer edge.</summary>
    public float Height(float x, float z)
    {
        int side = SamplesPerSide;
        float column = Math.Clamp((x + _margin) / PlaceSource.SpacingMeters, 0, side - 1), row = Math.Clamp((z + _margin) / PlaceSource.SpacingMeters, 0, side - 1);
        int left = Math.Min((int)column, side - 2), top = Math.Min((int)row, side - 2);
        float At(int right, int down) => _heights[(top + down) * side + left + right] / 1000f;
        return float.Lerp(float.Lerp(At(0, 0), At(1, 0), column - left), float.Lerp(At(0, 1), At(1, 1), column - left), row - top);
    }

    internal static TerrainWorld CreateTerrain(int[] heights, int edge, int margin)
    {
        int width = edge / 256, side = (edge + 2 * margin) / PlaceSource.SpacingMeters + 1, first = margin / PlaceSource.SpacingMeters;
        return new(new WorldGridSettings(), ChunkWork.Run(width * width, index =>
        {
            int chunkX = index % width, chunkZ = index / width;
            var samples = new float[65 * 65];
            for (int z = 0; z < 65; z++)
                for (int x = 0; x < 65; x++) samples[z * 65 + x] = heights[(first + chunkZ * 64 + z) * side + first + chunkX * 64 + x] / 1000f;
            return new TerrainChunk(new(chunkX, chunkZ), new(65, 256, samples));
        }));
    }

    /// <summary>Everything that the game needs of the ground. <see cref="Read"/> restores it without the source.</summary>
    public void Write(BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(_edge);
        writer.Write(_margin);
        // Neighbours are almost equal, and small steps take one or two bytes.
        int side = SamplesPerSide;
        for (int index = 0; index < _heights.Length; index++)
        {
            int step = _heights[index] - (index % side > 0 ? _heights[index - 1] : index > 0 ? _heights[index - side] : 0);
            writer.Write7BitEncodedInt((step << 1) ^ (step >> 31));
        }
        writer.Write(_water);
        writer.Write(Waters.Count);
        foreach (PlaceWaterLevel water in Waters) { writer.Write(water.Class); writer.Write(water.Area); writer.Write(water.LevelMillimeters); }
        writer.Write(Diagnostics.RoadSamples);
        writer.Write(Diagnostics.SteepRoadEdges);
        writer.Write(Diagnostics.ClearedSamples);
        writer.Write(Diagnostics.UnbridgedMeters);
        writer.Write(Diagnostics.TerrainSha256);
        LandUse.Write(writer);
    }

    public static PlaceTerrainOutput Read(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int edge = reader.ReadInt32(), margin = reader.ReadInt32();
        if (edge is < 1024 or > 8192 || margin is < 0 or > 1024 || edge % 256 != 0 || margin % 256 != 0) throw new InvalidDataException("A compiled place has an unknown size.");
        int side = (edge + 2 * margin) / PlaceSource.SpacingMeters + 1;
        var heights = new int[side * side];
        for (int index = 0; index < heights.Length; index++)
        {
            uint step = (uint)reader.Read7BitEncodedInt();
            heights[index] = (int)(step >> 1) ^ -(int)(step & 1);
            heights[index] += index % side > 0 ? heights[index - 1] : index > 0 ? heights[index - side] : 0;
        }
        byte[] water = reader.ReadBytes(heights.Length);
        var waters = new PlaceWaterLevel[reader.ReadInt32()];
        for (int index = 0; index < waters.Length; index++) waters[index] = new(reader.ReadString(), reader.ReadInt32(), reader.ReadInt32());
        int roads = reader.ReadInt32(), steep = reader.ReadInt32(), cleared = reader.ReadInt32(), unbridged = reader.ReadInt32();
        string hash = reader.ReadString();
        PlaceLandUse land = PlaceLandUse.Read(reader, edge, margin);
        TerrainWorld terrain = CreateTerrain(heights, edge, margin);
        return new(edge, margin, heights, water, waters, terrain,
            new(terrain.Chunks.Count, terrain.WorldBounds.Minimum.Y, terrain.WorldBounds.Maximum.Y, roads, steep, cleared, unbridged, 0, hash), land);
    }
}

/// <summary>
/// Shapes the ground of a real place from its survey. All steps use whole millimeters and a fixed order, so the same source gives the same
/// terrain on every system.
/// </summary>
public static class PlaceTerrainFactory
{
    private const int Spacing = PlaceSource.SpacingMeters * 10;
    /// <summary>The largest step between two samples under a road: 16 percent along an axis, at most 12.8 degrees across a cell.</summary>
    internal const int RoadStepMillimeters = 640;
    /// <summary>From a point to the far corner of its cell, and to the middle between two visited points.</summary>
    private const int CellReach = 57 + 10;
    /// <summary>A sample that stands this far above or below its surroundings is an error of the survey, a vehicle or the rest of a bridge.</summary>
    private const int SpikeMillimeters = 3_000;
    private const int SmoothPasses = 3, RelaxationSweeps = 50_000, LevelEdgeMeters = 96, WatercourseDepth = 600;
    /// <summary>The ground of a deck reaches this far to both sides, in decimeters, so that every cell of its way is level.</summary>
    private const int DeckReach = 280;
    private const int DeckClearance = 6_000;

    public static PlaceTerrainOutput Create(PlaceSource source, PlaceTerrainRecipe? recipe = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        recipe ??= new();
        recipe.Validate(source);
        int percent = recipe.HeightPercent ?? source.HeightPercent;
        var timer = Stopwatch.StartNew();
        var field = new Field(source);
        int cleared = field.ClearSpikes();
        field.Exaggerate(percent);
        foreach (PlaceLevelArea area in recipe.StartAreas) field.Level(area);
        byte[] water = field.MarkWaters();
        bool[] decks = field.MarkDecks(recipe.Network);
        int[] roads = field.MarkRoads(water, decks, recipe.Network, out int unbridged);
        PlaceWaterLevel[] levels = field.LowerBeds(water);
        field.RaiseDecks(recipe.Network, levels);
        int steep = field.LevelRoads(roads, decks);

        TerrainWorld terrain = PlaceTerrainOutput.CreateTerrain(field.Heights, source.EdgeMeters, source.MarginMeters);
        string hash = Hash(source, recipe, percent, field.Heights);
        timer.Stop();
        return new(source, field.Heights, water, terrain, levels, new(terrain.Chunks.Count, terrain.WorldBounds.Minimum.Y, terrain.WorldBounds.Maximum.Y,
            roads.Length, steep, cleared, unbridged, timer.Elapsed.TotalMilliseconds, hash));
    }

    /// <summary>The usual width of a road in decimeters, if the data names none.</summary>
    internal static int RoadWidth(PlaceLine road) => road.WidthDecimeters > 0 ? Math.Min(road.WidthDecimeters, 400) : road.Class switch
    {
        "motorway" or "trunk" or "primary" => 120,
        "secondary" => 100,
        "tertiary" => 80,
        "residential" or "living_street" or "unclassified" => 65,
        _ => 50
    };

    private static string Hash(PlaceSource source, PlaceTerrainRecipe recipe, int percent, int[] heights)
    {
        var header = new WorldCanonicalWriter();
        header.WriteIdentifier(PlaceTerrainRecipe.ProfileId);
        header.WriteUInt32(PlaceTerrainRecipe.CurrentVersion);
        header.WriteIdentifier(source.Identity);
        header.WriteInt32(percent);
        header.WriteInt32(recipe.StartAreas.Count);
        foreach (PlaceLevelArea area in recipe.StartAreas)
        {
            header.WriteInt32(area.XMeters);
            header.WriteInt32(area.ZMeters);
            header.WriteInt32(area.RadiusMeters);
        }

        if (recipe.Network is { } network)
        {
            header.WriteInt32(network.Roads.Count);
            foreach (PlaceRoad road in network.Roads)
            {
                header.WriteInt32((road.Bridge ? 1 : 0) + road.Points.Length * 2);
                foreach (int value in Decimeters(road.Points)) header.WriteInt32(value);
            }
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header.ToArray());
        var row = new byte[source.SamplesPerSide * 4];
        for (int start = 0; start < heights.Length; start += source.SamplesPerSide)
        {
            for (int index = 0; index < source.SamplesPerSide; index++) BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(index * 4), heights[start + index]);
            hash.AppendData(row);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static int[] Decimeters(PlacePoint[] points) => [.. points.SelectMany(static point => new[] { (int)Math.Round(point.X * 10), (int)Math.Round(point.Z * 10) })];

    private sealed class Field
    {
        private readonly PlaceSource _source;
        private readonly int _side, _margin;

        internal Field(PlaceSource source)
        {
            (_source, _side, _margin) = (source, source.SamplesPerSide, source.MarginMeters * 10);
            Heights = new int[_side * _side];
            for (int row = 0; row < _side; row++)
                for (int column = 0; column < _side; column++) Heights[row * _side + column] = source.HeightMillimeters(column, row);
        }

        internal int[] Heights { get; private set; }

        /// <summary>Compares every sample with the middle value of the 25 around it. Dikes, quays and embankments are wide enough to stay.</summary>
        internal int ClearSpikes()
        {
            int[] before = Heights, after = (int[])before.Clone();
            int[] counts = ChunkWork.Run(_side - 4, line =>
            {
                Span<int> around = stackalloc int[25];
                int row = line + 2, count = 0;
                for (int column = 2; column < _side - 2; column++)
                {
                    int index = row * _side + column;
                    for (int item = 0; item < 25; item++) around[item] = before[index + (item / 5 - 2) * _side + item % 5 - 2];
                    around.Sort();
                    if (Math.Abs(before[index] - around[12]) <= SpikeMillimeters) continue;
                    after[index] = around[12];
                    count++;
                }

                return count;
            });
            Heights = after;
            return counts.Sum();
        }

        internal void Exaggerate(int percent)
        {
            if (percent == 100) return;
            int middle = Middle(Heights);
            for (int index = 0; index < Heights.Length; index++) Heights[index] = middle + (Heights[index] - middle) * percent / 100;
        }

        internal void Level(in PlaceLevelArea area)
        {
            int reach = area.RadiusMeters + LevelEdgeMeters, size = PlaceSource.SpacingMeters;
            int centerX = area.XMeters + _source.MarginMeters, centerZ = area.ZMeters + _source.MarginMeters;
            var samples = new List<(int Index, int Distance)>();
            for (int row = Math.Max(0, (centerZ - reach) / size); row <= Math.Min(_side - 1, (centerZ + reach) / size); row++)
                for (int column = Math.Max(0, (centerX - reach) / size); column <= Math.Min(_side - 1, (centerX + reach) / size); column++)
                {
                    int distance = (int)Root(Square(column * size - centerX) + Square(row * size - centerZ));
                    if (distance < reach) samples.Add((row * _side + column, distance));
                }

            int radius = area.RadiusMeters, level = Middle([.. samples.Where(sample => sample.Distance <= radius).Select(sample => Heights[sample.Index])]);
            foreach ((int index, int distance) in samples)
            {
                long share = Math.Max(0, distance - radius) * 1000L / LevelEdgeMeters;
                share = share * share * (3000 - 2 * share) / 1_000_000;
                Heights[index] = level + (int)((Heights[index] - level) * share / 1000);
            }
        }

        /// <summary>The number of the water area plus one at every sample that lies in water.</summary>
        internal byte[] MarkWaters()
        {
            var water = new byte[Heights.Length];
            if (_source.Waters.Count > byte.MaxValue - 1) throw new InvalidDataException("The place source has too many water areas.");
            for (int area = 0; area < _source.Waters.Count; area++)
            {
                PlaceArea item = _source.Waters[area];
                int[][] rings = [item.Outline, .. item.Holes];
                var crossings = new List<long>();
                for (int row = 0; row < _side; row++)
                {
                    long z = row * Spacing - _margin;
                    crossings.Clear();
                    foreach (int[] ring in rings)
                        for (int point = 0; point < ring.Length; point += 2)
                        {
                            int next = (point + 2) % ring.Length;
                            long fromZ = ring[point + 1], toZ = ring[next + 1];
                            if (fromZ <= z != toZ <= z) crossings.Add(ring[point] + FloorDivide((z - fromZ) * (ring[next] - ring[point]), toZ - fromZ));
                        }

                    crossings.Sort();
                    for (int pair = 0; pair + 1 < crossings.Count; pair += 2)
                        for (long column = Math.Max(0, FloorDivide(crossings[pair] + _margin, Spacing) + 1); column < _side && column * Spacing - _margin <= crossings[pair + 1]; column++)
                            water[row * _side + column] = (byte)(area + 1);
                }
            }

            return water;
        }

        /// <summary>
        /// The samples that carry a road or a railway on the ground, in reading order. They belong to the land, also at the edge of a quay.
        /// Bridges and ramps on pillars leave the ground as it is, unless a road of the game uses them.
        /// </summary>
        internal int[] MarkRoads(byte[] water, bool[] decks, PlaceRoadNetwork? network, out int unbridged)
        {
            var road = new bool[Heights.Length];
            int wet = 0;
            foreach (PlaceLine line in _source.Roads) if (!line.Bridge && line.Level <= 0) Mark(line.Points, RoadWidth(line) / 2 + CellReach, false);
            foreach (PlaceLine line in _source.Rails) if (!line.Bridge && line.Level <= 0) Mark(line.Points, 40, false);
            unbridged = wet * 2;
            // A road of the game never has a gap. Narrow water runs below it in a culvert.
            foreach (PlaceRoad line in network?.Roads ?? []) if (!line.Bridge) Mark(Decimeters(line.Points), (int)(line.WidthMeters * 5) + CellReach, true);
            for (int index = 0; index < road.Length; index++) road[index] |= decks[index];
            int[] samples = [.. Enumerable.Range(0, road.Length).Where(index => road[index])];
            foreach (int index in samples) water[index] = 0;
            return samples;

            void Mark(int[] points, int radius, bool overWater)
            {
                Walk(points, (x, z) =>
                {
                    int column = Nearest(x), row = Nearest(z);
                    if (column < 0 || row < 0 || column >= _side || row >= _side) return;
                    int left = (int)FloorDivide(x + _margin, Spacing), top = (int)FloorDivide(z + _margin, Spacing);
                    if (!overWater && Wet(left, top) && Wet(left + 1, top) && Wet(left, top + 1) && Wet(left + 1, top + 1)) { wet++; return; }
                    int reach = radius / Spacing + 1;
                    for (int nearRow = Math.Max(0, row - reach); nearRow <= Math.Min(_side - 1, row + reach); nearRow++)
                        for (int nearColumn = Math.Max(0, column - reach); nearColumn <= Math.Min(_side - 1, column + reach); nearColumn++)
                            if (Square(nearColumn * Spacing - _margin - x) + Square(nearRow * Spacing - _margin - z) <= Square(radius)) road[nearRow * _side + nearColumn] = true;
                });
            }

            bool Wet(int column, int row) => column < 0 || row < 0 || column >= _side || row >= _side || water[row * _side + column] != 0;
        }

        internal bool[] MarkDecks(PlaceRoadNetwork? network)
        {
            var decks = new bool[Heights.Length];
            foreach (PlaceRoad road in network?.Roads ?? [])
                if (road.Bridge) OnDeck(road, (index, _) => decks[index] = true);
            return decks;
        }

        /// <summary>A deck runs straight between its bank heads and stays clear of the water.</summary>
        internal void RaiseDecks(PlaceRoadNetwork? network, PlaceWaterLevel[] levels)
        {
            int[] before = (int[])Heights.Clone();
            int water = levels.Where(static level => level.Class == "river").Select(static level => level.LevelMillimeters).DefaultIfEmpty(int.MinValue / 2).Max();
            foreach (PlaceRoad road in network?.Roads ?? [])
            {
                if (!road.Bridge) continue;
                int[] ends = Decimeters(road.Points);
                int from = At(ends[0], ends[1]), to = At(ends[2], ends[3]);
                OnDeck(road, (index, permille) => Heights[index] = from + (int)((to - from) * (long)permille / 1000));
            }

            int At(int x, int z) => Math.Max(before[Math.Clamp(Nearest(z), 0, _side - 1) * _side + Math.Clamp(Nearest(x), 0, _side - 1)], water + DeckClearance);
        }

        private void OnDeck(PlaceRoad road, Action<int, int> visit)
        {
            int[] ends = Decimeters(road.Points);
            long x = ends[2] - ends[0], z = ends[3] - ends[1], length = x * x + z * z;
            for (int row = Math.Max(0, Nearest(Math.Min(ends[1], ends[3]) - DeckReach)); row <= Math.Min(_side - 1, Nearest(Math.Max(ends[1], ends[3]) + DeckReach)); row++)
                for (int column = Math.Max(0, Nearest(Math.Min(ends[0], ends[2]) - DeckReach)); column <= Math.Min(_side - 1, Nearest(Math.Max(ends[0], ends[2]) + DeckReach)); column++)
                {
                    long toX = column * Spacing - _margin - ends[0], toZ = row * Spacing - _margin - ends[1], along = toX * x + toZ * z;
                    if (along < 0 || along > length || Square(toX * z - toZ * x) / length > Square(DeckReach)) continue;
                    visit(row * _side + column, (int)(along * 1000 / length));
                }
        }

        /// <summary>The survey knows only the surface of the water. The bed falls from the bank to the depth that such a water has.</summary>
        internal PlaceWaterLevel[] LowerBeds(byte[] water)
        {
            var levels = new PlaceWaterLevel[_source.Waters.Count];
            var samples = new List<int>[levels.Length];
            for (int area = 0; area < samples.Length; area++) samples[area] = [];
            for (int index = 0; index < water.Length; index++) if (water[index] != 0) samples[water[index] - 1].Add(index);
            int[] steps = StepsFromBank(water);
            foreach (PlaceLine line in _source.Watercourses)
                Walk(line.Points, (x, z) =>
                {
                    int column = Nearest(x), row = Nearest(z), index = row * _side + column;
                    if (column < 0 || row < 0 || column >= _side || row >= _side || water[index] != 0 || steps[index] < 0) return;
                    Heights[index] -= WatercourseDepth;
                    steps[index] = -1;
                });
            for (int area = 0; area < samples.Length; area++)
            {
                string kind = _source.Waters[area].Class;
                int level = samples[area].Count == 0 ? 0 : Middle([.. samples[area].Select(index => Heights[index])]);
                int deepest = kind switch { "river" => 5_000, "reservoir" => 5_000, "basin" or "canal" or "water" or "lake" => 3_000, _ => 1_500 };
                levels[area] = new(kind, area, level);
                foreach (int index in samples[area]) Heights[index] = level - Math.Min(deepest, 700 + (steps[index] - 1) * 700);
            }

            return levels;
        }

        /// <summary>
        /// Evens out the course of the roads and then moves neighbours towards each other until no step is too high.
        /// Returns the number of steps that are left.
        /// </summary>
        internal int LevelRoads(int[] samples, bool[] fixedSamples)
        {
            var road = new bool[Heights.Length];
            foreach (int index in samples) road[index] = true;
            var smooth = new int[samples.Length];
            for (int pass = 0; pass < SmoothPasses; pass++)
            {
                for (int item = 0; item < samples.Length; item++)
                {
                    int index = samples[item], column = index % _side, count = 4;
                    long sum = 4L * Heights[index];
                    void Add(int neighbour) { if (road[neighbour]) { sum += Heights[neighbour]; count++; } }
                    if (fixedSamples[index]) { smooth[item] = Heights[index]; continue; }
                    if (column > 0) Add(index - 1);
                    if (column < _side - 1) Add(index + 1);
                    if (index >= _side) Add(index - _side);
                    if (index < Heights.Length - _side) Add(index + _side);
                    smooth[item] = (int)(sum / count);
                }

                for (int item = 0; item < samples.Length; item++) Heights[samples[item]] = smooth[item];
            }

            // Only the samples beside a step that was still too high can change in the next round.
            var waits = new bool[Heights.Length];
            var next = new List<int>();
            int[] now = samples;
            for (int sweep = 0; sweep < RelaxationSweeps && now.Length > 0; sweep++)
            {
                for (int item = 0; item < now.Length; item++)
                {
                    int index = now[sweep % 2 == 0 ? item : now.Length - 1 - item];
                    if (index % _side < _side - 1) Settle(index, index + 1);
                    if (index % _side > 0) Settle(index - 1, index);
                    if (index + _side < road.Length) Settle(index, index + _side);
                    if (index >= _side) Settle(index - _side, index);
                }

                next.Sort();
                now = [.. next];
                foreach (int index in now) waits[index] = false;
                next.Clear();
            }

            return samples.Count(index => index % _side < _side - 1 && road[index + 1] && Math.Abs(Heights[index + 1] - Heights[index]) > RoadStepMillimeters) +
                samples.Count(index => index + _side < road.Length && road[index + _side] && Math.Abs(Heights[index + _side] - Heights[index]) > RoadStepMillimeters);

            void Settle(int a, int b)
            {
                if (!road[a] || !road[b]) return;
                int step = Heights[b] - Heights[a], excess = Math.Abs(step) - RoadStepMillimeters;
                if (excess <= 0) return;
                if (fixedSamples[a] && fixedSamples[b]) return;
                // Decks stay, the road in front of them rises.
                int move = (fixedSamples[a] || fixedSamples[b] ? excess : (excess + 1) / 2) * Math.Sign(step);
                if (!fixedSamples[a]) Heights[a] += move;
                if (!fixedSamples[b]) Heights[b] -= move;
                Wait(a);
                Wait(b);
            }

            void Wait(int index)
            {
                if (waits[index]) return;
                waits[index] = true;
                next.Add(index);
            }
        }

        /// <summary>How many samples lie between a water sample and the nearest bank, counted along the axes.</summary>
        private int[] StepsFromBank(byte[] water)
        {
            var steps = new int[water.Length];
            var next = new Queue<int>();
            for (int index = 0; index < water.Length; index++)
                if (water[index] == 0) Visit(index, (neighbour) => { if (water[neighbour] != 0 && steps[neighbour] == 0) { steps[neighbour] = 1; next.Enqueue(neighbour); } });
            while (next.TryDequeue(out int index))
                Visit(index, (neighbour) => { if (water[neighbour] != 0 && steps[neighbour] == 0) { steps[neighbour] = steps[index] + 1; next.Enqueue(neighbour); } });
            return steps;
        }

        private void Visit(int index, Action<int> visit)
        {
            int column = index % _side;
            if (column > 0) visit(index - 1);
            if (column < _side - 1) visit(index + 1);
            if (index >= _side) visit(index - _side);
            if (index < _side * (_side - 1)) visit(index + _side);
        }

        /// <summary>Visits a line every two meters.</summary>
        private static void Walk(int[] points, Action<int, int> visit)
        {
            for (int point = 0; point + 3 < points.Length; point += 2)
            {
                long x = points[point], z = points[point + 1], alongX = points[point + 2] - x, alongZ = points[point + 3] - z;
                long steps = Math.Max(1, (Root(alongX * alongX + alongZ * alongZ) + 19) / 20);
                for (long step = point == 0 ? 0 : 1; step <= steps; step++) visit((int)(x + alongX * step / steps), (int)(z + alongZ * step / steps));
            }
        }

        private int Nearest(int decimeters) => (int)FloorDivide(decimeters + _margin + Spacing / 2, Spacing);

        private static int Middle(int[] values)
        {
            int[] sorted = (int[])values.Clone();
            Array.Sort(sorted);
            return sorted[sorted.Length / 2];
        }

        private static long Square(long value) => value * value;

        private static long FloorDivide(long value, long divisor)
        {
            long result = Math.DivRem(value, divisor, out long rest);
            return rest != 0 && rest < 0 != divisor < 0 ? result - 1 : result;
        }

        /// <summary>The whole part of the square root, without the rounding of a floating point unit.</summary>
        private static long Root(long value)
        {
            long root = (long)Math.Sqrt(value);
            while (root * root > value) root--;
            while ((root + 1) * (root + 1) <= value) root++;
            return root;
        }
    }
}
