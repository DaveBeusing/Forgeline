using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class RoadAccessTests
{
    private static readonly PlayerId Owner = new(1);

    /// <summary>A long wall at z = 120 parts the building from the road that is closest as the crow flies.</summary>
    [Theory]
    [InlineData(true, "reached")]
    [InlineData(false, "closest")]
    public void ABuildingOfARealPlaceUsesTheRoadThatATruckReachesFirst(bool realPlace, string expected)
    {
        var field = new Field(realPlace);
        EntityId building = field.Build(new(128, 0, 100), Owner);
        field.Simulation.AdvanceOneTick();
        Assert.Equal(field.Roads[expected], field.Network.GetEdges().Single().Destination);
        Assert.Equal(field.Node(building), field.Network.GetEdges().Single().Source);
    }

    [Fact]
    public void OnlyNearBuildingsOfOneSideSupplyEachOtherWithoutARoad()
    {
        var field = new Field(realPlace: true);
        EntityId first = field.Build(new(60, 0, 60), Owner), second = field.Build(new(140, 0, 60), Owner);
        field.Build(new(100, 0, 60), new(2));
        // Behind the wall, 60 m away but a drive of more than 200 m.
        EntityId behind = field.Build(new(128, 0, 150), Owner);
        field.Simulation.AdvanceOneTick();

        LogisticsRouteSearchResult direct = field.Network.FindRoute(field.Node(first), field.Node(second));
        LogisticsEdge[] between = [.. field.Network.GetEdges().Where(edge => !field.Roads.ContainsValue(edge.Destination))];
        Assert.Single(direct.Route!.Segments);
        Assert.Equal(3, between.Length);
        Assert.All(between, edge => Assert.True(edge.DistanceMeters <= RoadAccessSystem.DirectDistanceMeters));
        Assert.True(between.Single(edge => Connects(edge, second, behind)).DistanceMeters > 200);

        field.Network.RemoveNode(field.Node(second));
        field.Simulation.Entities.DestroyEntity(second);
        field.Simulation.AdvanceOneTick();
        Assert.Single(field.Network.GetEdges(), edge => !field.Roads.ContainsValue(edge.Destination));

        bool Connects(LogisticsEdge edge, EntityId a, EntityId b) =>
            edge.Source == field.Node(a) && edge.Destination == field.Node(b) || edge.Source == field.Node(b) && edge.Destination == field.Node(a);
    }

    private sealed class Field
    {
        internal SimulationCoordinator Simulation { get; } = new(ticksPerSecond: 20);
        internal LogisticsNetwork Network { get; } = new();
        internal Dictionary<string, LogisticsNodeId> Roads { get; } = [];

        internal Field(bool realPlace)
        {
            var terrain = new TerrainWorld(new WorldGridSettings { ChunkSizeMeters = 256, HeightSamplesPerSide = 65 },
                [new TerrainChunk(new ChunkCoordinate(0, 0), new TerrainHeightfield(65, 256, new float[65 * 65]))]);
            NavigationWorld world = NavigationWorld.Build(terrain, [new AxisAlignedBounds(new(40, -1, 116), new(256, 4, 124))],
                new NavigationGridSettings { CellSizeMeters = 8 }, new NavigationSectorSettings { SectorSizeCells = 4 });
            Road("closest", new(128, 0, 140));
            Road("reached", new(200, 0, 60));
            Simulation.RegisterSystem(new RoadAccessSystem(Network, Roads, streets: realPlace ? world : null));
        }

        internal EntityId Build(Vector3 position, PlayerId owner)
        {
            EntityId building = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(building, new CompletedBuilding(BuildingIds.StorageDepot, owner, SimulationTick.Zero));
            Network.AddNode(building, position, LogisticsNodeKind.StorageDepot, LogisticsNodeCapabilities.Storage);
            return building;
        }

        internal LogisticsNodeId Node(EntityId building) => Network.TryGetNodeForEntity(building, out LogisticsNodeId node) ? node : default;

        private void Road(string key, Vector3 position) =>
            Roads[key] = Network.AddNode(Simulation.Entities.CreateEntity(), position, LogisticsNodeKind.LogisticsHub, LogisticsNodeCapabilities.Distribution);
    }
}
