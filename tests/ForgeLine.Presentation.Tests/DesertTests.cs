using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class DesertTests
{
    private static readonly BiomeLook Desert = BiomeLook.For(BiomeProfiles.Desert);

    private static readonly string[] Kinds = ["palm", "acacia", "thorn"];

    [Fact]
    public void OnlyTheDesertLoadsItsGroundAndHouses()
    {
        string[] own = [.. Desert.Ground.Select(ground => ground.Own!), "mesh.world.settlement.desert_house", "mesh.world.settlement.damage.desert_house.ruined"];
        Assert.Equal(7, own.Length);
        foreach (string id in BiomeProfiles.All)
            Assert.All(own, asset => Assert.Equal(id == BiomeProfiles.Desert, BiomeLook.For(BiomeProfiles.ToChoice(id)).Uses(asset)));
        Assert.All(SettlementCatalog.Models.Where(model => !model.Name.StartsWith("desert_", StringComparison.Ordinal)), model => Assert.True(BiomeLook.Temperate.Uses(model.AssetId)));
    }

    [Fact]
    public void OnlyPlantsOfADryCountryGrowInTheDesert()
    {
        foreach (ForestModel model in ForestCatalog.Models.Where(model => model.Plant is ForestPlant.Tree or ForestPlant.Shrub))
        {
            int trees = 0;
            for (int i = 0; i < 200; i++)
            {
                (string asset, float height) = ForestPalette.InDryLand(model.AssetId, i / 200.0);
                ForestModel plant = ForestCatalog.Find(asset)!;
                string kind = plant.Name[..^2];
                Assert.Contains(kind, Kinds);
                if (model.Name.StartsWith("poplar", StringComparison.Ordinal)) Assert.Equal("palm", kind);
                if (plant.Plant == ForestPlant.Tree) trees++;
                // No plant is stretched far beyond the size it was drawn for.
                Assert.InRange(model.Height * height / plant.Height, .4f, 1.6f);
            }
            // Woods become open scrub, so units stay visible between them.
            if (!model.Name.StartsWith("poplar", StringComparison.Ordinal)) Assert.InRange(trees, 0, 40);
        }
        Assert.Equal(ForestCatalog.SummerMaterialId, ForestCatalog.MaterialFor(Desert.Season, card: false));
    }

    [Fact]
    public void TheSunIsWarmAndTheShadowsAreBlue()
    {
        SceneLightingSettings light = Desert.Light(MatchDaylightPresets.Lighting(MatchDaylight.ClearDay, SceneLightingSettings.Default), MatchDaylight.ClearDay);
        Assert.True(light.DirectionalColor.Z / light.DirectionalColor.X < .85f * SceneLightingSettings.Default.DirectionalColor.Z / SceneLightingSettings.Default.DirectionalColor.X);
        Assert.True(light.AmbientColor.Z > light.AmbientColor.X * 1.15f);
        Assert.True(Desert.RisingDust > 1 && BiomeLook.Temperate.RisingDust == 1);
    }

    [Fact]
    public void YardsOfTheDesertHoldNoThingsOfOtherClimates()
    {
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(new() { SettlementProfileId = SettlementGenerator.DesertProfile, BiomeProfileId = BiomeProfiles.Desert },
            new string('0', 64), TestContext.Current.CancellationToken);
        SettlementObject[] objects = SettlementYards.Create(package.Definition.Settlement, package.CreateTerrain());
        string[] added = [.. objects[package.Definition.Settlement.Objects.Count..].Select(item => SettlementCatalog.Models[item.Model].Name).Distinct()];
        Assert.Contains("yard_cart", added);
        Assert.DoesNotContain("yard_greenhouse", added);
        Assert.DoesNotContain("yard_swing", added);
    }
}
