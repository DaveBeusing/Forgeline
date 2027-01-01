using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Navigation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class PlaceSceneryTests(ITestOutputHelper output)
{
    private static readonly Lazy<PlaceSource> s_source = new(static () => PlaceSource.Load(Path.Combine(PlaceInfrastructureTests.Root(), "assets/source/maps/cologne")));
    private static readonly Lazy<PlaceBuildings> s_houses = new(static () => PlaceBuildings.Create(s_source.Value, PlaceInfrastructureTests.Cologne.Value));
    private static readonly Lazy<PlaceScenery> s_cologne = new(static () => PlaceScenery.Create(s_source.Value, PlaceInfrastructureTests.Cologne.Value, s_houses.Value));

    [Fact]
    public void CologneHasTheTreesLampsAndFencesOfTheSurvey()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        PlaceScenery scenery = s_cologne.Value;
        output.WriteLine($"{scenery.Objects.Length} things, {scenery.Omitted} omitted, {place.Tracks.Length} tracks, {s_houses.Value.Objects.Length} houses");
        Dictionary<string, int> counts = scenery.Objects.GroupBy(static item => Name(item)).ToDictionary(static group => group.Key, static group => group.Count());
        foreach ((string name, int count) in counts) output.WriteLine($"{name} {count}");
        Assert.Equal(0, scenery.Omitted);
        Assert.InRange(scenery.Objects.Length + place.Tracks.Length + s_houses.Value.Objects.Length, 1, PlaceScenery.MaximumObjects);
        Assert.InRange(counts["tree_summer"] + counts["tree_poplar"], 2_500, 6_000);
        Assert.InRange(counts["street_lamp"], 1_500, 2_200);
        foreach (string name in (string[])["hedge", "fence_stone", "fence_timber", "yard_bench", "yard_swing", "yard_vegetable_bed", "car_sedan"]) Assert.InRange(counts.GetValueOrDefault(name), 20, 8_000);
    }

    [Fact]
    public void NothingStandsInAHouseAStreetOrTheWater()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        ILookup<(int, int), AxisAlignedBounds> walls = s_houses.Value.Obstacles.SelectMany(static wall =>
            from z in Enumerable.Range((int)wall.Minimum.Z / 32, (int)wall.Maximum.Z / 32 - (int)wall.Minimum.Z / 32 + 1)
            from x in Enumerable.Range((int)wall.Minimum.X / 32, (int)wall.Maximum.X / 32 - (int)wall.Minimum.X / 32 + 1) select ((x, z), wall)).ToLookup(static item => item.Item1, static item => item.wall);
        ILookup<(int, int), SettlementStreet> streets = place.Streets.SelectMany(static street =>
            from z in Enumerable.Range((Math.Min(street.StartZ, street.EndZ) - 8000) / 64_000, 1 + (Math.Max(street.StartZ, street.EndZ) + 8000) / 64_000 - (Math.Min(street.StartZ, street.EndZ) - 8000) / 64_000)
            from x in Enumerable.Range((Math.Min(street.StartX, street.EndX) - 8000) / 64_000, 1 + (Math.Max(street.StartX, street.EndX) + 8000) / 64_000 - (Math.Min(street.StartX, street.EndX) - 8000) / 64_000)
            select ((x, z), street)).ToLookup(static item => item.Item1, static item => item.street);
        foreach (SettlementObject item in s_cologne.Value.Objects)
        {
            float x = item.X / 1000f, z = item.Z / 1000f;
            Assert.DoesNotContain(walls[((int)x / 32, (int)z / 32)], wall => x > wall.Minimum.X && x < wall.Maximum.X && z > wall.Minimum.Z && z < wall.Maximum.Z);
            Assert.DoesNotContain(streets[((int)x / 64, (int)z / 64)], street => Away(street, new(x, z)) < street.WidthMeters / 2 - .75f);
            Assert.Equal(0, place.Ground.WaterDepth(x, z));
            Assert.NotEqual(SettlementRole.Building, SettlementCatalog.Models[item.Model].Role);
        }
    }

    [Fact]
    public void TreesOfAnAvenueFollowEachOtherAndGiveCover()
    {
        SettlementObject[] trees = [.. s_cologne.Value.Objects.Where(static item => SettlementCatalog.Models[item.Model].Role == SettlementRole.Tree)];
        int rows = Enumerable.Range(1, trees.Length - 1).Count(index => Vector2.Distance(new(trees[index].X, trees[index].Z), new(trees[index - 1].X, trees[index - 1].Z)) <= 11_000);
        output.WriteLine($"{rows} of {trees.Length} trees continue a row");
        Assert.True(rows > trees.Length / 2);
    }

    [Fact]
    public void TheSameSourceGivesTheSameThings()
    {
        PlaceScenery second = PlaceScenery.Create(s_source.Value, PlaceInfrastructureTests.Cologne.Value, s_houses.Value);
        Assert.Equal(s_cologne.Value.Objects, second.Objects);
        Assert.Equal(s_cologne.Value.Fields, second.Fields);
    }

    [Fact]
    public void WoodsSlowUnitsAndHideThem()
    {
        BattlefieldDefinition map = PlaceInfrastructureTests.Cologne.Value.CreateMap(new("test", "Test", 4096, 4096, 2), [], [], [], s_houses.Value, s_cologne.Value);
        WoodMap woods = map.TacticalAreas.Woods!;
        var state = new SettlementBuildingState(map);
        for (int row = 0; row < woods.CellsPerSide; row++)
            for (int column = 0; column < woods.CellsPerSide; column++)
            {
                var middle = new Vector3(column * 8 + 4, 0, row * 8 + 4);
                bool wood = woods.At(column, row);
                Assert.Equal(wood ? WoodMap.Key : "", map.TacticalAreas.VisualScreenAt(middle));
                Assert.Equal(wood ? .5f : 1, state.MaximumSpeedScale(middle, NavigationMovementClass.Wheeled));
                Assert.Equal(wood ? .65f : 1, state.MaximumSpeedScale(middle, NavigationMovementClass.Tracked));
                Assert.Equal(wood ? .85f : 1, state.MaximumSpeedScale(middle, NavigationMovementClass.Infantry));
            }
        Assert.InRange(woods.CellCount, 2_000, 10_000);
    }

    [Fact]
    public void FarmlandHasRowsAndHedgesOnItsRealBorder()
    {
        using var folder = new Folder("""[{"class":"farmland","outline":[300,300,2000,500,1800,1700,200,1500]},{"class":"greenfield","outline":[0,0,2560,0,2560,2560,0,2560]}]""");
        PlaceSource source = PlaceSource.Load(folder.Path);
        PlaceInfrastructure place = PlaceInfrastructure.Create(source);
        PlaceScenery scenery = PlaceScenery.Create(source, place);
        Assert.NotEmpty(scenery.Fields);
        double tilled = scenery.Fields.Sum(static field => 4.0 * field.HalfWidth * field.HalfDepth / 1e6);
        output.WriteLine($"{scenery.Fields.Length} fields with {tilled:0} m², {scenery.Objects.Length} things");
        // The area has 19,700 m².
        Assert.InRange(tilled, 14_000, 19_700);
        SettlementObject[] hedges = [.. scenery.Objects.Where(static item => Name(item) == "hedge")];
        Assert.InRange(hedges.Length, 40, 80);
        Assert.Equal(PlaceGround.Field, place.Ground.LandUse.At(100, 100));
        Assert.Equal(PlaceGround.Meadow, place.Ground.LandUse.At(10, 10));
        foreach (SettlementObject item in scenery.Objects.Where(static item => SettlementCatalog.Models[item.Model].Role == SettlementRole.Crop))
            Assert.Equal(PlaceGround.Field, place.Ground.LandUse.At(item.X / 1000f, item.Z / 1000f));
    }

    private static string Name(in SettlementObject item) => SettlementCatalog.Models[item.Model].Name;

    private static float Away(SettlementStreet street, Vector2 point)
    {
        Vector2 along = street.End - street.Start;
        return Vector2.Distance(point, street.Start + along * Math.Clamp(Vector2.Dot(point - street.Start, along) / along.LengthSquared(), 0, 1));
    }

    /// <summary>A flat place of 256 m with nothing but this land use.</summary>
    private sealed class Folder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("place").FullName;

        internal Folder(string landUse)
        {
            var heights = new byte[65 * 65 * 2];
            var files = new Dictionary<string, byte[]> { ["heights.bin"] = heights, ["landuse.json"] = System.Text.Encoding.UTF8.GetBytes(landUse) };
            foreach (string name in (string[])["roads.json", "rails.json", "water.json", "buildings.json", "structures.json", "objects.json"]) files.Add(name, "[]"u8.ToArray());
            foreach ((string name, byte[] content) in files) File.WriteAllBytes(System.IO.Path.Combine(Path, name), content);
            File.WriteAllText(System.IO.Path.Combine(Path, "place.json"), JsonSerializer.Serialize(new
            {
                schemaVersion = 1, id = "test", name = new { en = "Test" }, edgeMeters = 256, marginMeters = 0, railwayBridgesCarryVehicles = false,
                heights = new { spacingMeters = 4, firstSampleMeters = 0, baseCentimeters = 1000, percent = 100 },
                files = files.ToDictionary(static file => file.Key, static file => new { sha256 = Convert.ToHexStringLower(SHA256.HashData(file.Value)) })
            }));
        }

        public void Dispose() => Directory.Delete(Path, true);
    }
}
