using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AutumnTests
{
    private static readonly BiomeLook Autumn = BiomeLook.For(BiomeProfiles.Autumn);
    private static readonly string[] Harvest = ["yard_pumpkins", "yard_log_pile", "yard_field_camp"];

    [Fact]
    public void HarvestOnlyAddsThingsToFieldsAndYards()
    {
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(new() { ScatterProfileId = EnvironmentScatterProfile.TemperateWoodsId, SettlementProfileId = SettlementGenerator.CountrysideProfile },
            new string('0', 64), TestContext.Current.CancellationToken);
        SettlementPlan plan = package.Definition.Settlement;
        TerrainWorld terrain = package.CreateTerrain();
        SettlementObject[] summer = SettlementYards.Create(plan, terrain), autumn = SettlementYards.Create(plan, terrain, harvest: true);
        Assert.Equal(autumn, SettlementYards.Create(plan, terrain, harvest: true));
        // What the map consists of stays the same object by object.
        Assert.Equal(summer[..plan.Objects.Count], autumn[..plan.Objects.Count]);
        Assert.DoesNotContain(summer, item => Harvest.Contains(Name(item)));
        Assert.All(Harvest, name => Assert.Contains(autumn, item => Name(item) == name));
        // The camps leave streets, tracks and houses free.
        GroundFootprint[] solid = [.. plan.Objects.Where(o => SettlementCatalog.Models[o.Model].Role == SettlementRole.Building).Select(Place)];
        Assert.All(autumn[plan.Objects.Count..], item => Assert.DoesNotContain(solid, house => SettlementYards.Overlaps(Place(item), house)));

        static string Name(SettlementObject item) => SettlementCatalog.Models[item.Model].Name;
        static GroundFootprint Place(SettlementObject item)
        {
            SettlementModel model = SettlementCatalog.Models[item.Model];
            return new(new Vector2(item.X, item.Z) / 1000, model.Width * item.ScalePermille / 2_000_000f, model.Depth * item.ScalePermille / 2_000_000f, item.YawCentidegrees * MathF.PI / 18000);
        }
    }

    [Fact]
    public void RainOnlyFallsOnOvercastDaysAndTheFogLiesLowWhenTheSunDoes()
    {
        foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
        {
            SceneLightingSettings light = Autumn.Light(MatchDaylightPresets.Lighting(daylight, SceneLightingSettings.Default), daylight);
            Assert.Equal(daylight == MatchDaylight.Overcast, light.Rain);
            Assert.True(light.Moss > 0 && light.Snow == 0);
            GraphicsAtmosphereSettings plain = MatchDaylightPresets.Atmosphere(daylight, GraphicsAtmosphereSettings.Default), air = Autumn.Air(plain, daylight);
            Assert.Equal(daylight == MatchDaylight.Dusk, air.Density > plain.Density && air.HeightFalloff > plain.HeightFalloff);
            Assert.False(BiomeLook.For(BiomeProfiles.Winter).Light(light, daylight).Rain);
        }
        SceneLightingSettings noon = MatchDaylightPresets.Lighting(MatchDaylight.ClearDay, SceneLightingSettings.Default);
        Assert.True(Height(Autumn.Light(noon, MatchDaylight.ClearDay)) < Height(noon) - .1f);

        static float Height(in SceneLightingSettings light) => Vector3.Normalize(light.DirectionToLight).Y;
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(.9f, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(1, .34f, true)]
    public void CoverAndGroundLightShareOneNumber(float snow, float moss, bool rain)
    {
        const float ground = .53f;
        float shared = ground + 2 * SkyLight.PackCover(snow, moss, rain);
        uint code = (uint)(shared * .5f);
        Assert.Equal(ground, shared % 2, 4);
        Assert.Equal((snow, moss, rain ? 1u : 0), (MathF.Round((code & 15) / 15f, 1), MathF.Abs((code >> 4 & 3) / 3f - moss) < .01f ? moss : -1, code >> 6));
    }

    [Fact]
    public void RainAndLeavesHaveAFixedNumberOfPieces()
    {
        SceneLightingSettings rainy = SceneLightingSettings.Default with { Rain = true };
        var camera = new RtsCamera(new() { InitialDistance = 120 });
        Assert.Equal(0, ClimateAir.CapacityOf(ParticleQuality.Low, rainy, true));
        foreach (ParticleQuality quality in new[] { ParticleQuality.Medium, ParticleQuality.High, ParticleQuality.Ultra })
        {
            int leaves = Count(quality, SceneLightingSettings.Default, true), rain = Count(quality, rainy, false);
            Assert.InRange(leaves, 10, rain / 4);
            Assert.Equal(leaves + rain, Count(quality, rainy, true));
            Count(quality, SceneLightingSettings.Default with { Snow = 1 }, false);
        }

        int Count(ParticleQuality quality, SceneLightingSettings lighting, bool leaves)
        {
            var air = new ClimateAir(quality, lighting, leaves);
            air.Prepare(null, camera, 2.5);
            Assert.InRange(air.Particles.Length, 1, ClimateAir.CapacityOf(quality, lighting, leaves));
            foreach (GraphicsParticle particle in air.Particles) particle.Validate();
            return air.Particles.Length;
        }
    }

    [Fact]
    public void EveryClimateHasItsOwnPlantsAndTallGrassStaysBelowTheLimit()
    {
        Assert.Equal("material.world.autumn.forest", ForestCatalog.MaterialFor(Autumn.Season, card: false));
        Assert.Equal("material.world.autumn.forest_views", ForestCatalog.MaterialFor(Autumn.Season, card: true));
        foreach (string id in BiomeProfiles.All) Assert.Equal(id == BiomeProfiles.Autumn, BiomeLook.For(BiomeProfiles.ToChoice(id)).Uses("material.world.autumn.forest"));
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        weights[(int)TerrainMaterialSlot.GrassGround] = 1;
        Vector3 growth = GroundCoverField.Growth(weights, Autumn.Meadow);
        Assert.InRange(growth.X + growth.Y + growth.Z, .9f, 1);
        Assert.True(growth.Y > growth.X * 3);
    }
}
