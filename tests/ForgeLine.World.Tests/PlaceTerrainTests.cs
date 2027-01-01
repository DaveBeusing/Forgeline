using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace ForgeLine.World.Tests;

public sealed class PlaceTerrainTests(ITestOutputHelper output)
{
    private const string CologneSha256 = "4ca4b496f9d794450578a500d24e77b096c8115d7bfe2ca3c399731149938caa";
    /// <summary>The steepest ground that heavy vehicles drive on.</summary>
    private const double VehicleSlopeDegrees = 24;

    private static readonly Lazy<PlaceSource> s_cologne = new(static () => PlaceSource.Load(Path.Combine(Root(), "assets/source/maps/cologne")));
    private static readonly Lazy<PlaceTerrainOutput> s_terrain = new(static () => PlaceTerrainFactory.Create(s_cologne.Value, new() { HeightPercent = 100 }));

    [Fact]
    public void CologneKeepsItsRealHeightsOutsideRoadsAndWater()
    {
        PlaceSource source = s_cologne.Value;
        PlaceTerrainOutput place = s_terrain.Value;
        output.WriteLine(place.Diagnostics.ToString());
        Assert.Equal(256, place.Diagnostics.ChunkCount);
        Assert.InRange(place.Diagnostics.GenerationMilliseconds, 0, 20_000);
        bool[] wet = Water(source), road = Roads(source);
        double all = 0, onRoads = 0;
        int count = 0, far = 0, roads = 0;
        Each(source, (x, z, height) =>
        {
            int index = (int)(z / 4) * (source.EdgeMeters / 4 + 1) + (int)(x / 4);
            double difference = Math.Abs(place.Height(x, z) - height);
            if (wet[index]) return;
            if (road[index]) { onRoads += difference; roads++; return; }
            all += difference;
            count++;
            if (difference > 1) far++;
        });
        output.WriteLine($"{all / count:0.0000} m on average, {far * 100.0 / count:0.00} % by more than 1 m; roads and railways {onRoads / roads:0.000} m");
        Assert.InRange(all / count, 0, 1);
        Assert.InRange(onRoads / roads, 0, 1);
    }

    [Fact]
    public void TheSameSourceGivesTheSameGroundOnEverySystem() => Assert.Equal(CologneSha256, s_terrain.Value.Diagnostics.TerrainSha256);

    [Fact]
    public void ChunksMeetWithoutStepsAndTheMarginContinuesThem()
    {
        PlaceTerrainOutput place = s_terrain.Value;
        foreach (TerrainChunk chunk in place.Terrain.Chunks)
        {
            for (int sample = 0; sample < 65; sample++)
            {
                if (place.Terrain.TryGetChunk(new(chunk.Coordinate.X + 1, chunk.Coordinate.Z), out TerrainChunk? right))
                    Assert.Equal(chunk.Heightfield.GetHeight(64, sample), right!.Heightfield.GetHeight(0, sample));
                if (place.Terrain.TryGetChunk(new(chunk.Coordinate.X, chunk.Coordinate.Z + 1), out TerrainChunk? below))
                    Assert.Equal(chunk.Heightfield.GetHeight(sample, 64), below!.Heightfield.GetHeight(sample, 0));
                Assert.Equal(chunk.Heightfield.GetHeight(0, sample), place.Height(chunk.Coordinate.X * 256, chunk.Coordinate.Z * 256 + sample * 4));
            }
        }

        // The heights go on behind the border and end at the outer edge of the margin.
        Assert.InRange(Math.Abs(place.Height(-4, 2000) - place.Height(0, 2000)), 0, 2);
        Assert.NotEqual(place.Height(0, 2000), place.Height(-400, 2000));
        Assert.Equal(place.Height(-512, 2000), place.Height(-900, 2000));
    }

    [Fact]
    public void TheBedOfEveryWaterLiesBelowItsSurfaceAndTheRhineIsDeep()
    {
        PlaceSource source = s_cologne.Value;
        PlaceTerrainOutput place = s_terrain.Value;
        Assert.Equal(source.Waters.Count, place.Waters.Count);
        int wet = 0, deep = 0;
        foreach (PlaceWaterLevel water in place.Waters.Where(static water => water.LevelMillimeters != 0))
        {
            PlaceArea area = source.Waters[water.Area];
            for (int row = 0; row < source.EdgeMeters / 4; row++)
                foreach (int column in Columns(area, row * 40, source.EdgeMeters))
                {
                    float height = place.Height(column * 4, row * 4);
                    if (height > water.LevelMillimeters / 1000f - .69f) continue; // The bank under a road.
                    wet++;
                    if (water.Class == "river" && height < water.LevelMillimeters / 1000f - 4.9f) deep++;
                }
        }

        int inside = Water(source).Count(static item => item);
        output.WriteLine($"{wet} of {inside} samples below the water, {deep} at the full depth");
        Assert.InRange(wet, inside * .97, inside * 1.01);
        Assert.InRange(deep, inside * .5, inside);
    }

