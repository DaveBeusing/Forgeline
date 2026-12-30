using System.Numerics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Navigation.Tests;

public sealed class HierarchicalPathfinderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProjectedStartIsNotRepeatedWhenBothEndpointsResolveToOneCell(bool sameCell)
    {
        var world = NavigationWorld.Build(CreateFlatWorld(),
            [new AxisAlignedBounds(new(28, -1, 24), new(29, 2, 25))],
            new NavigationGridSettings { CellSizeMeters = 4 },
            new NavigationSectorSettings { SectorSizeCells = 4 });
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        Vector3 start = new(30, 0, 26);
        Vector3 goal = sameCell ? new(30.5f, 0, 26.5f) : new(30, 0, 27.5f);
        var result = new HierarchicalPathfinder(world).FindPath(start, goal, capabilities, projectBlockedEndpoints: true);
        Assert.True(result.Succeeded);
        var path = Assert.IsType<NavigationPath>(result.Path);
        Assert.Equal(goal, path.RequestedDestination);
        Assert.Equal(world.Grid.GetCellCenter(path.RefinedCells[0]), path.Waypoints[0]);
        if (sameCell) Assert.Single(path.Waypoints);
        else Assert.True(path.Waypoints.Count >= 2);
        for (int index = 1; index < path.Waypoints.Count; index++)
            Assert.NotEqual(path.Waypoints[index - 1], path.Waypoints[index]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CanProjectAnEndpointOutsideABuildingButInsideItsBlockedCell(bool blockedStart)
    {
        NavigationWorld world = NavigationWorld.Build(
            CreateFlatWorld(),
            [new AxisAlignedBounds(new Vector3(28.0f, -1.0f, 24.0f), new Vector3(29.0f, 2.0f, 25.0f))],
            new NavigationGridSettings { CellSizeMeters = 4.0f },
            new NavigationSectorSettings { SectorSizeCells = 4 });
        var pathfinder = new HierarchicalPathfinder(world);
        NavigationCapabilities capabilities = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        Vector3 blocked = new(30.0f, 0.0f, 26.0f);
        Vector3 open = new(4.0f, 0.0f, 4.0f);
        Vector3 start = blockedStart ? blocked : open;
        Vector3 destination = blockedStart ? open : blocked;

        Assert.False(pathfinder.FindPath(start, destination, capabilities).Succeeded);
        NavigationSearchResult projected = pathfinder.FindPath(
            start, destination, capabilities, projectBlockedEndpoints: true);

        Assert.True(projected.Succeeded);
        Assert.NotNull(projected.Path);
        Assert.Equal(destination, projected.Path.RequestedDestination);
        foreach (Vector3 waypoint in projected.Path.Waypoints)
        {
            Assert.True(world.Grid.TryWorldToCell(waypoint, out NavigationCellCoordinate cell));
            Assert.True(world.Grid.IsTraversable(cell, capabilities));
        }
    }

    [Fact]
    public void RefinesMultiSectorRouteThroughChokePoint()
    {
        TerrainWorld terrain = CreateFlatWorld();
        AxisAlignedBounds[] obstacles =
        [
            new AxisAlignedBounds(
                new Vector3(30.0f, -1.0f, 0.0f),
                new Vector3(34.0f, 2.0f, 24.0f)),
            new AxisAlignedBounds(
                new Vector3(30.0f, -1.0f, 40.0f),
                new Vector3(34.0f, 2.0f, 64.0f))
        ];

        NavigationWorld world = NavigationWorld.Build(
            terrain,
            obstacles,
            new NavigationGridSettings
            {
                CellSizeMeters = 4.0f,
                StaticObstacleClearanceMeters = 0.0f
            },
            new NavigationSectorSettings
            {
                SectorSizeCells = 4
            });

        var pathfinder = new HierarchicalPathfinder(world);
        NavigationCapabilities capabilities =
            NavigationCapabilities.For(
                NavigationMovementClass.Tracked);

        NavigationSearchResult result =
            pathfinder.FindPath(
                new Vector3(4.0f, 0.0f, 4.0f),
                new Vector3(60.0f, 0.0f, 60.0f),
                capabilities);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Path);
        Assert.True(result.Path.Sectors.Count > 1);
        Assert.NotEmpty(result.Path.Portals);
        Assert.NotEmpty(result.Path.Waypoints);
        Assert.True(result.Path.Diagnostics.ExpandedHighLevelNodes > 0);
        Assert.True(result.Path.Diagnostics.ExpandedLocalNodes > 0);

        foreach (NavigationCellCoordinate cell in result.Path.RefinedCells)
        {
            Assert.True(
                world.Grid.IsTraversable(cell, capabilities));
        }
    }

    [Fact]
    public void ReusesVersionedHighLevelRoutes()
    {
        NavigationWorld world = NavigationWorld.Build(
            CreateFlatWorld(),
            gridSettings: new NavigationGridSettings
            {
                CellSizeMeters = 4.0f
            },
            sectorSettings: new NavigationSectorSettings
            {
                SectorSizeCells = 4
            });

        var pathfinder = new HierarchicalPathfinder(world);
        NavigationCapabilities capabilities =
            NavigationCapabilities.For(
                NavigationMovementClass.Infantry);

        NavigationSearchResult first =
            pathfinder.FindPath(
                new Vector3(4.0f, 0.0f, 4.0f),
                new Vector3(60.0f, 0.0f, 60.0f),
                capabilities);
        NavigationSearchResult second =
            pathfinder.FindPath(
                new Vector3(6.0f, 0.0f, 6.0f),
                new Vector3(58.0f, 0.0f, 58.0f),
                capabilities);

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.False(first.Path!.Diagnostics.HighLevelCacheHit);
        Assert.True(second.Path!.Diagnostics.HighLevelCacheHit);
        Assert.Equal(1, pathfinder.HighLevelCacheEntryCount);
    }


    [Fact]
    public void ThePathsOfPreparedSearchesDoNotDependOnWhichWorkerIsFirst()
    {
        var world = NavigationWorld.Build(CreateFlatWorld(),
            gridSettings: new NavigationGridSettings { CellSizeMeters = 4 },
            sectorSettings: new NavigationSectorSettings { SectorSizeCells = 4 });
        var pathfinder = new HierarchicalPathfinder(world);
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Infantry);
        NavigationPathPreparation first = pathfinder.Prepare(new(4, 0, 4), new(60, 0, 60), capabilities);
        NavigationPathPreparation second = pathfinder.Prepare(new(6, 0, 6), new(58, 0, 58), capabilities);

        NavigationSearchResult late = pathfinder.FindPath(second);
        NavigationSearchResult early = pathfinder.FindPath(first);

        Assert.False(early.Path!.Diagnostics.HighLevelCacheHit);
        Assert.True(late.Path!.Diagnostics.HighLevelCacheHit);
        Assert.Equal(1, pathfinder.HighLevelCacheEntryCount);
        Assert.Equal(NavigationFailureReason.StartOutsideWorld,
            pathfinder.FindPath(pathfinder.Prepare(new(-900, 0, 4), new(60, 0, 60), capabilities)).FailureReason);
    }

    [Fact]
    public void ConcurrentRequestsShareOneHighLevelCacheEntry()
    {
        NavigationWorld world = NavigationWorld.Build(
            CreateFlatWorld(),
            gridSettings: new NavigationGridSettings
            {
                CellSizeMeters = 4.0f
            },
            sectorSettings: new NavigationSectorSettings
            {
                SectorSizeCells = 4
            });

        var pathfinder = new HierarchicalPathfinder(world);
        NavigationCapabilities capabilities =
            NavigationCapabilities.For(
                NavigationMovementClass.Tracked);
        var results = new NavigationSearchResult[16];

        Parallel.For(
            0,
            results.Length,
            index =>
            {
                results[index] = pathfinder.FindPath(
                    new Vector3(4.0f, 0.0f, 4.0f),
                    new Vector3(60.0f, 0.0f, 60.0f),
                    capabilities);
            });

        Assert.All(results, result => Assert.True(result.Succeeded));
        Assert.Equal(1, pathfinder.HighLevelCacheEntryCount);
        Assert.Equal(1, world.SectorGraphCacheEntryCount);
    }

    [Fact]
    public void ReturnsExplicitFailureWhenDestinationIsSeparated()
    {
        TerrainWorld terrain = CreateFlatWorld();
        var wall = new AxisAlignedBounds(
            new Vector3(28.0f, -1.0f, 0.0f),
            new Vector3(36.0f, 2.0f, 64.0f));

        NavigationWorld world = NavigationWorld.Build(
            terrain,
            [wall],
            new NavigationGridSettings
            {
                CellSizeMeters = 4.0f,
                StaticObstacleClearanceMeters = 0.0f
            },
            new NavigationSectorSettings
            {
                SectorSizeCells = 4
            });

        var pathfinder = new HierarchicalPathfinder(world);

        NavigationSearchResult result =
            pathfinder.FindPath(
                new Vector3(4.0f, 0.0f, 32.0f),
                new Vector3(60.0f, 0.0f, 32.0f),
                NavigationCapabilities.For(
                    NavigationMovementClass.Tracked));

        Assert.False(result.Succeeded);
        Assert.Equal(
            NavigationFailureReason.NoHighLevelRoute,
            result.FailureReason);
    }

    [Theory]
    [InlineData(NavigationMovementClass.Infantry)]
    [InlineData(NavigationMovementClass.Wheeled)]
    [InlineData(NavigationMovementClass.Tracked)]
    public void FindsDetourBeyondBothRefinementCorridors(NavigationMovementClass movementClass)
    {
        var wall = new AxisAlignedBounds(new Vector3(28.1f, -1, 16.1f), new Vector3(28.9f, 2, 39.9f));
        NavigationWorld world = NavigationWorld.Build(CreateFlatWorld(), [wall],
            new NavigationGridSettings { CellSizeMeters = 1, StaticObstacleClearanceMeters = 0 },
            new NavigationSectorSettings { SectorSizeCells = 8 });
        var pathfinder = new HierarchicalPathfinder(world);
        var capabilities = NavigationCapabilities.For(movementClass);
        var first = pathfinder.FindPath(new Vector3(26.5f, 0, 26.5f), new Vector3(29.5f, 0, 26.5f), capabilities);
        var second = pathfinder.FindPath(new Vector3(26.5f, 0, 26.5f), new Vector3(29.5f, 0, 26.5f), capabilities);
        Assert.True(first.Succeeded, first.FailureReason.ToString());
        Assert.Equal(first.Path!.RefinedCells, second.Path!.RefinedCells);
        Assert.Contains(first.Path.RefinedCells, cell => cell.Z < 16 || cell.Z > 39);
        Assert.All(first.Path.RefinedCells, cell => Assert.True(world.Grid.IsTraversable(cell, capabilities)));
    }

    [Fact]
    public void ExhaustedFallbackIsDistinctFromProvenUnreachableAndDoesNotAffectFastPath()
    {
        var wall = new AxisAlignedBounds(new Vector3(28.1f, -1, 16.1f), new Vector3(28.9f, 2, 39.9f));
        NavigationWorld world = NavigationWorld.Build(CreateFlatWorld(), [wall],
            new NavigationGridSettings { CellSizeMeters = 1, StaticObstacleClearanceMeters = 0 },
            new NavigationSectorSettings { SectorSizeCells = 8 });
        var pathfinder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: 1);
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        var exhausted = pathfinder.FindPath(new Vector3(26.5f, 0, 26.5f), new Vector3(29.5f, 0, 26.5f), capabilities);
        Assert.Equal(NavigationFailureReason.SearchBudgetExhausted, exhausted.FailureReason);
        Assert.Null(exhausted.Path);
        Assert.True(pathfinder.FindPath(new Vector3(2.5f, 0, 2.5f), new Vector3(60.5f, 0, 2.5f), capabilities).Succeeded);
    }

    [Fact]
    public void FullBarrierWithinOneCoarseSectorIsProvenUnreachableAfterFallback()
    {
        var wall = new AxisAlignedBounds(new Vector3(28.1f, -1, 0), new Vector3(28.9f, 2, 64));
        NavigationWorld world = NavigationWorld.Build(CreateFlatWorld(), [wall],
            new NavigationGridSettings { CellSizeMeters = 1, StaticObstacleClearanceMeters = 0 },
            new NavigationSectorSettings { SectorSizeCells = 8 });
        var result = new HierarchicalPathfinder(world).FindPath(new Vector3(26.5f, 0, 26.5f),
            new Vector3(29.5f, 0, 26.5f), NavigationCapabilities.For(NavigationMovementClass.Tracked));
        Assert.Equal(NavigationFailureReason.NoLocalRoute, result.FailureReason);
    }

    [Fact]
    public void ARiverThroughSectorsIsCrossedAtItsBridgeWithoutTheGeneralSearch()
    {
        // The water cuts every sector of one column in two, except where the bridge is.
        AxisAlignedBounds[] water = [new(new Vector3(28.1f, -1, 0), new Vector3(28.9f, 2, 53.9f)), new(new Vector3(28.1f, -1, 55.1f), new Vector3(28.9f, 2, 64))];
        NavigationWorld world = NavigationWorld.Build(CreateFlatWorld(), water,
            new NavigationGridSettings { CellSizeMeters = 1, StaticObstacleClearanceMeters = 0 },
            new NavigationSectorSettings { SectorSizeCells = 8, SplitSectors = true });
        var pathfinder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: 1);
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        var over = pathfinder.FindPath(new Vector3(4.5f, 0, 4.5f), new Vector3(60.5f, 0, 4.5f), capabilities);
        Assert.True(over.Succeeded, over.FailureReason.ToString());
        Assert.Contains(over.Path!.RefinedCells, cell => cell.Z == 54);
        // Both banks of one sector are planned apart, although they share it.
        var bank = pathfinder.FindPath(new Vector3(26.5f, 0, 4.5f), new Vector3(30.5f, 0, 4.5f), capabilities);
        Assert.True(bank.Succeeded, bank.FailureReason.ToString());
        Assert.True(pathfinder.FindPath(new Vector3(26.5f, 0, 4.5f), new Vector3(24.5f, 0, 6.5f), capabilities).Path!.Diagnostics.RouteLengthMeters < 5);
    }

    [Fact]
    public void DifferentSectorDetourEscapesTheFalseCoarseCorridor()
    {
        var wall = new AxisAlignedBounds(new Vector3(28.1f, -1, 0), new Vector3(28.9f, 2, 47.9f));
        NavigationWorld world = NavigationWorld.Build(CreateFlatWorld(), [wall],
            new NavigationGridSettings { CellSizeMeters = 1, StaticObstacleClearanceMeters = 0 },
            new NavigationSectorSettings { SectorSizeCells = 8 });
        var result = new HierarchicalPathfinder(world).FindPath(new Vector3(26.5f, 0, 26.5f),
            new Vector3(37.5f, 0, 26.5f), NavigationCapabilities.For(NavigationMovementClass.Tracked));
        Assert.True(result.Succeeded, result.FailureReason.ToString());
        Assert.Contains(result.Path!.RefinedCells, cell => cell.Z >= 48);
    }

    [Theory]
    [InlineData(NavigationMovementClass.Infantry, false)]
    [InlineData(NavigationMovementClass.Wheeled, false)]
    [InlineData(NavigationMovementClass.Tracked, false)]
    [InlineData(NavigationMovementClass.Infantry, true)]
    [InlineData(NavigationMovementClass.Wheeled, true)]
    [InlineData(NavigationMovementClass.Tracked, true)]
    public void SmallSeededMapsAgreeWithReferenceReachability(NavigationMovementClass movementClass, bool splitSectors)
    {
        var capabilities = NavigationCapabilities.For(movementClass);
        for (int seed = 0; seed < 24; seed++)
        {
            var random = new Random(seed);
            var obstacles = new List<AxisAlignedBounds>();
            for (int z = 0; z < 16; z++)
                for (int x = 0; x < 16; x++)
                    if ((x != 0 || z != 0) && (x != 15 || z != 15) && random.NextDouble() < 0.3)
                        obstacles.Add(new AxisAlignedBounds(new Vector3(x * 4 + .1f, -1, z * 4 + .1f),
                            new Vector3(x * 4 + 3.9f, 2, z * 4 + 3.9f)));
            NavigationWorld world = NavigationWorld.Build(CreateFlatWorld(), obstacles,
                new NavigationGridSettings { CellSizeMeters = 4, StaticObstacleClearanceMeters = 0 },
                new NavigationSectorSettings { SectorSizeCells = 4, SplitSectors = splitSectors });
            var start = new NavigationCellCoordinate(0, 0);
            var destination = new NavigationCellCoordinate(15, 15);
            var queue = new Queue<NavigationCellCoordinate>();
            var visited = new HashSet<NavigationCellCoordinate> { start };
            queue.Enqueue(start);
            while (queue.TryDequeue(out var cell))
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var next = new NavigationCellCoordinate(cell.X + dx, cell.Z + dz);
                        if (!world.Grid.IsTraversable(next, capabilities) ||
                            (dx != 0 && dz != 0 &&
                             (!world.Grid.IsTraversable(new(cell.X + dx, cell.Z), capabilities) ||
                              !world.Grid.IsTraversable(new(cell.X, cell.Z + dz), capabilities)))) continue;
                        if (visited.Add(next)) queue.Enqueue(next);
                    }
            // A plan over connected parts of the sectors never needs the general search.
            var result = new HierarchicalPathfinder(world, splitSectors ? 1 : 16_384).FindPath(world.Grid.GetCellCenter(start),
                world.Grid.GetCellCenter(destination), capabilities);
            Assert.Equal(visited.Contains(destination), result.Succeeded);
            if (result.Path is not null)
            {
                for (int i = 1; i < result.Path.RefinedCells.Count; i++)
                {
                    var current = result.Path.RefinedCells[i - 1];
                    var target = result.Path.RefinedCells[i];
                    int dx = Math.Sign(target.X - current.X), dz = Math.Sign(target.Z - current.Z);
                    while (current != target)
                    {
                        var next = new NavigationCellCoordinate(current.X + dx, current.Z + dz);
                        Assert.True(world.Grid.IsTraversable(next, capabilities));
                        if (dx != 0 && dz != 0)
                        {
                            Assert.True(world.Grid.IsTraversable(new(current.X + dx, current.Z), capabilities));
                            Assert.True(world.Grid.IsTraversable(new(current.X, current.Z + dz), capabilities));
                        }
                        current = next;
                    }
                }
            }
        }
    }

    private static TerrainWorld CreateFlatWorld()
    {
        var settings = new WorldGridSettings
        {
            ChunkSizeMeters = 32.0f,
            HeightSamplesPerSide = 9
        };

        var chunks = new List<TerrainChunk>();

        for (int z = 0; z < 2; z++)
        {
            for (int x = 0; x < 2; x++)
            {
                int count =
                    settings.HeightSamplesPerSide *
                    settings.HeightSamplesPerSide;

                chunks.Add(
                    new TerrainChunk(
                        new ChunkCoordinate(x, z),
                        new TerrainHeightfield(
                            settings.HeightSamplesPerSide,
                            settings.ChunkSizeMeters,
                            new float[count])));
            }
        }

        return new TerrainWorld(settings, chunks);
    }
}
