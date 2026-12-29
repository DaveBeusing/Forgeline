using System.Numerics;
using ForgeLine.Core;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.World.Tests;

public sealed class SpatialGridIndexAreaTests
{
    [Fact]
    public void AreaQueriesFindExactlyWhatAFullSearchFinds()
    {
        var random = new Random(610);
        var index = new SpatialGridIndex();
        var entries = new Dictionary<EntityId, SpatialEntry>();
        var buffer = new SpatialQueryBuffer();
        for (int round = 0; round < 1500; round++)
        {
            for (int change = 0; change < 3; change++)
            {
                var entity = new EntityId((uint)random.Next(1, 300), 1);
                if (random.Next(4) == 0) Assert.Equal(entries.Remove(entity), index.Remove(entity));
                else
                {
                    // Small vehicles, wide buildings and long walls, on both sides of the origin.
                    var center = new Vector3(random.Next(-400, 400), random.Next(5), random.Next(-400, 400));
                    var half = new Vector3(random.Next(1, 60), 2, random.Next(1, 25));
                    var entry = new SpatialEntry(entity, new AxisAlignedBounds(center - half, center + half), new((ulong)random.Next(3), 1));
                    index.Upsert(entry);
                    entries[entity] = entry;
                }
            }

            var filter = random.Next(3) == 0 ? new SpatialQueryFilter(Faction: 1) : default;
            var from = new Vector3(random.Next(-450, 450), 0, random.Next(-450, 450));
            float radius = random.Next(250);
            index.QueryRadius(from, radius, buffer, filter);
            Check(entry => Distance(from, entry.Bounds) <= radius * radius);

            var area = new AxisAlignedBounds(from, from + new Vector3(random.Next(300), 10, random.Next(300)));
            index.QueryAabb(area, buffer, filter);
            Check(entry => entry.Bounds.Minimum.X <= area.Maximum.X && entry.Bounds.Maximum.X >= area.Minimum.X &&
                entry.Bounds.Minimum.Y <= area.Maximum.Y && entry.Bounds.Maximum.Y >= area.Minimum.Y &&
                entry.Bounds.Minimum.Z <= area.Maximum.Z && entry.Bounds.Maximum.Z >= area.Minimum.Z);

            void Check(Func<SpatialEntry, bool> isInside)
            {
                EntityId[] expected = [.. entries.Values.Where(entry => filter.Matches(entry) && isInside(entry)).Select(entry => entry.Entity).Order()];
                Assert.Equal(expected.Length, buffer.Count);
                buffer.SortStable();
                Assert.Equal(expected, buffer.Results.ToArray());
            }
        }

        foreach (EntityId entity in entries.Keys) index.Remove(entity);
        Assert.Equal((0, 0), (index.Count, index.OccupiedCellCount));
    }

    private static float Distance(Vector3 point, AxisAlignedBounds bounds)
    {
        float x = point.X - Math.Clamp(point.X, bounds.Minimum.X, bounds.Maximum.X);
        float z = point.Z - Math.Clamp(point.Z, bounds.Minimum.Z, bounds.Maximum.Z);
        return x * x + z * z;
    }
}
