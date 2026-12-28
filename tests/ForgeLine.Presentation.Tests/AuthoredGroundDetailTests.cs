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
        ChunkDecorationSnapshot detail = AuthoredGroundDetail.Create(map, terrain, cancellationToken: token);
        ChunkDecorationSnapshot again = AuthoredGroundDetail.Create(map, terrain, cancellationToken: token);

        Assert.Equal(terrain.Chunks.Count, detail.ChunkCount);
        Assert.InRange(detail.InstanceCount, terrain.Chunks.Count * 200, terrain.Chunks.Count * 1500);
        var materials = AuthoredGroundDetail.CreateTerrainProfile(map, terrain);
        TerrainWorld ground = materials.Water!.Ground;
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
                Assert.True(ground.TrySampleHeight(point.X, point.Y, out float height));
                Assert.InRange(transform.PositionMeters.Y - height, -.01f, 1);
                Assert.True(ground.TrySampleNormal(point.X, point.Y, out Vector3 normal));
                materials.CalculateMaterialWeights(new(point.X, height, point.Y), normal, weights);
                Assert.True(weights[(int)TerrainMaterialSlot.Concrete] + weights[(int)TerrainMaterialSlot.IndustrialGround] < .5f);
            }
        }
        Assert.Equal([ScatterClassification.Shrub, ScatterClassification.Grass, ScatterClassification.Rock], classes.Order());
    }

    [Fact]
    public void EveryMapWearsTheGroundOfItsOwnRoads()
    {
        Vector3[] centralDivideOnly = [new(1536, 0, 920), new(1610, 0, 1690), new(650, 0, 520), new(460, 0, 1220)];
        BattlefieldDefinition basinMap = SplitBasinBattlefield.Create(), divide = CentralDivideBattlefield.Create();
        var basin = AuthoredGroundDetail.CreateTerrainProfile(basinMap, BattlefieldTerrainFactory.Create(basinMap, SplitBasinBattlefield.CreateTerrainRecipe()));
        var weights = new float[TerrainPresentationProfile.MaterialSlotCount];
        foreach (Vector3 point in centralDivideOnly)
        {
            basin.CalculateMaterialWeights(point, Vector3.UnitY, weights);
            Assert.Equal(0, weights[(int)TerrainMaterialSlot.IndustrialGround] + weights[(int)TerrainMaterialSlot.Concrete] +
                weights[(int)TerrainMaterialSlot.Scorched] + weights[(int)TerrainMaterialSlot.Gravel]);
        }
        Assert.True(Dirt(new(620, 0, 1024)) > Dirt(new(620, 0, 1110)) + .2f);

        // Central Divide keeps its hand-placed yards.
        AuthoredGroundDetail.CreateTerrainProfile(divide, CentralDivideTerrainFactory.Create(divide))
            .CalculateMaterialWeights(centralDivideOnly[0] + new Vector3(-50, 0, 30), Vector3.UnitY, weights);
        Assert.True(weights[(int)TerrainMaterialSlot.Concrete] > .8f);

        float Dirt(Vector3 point)
        {
            basin.CalculateMaterialWeights(point, Vector3.UnitY, weights);
            return weights[(int)TerrainMaterialSlot.Dirt];
        }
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
