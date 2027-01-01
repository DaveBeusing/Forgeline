using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RoadVisualNetworkTests
{
    private const float Cell = 16;

    [Fact]
    public void AStaircaseBecomesOneStraightDiagonal()
    {
        var network = RoadVisualNetwork.Create(Links(Stairs(12, xFirst: true)));

        Vector2[] road = Assert.Single(network.Lines);
        Assert.Equal(Vector2.Zero, road[0]);
        Assert.Equal(new Vector2(12 * Cell), road[^1]);
        // Half a cell at each end leads onto the diagonal.
        Assert.InRange(road.Length, 2, 4);
        Assert.InRange(Turn(network.Roads[0]), 0, 30);
    }

    [Fact]
    public void TwoStaircasesAlongTheSameDiagonalBecomeOneRoad()
    {
        var links = Links(Stairs(8, xFirst: true)).Concat(Links(Stairs(8, xFirst: false))).ToArray();
        var expected = RoadVisualNetwork.Create(links);

        Assert.Single(expected.Lines);
        var reversed = RoadVisualNetwork.Create(links.Reverse().Select(l => (l.End, l.Start)));
        Assert.Equal(expected.Roads[0], reversed.Roads[0]);
    }

    [Fact]
    public void RoadsStillMeetAtJunctionsAndLoopsStayClosed()
    {
        Vector2[] through = [.. Enumerable.Range(0, 9).Select(x => new Vector2(x * Cell, 0))];
        Vector2[] side = [.. Enumerable.Range(0, 5).Select(z => new Vector2(4 * Cell, z * Cell))];
        var junction = RoadVisualNetwork.Create(Links(through).Concat(Links(side)));
        Assert.Equal(3, junction.Roads.Count);
        Assert.All(junction.Roads, road => Assert.Contains(new Vector2(4 * Cell, 0), new[] { road[0], road[^1] }));

        Vector2[] ring = [new(0, 0), new(16, 0), new(32, 0), new(32, 16), new(32, 32), new(16, 32), new(0, 32), new(0, 16), new(0, 0)];
        Vector2[] loop = Assert.Single(RoadVisualNetwork.Create(Links(ring)).Roads);
        Assert.Equal(loop[0], loop[^1]);
    }

    [Fact]
    public void AuthoredRoadsAreUnchanged()
    {
        Assert.Null(RoadVisualNetwork.Create(CentralDivideBattlefield.Create()));
        Assert.Null(RoadVisualNetwork.Create(SplitBasinBattlefield.Create()));
    }

    [Theory]
    [InlineData(17, 12)]
    [InlineData(4, 16)]
    [InlineData(5, 12)]
    public void GeneratedRoadsAreSmoothCloseToTheirLinksAndOnWornGround(ulong seed, int chunks)
    {
        var recipe = new GeneratedMapRecipe();
        recipe = recipe with
        {
            Terrain = recipe.Terrain with
            {
                Generation = recipe.Terrain.Generation with { Seed = seed, WidthInChunks = chunks, HeightInChunks = chunks }
            }
        };
        var package = GeneratedMapCompiler.Compile(recipe, new string('a', 64), TestContext.Current.CancellationToken);
        BattlefieldDefinition map = package.Definition;
        var terrain = package.CreateTerrain();
        var network = Assert.IsType<RoadVisualNetwork>(RoadVisualNetwork.Create(map));
        var nodes = map.RoadNodes.ToDictionary(n => n.Key, n => new Vector2(n.Position.X, n.Position.Z));
        var links = map.RoadEdges.Select(e => (Start: nodes[e.SourceNodeKey], End: nodes[e.DestinationNodeKey])).ToArray();
        var pieces = network.Roads.SelectMany(Links).ToArray();
        foreach (Vector2 point in network.Roads.SelectMany(r => r))
            Assert.InRange(links.Min(l => RoadVisualNetwork.DistanceToSegment(point, l.Start, l.End)), 0, RoadVisualNetwork.LargestShiftMeters);
        // The outer corner of a removed double stair lies one cell diagonal (17 m) from the remaining diagonal road.
        foreach (Vector2 node in nodes.Values)
            Assert.InRange(pieces.Min(p => RoadVisualNetwork.DistanceToSegment(node, p.Start, p.End)), 0, Cell * 1.4f);

        var layout = CrossingVisualLayout.Create(map, terrain);
        Assert.InRange(layout.Roads.Count(piece => piece.InfrastructureFeature.Kind == InfrastructurePresentationKind.RoadSegment), 1, map.RoadEdges.Count);
        // Two shoulders each, and the corners and cuts where roads meet.
        Assert.InRange(layout.Roads.Count, 1, map.RoadEdges.Count * 4);
        Assert.All(map.RoadEdges, edge => Assert.True(layout.IsReplacedRoad(edge.Key)));
        Assert.All(map.RoadNodes, node => Assert.True(layout.IsReplacedRoad(node.Key + ".surface")));

        // Every chunk keeps its four-material limit, which the profile checks here.
        var environment = TerrainVisualProfileResolver.CreateEnvironment(terrain, recipe.Terrain.Generation);
        var plain = TerrainVisualProfileResolver.Resolve(map.TerrainVisual, terrain, environment);
        var worn = TerrainVisualProfileResolver.Resolve(map.TerrainVisual, terrain, environment, TerrainInfrastructureMask.ForGeneratedMap(map));
        Assert.True(Dirt(worn) > Dirt(plain) + .15f);

        float Dirt(TerrainPresentationProfile profile)
        {
            Span<float> weights = stackalloc float[8];
            float total = 0;
            foreach (var (start, end) in pieces)
            {
                Vector2 middle = (start + end) * .5f;
                Assert.True(terrain.TrySampleHeight(middle.X, middle.Y, out float height));
                profile.CalculateMaterialWeights(new(middle.X, height, middle.Y), Vector3.UnitY, weights);
                total += weights[(int)TerrainMaterialSlot.Dirt];
            }
            return total / pieces.Length;
        }
    }

    private static Vector2[] Stairs(int steps, bool xFirst)
    {
        var points = new List<Vector2> { Vector2.Zero };
        for (int i = 0; i < steps; i++)
        {
            points.Add(points[^1] + (xFirst ? new Vector2(Cell, 0) : new Vector2(0, Cell)));
            points.Add(new((i + 1) * Cell));
        }
        return [.. points];
    }

    private static IEnumerable<(Vector2 Start, Vector2 End)> Links(Vector2[] points) => points.Zip(points.Skip(1));

    private static float Turn(Vector2[] road)
    {
        float largest = 0;
        for (int i = 1; i < road.Length - 1; i++)
        {
            float cosine = Vector2.Dot(Vector2.Normalize(road[i] - road[i - 1]), Vector2.Normalize(road[i + 1] - road[i]));
            largest = Math.Max(largest, MathF.Acos(Math.Clamp(cosine, -1, 1)) * 180 / MathF.PI);
        }
        return largest;
    }
}
