using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RiverPictureTests
{
    [Theory]
    [InlineData(12, 1, 1UL)]
    [InlineData(12, 2, 2UL)]
    [InlineData(8, 1, 3UL)]
    [InlineData(24, 1, 4UL)]
    public void WaterFillsTheBlockersAndStaysShallowInEveryCrossing(int side, int rivers, ulong seed)
    {
        (BattlefieldDefinition map, TerrainWorld terrain) = Create(side, rivers, seed);
        MapWater water = MapWater.Create(map, terrain)!;
        water.Validate();

        Assert.Equal(rivers, water.Rivers.Count());
        Assert.Equal(rivers, water.Reaches.Count);
        foreach (MapRiver river in map.Rivers)
            for (float z = 20; z < map.Metadata.HeightMeters - 20; z += 24)
            {
                float x = river.At(z).X;
                // Water can be seen wherever the map has a river, and is deep only where nobody can go.
                BattlefieldCrossingDefinition? crossing = map.Crossings.Cast<BattlefieldCrossingDefinition?>().FirstOrDefault(c => Contains(c!.Value.PassageBounds, x, z));
                bool deck = crossing is { } bridge && bridge.LogisticsEdgeKey.Contains("bridge", StringComparison.Ordinal) && MathF.Abs(z - bridge.Position.Z) < 26;
                if (!deck) Assert.True(water.Depth(x, z) > .02f, $"dry at {x:0}, {z:0}: {water.Depth(x, z):0.00}");
                if (water.Depth(x, z) > MapWater.FordableDepthMeters) Assert.Contains(map.StaticNavigationObstacles, b => Contains(b, x, z));
                // Deep water never stands above the land beside it. In a ford it covers the ground.
                foreach (float bank in (ReadOnlySpan<float>)[-60, 60])
                    if (water.Depth(x, z) > MapWater.FordableDepthMeters && terrain.TrySampleHeight(x + bank, z, out float land)) Assert.True(water.Depth(x, z) + Ground(water, x, z) < land, $"flood at {z:0}");
            }
        Assert.All(map.Crossings, c => Assert.InRange(MathF.Abs(map.Rivers.Min(r => MathF.Abs(r.At(c.Position.Z).X - c.Position.X))), 0, 1));
    }

    [Fact]
    public void RoadsOfARiverMapStaySmoothAndEndAtItsCrossings()
    {
        (BattlefieldDefinition map, TerrainWorld terrain) = Create(12, 2, 2);

        RoadVisualNetwork network = RoadVisualNetwork.Create(map)!;
        CrossingVisualLayout layout = CrossingVisualLayout.Create(map, terrain);

        Assert.Equal(6, layout.Crossings.Count);
        Assert.NotEmpty(layout.Roads);
        var nodes = map.RoadNodes.ToDictionary(n => n.Key, n => new Vector2(n.Position.X, n.Position.Z), StringComparer.Ordinal);
        foreach (BattlefieldCrossingDefinition crossing in map.Crossings)
        {
            BattlefieldRoadEdgeDefinition edge = map.GetRoadEdge(crossing.LogisticsEdgeKey);
            foreach (string end in (string[])[edge.SourceNodeKey, edge.DestinationNodeKey])
                Assert.Contains(network.Roads, road => road[0] == nodes[end] || road[^1] == nodes[end]);
        }
        Assert.Null(RoadVisualNetwork.Create(ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey).Battlefield));
    }

    [Fact]
    public void TheRoadReachesTheDeckOfEveryBridge()
    {
        (BattlefieldDefinition map, TerrainWorld terrain) = Create(12, 2, 2);
        CrossingVisualLayout layout = CrossingVisualLayout.Create(map, terrain);

        foreach (BattlefieldCrossingDefinition bridge in map.Crossings.Where(c => c.LogisticsEdgeKey.Contains("bridge", StringComparison.Ordinal)))
        {
            Vector3 along = Vector3.Transform(Vector3.UnitZ, layout.Crossings[bridge.Key].Rotation);
            foreach (float distance in (ReadOnlySpan<float>)[-28, -25, -22, 22, 25, 28])
            {
                Vector3 place = bridge.Position + along * distance;
                Assert.Contains(layout.Approaches, piece => piece.InfrastructureFeature.Kind == InfrastructurePresentationKind.RoadSegment &&
                    Covers(piece.Transform, place));
            }
        }

        static bool Covers(RenderTransform piece, Vector3 place)
        {
            Vector3 local = Vector3.Transform(place - piece.Position, Quaternion.Inverse(piece.Rotation));
            return MathF.Abs(local.X) <= piece.Scale.X / 2 && MathF.Abs(local.Z) <= piece.Scale.Z / 2;
        }
    }

    private static float Ground(MapWater water, float x, float z) => water.Ground.TrySampleHeight(x, z, out float height) ? height : 0;

    private static bool Contains(AxisAlignedBounds box, float x, float z) => x >= box.Minimum.X && x <= box.Maximum.X && z >= box.Minimum.Z && z <= box.Maximum.Z;

    private static (BattlefieldDefinition, TerrainWorld) Create(int side, int rivers, ulong seed)
    {
        ProceduralTerrainRecipe recipe = new GeneratedMapRecipe().WithSize(side, side).WithRivers(rivers).Terrain;
        recipe = recipe with { Generation = recipe.Generation with { Seed = seed } };
        ProceduralStrategicLayout layout = ProceduralStrategicLayoutGenerator.Generate(ProceduralTerrainFactory.Create(recipe).Terrain, recipe.Generation,
            cancellationToken: TestContext.Current.CancellationToken).Layout!;
        return (layout.Definition, layout.Terrain);
    }
}
