using System.Numerics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Navigation.Tests;

public sealed class VehicleRoutingKernelTests
{
    [Theory]
    [InlineData(43.3f, true)]
    [InlineData(48, true)]
    [InlineData(38, false)]
    public void StoppedVehicleBesideAWallCanDepartButAnEmbeddedStartCannot(float startX, bool found)
    {
        var terrain = new TerrainWorld(new WorldGridSettings { ChunkSizeMeters = 64, HeightSamplesPerSide = 17 },
            [new TerrainChunk(new ChunkCoordinate(0, 0), new TerrainHeightfield(17, 64, new float[289]))]);
        var world = NavigationWorld.Build(terrain,
            [new AxisAlignedBounds(new(20, -1, 20), new(40, 2, 40))],
            new NavigationGridSettings { CellSizeMeters = 8 },
            new NavigationSectorSettings { SectorSizeCells = 4 });
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        var snapshot = new NavigationWorldSnapshot(world, world.GetSectorGraph(capabilities), capabilities,
            terrain, 0, 1, NavigationModuleAvailability.NotConnected, [], []);
        Vector3 destination = new(52, 0, 52);
        var request = new NavigationSearchSpecification(1, new(new(startX, 0, 28), Quaternion.Identity), destination,
            NavigationTargetSemantics.Transit, new(16, .5f, null, MathF.PI), capabilities,
            new(new(1.6f, 1.2f, 3.2f), .25f, 6, 4, 4, 2), snapshot.Revision, snapshot.KnowledgeScope,
            10_000, 2 * 1024 * 1024, 16);

        using var session = new VehicleRoutingKernel().CreateSession(snapshot, request);
        NavigationSearchAdvance result = session.Advance(request.MaximumWork);

        Assert.Equal(found, result.Status == NavigationSearchStatus.Found);
        if (!found) return;
        Assert.NotNull(result.Route);
        Assert.Equal(destination, result.Route.ResolvedDestination);
    }
}
