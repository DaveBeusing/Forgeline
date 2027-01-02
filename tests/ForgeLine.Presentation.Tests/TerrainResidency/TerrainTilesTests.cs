using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.TerrainResidency.TerrainTestWorlds;

namespace ForgeLine.Presentation.Tests.TerrainResidency;

public sealed class TerrainTilesTests
{
    [Fact]
    public void EveryLevelKeepsTheHeightsOfTheRules()
    {
        TerrainWorld world = Create(5, 3, Hills, -2, 4);
        var tiles = new TerrainTiles(world, TerrainPresentationProfile.CreateCentralDivide());
        TerrainFineTile[] fine = [.. Enumerable.Range(0, tiles.ChunkCount).Select(tiles.BuildFine)];
        TerrainCoarseTile[][] coarse = tiles.BuildCoarse(fine, new Vector3[TerrainPresentationProfile.MaterialSlotCount]);
        Assert.Equal(3, coarse.Length);
        Assert.Equal([3 * 2, 2, 1], coarse.Select(level => level.Length));
        float step = tiles.HeightRange / 65535;
        Assert.InRange(step, 0, .005f);
        for (int level = 0; level <= tiles.CoarseLevels; level++)
        for (int z = 0; z < tiles.TilesZ(level); z++)
        for (int x = 0; x < tiles.TilesX(level); x++)
        {
            byte[] surface = level == 0 ? fine[z * tiles.ChunksX + x].Surface : coarse[level - 1][z * tiles.TilesX(level) + x].Surface;
            Assert.Equal(TerrainTiles.Points * TerrainTiles.Points * 4, surface.Length);
            for (int row = 0; row < TerrainTiles.Points; row += 4)
            for (int column = 0; column < TerrainTiles.Points; column += 4)
            {
                Vector2 place = tiles.Origin + new Vector2(x * 64 + column, z * 64 + row) * (tiles.CellMeters * (1 << level));
                Vector2 last = tiles.Origin + tiles.Size;
                // Ground beyond the border repeats it.
                place = Vector2.Min(place, last - new Vector2(.001f));
                Assert.True(world.TrySampleHeight(place.X, place.Y, out float height));
                float stored = tiles.LowestHeight + TerrainTexels.ReadHeight(surface.AsSpan((row * TerrainTiles.Points + column) * 4)) * tiles.HeightRange;
                Assert.InRange(MathF.Abs(stored - height), 0, step + .002f);
            }
        }
    }

    [Theory]
    [InlineData(2)] [InlineData(33)] [InlineData(65)]
    public void MapsWithOtherSampleCountsAreConverted(int samples)
    {
        TerrainWorld world = Create(2, 1, static (x, z) => x * .05f + z * .02f, samples: samples);
        var tiles = new TerrainTiles(world, new([]), new(-10, 500));
        Assert.Equal((-10f, 510f), (tiles.LowestHeight, tiles.HeightRange));
        for (int z = 0; z <= 64; z += 8)
        for (int x = 0; x <= 128; x += 8) Assert.Equal(x * 4 * .05f + z * 4 * .02f, tiles.Height(x, z), .001f);
        Assert.Equal(tiles.Height(128, 64), tiles.Height(500, 500));
    }

    [Fact]
    public void BlocksKnowTheirLowestAndHighestGround()
    {
        TerrainWorld world = Create(3, 2, Hills);
        TerrainHeightBlocks blocks = new TerrainTiles(world, new([])).Blocks;
        Assert.True(blocks.TryGet(blocks.Top, 0, 0, out Vector2 whole));
        Assert.Equal(new(world.WorldBounds.Minimum.Y, world.WorldBounds.Maximum.Y), whole);
        Assert.False(blocks.TryGet(0, 12, 0, out _)); // beyond the border
        Assert.True(blocks.TryGet(1, 0, 0, out Vector2 range));
        for (float z = 0; z <= 128; z += 3)
        for (float x = 0; x <= 128; x += 3)
        {
            world.TrySampleHeight(x, z, out float height);
            Assert.InRange(height, range.X - .001f, range.Y + .001f);
        }
    }

    [Fact]
    public void AMapWithAGapIsRejected()
    {
        TerrainWorld world = Create(3, 2);
        var sparse = new TerrainWorld(world.Settings, world.Chunks.Where(chunk => chunk.Coordinate != new ChunkCoordinate(1, 1)));
        Assert.Throws<ArgumentException>(() => new TerrainTiles(sparse, new([])));
    }

    [Fact]
    public void WorkedGroundSurvivesItsTexels()
    {
        Span<byte> pixel = stackalloc byte[4];
        foreach (TerrainWork work in new TerrainWork[] { TerrainWork.None, new(new(.6f, -.7f), -.8f), new(new(-.99f, .05f), 0), new(Vector2.Zero, .7f) { Brightness = 1.4f },
            new(Vector2.Zero, 0) { Haze = .4f, Brightness = .8f }, new(Vector2.Zero, 0) { Haze = 1 } })
        {
            TerrainTexels.Work(pixel, work);
            TerrainWork read = TerrainTexels.ReadWork(pixel);
            Assert.InRange(Vector2.Distance(work.Rows, read.Rows), 0, .02f);
            Assert.Equal(work.Wet, read.Wet, .005f);
            Assert.Equal(work.Haze, read.Haze, .005f);
            Assert.Equal(work.Brightness, read.Brightness, .005f);
        }
        TerrainTexels.Work(pixel, TerrainWork.None);
        Assert.Equal(TerrainWork.None, TerrainTexels.ReadWork(pixel));
    }

