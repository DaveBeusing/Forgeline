using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class CoastPictureTests
{
    private static readonly Lazy<(GeneratedMapPackage Package, TerrainPresentationProfile Profile, TerrainWorld Terrain)> Small = new(() => Create(8, 1));

    [Fact]
    public void TheSeaCoversItsBedAndGoesOnBeyondTheBorder()
    {
        var (package, profile, _) = Small.Value;
        MapCoast coast = package.Definition.Coast!;
        MapWater water = profile.Water!;
        LandscapeBelt belt = profile.Surroundings!;
        for (float x = -1400; x <= coast.WidthMeters + 1400; x += 50)
            for (float reach = -1400; reach < 700; reach += 50)
            {
                float z = coast.ToZ(reach), inland = coast.Inland(x, z);
                bool inside = x > 0 && x < coast.WidthMeters && z > 0 && z < coast.HeightMeters;
                if (inland < -20)
                {
                    if (inside) Assert.InRange(water.Depth(x, z), 1, 12);
                    else
                    {
                        Assert.True(belt.Height(x, z) < coast.LevelMeters - 1, $"land at {x:0}, {z:0}");
                        Assert.True(belt.IsOpen(x, z));
                    }
                }
                if (inland > 20 && inside) Assert.True(water.Depth(x, z) <= 0, $"flood at {x:0}, {z:0}");
            }
        WaterSurfaceMesh mesh = new(water, Vector3.Normalize(new(1, 2, 1)), belt);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(-1, vertex.Flow.Z));
        Assert.Contains(mesh.Vertices, vertex => vertex.Place.X < -1000);
    }

    [Fact]
    public void BeachesAreSandAndBanksAreStone()
    {
        var (package, profile, terrain) = Small.Value;
        MapCoast coast = package.Definition.Coast!;
        float landward = coast.South ? -1 : 1;
        var weights = new float[TerrainPresentationProfile.MaterialSlotCount];
        foreach (CoastPlace beach in coast.Places.Where(static place => place.Shore == CoastShore.Beach))
        {
            Weigh(beach.Position.X, beach.Position.Z + landward * 4);
            Assert.True(weights[(int)TerrainMaterialSlot.GrassGround] < .1f);
            Assert.True(weights[(int)TerrainMaterialSlot.Gravel] > .2f);
        }
        float bank = Enumerable.Range(1, (int)coast.WidthMeters / 16 - 2).Select(static step => step * 16f).First(x => coast.BankShare(x, coast.ToZ(coast.ReachAt(x))) > .99f);
        Weigh(bank, coast.ToZ(coast.ReachAt(bank)) + landward * 3);
        Assert.True(weights[(int)TerrainMaterialSlot.Rock] > .4f);

        void Weigh(float x, float z)
        {
            Assert.True(terrain.TrySampleHeight(x, z, out float height));
            profile.CalculateMaterialWeights(new(x, height, z), Vector3.UnitY, weights);
        }
    }

    [Fact]
    public void NothingGrowsInTheSeaOrOnItsBeaches()
    {
        GeneratedMapPackage package = Small.Value.Package;
        MapCoast coast = package.Definition.Coast!;
        foreach (EnvironmentScatterChunk chunk in package.GenerateDecorations(TestContext.Current.CancellationToken))
            foreach (ScatterInstance item in chunk.Instances)
                Assert.True(coast.Inland(chunk.Coordinate.X * 256 + item.LocalXMillimeters / 1000f, chunk.Coordinate.Z * 256 + item.LocalZMillimeters / 1000f) > 4);
    }

    /// <summary>A chunk shows at most four materials. Sand, rock, grass and a yard must not ask for more.</summary>
    [Theory]
    [InlineData(8, 2UL)]
    [InlineData(8, 3UL)]
    [InlineData(12, 4UL)]
    [InlineData(16, 5UL)]
    public void TheGroundOfEveryChunkFitsItsMaterials(int side, ulong seed)
    {
        var (package, profile, _) = Create(side, seed);
        foreach (TerrainChunk chunk in profile.Water!.Ground.Chunks) TerrainSplatMapBuilder.Build(chunk, profile);
        foreach (CoastPlace beach in package.Definition.Coast!.Places.Where(static place => place.Shore == CoastShore.Beach))
            Assert.Contains(TerrainMaterialSlot.Gravel, profile.CaptureBiomePalette(new((int)(beach.Position.X / 256), (int)(beach.Position.Z / 256)))!.Palette);
    }

    private static (GeneratedMapPackage Package, TerrainPresentationProfile Profile, TerrainWorld Terrain) Create(int side, ulong seed)
    {
        GeneratedMapRecipe recipe = new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.CountrysideProfile, ScatterProfileId = EnvironmentScatterProfile.TemperateWoodsId }.WithSize(side, side).WithCoast();
        recipe = recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } };
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(recipe, new('0', 64), TestContext.Current.CancellationToken);
        TerrainWorld terrain = package.CreateTerrain();
        BattlefieldDefinition map = package.Definition;
        MapWater water = MapWater.Create(map, terrain)!;
        TerrainPresentationProfile profile = TerrainVisualProfileResolver.Resolve(map.TerrainVisual, water.Ground, TerrainVisualProfileResolver.CreateEnvironment(terrain, recipe.Terrain.Generation),
            TerrainInfrastructureMask.ForGeneratedMap(map)).WithFields(map.Settlement).WithWater(water).WithSurroundings(terrain);
        return (package, profile, terrain);
    }
}
