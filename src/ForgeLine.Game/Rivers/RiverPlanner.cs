using System.Numerics;
using ForgeLine.Core;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The rivers or the sea of one map with the ground, blockers and crossings that belong to them.</summary>
internal sealed record RiverPlan(MapRiver[] Rivers, TerrainWorld Terrain, AxisAlignedBounds[] Blockers, RiverCrossing[] Crossings)
{
    internal MapCoast? Coast { get; init; }
}

/// <summary>A place where a road crosses. The road enters and leaves it in the middle of a navigation cell.</summary>
internal readonly record struct RiverCrossing(int River, int Row, float X, float Z, bool Bridge)
{
    internal float HalfPassage => Bridge ? 40 : 72;
}

/// <summary>
/// Lays rivers from the north to the south border along low ground. The map looks the same after half a turn around its
/// middle, so both sides have equal ways to the crossings.
/// </summary>
internal static class RiverPlanner
{
    internal const int Cell = 16;
    /// <summary>From the middle of a crossing to the road nodes on its banks.</summary>
    internal const float HalfCrossing = 56;
    /// <summary>Dry ground of a gorge beside the water, which nobody can enter.</summary>
    internal const float BankMeters = 20;
    internal const float Inset = 1;
    private const float Width = 56, Depth = 3.2f, BridgeWidth = 30, BridgeDepth = .3f, FordWidth = 48, FordDepth = .4f;
    private const float SmallestRelief = 26, LargestSink = 12;
    private const float LakeWidth = 120, LakeDepth = 4;
    private const float RowStep = 64, ColumnStep = 32, FlatHalfWidth = 64;
    // Meanders stay straight this far from a crossing, so that roads meet the water at a right angle.
    private const float Straight = 128;
    private const ulong Stream = 0x52495645;

    internal static RiverPlan Create(TerrainWorld terrain, WorldGenerationRandom random, int count, int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 2);
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z;
        ulong Draw(int slot) => random.At(WorldGenerationDomain.Geography, new(slot, count), (ulong)attempt, Stream);
        float Unit(int slot) => (Draw(slot) >> 40) / (float)(1 << 24);

        // A ford in the middle and a bridge on each flank.
        float north = Snap(height * (.20f + .06f * Unit(0)));
        float[] rows = [north, height * .5f + Cell / 2, height - north];
        float[] line = Trace(terrain, count == 1 ? width * .5f : Snap(width * .4f) - Cell / 2, width * .07f, rows, count == 1,
            slot => Unit(slot + 16));
        var points = Points(line, rows, height, Unit(1) < .5f ? 0 : 1);
        MapRiver[] rivers = count == 1 ? [new("river.0", points)] :
            [new("river.0", points), new("river.1", [.. points.Reverse().Select(p => p with { X = width - p.X, Z = height - p.Z })])];

        var crossings = new List<RiverCrossing>();
        for (int river = 0; river < rivers.Length; river++)
            for (int row = 0; row < rows.Length; row++)
            {
                float z = river == 0 ? rows[row] : height - rows[rows.Length - 1 - row];
                crossings.Add(new(river, row, MathF.Round(rivers[river].At(z).X / Cell) * Cell, z, row != 1));
            }
        foreach (var river in rivers) terrain = Carve(terrain, river);
        return new(rivers, terrain, [.. rivers.SelectMany((river, index) => Blockers(river, height, [.. crossings.Where(c => c.River == index)]))], [.. crossings]);

