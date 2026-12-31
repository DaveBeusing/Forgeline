using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>The ground, the woods and the gardens of Cologne show the real land use in every climate.</summary>
public sealed class PlaceGroundCoverTests(ITestOutputHelper output)
{
    private static readonly Lazy<(PlaceInfrastructure Place, PlaceBuildings Houses, PlaceScenery Scenery)> s_cologne = new(Create);

    public static TheoryData<string> Climates => [BiomeProfiles.Temperate, BiomeProfiles.Winter, BiomeProfiles.Autumn, BiomeProfiles.Desert];

    [Fact]
    public void TreesStandInTheCellsThatHideUnits()
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = Map(null);
        ChunkDecorationSnapshot scenery = AuthoredGroundDetail.Create(map, ground.Terrain, AuthoredGroundDetail.CreateTerrainProfile(map, ground.Terrain, place: ground), TestContext.Current.CancellationToken);
        WoodMap woods = map.TacticalAreas.Woods!;
        var covered = new HashSet<(int, int)>();
        int inside = 0, single = 0;
        foreach (ChunkDecorationChunk chunk in scenery.Chunks)
            foreach (ScatterInstance item in chunk.Instances)
            {
                if (item.Classification != ScatterClassification.Tree) continue;
                Vector3 place = chunk.Transform(item).PositionMeters;
                if (woods.Contains(place.X, place.Z)) { inside++; covered.Add(((int)place.X / 8, (int)place.Z / 8)); }
                else single++;
            }
        int empty = 0;
        for (int row = 0; row < woods.CellsPerSide; row++)
            for (int column = 0; column < woods.CellsPerSide; column++)
            {
                if (!woods.At(column, row)) continue;
                bool near = false;
                for (int z = -1; z <= 1; z++) for (int x = -1; x <= 1; x++) near |= covered.Contains((column + x, row + z));
                if (!near) empty++;
            }
        output.WriteLine($"{inside} trees in {woods.CellCount} cells of wood, {empty} cells without a tree beside them, {single} single trees, {scenery.InstanceCount} plants and objects");
        Assert.InRange(empty, 0, woods.CellCount / 50);
        Assert.True(inside > woods.CellCount * 2 / 3);
        // A park has single trees, but never as close as a wood.
        Assert.InRange(single, 500, 12_000);
    }

    [Theory]
    [MemberData(nameof(Climates))]
    public void EveryClimateShowsTheLandUse(string climate)
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = Map(climate == BiomeProfiles.Temperate ? null : climate);
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(map, ground.Terrain, place: ground);
        Assert.Equal(climate, profile.Biome.Id);
        var sums = new Dictionary<PlaceGround, (int Count, float[] Weights)>();
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        for (int z = 8; z < 4096; z += 12)
            for (int x = 8; x < 4096; x += 12)
            {
                // Only places without another ground beside them.
                PlaceGround here = ground.LandUse.At(x + 2, z + 2);
                if (ground.LandUse.At(x - 2, z - 2) != here || ground.LandUse.At(x + 2, z - 2) != here || ground.LandUse.At(x - 2, z + 2) != here) continue;
                profile.CalculateMaterialWeights(new(x, ground.Height(x, z), z), Vector3.UnitY, weights);
                Assert.InRange(weights.ToArray().Sum(), .999f, 1.001f);
                if (!sums.TryGetValue(here, out var sum)) sum = (0, new float[weights.Length]);
                for (int slot = 0; slot < weights.Length; slot++) sum.Weights[slot] += weights[slot];
                sums[here] = (sum.Count + 1, sum.Weights);
            }
        float Share(PlaceGround land, params TerrainMaterialSlot[] slots) => slots.Sum(slot => sums[land].Weights[(int)slot]) / sums[land].Count;
        foreach ((PlaceGround land, (int count, float[] total)) in sums.OrderBy(static item => item.Key))
            output.WriteLine($"{land} {count}: {string.Join(' ', total.Select(value => $"{value / count:0.00}"))}");
        Assert.True(Share(PlaceGround.Park, TerrainMaterialSlot.GrassGround) > .7f);
        Assert.True(Share(PlaceGround.Lawn, TerrainMaterialSlot.GrassGround) > .6f);
        Assert.True(Share(PlaceGround.Wood, TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Mud) > .5f);
        Assert.True(Share(PlaceGround.Soil, TerrainMaterialSlot.Dirt) > .6f);
        // Snow lies on yards and squares, but their ground still shows.
        float least = climate == BiomeProfiles.Winter ? .2f : .5f;
        Assert.True(Share(PlaceGround.Paved, TerrainMaterialSlot.Concrete) > least);
        Assert.True(Share(PlaceGround.Industrial, TerrainMaterialSlot.IndustrialGround) > least);
        Assert.True(Share(PlaceGround.Gravel, TerrainMaterialSlot.Gravel) > least);
    }

    private static (BattlefieldDefinition Map, PlaceTerrainOutput Ground) Map(string? climate)
    {
        (PlaceInfrastructure place, PlaceBuildings houses, PlaceScenery scenery) = s_cologne.Value;
        return (place.CreateMap(new("test.cologne", "Cologne", 4096, 4096, 2), [], [], [], houses, scenery, climate), place.Ground);
    }

    private static (PlaceInfrastructure, PlaceBuildings, PlaceScenery) Create()
    {
        string folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "assets/source/maps"))) folder = Path.GetDirectoryName(folder)!;
        PlaceSource source = PlaceSource.Load(Path.Combine(folder, "assets/source/maps/cologne"));
        PlaceInfrastructure place = PlaceInfrastructure.Create(source);
        PlaceBuildings houses = PlaceBuildings.Create(source, place);
        return (place, houses, PlaceScenery.Create(source, place, houses));
    }
}
