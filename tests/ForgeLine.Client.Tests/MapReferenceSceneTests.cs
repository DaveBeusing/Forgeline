using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class MapReferenceSceneTests
{
    [Theory]
    [InlineData(VisualReferenceSceneKind.MapCentralDivide)]
    [InlineData(VisualReferenceSceneKind.MapSplitBasin)]
    [InlineData(VisualReferenceSceneKind.MapGenerated)]
    public void EveryMapBringsItsOwnGroundDetailAndBase(VisualReferenceSceneKind kind)
    {
        VisualReferenceScene scene = MapReferenceScene.Create(kind, assets: null, token: TestContext.Current.CancellationToken);
        ReferenceMap map = Assert.IsType<ReferenceMap>(scene.Map);
        Assert.Same(map.Profile, scene.ResolveTerrainProfile(TerrainPresentationProfile.CreateCentralDivide()));
        Assert.True(map.Terrain.TrySampleHeight(scene.Target.X, scene.Target.Z, out float height));
        Assert.InRange(scene.Target.Y, height - 1, height + 20);
        Assert.NotNull(scene.Snapshot.ChunkDecorations);
        // The camera looks at the first player's base.
        Assert.Contains(scene.Snapshot.Instances.ToArray(), instance => instance.BuildingFeature.IsSpecified &&
            System.Numerics.Vector3.Distance(instance.Transform.Position, scene.Target) < 30);
    }

    [Fact]
    public void TheFieldSceneLooksAtAHarvestedField()
    {
        VisualReferenceScene scene = MapReferenceScene.Create(VisualReferenceSceneKind.MapFields, assets: null, token: TestContext.Current.CancellationToken);
        System.Numerics.Vector3 rows = scene.Map!.Profile.FieldRows.Sample(new(scene.Target.X, scene.Target.Z));
        Assert.Equal(1, new System.Numerics.Vector2(rows.X, rows.Y).Length(), .01f);
        Assert.Equal(1, rows.Z, .01f);
    }

    [Fact]
    public void TheRiverSceneLooksAtABridge()
    {
        VisualReferenceScene scene = MapReferenceScene.Create(VisualReferenceSceneKind.MapRiver, assets: null, token: TestContext.Current.CancellationToken);
        MapWater water = scene.Map!.Profile.Water!;
        Assert.Same(water.Ground, scene.Map.Terrain);
        water.Validate();
        // The ground with the river bed is the one that is drawn, so its materials must belong to it.
        foreach (TerrainChunk chunk in scene.Map.Terrain.Chunks) TerrainSplatMapBuilder.Build(chunk, scene.Map.Profile);
        Assert.Contains(scene.Snapshot.Instances.ToArray(), instance => instance.InfrastructureFeature.Kind == InfrastructurePresentationKind.RoadBridge &&
            System.Numerics.Vector3.Distance(instance.Transform.Position, scene.Target) < 10);
    }

    [Fact]
    public void TheCoastSceneLooksAtABeachBesideABank()
    {
        VisualReferenceScene scene = MapReferenceScene.Create(VisualReferenceSceneKind.MapCoast, assets: null, token: TestContext.Current.CancellationToken);
        MapCoast coast = scene.Map!.Battlefield.Coast!;
        Assert.InRange(coast.Inland(scene.Target.X, scene.Target.Z), -2, 2);
        Assert.True(coast.BeachShare(scene.Target.X, scene.Target.Z) > .9f);
        foreach (TerrainChunk chunk in scene.Map.Terrain.Chunks) TerrainSplatMapBuilder.Build(chunk, scene.Map.Profile);
    }

    [Fact]
    public void TheForestSceneLooksAtTheEdgeOfAWood()
    {
        VisualReferenceScene scene = MapReferenceScene.Create(VisualReferenceSceneKind.MapForest, assets: null, token: TestContext.Current.CancellationToken);
        Assert.Equal((int)VisualReferenceSceneKind.BattleTheatre + 1, (int)VisualReferenceSceneKind.MapForest);
        int wooded = 0, open = 0;
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            ChunkCoordinate chunk = new((int)(scene.Target.X / 256) + dx, (int)(scene.Target.Z / 256) + dz);
            foreach (ScatterInstance item in scene.Snapshot.ChunkDecorations!.CaptureInstances(chunk))
            {
                float x = chunk.X * 256 + item.LocalXMillimeters / 1000f - scene.Target.X, z = chunk.Z * 256 + item.LocalZMillimeters / 1000f - scene.Target.Z;
                if (item.Classification != ScatterClassification.Tree || MathF.Abs(x) > 96) continue;
                if (z is > -96 and < 0) wooded++; else if (z is >= 0 and < 96) open++;
            }
        }
        Assert.True(wooded > 100 && open * 4 < wooded, $"{wooded} trees in the wood, {open} in front of it.");
    }
}
