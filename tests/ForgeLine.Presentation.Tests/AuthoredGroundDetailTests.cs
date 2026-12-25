using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AuthoredGroundDetailTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DetailIsRepeatableLowAndLeavesRoadsResourcesAndPavedGroundFree(bool splitBasin)
    {
        BattlefieldDefinition map = splitBasin ? SplitBasinBattlefield.Create() : CentralDivideBattlefield.Create();
        TerrainWorld terrain = splitBasin
            ? BattlefieldTerrainFactory.Create(map, SplitBasinBattlefield.CreateTerrainRecipe())
            : CentralDivideTerrainFactory.Create(map);
        CancellationToken token = TestContext.Current.CancellationToken;
        ChunkDecorationSnapshot detail = AuthoredGroundDetail.Create(map, terrain, token);
        ChunkDecorationSnapshot again = AuthoredGroundDetail.Create(map, terrain, token);

        Assert.Equal(terrain.Chunks.Count, detail.ChunkCount);
        Assert.InRange(detail.InstanceCount, terrain.Chunks.Count * 200, terrain.Chunks.Count * 1500);
        var materials = TerrainPresentationProfile.CreateCentralDivide();
        var nodes = map.RoadNodes.ToDictionary(n => n.Key, n => new Vector2(n.Position.X, n.Position.Z));
        var roads = map.RoadEdges.Select(e => (nodes[e.SourceNodeKey], nodes[e.DestinationNodeKey])).ToArray();
        var classes = new HashSet<ScatterClassification>();
        var weights = new float[TerrainPresentationProfile.MaterialSlotCount];
        foreach (ChunkDecorationChunk chunk in detail.Chunks)
        {
            Assert.Equal(chunk.Instances, again.CaptureInstances(chunk.Coordinate));
            Assert.False(chunk.HasShadowCasters);
            foreach (ScatterInstance item in chunk.Instances)
            {
                ScatterTransform transform = chunk.Transform(item);
                var point = new Vector2(transform.PositionMeters.X, transform.PositionMeters.Z);
                classes.Add(item.Classification);
                Assert.InRange(transform.SizeMeters.Y, .1f, 1);
                Assert.True(roads.All(r => Distance(point, r.Item1, r.Item2) > 11));
                Assert.True(map.Resources.All(r => Vector2.Distance(point, new(r.Center.X, r.Center.Z)) >
                    MathF.Max(r.HalfExtents.X, r.HalfExtents.Z)));
                Assert.True(terrain.TrySampleHeight(point.X, point.Y, out float height));
                Assert.InRange(transform.PositionMeters.Y - height, -.01f, 1);
                Assert.True(terrain.TrySampleNormal(point.X, point.Y, out Vector3 normal));
                materials.CalculateMaterialWeights(new(point.X, height, point.Y), normal, weights);
                Assert.True(weights[(int)TerrainMaterialSlot.Concrete] + weights[(int)TerrainMaterialSlot.IndustrialGround] < .5f);
            }
        }
        Assert.Equal([ScatterClassification.Shrub, ScatterClassification.Grass, ScatterClassification.Rock], classes.Order());
    }

    [Fact]
    public void DetailThinsOutWithCameraDistanceAndIsGoneBeforeTheOverview()
    {
        Assert.Equal(1, RtsOverviewDetail.FadeShare(120, AuthoredGroundDetail.FadeStartMeters, AuthoredGroundDetail.FadeEndMeters));
        Assert.Equal(1, RtsOverviewDetail.FadeShare(300, AuthoredGroundDetail.FadeStartMeters, AuthoredGroundDetail.FadeEndMeters));
        Assert.InRange(RtsOverviewDetail.FadeShare(420, AuthoredGroundDetail.FadeStartMeters, AuthoredGroundDetail.FadeEndMeters), .3f, .6f);
        Assert.Equal(0, RtsOverviewDetail.FadeShare(900, AuthoredGroundDetail.FadeStartMeters, AuthoredGroundDetail.FadeEndMeters));
        Assert.Equal(0, RtsOverviewDetail.FadeShare(1000, AuthoredGroundDetail.FadeStartMeters, AuthoredGroundDetail.FadeEndMeters));
    }

    private static float Distance(Vector2 point, Vector2 start, Vector2 end)
    {
        Vector2 line = end - start;
        float t = Math.Clamp(Vector2.Dot(point - start, line) / line.LengthSquared(), 0, 1);
        return Vector2.Distance(point, start + line * t);
    }
}
