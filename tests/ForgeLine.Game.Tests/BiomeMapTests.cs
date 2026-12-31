using System.Text;
using System.Text.Json;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>A climate changes the picture of a map and nothing that a match depends on.</summary>
public sealed class BiomeMapTests
{
    private static readonly string Assets = new('a', 64);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<ulong> Seeds => [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void TheSameSeedPlaysTheSameInEveryClimate(ulong seed)
    {
        var maps = BiomeProfiles.All.Select(id => GeneratedMapCompiler.Compile(Recipe(seed, id), Assets, Token)).ToArray();
        GeneratedMapManifest temperate = maps[0].Manifest;
        foreach (GeneratedMapPackage map in maps)
        {
            // The compiler only returns maps that pass the whole audit.
            Assert.Equal(0, map.Audit.ErrorCount + map.Audit.WarningCount);
            Assert.Equal(temperate.GameplaySha256, map.Manifest.GameplaySha256);
            Assert.Equal(temperate.Geography, map.Manifest.Geography);
            Assert.Equal(temperate.Terrain, map.Manifest.Terrain);
            Assert.Equal(maps[0].CompositionKey, map.CompositionKey);
            Assert.Equal(map.Manifest.Recipe.BiomeProfileId, map.Definition.TerrainVisual.BiomeProfileId);
        }
        Assert.Equal(maps.Length, maps.Select(map => map.Manifest.VisualSha256).Distinct().Count());
        Assert.Equal(maps.Length, maps.Select(map => map.ManifestSha256).Distinct().Count());
    }

    [Fact]
    public void PackagesOfEveryClimateLoadAgain()
    {
        foreach (string id in BiomeProfiles.All)
        {
            string directory = Path.Combine(Path.GetTempPath(), "forgeline-biome-" + Guid.NewGuid().ToString("N"));
            try
            {
                var package = GeneratedMapCompiler.Compile(Recipe(17, id, SettlementGenerator.CountrysideProfile), Assets, Token);
                package.Write(directory);
                var loaded = GeneratedMapPackage.Load(directory, Assets, package.ManifestSha256, Token);
                Assert.Equal(id, BiomeProfiles.Resolve(loaded.Definition.TerrainVisual.BiomeProfileId));
                Assert.Equal(package.CreateComposition().Identity, loaded.CreateComposition().Identity);
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        }
    }

    [Fact]
    public void TheTemperateClimateIsNeverWritten()
    {
        Assert.DoesNotContain("BiomeProfileId", Encoding.UTF8.GetString(GeneratedMapCompiler.Compile(Recipe(17, BiomeProfiles.Temperate), Assets, Token).GetManifestBytes()));
        Assert.DoesNotContain("biomeProfileId", JsonSerializer.Serialize(CentralDivideBattlefield.Create().TerrainVisual), StringComparison.OrdinalIgnoreCase);
        // One map must not have two identities.
        Assert.Throws<InvalidDataException>(() => (new GeneratedMapRecipe() with { BiomeProfileId = BiomeProfiles.Temperate }).Validate());
        Assert.Throws<InvalidDataException>(() => (new GeneratedMapRecipe() with { BiomeProfileId = "biome.swamp.v1" }).Validate());
    }

    [Fact]
    public void AnAuthoredMapCanNameAClimate()
    {
        BattlefieldTerrainVisualDefinition visual = CentralDivideBattlefield.Create().TerrainVisual;
        (visual with { BiomeProfileId = BiomeProfiles.Winter }).Validate();
        Assert.Throws<InvalidOperationException>(() => (visual with { BiomeProfileId = "biome.swamp.v1" }).Validate());
    }

    internal static GeneratedMapRecipe Recipe(ulong seed, string biome, string? settlements = null)
    {
        var recipe = new GeneratedMapRecipe { SettlementProfileId = settlements, BiomeProfileId = BiomeProfiles.ToChoice(biome) };
        return recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } };
    }
}
