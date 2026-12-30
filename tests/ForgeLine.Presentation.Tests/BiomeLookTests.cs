using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class BiomeLookTests
{
    public static TheoryData<string> Climates => [.. BiomeProfiles.All];

    [Theory]
    [MemberData(nameof(Climates))]
    public void EveryClimateHasALookThatFitsTheRenderer(string id)
    {
        BiomeLook look = BiomeLook.For(BiomeProfiles.ToChoice(id));
        Assert.Equal(id, look.Id);
        TerrainPresentationProfile plain = TerrainPresentationProfile.CreateCentralDivide(), ground = plain.WithBiome(look);
        // A match holds eight ground materials, however many climates there are.
        Assert.Equal(plain.Materials.Select(m => m.Slot), ground.Materials.Select(m => m.Slot));
        Assert.Subset(plain.Materials.Select(m => m.AssetId).ToHashSet(), ground.Materials.Select(m => m.AssetId).ToHashSet());
        foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
        {
            look.Light(MatchDaylightPresets.Lighting(daylight, SceneLightingSettings.Default)).Validate();
            look.Air(MatchDaylightPresets.Atmosphere(daylight, GraphicsAtmosphereSettings.Default)).Validate();
            look.Air(MatchDaylightPresets.Atmosphere(daylight, SceneAtmosphereSettings.Default)).Validate();
        }
    }

    [Fact]
    public void TheTemperateClimateChangesNothing()
    {
        TerrainPresentationProfile plain = TerrainPresentationProfile.CreateCentralDivide();
        Assert.Same(plain, plain.WithBiome(BiomeLook.For(null)));
        Assert.Equal(SceneLightingSettings.Default, BiomeLook.Temperate.Light(SceneLightingSettings.Default));
        Assert.Equal(UnitCamouflage.Temperate, BiomeLook.Temperate.Camouflage);
    }

    [Fact]
    public void TheGroundKeepsItsClimateThroughEveryStep()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        Vector3 place = new(400, 0, 900);
        TerrainPresentationProfile plain = TerrainPresentationProfile.CreateCentralDivide();
        Vector4 summer = plain.SampleBaseColor(place, Vector3.UnitY), autumn = plain.WithBiome(BiomeLook.For(BiomeProfiles.Autumn)).SampleBaseColor(place, Vector3.UnitY);
        Assert.True(autumn.Y / autumn.X < summer.Y / summer.X && autumn.Z / autumn.X < summer.Z / summer.X, $"{summer} {autumn}");

        TerrainPresentationProfile ground = plain.WithBiome(BiomeLook.For(BiomeProfiles.Desert)).WithFields(SettlementPlan.Empty).WithWater(null).WithRegions([]).WithSurroundings(terrain);
        Assert.Equal(BiomeProfiles.Desert, ground.Biome.Id);
        Assert.Throws<InvalidOperationException>(() => ground.WithBiome(BiomeLook.For(BiomeProfiles.Winter)));
    }
}
