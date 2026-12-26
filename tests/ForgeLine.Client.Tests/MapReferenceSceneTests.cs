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
        VisualReferenceScene scene = MapReferenceScene.Create(kind, assets: null, TestContext.Current.CancellationToken);
        ReferenceMap map = Assert.IsType<ReferenceMap>(scene.Map);
        Assert.Same(map.Profile, scene.ResolveTerrainProfile(TerrainPresentationProfile.CreateCentralDivide()));
        Assert.True(map.Terrain.TrySampleHeight(scene.Target.X, scene.Target.Z, out float height));
        Assert.InRange(scene.Target.Y, height - 1, height + 20);
        Assert.NotNull(scene.Snapshot.ChunkDecorations);
        // The camera looks at the first player's base.
        Assert.Contains(scene.Snapshot.Instances.ToArray(), instance => instance.BuildingFeature.IsSpecified &&
            System.Numerics.Vector3.Distance(instance.Transform.Position, scene.Target) < 30);
    }
}