        static float Snap(float value) => MathF.Floor(value / Cell) * Cell + Cell / 2;
    }

    /// <summary>The cheapest way over low ground. One river turns around the middle of the map, so only half of it is searched.</summary>
    private static float[] Trace(TerrainWorld terrain, float center, float reach, float[] crossings, bool symmetric, Func<int, float> draw)
    {
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z;
        int side = (int)(reach / ColumnStep), columns = side * 2 + 1, all = (int)(height / RowStep) + 1, rows = symmetric ? all / 2 + 1 : all;
        float X(int column) => center + (column - side) * ColumnStep;
        var cost = new float[rows, columns];
        var from = new int[rows, columns];
        for (int row = 0; row < rows; row++)
        {
            float z = row * RowStep;
            // Bends that differ with every try, about one per 600 m.
            float bend = z / 600, share = bend - MathF.Floor(bend);
            share = share * share * (3 - 2 * share);
            float wish = float.Lerp(draw((int)bend), draw((int)bend + 1), share) * 2 - 1;
            bool straight = row > 0 && crossings.Any(crossing => MathF.Min(MathF.Abs(z - crossing), MathF.Abs(z - RowStep - crossing)) < Straight);
            for (int column = 0; column < columns; column++)
            {
                float offset = (column - side) / (float)side;
                float local = (Height(X(column), z) + Height(width - X(column), height - z)) * .5f + 6 * (offset - wish) * (offset - wish);
                int best = column;
                if (row > 0)
                    for (int before = Math.Max(0, column - 1); before <= Math.Min(columns - 1, column + 1); before++)
                        if (before == column || !straight)
                            if (cost[row - 1, before] + MathF.Abs(before - column) * .4f < cost[row - 1, best] + MathF.Abs(best - column) * .4f) best = before;
                cost[row, column] = local + (row == 0 ? 0 : cost[row - 1, best] + MathF.Abs(best - column) * .4f);
                from[row, column] = best;
            }
        }
        int end = side;
        if (!symmetric)
            for (int column = 0; column < columns; column++)
                if (cost[rows - 1, column] < cost[rows - 1, end]) end = column;
        var line = new float[all];
        for (int row = rows - 1; row >= 0; end = from[row, end], row--) line[row] = X(end);
        if (symmetric)
            for (int row = rows; row < all; row++) line[row] = width - line[all - 1 - row];
        return line;

        float Height(float x, float z) => HeightAt(terrain, x, z);
    }

    private static RiverPoint[] Points(float[] line, float[] crossings, float height, int lake)
    {
        var points = new SortedDictionary<float, RiverPoint>();
        for (int row = 0; row < line.Length; row++)
        {
            float z = row * RowStep;
            if (crossings.All(crossing => MathF.Abs(z - crossing) >= Straight)) points[z] = new(line[row], z, Width, Depth);
        }
        for (int i = 0; i < crossings.Length; i++)
        {
            float x = MathF.Round(line[(int)MathF.Round(crossings[i] / RowStep)] / Cell) * Cell, half = i == 1 ? 72 : 40;
            var (width, depth) = i == 1 ? (FordWidth, FordDepth) : (BridgeWidth, BridgeDepth);
            foreach (int side in (ReadOnlySpan<int>)[-1, 1])
            {
                points[crossings[i] + side * (half + 50)] = new(x, crossings[i] + side * (half + 50), Width, Depth);
                points[crossings[i] + side * (half + 4)] = new(x, crossings[i] + side * (half + 4), width, depth);
            }
        }
        // Two quiet reaches widen to a lake, on every second map.
        if (lake == 1)
            foreach (float middle in (ReadOnlySpan<float>)[crossings[0] * .45f, height - crossings[0] * .45f])
                foreach (float z in points.Keys.Where(z => MathF.Abs(z - middle) < 100).ToArray())
                    points[z] = points[z] with { WidthMeters = LakeWidth, DepthMeters = LakeDepth };
        return [.. points.Values];
    }

    /// <summary>
    /// Lowers the hills and raises the hollows along the river, so that it falls evenly from one border to the other
    /// between gentle slopes. Beside a crossing the ground is level.
    /// </summary>
    private static TerrainWorld Carve(TerrainWorld terrain, MapRiver river)
    {
        float height = terrain.WorldBounds.Maximum.Z;
        const float step = 16;
        var floor = new double[(int)(height / step) + 1];
        for (int i = 0; i < floor.Length; i++) floor[i] = HeightAt(terrain, river.At(i * step).X, i * step);
        // Water runs toward the end that is lower on average.
        bool reversed = floor.Take(floor.Length / 2).Sum() < floor.Skip(floor.Length - floor.Length / 2).Sum();
        if (reversed) Array.Reverse(floor);
        MakeFalling(floor);
        if (reversed) Array.Reverse(floor);
        floor = Smooth(Smooth(floor, 12), 12);
        // In flat country the valley lies deeper, so that its sides are worth holding.
        double sink = Math.Clamp(floor.Min() - (Highest(terrain) - SmallestRelief), 0, LargestSink);
        for (int i = 0; i < floor.Length; i++) floor[i] -= sink;
        var chunks = new List<TerrainChunk>(terrain.Chunks.Count);
        foreach (TerrainChunk chunk in terrain.Chunks)
        {
            TerrainHeightfield source = chunk.Heightfield;
            int side = source.SamplesPerSide;
            float[]? heights = null;
            for (int z = 0; z < side; z++)
            {
                float worldZ = chunk.Bounds.Minimum.Z + z * source.SampleSpacing, row = worldZ / step;
                int index = Math.Min((int)row, floor.Length - 2);
                float level = (float)(floor[index] + (floor[index + 1] - floor[index]) * (row - index));
                float middle = river.At(worldZ).X, flat = MathF.Max(FlatHalfWidth, river.At(worldZ).WidthMeters / 2 + BankMeters + 8);
                float natural = HeightAt(terrain, middle, worldZ);
                // The higher the step between river and country, the wider the valley.
                float valley = Math.Clamp(MathF.Abs(natural - level) * 18, 96, 288);
                for (int x = 0; x < side; x++)
                {
                    float across = MathF.Abs(chunk.Bounds.Minimum.X + x * source.SampleSpacing - middle);
                    if (across >= flat + valley) continue;
                    if (heights is null)
                    {
                        heights = new float[side * side];
                        for (int i = 0; i < heights.Length; i++) heights[i] = source.GetHeight(i % side, i / side);
                    }
                    float share = Math.Clamp((across - flat) / valley, 0, 1);
                    share = share * share * (3 - 2 * share);
                    heights[z * side + x] = float.Lerp(level, heights[z * side + x], share);
                }
            }
            chunks.Add(heights is null ? chunk : new(chunk.Coordinate, new(side, source.ChunkSizeMeters, heights)));
        }
        return new(terrain.Settings, chunks);
    }

    private static float Highest(TerrainWorld terrain)
    {
        float highest = float.NegativeInfinity;
        for (float z = 32; z < terrain.WorldBounds.Maximum.Z; z += 64)
            for (float x = 32; x < terrain.WorldBounds.Maximum.X; x += 64) highest = MathF.Max(highest, HeightAt(terrain, x, z));
        return highest;
    }

    /// <summary>The falling line with the smallest squared distance: neighbours that rise share their average.</summary>
    private static void MakeFalling(double[] values)
    {
        var pools = new Stack<(double Sum, int Count)>();
        foreach (double value in values)
        {
            var pool = (Sum: value, Count: 1);
            while (pools.TryPeek(out var before) && before.Sum / before.Count < pool.Sum / pool.Count)
            {
                pools.Pop();
                pool = (pool.Sum + before.Sum, pool.Count + before.Count);
            }
            pools.Push(pool);
        }
        int end = values.Length;
        while (pools.TryPop(out var pool))
            for (int i = 0; i < pool.Count; i++) values[--end] = pool.Sum / pool.Count;
    }

    private static double[] Smooth(double[] values, int reach)
    {
        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            for (int k = -reach; k <= reach; k++) result[i] += values[Math.Clamp(i + k, 0, values.Length - 1)];
            result[i] /= reach * 2 + 1;
        }
        return result;
    }

    /// <summary>One box per line of navigation cells; equal neighbours are joined.</summary>
    private static List<AxisAlignedBounds> Blockers(MapRiver river, float height, RiverCrossing[] crossings)
    {
        var result = new List<AxisAlignedBounds>();
        for (float z = 0; z < height; z += Cell)
        {
            if (crossings.Any(c => MathF.Abs(z + Cell / 2 - c.Z) < c.HalfPassage)) continue;
            float minimum = float.MaxValue, maximum = float.MinValue;
            for (int i = 0; i <= 4; i++)
            {
                RiverPoint point = river.At(z + i * Cell / 4f);
                float half = MathF.Max(point.WidthMeters, Width) / 2 + BankMeters;
                minimum = MathF.Min(minimum, point.X - half); maximum = MathF.Max(maximum, point.X + half);
            }
            minimum = MathF.Floor(minimum / Cell) * Cell; maximum = MathF.Ceiling(maximum / Cell) * Cell;
            if (result.Count > 0 && result[^1] is var last && last.Minimum.X == minimum && last.Maximum.X == maximum && last.Maximum.Z == z)
                result[^1] = new(last.Minimum, last.Maximum with { Z = z + Cell });
            else result.Add(new(new(minimum, -64, z), new(maximum, 128, z + Cell)));
        }
        // Obstacles keep half a meter of clearance. Without this the cells on the banks and beside a bridge were closed too.
        for (int i = 0; i < result.Count; i++)
        {
            var (minimum, maximum) = (result[i].Minimum, result[i].Maximum);
            bool after = crossings.Any(c => c.Z + c.HalfPassage == minimum.Z), before = crossings.Any(c => c.Z - c.HalfPassage == maximum.Z);
            result[i] = new(minimum + new Vector3(Inset, 0, after ? Inset : 0), maximum - new Vector3(Inset, 0, before ? Inset : 0));
        }
        return result;
    }

    internal static float HeightAt(TerrainWorld terrain, float x, float z)
    {
        // The far border itself belongs to no chunk.
        AxisAlignedBounds map = terrain.WorldBounds;
        return terrain.TrySampleHeight(Math.Clamp(x, map.Minimum.X, map.Maximum.X - .01f), Math.Clamp(z, map.Minimum.Z, map.Maximum.Z - .01f), out float height)
            ? height : throw new InvalidOperationException("A river lies outside of the terrain.");
    }
}