    [Fact]
    public void AStartAreaIsLevelAndPassesIntoTheSurroundings()
    {
        // The hill of rubble in the north-west park, the steepest ground of the map.
        var area = new PlaceLevelArea(450, 660, 100);
        PlaceTerrainOutput natural = s_terrain.Value, level = PlaceTerrainFactory.Create(s_cologne.Value, new() { HeightPercent = 100, StartAreas = [area] });
        Assert.NotEqual(natural.Diagnostics.TerrainSha256, level.Diagnostics.TerrainSha256);
        Assert.Equal(0, level.Diagnostics.SteepRoadEdges);
        float Span(PlaceTerrainOutput place)
        {
            var heights = new List<float>();
            for (int z = -100; z <= 100; z += 4)
                for (int x = -100; x <= 100; x += 4) if (x * x + z * z <= 10_000) heights.Add(place.Height(area.XMeters + x, area.ZMeters + z));
            return heights.Max() - heights.Min();
        }

        output.WriteLine($"{Span(natural):0.0} m before, {Span(level):0.0} m after");
        Assert.True(Span(natural) > 5);
        Assert.InRange(Span(level), 0, 1);
        Assert.Equal(natural.Height(area.XMeters + 260, area.ZMeters), level.Height(area.XMeters + 260, area.ZMeters));
    }

    [Fact]
    public void ExaggerationStretchesTheHeightsAroundTheMiddle()
    {
        PlaceTerrainOutput real = s_terrain.Value, high = PlaceTerrainFactory.Create(s_cologne.Value, new() { HeightPercent = 200 });
        Assert.InRange(high.Diagnostics.MaximumHeightMeters - 47.8, 1.9 * (real.Diagnostics.MaximumHeightMeters - 47.8), 2.1 * (real.Diagnostics.MaximumHeightMeters - 47.8));
        Assert.Throws<InvalidOperationException>(() => PlaceTerrainFactory.Create(s_cologne.Value, new() { HeightPercent = 90 }));
        Assert.Throws<InvalidOperationException>(() => PlaceTerrainFactory.Create(s_cologne.Value, new() { StartAreas = [new(-1, 0, 100)] }));
    }

