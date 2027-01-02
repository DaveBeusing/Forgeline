using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class BattleReferenceSceneTests
{
    private static readonly TerrainWorld Terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());

    [Fact]
    public void BattlesAreAppendedAfterTheMapScenes()
    {
        Assert.Equal((int)VisualReferenceSceneKind.MapGenerated + 1, (int)VisualReferenceSceneKind.BattleVillage);
        Assert.Equal((int)VisualReferenceSceneKind.BattleVillage + 1, (int)VisualReferenceSceneKind.BattleOpenField);
        Assert.Equal((int)VisualReferenceSceneKind.BattleOpenField + 1, (int)VisualReferenceSceneKind.BattleStress);
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.BattleVillage, 24, 8, 18)]
    [InlineData(VisualReferenceSceneKind.BattleOpenField, 10, 22, 16)]
    [InlineData(VisualReferenceSceneKind.BattleStress, 200, 80, 60)]
    public void BothSidesAreVisibleInTheAnnouncedStrength(VisualReferenceSceneKind kind, int squads, int vehicles, int effects)
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, Terrain);
        RenderInstance[] near = [.. scene.Snapshot.Instances.ToArray().Where(x => Vector3.Distance(x.Transform.Position, scene.Target) < 420)];
        RenderInstance[] units = [.. near.Where(x => x.UnitFeature.IsSpecified && !x.UnitFeature.IsWreck)];

        Assert.Equal(squads, units.Count(IsSquad));
        Assert.Equal(vehicles, units.Count(x => !IsSquad(x)));
        Assert.Equal(units.Length / 2, units.Count(x => x.Selectable.Owner == new PlayerId(1)));
        Assert.Equal(effects, scene.Snapshot.Instances.ToArray().Count(x => x.VfxFeature.IsSpecified));
        Assert.Contains(near, x => x.UnitFeature.IsWreck);
        Assert.True(scene.Snapshot.GroundMarks.Count > 0);
        Assert.True(scene.Overlay!.Draw.Lines.IsEmpty);
    }

    [Fact]
    public void TheVillageHasHousesAndTheOpenFieldHasCropsTreesAndTrenches()
    {
        VisualReferenceScene village = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleVillage, Terrain);
        VisualReferenceScene field = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleOpenField, Terrain);

        Assert.True(Scenery(village, SettlementRole.Building) >= 10);
        Assert.True(Scenery(field, SettlementRole.Crop) >= 20);
        Assert.True(Scenery(field, SettlementRole.Tree) >= 5);
        Assert.Equal(10, field.Snapshot.Instances.ToArray().Count(x => x.BuildingFeature.Building == BuildingIds.Trench));
    }

    [Fact]
    public void RepeatedCreationReturnsTheSameBattle()
    {
        VisualReferenceScene first = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleVillage, Terrain);
        VisualReferenceScene second = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleVillage, Terrain);
        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.Equal(first.Target, second.Target);
    }

    private static bool IsSquad(RenderInstance instance) =>
        instance.UnitFeature.Unit == UnitIds.RifleSquad || instance.UnitFeature.Unit == UnitIds.CombatEngineer;

    private static int Scenery(VisualReferenceScene scene, SettlementRole role)
    {
        string[] models = [.. SettlementCatalog.Models.Where(model => model.Role == role).Select(model => model.AssetId)];
        return scene.Snapshot.ChunkDecorations!.Chunks.Sum(chunk => chunk.Instances.Count(item =>
            models.Contains(chunk.Species[item.SpeciesIndex].AssetId) &&
            Vector3.Distance(chunk.Transform(item).PositionMeters, scene.Target) < 120));
    }

    [Fact]
    public void TheCountryGoesOnBehindTheMapInEveryClimate()
    {
        VisualReferenceScene summer = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleOpenField, Terrain);
        VisualReferenceScene winter = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleOpenField, Terrain, biomeProfileId: BiomeProfiles.Winter);
        Assert.NotNull(summer.Map!.Profile.Surroundings);
        Assert.NotNull(winter.Map!.Profile.Surroundings);
        Assert.Equal(summer.Target, winter.Target);
        Assert.NotEqual(summer.Map.Profile.Biome, winter.Map.Profile.Biome);
    }
}
