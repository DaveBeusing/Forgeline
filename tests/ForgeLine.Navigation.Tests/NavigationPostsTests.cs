using System.Numerics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Navigation.Tests;

public sealed class NavigationPostsTests
{
    private static readonly NavigationCapabilities Tracked = NavigationCapabilities.For(NavigationMovementClass.Tracked);

    [Theory]
    [InlineData(16f, 128f)]
    [InlineData(16f, 120f)]
    [InlineData(8f, 128f)]
    public void AWideGapStaysOpenAndTheWayKeepsItsDistance(float cellSize, float line)
    {
        // Posts every 8 m across the whole map, with one gap of 16 m around z = 128.
        AxisAlignedBounds[] posts = Row(line, z => z is < 120 or > 136 || z == 120 || z == 136);
        NavigationSearchResult result = Find(cellSize, posts, new(40, 0, 60), new(216, 0, 200));

        Assert.True(result.Succeeded, result.FailureReason.ToString());
        Vector3 previous = new(40, 0, 60);
        bool crossed = false;
        foreach (Vector3 point in result.Path!.Waypoints)
        {
            foreach (AxisAlignedBounds post in posts)
                Assert.True(Distance(post.Center, previous, point) >= 4.5f, $"{previous} to {point} passes {post.Center}.");
            crossed |= previous.X < line && point.X >= line;
            previous = point;
        }
        Assert.True(crossed);
    }

    [Theory]
    [InlineData(4f)]
    [InlineData(8f)]
    [InlineData(16f)]
    [InlineData(32f)]
    public void ARowWithoutAWideGapIsClosed(float cellSize)
    {
        NavigationSearchResult result = Find(cellSize, Row(128, _ => true, step: 4), new(40, 0, 60), new(216, 0, 200));
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void ATankDoesNotFitBetweenFeetThatStandEightMetersApart() =>
        Assert.False(Find(16, Row(128, _ => true), new(40, 0, 60), new(216, 0, 200)).Succeeded);

    [Fact]
    public void WithoutPostsTheGridIsUnchanged()
    {
        TerrainWorld terrain = Terrain();
        var settings = new NavigationGridSettings { CellSizeMeters = 16 };
        NavigationGrid plain = NavigationGridBuilder.Build(terrain, settings: settings);
        NavigationGrid empty = NavigationGridBuilder.Build(terrain, settings: settings, posts: []);
        for (int index = 0; index < plain.CellCount; index++)
        {
            NavigationCellCoordinate cell = plain.GetCoordinate(index);
            Assert.Equal(plain.GetCell(cell), empty.GetCell(cell));
            Assert.Equal(plain.GetCellCenter(cell), empty.GetCellCenter(cell));
        }
    }

    [Fact]
    public void SmallCellsStillBlockTheCellOfAPost()
    {
        NavigationGrid grid = NavigationGridBuilder.Build(Terrain(), settings: new NavigationGridSettings { CellSizeMeters = 4 },
            posts: [Post(130, 130)]);
        Assert.True(grid.TryWorldToCell(new(130, 0, 130), out NavigationCellCoordinate cell));
        Assert.False(grid.IsTraversable(cell, Tracked));
        Assert.Single(grid.StaticObstacles);
        Assert.Empty(grid.Posts);
    }

    private static NavigationSearchResult Find(float cellSize, AxisAlignedBounds[] posts, Vector3 start, Vector3 end) =>
        new HierarchicalPathfinder(NavigationWorld.Build(Terrain(), gridSettings: new NavigationGridSettings { CellSizeMeters = cellSize },
            sectorSettings: new NavigationSectorSettings { SectorSizeCells = 4 }, posts: posts)).FindPath(start, end, Tracked);

    private static float Distance(Vector3 post, Vector3 from, Vector3 to)
    {
        Vector2 start = new(from.X, from.Z), way = new Vector2(to.X, to.Z) - start, position = new(post.X, post.Z);
        float along = Math.Clamp(Vector2.Dot(position - start, way) / way.LengthSquared(), 0, 1);
        return Vector2.Distance(position, start + way * along);
    }

    private static AxisAlignedBounds[] Row(float x, Func<int, bool> stands, int step = 8) =>
        Enumerable.Range(0, 256 / step + 1).Select(index => index * step).Where(stands)
            .Select(z => Post(x, Math.Clamp(z, .5f, 255.5f))).ToArray();

    private static AxisAlignedBounds Post(float x, float z) => new(new(x - .4f, 0, z - .4f), new(x + .4f, 5, z + .4f));

    private static TerrainWorld Terrain() => new(new WorldGridSettings { ChunkSizeMeters = 256, HeightSamplesPerSide = 9 },
        [new TerrainChunk(new ChunkCoordinate(0, 0), new TerrainHeightfield(9, 256, new float[81]))]);
}
