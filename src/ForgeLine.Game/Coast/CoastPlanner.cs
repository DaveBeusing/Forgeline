using System.Numerics;
using ForgeLine.Core;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Lays a sea along the north or the south border, with a bay in the middle that both sides reach equally fast.</summary>
internal static class CoastPlanner
{
    /// <summary>Maps from this width on have an island.</summary>
    internal const float SmallestWidthWithIsland = 4_096;
    /// <summary>Vehicles can drive through water up to this depth.</summary>
    internal const float FordableMeters = .6f;
    private const int Cell = 16;
    private const float SideReach = .13f, BayReach = .27f, HarbourHalfWidth = 80, LevelBelowCountry = 2;
    private const ulong Stream = 0x434f415354;

    internal static RiverPlan Create(TerrainWorld terrain, WorldGenerationRandom random, int attempt)
    {
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z, half = width / 2;
        float Unit(int slot, int place, int turn) => (random.At(WorldGenerationDomain.Geography, new(slot, place), (ulong)turn, Stream) >> 40) / (float)(1 << 24);
        // The border stays the same for every try.
        bool south = Unit(0, 0, 0) >= .5f;

        float Place(int slot, float share) => MathF.Round(half * (share + (width < SmallestWidthWithIsland ? .02f : .06f) * (Unit(1, slot, attempt) - .5f)) / MapCoast.StepMeters) * MapCoast.StepMeters;
        float beach = Math.Clamp(half * .1f, 96, 220), near = Place(0, .36f), middle = Place(1, .58f), far = Place(2, .81f);
        CoastStretch[] stretches =
        [
            new(CoastShore.Beach, 0, beach), new(CoastShore.Harbour, near - HarbourHalfWidth, near + HarbourHalfWidth),
            new(CoastShore.Beach, middle - beach, middle + beach), new(CoastShore.Harbour, far - HarbourHalfWidth, far + HarbourHalfWidth)
        ];

        float side = height * (SideReach + .03f * (Unit(1, 3, attempt) - .5f)), bay = height * (BayReach + .03f * (Unit(1, 4, attempt) - .5f));
        float wide = Math.Clamp(height * .012f, 16, 56);
        var reach = new float[(int)(half + MapCoast.BeyondMeters) / MapCoast.StepMeters + 1];
        for (int i = 0; i < reach.Length; i++)
        {
            float away = i * MapCoast.StepMeters;
            reach[i] = float.Lerp(bay, side, MapCoast.Smooth(half * .12f, half * .9f, away)) + Wave(2, away / 420) * wide + Wave(3, away / 130) * wide * .35f;
        }
        // Harbours need a straight shore.
        float[] natural = [.. reach];
        foreach (CoastStretch stretch in stretches)
        {
            if (stretch.Shore != CoastShore.Harbour) continue;
            float level = natural[(int)((stretch.FromMeters + stretch.ToMeters) / 2 / MapCoast.StepMeters)];
            for (int i = 0; i < reach.Length; i++)
            {
                float outside = MathF.Max(stretch.FromMeters - 16 - i * MapCoast.StepMeters, i * MapCoast.StepMeters - stretch.ToMeters - 16);
                reach[i] = float.Lerp(level, reach[i], MapCoast.Smooth(0, 80, outside));
            }
        }

        var coast = new MapCoast("sea", width, height, south, Level(terrain, reach, south), reach, stretches, width >= SmallestWidthWithIsland ? Island() : null);
        TerrainWorld ground = Carve(terrain, coast);
        return new([], ground, Blockers(ground, coast), []) { Coast = coast };

        float Wave(int slot, float at)
        {
            int cell = (int)at;
            return float.Lerp(Unit(slot, cell, attempt), Unit(slot, cell + 1, attempt), MapCoast.Smooth(0, 1, at - cell)) * 2 - 1;
        }

        CoastIsland Island()
        {
            const int steps = 32;
            // Room for a yard, and at least as much water on every side as a large ship needs to turn.
            float radius = Math.Clamp(bay * .2f, 190, 330);
            var edge = new float[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                // Round at both ends, where the two halves meet.
                float turn = 2 * MapCoast.Smooth(0, steps, i), across = 1 - (turn - 1) * (turn - 1);
                // A little longer from west to east.
                edge[i] = radius * (.86f + .3f * across + .2f * (Wave(4, turn * 2.5f) * .5f));
            }
            return new(bay * .47f, edge);
        }
    }