    [Fact]
    public void GroundFromFarAwayHasTheMeanColorOfItsMaterials()
    {
        var materials = new Vector3[TerrainPresentationProfile.MaterialSlotCount];
        for (int slot = 0; slot < materials.Length; slot++) materials[slot] = new Vector3(slot + 1, slot + 2, slot + 3) * .03f;
        TerrainMaterialSlot[] palette = [TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Rock, TerrainMaterialSlot.Gravel, TerrainMaterialSlot.Concrete];
        Vector4 color = TerrainTexels.DistantColor(palette, [128, 127, 0, 0], TerrainWork.None, materials);
        Vector3 expected = (materials[(int)palette[0]] * 128 + materials[(int)palette[1]] * 127) / 255;
        Assert.InRange(Vector3.Distance(expected, color.AsVector3()), 0, .0001f);
        Assert.Equal(1, color.W, .0001f);
        // Wet ground is darker, and a dark field stays a dark field.
        Assert.True(TerrainTexels.DistantColor(palette, [255, 0, 0, 0], new(Vector2.Zero, 1), materials).Length() < TerrainTexels.DistantColor(palette, [255, 0, 0, 0], TerrainWork.None, materials).Length());
    }

    // The colors come from an independent decoder.
    [Theory]
    [InlineData("09319DB29E260614407A73FA6D028AC1", 140, 136, 54)]
    [InlineData("49F5591C37F31F225B4F445054F6F309", 165, 132, 0)]
    [InlineData("32E683E6BFB459D03C083ACA8A254D29", 127, 202, 104)]
    [InlineData("725D1B804037733E7F8410FF922C6B03", 116, 0, 249)]
    [InlineData("2C0E91AEEF4BD82B1DDECA1F80277670", 57, 189, 132)]
    [InlineData("040F660F017932E265617C73F921D7DB", 103, 118, 125)]
    [InlineData("7815D4E52D9A8E77FD90CDB52A37444A", 10, 208, 126)]
    [InlineData("18F3C0930FBF879EB3DD53D8B27FBD1F", 121, 249, 217)]
    [InlineData("D02FB5E80CC4BD173CCC6A6825146039", 116, 81, 106)]
    [InlineData("B07BD51962483E6D05B43F0EC42ACC0A", 138, 166, 64)]
    [InlineData("6095CF8BDAF4439E6B33EB471FE011AC", 173, 94, 155)]
    [InlineData("E05BC5FF2960074F5D589D11436CF139", 130, 224, 157)]
    [InlineData("407F08AF435CB40640817D24BB7FDD54", 252, 240, 16)]
    [InlineData("407F47024FF6CD3BDB39592D4E254DE2", 189, 98, 180)]
    [InlineData("801C23467238FAD7165AA58CF3F5A29A", 97, 227, 251)]
    [InlineData("803E7F29B8848C59D9812DFC845482BA", 196, 104, 65)]
    public void CompressedTexturesGiveTheirMeanColor(string block, int red, int green, int blue)
    {
        Assert.InRange(Vector3.Distance(new(red, green, blue), TextureMeanColor.FirstPixel(Convert.FromHexString(block))), 0, .9f);
    }

    [Fact]
    public void MeanColorsAreLinear()
    {
        var texture = new RuntimeTextureData(1, 1, RuntimeTextureFormat.Rgba8Unorm, RuntimeTextureColorSpace.Srgb, RuntimeTextureUsage.BaseColor, [new(1, 1, 4, [188, 0, 255, 255])]);
        Assert.InRange(Vector3.Distance(new(.503f, 0, 1), TextureMeanColor.Of(texture)), 0, .002f);
    }

    [Fact]
    public void SlopesKeepTheirMeanBetweenTwoSteps()
    {
        Span<byte> pixel = stackalloc byte[4];
        TerrainTexels.Surface(pixel, 0, Vector3.UnitY, 5, 9);
        Assert.Equal((128, 128), (pixel[2], pixel[3]));
        Vector3 normal = Vector3.Normalize(new(.1f, 1, -.2f));
        Vector2 sum = Vector2.Zero;
        var codes = new HashSet<byte>();
        for (int z = 100; z < 108; z++)
        for (int x = 300; x < 308; x++)
        {
            TerrainTexels.Surface(pixel, 0, normal, x, z);
            codes.Add(pixel[2]);
            sum += new Vector2(Read(pixel[2]), Read(pixel[3])) / 64;
        }
        // One step is .005 here, and one code alone would be off by up to half of it.
        Assert.Equal(2, codes.Count);
        Assert.InRange(MathF.Abs(sum.X - normal.X), 0, .0006f);
        Assert.InRange(MathF.Abs(sum.Y - normal.Z), 0, .0006f);

        static float Read(byte code) => (code - 128) / 127f is var root ? root * MathF.Abs(root) : 0;
    }

    [Fact]
    public void TilesShareTheGroundAtTheirBorders()
    {
        var tiles = new TerrainTiles(Create(3, 2, Hills), TerrainPresentationProfile.CreateCentralDivide());
        byte[] west = tiles.BuildFine(0).Surface, east = tiles.BuildFine(1).Surface, north = tiles.BuildFine(3).Surface;
        const int points = TerrainTiles.Points, last = points - 1;
        for (int i = 0; i < points; i++)
        {
            Assert.Equal(west.AsSpan((i * points + last) * 4, 4), east.AsSpan(i * points * 4, 4));
            Assert.Equal(west.AsSpan((last * points + i) * 4, 4), north.AsSpan(i * 4, 4));
        }
    }
}
