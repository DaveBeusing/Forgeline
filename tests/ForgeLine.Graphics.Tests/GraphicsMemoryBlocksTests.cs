using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class GraphicsMemoryBlocksTests
{
    private const ulong Kilobyte = 1024, Megabyte = 1024 * 1024;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TenThousandRandomChangesNeverOverlapAndKeepTheBlocksFull(int seed)
    {
        var random = new Random(seed);
        var held = new HashSet<int>();
        var blocks = new GraphicsMemoryBlocks(D3D12MemoryPool.BlockBytes, index => Assert.True(held.Add(index)), index => Assert.True(held.Remove(index)));
        var places = new List<GraphicsMemoryBlocks.Place>();
        ulong expected = 0;
        double leastUse = 1;
        // Grows to about 300 MB and then keeps loading and unloading.
        for (int change = 0; change < 10_000; change++)
        {
            if (places.Count == 0 || expected < (285 + (ulong)random.Next(30)) * Megabyte)
            {
                bool small = random.Next(5) == 0;
                ulong alignment = small ? 4 * Kilobyte : 64 * Kilobyte;
                ulong bytes = small ? alignment * (ulong)random.Next(1, 16)
                    : Math.Max(alignment, (ulong)(D3D12MemoryPool.LargestPlacedBytes * Math.Pow(2, -4 * random.NextDouble())) / alignment * alignment);
                GraphicsMemoryBlocks.Place place = blocks.Take(bytes, alignment);
                Assert.Equal(0UL, place.Offset % alignment);
                Assert.True(place.Offset + place.Bytes <= blocks.BlockBytes);
                Assert.DoesNotContain(places, other => other.Block == place.Block && other.Offset < place.Offset + place.Bytes && place.Offset < other.Offset + other.Bytes);
                places.Add(place);
                expected += bytes;
            }
            else
            {
                int index = random.Next(places.Count);
                blocks.Return(places[index]);
                expected -= places[index].Bytes;
                places.RemoveAt(index);
            }
            Assert.Equal(expected, blocks.UsedBytes);
            Assert.Equal(held.Count, blocks.BlockCount);
            if (change > 5_000) leastUse = Math.Min(leastUse, (double)blocks.UsedBytes / blocks.TotalBytes);
        }
        Assert.True(leastUse >= .85, $"Only {leastUse:P1} of the blocks were used.");

        foreach (GraphicsMemoryBlocks.Place place in places) blocks.Return(place);
        Assert.Equal(0UL, blocks.UsedBytes);
        Assert.Equal(1, blocks.BlockCount);
        blocks.Clear();
        Assert.Empty(held);
    }

    [Fact]
    public void GapsJoinAgainAndTheSmallestFittingOneIsTaken()
    {
        var blocks = new GraphicsMemoryBlocks(16 * Kilobyte, _ => { }, _ => { });
        GraphicsMemoryBlocks.Place[] places = [.. Enumerable.Range(0, 4).Select(_ => blocks.Take(4 * Kilobyte, 4 * Kilobyte))];
        Assert.All(places, place => Assert.False(place.UsedBefore));
        blocks.Return(places[0]);
        blocks.Return(places[2]);
        blocks.Return(places[1]);
        Assert.Equal(12 * Kilobyte, blocks.TotalBytes - blocks.UsedBytes);
        GraphicsMemoryBlocks.Place large = blocks.Take(12 * Kilobyte, 4 * Kilobyte);
        Assert.Equal((0, 0UL, true), (large.Block, large.Offset, large.UsedBefore));

        Assert.Equal(1, blocks.Take(8 * Kilobyte, 4 * Kilobyte).Block);
        blocks.Return(places[3]);
        Assert.Equal((0, 12 * Kilobyte), (blocks.Take(4 * Kilobyte, 4 * Kilobyte) is var tight ? tight.Block : -1, tight.Offset));
    }

    [Fact]
    public void WrongSizesAndASecondReturnAreRefused()
    {
        var blocks = new GraphicsMemoryBlocks(16 * Kilobyte, _ => { }, _ => { });
        Assert.Throws<ArgumentOutOfRangeException>(() => blocks.Take(0, 4 * Kilobyte));
        Assert.Throws<ArgumentOutOfRangeException>(() => blocks.Take(20 * Kilobyte, 4 * Kilobyte));
        Assert.Throws<ArgumentException>(() => blocks.Take(5 * Kilobyte, 4 * Kilobyte));
        GraphicsMemoryBlocks.Place place = blocks.Take(4 * Kilobyte, 4 * Kilobyte);
        blocks.Return(place);
        Assert.Throws<InvalidOperationException>(() => blocks.Return(place));
        Assert.Equal(0UL, blocks.UsedBytes);
    }

    [Fact]
    public void ABlockThatCannotBeCreatedLeavesNothingBehind()
    {
        bool fail = true;
        var blocks = new GraphicsMemoryBlocks(16 * Kilobyte, _ => { if (fail) throw new InvalidOperationException("No memory."); }, _ => { });
        Assert.Throws<InvalidOperationException>(() => blocks.Take(4 * Kilobyte, 4 * Kilobyte));
        Assert.Equal((0, 0UL), (blocks.BlockCount, blocks.UsedBytes));
        fail = false;
        Assert.Equal(0, blocks.Take(4 * Kilobyte, 4 * Kilobyte).Block);
    }
}
