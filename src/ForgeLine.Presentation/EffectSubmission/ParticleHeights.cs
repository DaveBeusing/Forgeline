using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>The heights of a map in one regular grid, so that particles can land on it. The ground does not change during a match.</summary>
internal sealed class ParticleHeights
{
    /// <summary>Points along the longer side at most. Larger maps keep every second one.</summary>
    internal const int MaximumPoints = 2049;
    private readonly ushort[] _heights;

    internal ParticleHeights(TerrainWorld world)
    {
        float chunkMeters = world.Settings.ChunkSizeMeters;
        int minX = world.Chunks.Min(static chunk => chunk.Coordinate.X), minZ = world.Chunks.Min(static chunk => chunk.Coordinate.Z);
        int chunksX = world.Chunks.Max(static chunk => chunk.Coordinate.X) - minX + 1, chunksZ = world.Chunks.Max(static chunk => chunk.Coordinate.Z) - minZ + 1;
        int cells = 64;
        while (cells > 1 && Math.Max(chunksX, chunksZ) * cells + 1 > MaximumPoints) cells /= 2;
        (PointsX, PointsZ, CellMeters) = (chunksX * cells + 1, chunksZ * cells + 1, chunkMeters / cells);
        Origin = new Vector2(minX, minZ) * chunkMeters;
        Lowest = world.WorldBounds.Minimum.Y;
        Step = MathF.Max(world.WorldBounds.Maximum.Y - Lowest, .001f) / ushort.MaxValue;
        // Two heights share a word of the buffer.
        _heights = new ushort[checked(PointsX * PointsZ + 1) & ~1];
        TerrainChunk[] chunks = [.. world.Chunks];
        Parallel.For(0, chunks.Length, index =>
        {
            TerrainChunk chunk = chunks[index];
            int left = (chunk.Coordinate.X - minX) * cells, back = (chunk.Coordinate.Z - minZ) * cells;
            // The shared points belong to the neighbor with the higher coordinates.
            int lastX = chunk.Coordinate.X - minX == chunksX - 1 ? cells : cells - 1, lastZ = chunk.Coordinate.Z - minZ == chunksZ - 1 ? cells : cells - 1;
            for (int z = 0; z <= lastZ; z++)
            for (int x = 0; x <= lastX; x++)
                _heights[(back + z) * PointsX + left + x] = (ushort)Math.Clamp(MathF.Round(
                    (chunk.Heightfield.SampleHeight(x * CellMeters, z * CellMeters) - Lowest) / Step), 0, ushort.MaxValue);
        });
    }

    internal int PointsX { get; }
    internal int PointsZ { get; }
    internal float CellMeters { get; }
    internal Vector2 Origin { get; }
    internal float Lowest { get; }
    /// <summary>Meters for each step of a stored height.</summary>
    internal float Step { get; }
    internal ReadOnlySpan<ushort> Content => _heights;

    /// <summary>Direction of the ground in xyz and its height in w. Places beyond the map repeat its border.</summary>
    internal Vector4 Sample(float x, float z)
    {
        float gridX = Math.Clamp((x - Origin.X) / CellMeters, 0, PointsX - 1), gridZ = Math.Clamp((z - Origin.Y) / CellMeters, 0, PointsZ - 1);
        int left = Math.Min((int)gridX, PointsX - 2), back = Math.Min((int)gridZ, PointsZ - 2);
        (gridX, gridZ) = (gridX - left, gridZ - back);
        float a = Height(left, back), b = Height(left + 1, back), c = Height(left, back + 1), d = Height(left + 1, back + 1);
        float near = a + (b - a) * gridX, far = c + (d - c) * gridX;
        float slopeX = (b - a + (d - c - b + a) * gridZ) / CellMeters, slopeZ = (far - near) / CellMeters;
        return new(Vector3.Normalize(new(-slopeX, 1, -slopeZ)), near + (far - near) * gridZ);
    }

    private float Height(int x, int z) => Lowest + _heights[z * PointsX + x] * Step;
}