    [Fact]
    public void AChangedFileDoesNotLoad()
    {
        string copy = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(copy);
        try
        {
            foreach (string name in (string[])["place.json", "heights.bin", "roads.json", "rails.json", "water.json", "buildings.json", "landuse.json", "structures.json", "objects.json"])
                File.Copy(Path.Combine(Root(), "assets/source/maps/cologne", name), Path.Combine(copy, name));
            Assert.Equal(s_cologne.Value.Identity, PlaceSource.Load(copy).Identity);
            byte[] heights = File.ReadAllBytes(Path.Combine(copy, "heights.bin"));
            heights[1000] ^= 1;
            File.WriteAllBytes(Path.Combine(copy, "heights.bin"), heights);
            Assert.Throws<InvalidDataException>(() => PlaceSource.Load(copy));
        }
        finally { Directory.Delete(copy, true); }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public void EveryRoadStaysBelowTheSlopeLimitOfVehicles(int percent)
    {
        PlaceSource source = s_cologne.Value;
        PlaceTerrainOutput place = percent == 100 ? s_terrain.Value : PlaceTerrainFactory.Create(source, new() { HeightPercent = percent });
        bool[] water = Water(source);
        output.WriteLine(place.Diagnostics.ToString());
        Assert.Equal(0, place.Diagnostics.SteepRoadEdges);
        double steepest = 0;
        int points = 0, wet = 0;
        foreach (PlaceLine road in source.Roads.Where(static road => !road.Bridge && road.Level <= 0))
            for (int point = 0; point + 3 < road.Points.Length; point += 2)
            {
                float fromX = road.Points[point] / 10f, fromZ = road.Points[point + 1] / 10f, toX = road.Points[point + 2] / 10f, toZ = road.Points[point + 3] / 10f;
                int steps = Math.Max(1, (int)(MathF.Sqrt((toX - fromX) * (toX - fromX) + (toZ - fromZ) * (toZ - fromZ)) / 2));
                for (int step = 0; step < steps; step++)
                {
                    float x = float.Lerp(fromX, toX, step / (float)steps), z = float.Lerp(fromZ, toZ, step / (float)steps);
                    if (x < 0 || z < 0 || x >= source.EdgeMeters || z >= source.EdgeMeters) continue;
                    points++;
                    if (water[(int)MathF.Round(z / 4) * (source.EdgeMeters / 4 + 1) + (int)MathF.Round(x / 4)]) wet++;
                    // A road at the bank is as flat as any other, so points over water count as well.
                    double slope = Slope(place.Terrain, x, z);
                    if (slope > steepest) steepest = slope;
                }
            }

        output.WriteLine($"{points} points, {wet} over water, steepest {steepest:0.0} degrees");
        Assert.InRange(steepest, 0, VehicleSlopeDegrees);
        Assert.InRange(wet, 0, points / 100);
    }

    private static double Slope(TerrainWorld terrain, float x, float z)
    {
        int column = (int)(x / 4), row = (int)(z / 4);
        Assert.True(terrain.TryGetChunk(new(column / 64, row / 64), out TerrainChunk? chunk));
        TerrainHeightfield field = chunk!.Heightfield;
        int left = column % 64, top = row % 64;
        double a = field.GetHeight(left, top), b = field.GetHeight(left + 1, top), c = field.GetHeight(left, top + 1), d = field.GetHeight(left + 1, top + 1);
        double alongX = Math.Max(Math.Abs(b - a), Math.Abs(d - c)) / 4, alongZ = Math.Max(Math.Abs(c - a), Math.Abs(d - b)) / 4;
        return Math.Atan(Math.Sqrt(alongX * alongX + alongZ * alongZ)) * 180 / Math.PI;
    }

    /// <summary>The samples of the map inside the water areas.</summary>
    private static bool[] Water(PlaceSource source)
    {
        int side = source.EdgeMeters / 4 + 1;
        var water = new bool[side * side];
        foreach (PlaceArea area in source.Waters)
            for (int row = 0; row < side; row++)
                foreach (int column in Columns(area, row * 40, source.EdgeMeters)) water[row * side + column] = true;
        return water;
    }

    /// <summary>The samples of the map within twelve meters of a road or a railway.</summary>
    private static bool[] Roads(PlaceSource source)
    {
        int side = source.EdgeMeters / 4 + 1;
        var near = new bool[side * side];
        foreach (PlaceLine line in source.Roads.Concat(source.Rails))
            for (int point = 0; point + 3 < line.Points.Length; point += 2)
            {
                float fromX = line.Points[point] / 40f, fromZ = line.Points[point + 1] / 40f, alongX = line.Points[point + 2] / 40f - fromX, alongZ = line.Points[point + 3] / 40f - fromZ;
                int steps = Math.Max(1, (int)MathF.Sqrt(alongX * alongX + alongZ * alongZ));
                for (int step = 0; step <= steps; step++)
                {
                    int column = (int)MathF.Round(fromX + alongX * step / steps), row = (int)MathF.Round(fromZ + alongZ * step / steps);
                    for (int z = Math.Max(0, row - 3); z <= Math.Min(side - 1, row + 3); z++)
                        for (int x = Math.Max(0, column - 3); x <= Math.Min(side - 1, column + 3); x++) near[z * side + x] = true;
                }
            }

        return near;
    }

    /// <summary>The columns of one row of samples inside an area, by counting how many edges lie to the left.</summary>
    private static IEnumerable<int> Columns(PlaceArea area, int z, int edgeMeters)
    {
        double[] crossings = [.. ((int[][])[area.Outline, .. area.Holes]).SelectMany(ring => Enumerable.Range(0, ring.Length / 2)
            .Select(point => (X: ring[point * 2], Z: ring[point * 2 + 1], ToX: ring[(point * 2 + 2) % ring.Length], ToZ: ring[(point * 2 + 3) % ring.Length]))
            .Where(edge => edge.Z <= z != edge.ToZ <= z).Select(edge => edge.X + (double)(z - edge.Z) * (edge.ToX - edge.X) / (edge.ToZ - edge.Z))).Order()];
        for (int pair = 0; pair + 1 < crossings.Length; pair += 2)
            for (int column = Math.Max(0, (int)Math.Floor(crossings[pair] / 40) + 1); column <= Math.Min(edgeMeters / 4, (int)Math.Floor(crossings[pair + 1] / 40)); column++) yield return column;
    }

    private static void Each(PlaceSource source, Action<float, float, float> visit)
    {
        int margin = source.MarginMeters / 4;
        for (int row = margin; row < source.SamplesPerSide - margin; row++)
            for (int column = margin; column < source.SamplesPerSide - margin; column++)
                visit((column - margin) * 4, (row - margin) * 4, source.HeightMillimeters(column, row) / 1000f);
    }

    internal static string Root()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "ForgeLine.slnx")) && !Directory.Exists(Path.Combine(folder, ".github"))) folder = Path.GetDirectoryName(folder);
        return folder ?? throw new DirectoryNotFoundException();
    }
}
