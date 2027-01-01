using System.Numerics;
using ForgeLine.Navigation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Navigation.Tests;

public sealed class NavigationSharedGroundTests
{
    [Fact]
    public void AGridAfterANewBuildingEqualsOneBuiltFromTheStart()
    {
        AxisAlignedBounds building = new(new(20, 0, 20), new(40, 5, 30));
        TerrainWorld terrain = Hills();
        NavigationGrid open = NavigationGridBuilder.Build(terrain);
        NavigationGrid built = NavigationGridBuilder.Build(terrain, [building]);
        NavigationGrid fresh = NavigationGridBuilder.Build(Hills(), [building]);
        NavigationGrid coarse = NavigationGridBuilder.Build(terrain, [building], new NavigationGridSettings { CellSizeMeters = 16 });

        int blocked = 0;
        for (int index = 0; index < built.CellCount; index++)
        {
            NavigationCellCoordinate cell = built.GetCoordinate(index);
            Assert.Equal(fresh.GetCell(cell), built.GetCell(cell));
            Assert.False(open.GetCell(cell).StaticBlocked);
            Assert.Equal(open.GetCell(cell) with { StaticBlocked = built.GetCell(cell).StaticBlocked }, built.GetCell(cell));
            if (built.GetCell(cell).StaticBlocked) blocked++;
        }

        Assert.True(blocked > 0);
        Assert.Equal(built.CellCount / 4, coarse.CellCount);
    }

    [Fact]
    public void ANarrowBankClosesACellOnlyIfItsSteepestSpotCounts()
    {
        var heights = new float[17 * 17];
        // A step of 3 m between the samples at 24 m and 28 m. It lies in one half of the cell from 24 m to 32 m.
        for (int sample = 0; sample < heights.Length; sample++) heights[sample] = sample % 17 >= 7 ? 3 : 0;
        var terrain = new TerrainWorld(new() { ChunkSizeMeters = 64, HeightSamplesPerSide = 17 }, [new TerrainChunk(new(0, 0), new TerrainHeightfield(17, 64, heights))]);
        NavigationCapabilities truck = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        NavigationGrid middle = NavigationGridBuilder.Build(terrain, settings: new() { CellSizeMeters = 8 });
        NavigationGrid steepest = NavigationGridBuilder.Build(terrain, settings: new() { CellSizeMeters = 8, SteepestSpotCounts = true });

        Assert.Equal(36.87f, steepest.GetCell(new(3, 2)).SlopeDegrees, .01f);
        Assert.False(steepest.IsTraversable(new(3, 2), truck));
        Assert.True(steepest.GetCell(new(3, 2)).SlopeDegrees > middle.GetCell(new(3, 2)).SlopeDegrees);
        for (int x = 0; x < 8; x++) if (x != 3) Assert.True(steepest.IsTraversable(new(x, 2), truck));
    }

    private static TerrainWorld Hills()
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 64, HeightSamplesPerSide = 9 };
        var chunks = new List<TerrainChunk>();
        for (int z = 0; z < 2; z++)
        for (int x = 0; x < 2; x++)
        {
            var heights = new float[81];
            for (int sample = 0; sample < 81; sample++)
                heights[sample] = 6 * MathF.Sin((x * 8 + sample % 9) * .7f) * MathF.Cos((z * 8 + sample / 9) * .4f);
            chunks.Add(new TerrainChunk(new ChunkCoordinate(x, z), new TerrainHeightfield(9, 64, heights)));
        }

        return new TerrainWorld(settings, chunks);
    }
}
