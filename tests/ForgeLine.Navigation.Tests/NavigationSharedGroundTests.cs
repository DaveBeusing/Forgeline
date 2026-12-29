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