    /// <summary>The sea lies below nearly all of the country, so that no valley lies deeper than the sea.</summary>
    private static float Level(TerrainWorld terrain, float[] reach, bool south)
    {
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z;
        var heights = new List<float>();
        for (float x = 32; x < width; x += 64)
            for (float z = reach[(int)(MathF.Abs(x - width / 2) / MapCoast.StepMeters)]; z < height; z += 64)
                heights.Add(RiverPlanner.HeightAt(terrain, x, south ? height - z : z));
        heights.Sort();
        return heights[heights.Count / 50] - LevelBelowCountry;
    }

    private static TerrainWorld Carve(TerrainWorld terrain, MapCoast coast)
    {
        var chunks = new List<TerrainChunk>(terrain.Chunks.Count);
        float deepest = coast.ReachMeters.Max() + 640;
        foreach (TerrainChunk chunk in terrain.Chunks)
        {
            if ((coast.South ? coast.HeightMeters - chunk.Bounds.Maximum.Z : chunk.Bounds.Minimum.Z) > deepest) { chunks.Add(chunk); continue; }
            TerrainHeightfield source = chunk.Heightfield;
            int side = source.SamplesPerSide;
            var heights = new float[side * side];
            for (int z = 0; z < side; z++)
                for (int x = 0; x < side; x++)
                    heights[z * side + x] = coast.Height(chunk.Bounds.Minimum.X + x * source.SampleSpacing, chunk.Bounds.Minimum.Z + z * source.SampleSpacing, source.GetHeight(x, z));
            chunks.Add(new(chunk.Coordinate, new(side, source.ChunkSizeMeters, heights)));
        }
        return new(terrain.Settings, chunks);
    }

    /// <summary>Every navigation cell with deep water and every steep bank. Equal rows are joined.</summary>
    private static AxisAlignedBounds[] Blockers(TerrainWorld ground, MapCoast coast)
    {
        int columns = (int)coast.WidthMeters / Cell, rows = (int)coast.HeightMeters / Cell;
        var result = new List<AxisAlignedBounds>();
        var open = new Dictionary<(int From, int To), int>();
        for (int row = 0; row <= rows; row++)
        {
            var now = new HashSet<(int, int)>();
            for (int from = 0; row < rows && from < columns; from++)
            {
                if (!IsBlocked(from, row)) continue;
                int to = from + 1;
                while (to < columns && IsBlocked(to, row)) to++;
                now.Add((from, to));
                from = to;
            }
            foreach (((int from, int to), int top) in open.Where(run => !now.Contains(run.Key)).OrderBy(static run => run.Key).ToArray())
            {
                result.Add(new(new(from * Cell + RiverPlanner.Inset, -64, top * Cell + RiverPlanner.Inset), new(to * Cell - RiverPlanner.Inset, 128, row * Cell - RiverPlanner.Inset)));
                open.Remove((from, to));
            }
            foreach ((int, int) run in now) open.TryAdd(run, row);
        }
        return [.. result];

        bool IsBlocked(int column, int row)
        {
            float middleX = (column + .5f) * Cell, middleZ = (row + .5f) * Cell;
            float inland = coast.Inland(middleX, middleZ);
            if (inland > 2 * Cell) return false;
            if (inland < -2 * Cell) return true;
            for (int part = 0; part < 4; part++)
            {
                float x = middleX + (part % 2 - .5f) * Cell / 2, z = middleZ + (part / 2 - .5f) * Cell / 2;
                if (coast.LevelMeters - RiverPlanner.HeightAt(ground, x, z) > FordableMeters) return true;
            }
            return inland is > -Cell and < Cell && coast.BankShare(middleX, middleZ) > .5f;
        }
    }
}
