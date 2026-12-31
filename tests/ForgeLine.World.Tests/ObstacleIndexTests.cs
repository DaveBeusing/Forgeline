using System.Numerics;
using Xunit;

namespace ForgeLine.World.Tests;

public sealed class ObstacleIndexTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(300, -2000)]
    [InlineData(2000, 0)]
    public void ItFindsEveryBoxThatTouchesAnArea(int count, int origin)
    {
        var random = new Random(count);
        AxisAlignedBounds[] boxes = [.. Enumerable.Range(0, count).Select(_ =>
        {
            Vector3 low = new(origin + random.Next(1000), 0, origin + random.Next(1000));
            // A few long walls reach over many squares.
            return new AxisAlignedBounds(low, low + new Vector3(random.Next(20) == 0 ? 200 : random.Next(1, 30), 10, random.Next(1, 30)));
        })];
        var index = new ObstacleIndex(boxes);
        for (int question = 0; question < 200; question++)
        {
            float left = origin + random.Next(-200, 1200), bottom = origin + random.Next(-200, 1200), right = left + random.Next(120), top = bottom + random.Next(120);
            var found = new SortedSet<int>();
            foreach (int box in index.Near(left, bottom, right, top)) if (Touches(boxes[box])) found.Add(box);
            Assert.Equal(Enumerable.Range(0, count).Where(box => Touches(boxes[box])), found);

            bool Touches(in AxisAlignedBounds box) => box.Minimum.X <= right && box.Maximum.X >= left && box.Minimum.Z <= top && box.Maximum.Z >= bottom;
        }
    }

    [Fact]
    public void AnEmptyMapHasNothingNearby()
    {
        foreach (int box in new ObstacleIndex([]).Near(-10, -10, 10, 10)) Assert.Fail($"Box {box} does not exist.");
    }
}
