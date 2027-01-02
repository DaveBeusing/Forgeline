using System.Buffers.Binary;
using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation.TerrainResidency;

/// <summary>What the graphics card gets for one terrain chunk at full detail.</summary>
/// <param name="Surface">Height and direction of the ground, see <see cref="TerrainTexels.Surface"/>.</param>
/// <param name="Work">Rows of a field and wetness, see <see cref="TerrainTexels.Work"/>. Null for ground without either.</param>
internal sealed record TerrainFineTile(byte[] Surface, TerrainChunkSplatData Splat, byte[]? Work);

/// <summary>A square of the map with less detail: its ground and its color as it looks from far away.</summary>
internal readonly record struct TerrainCoarseTile(byte[] Surface, byte[] Color);

/// <summary>
/// The ground of a map in squares of 64 x 64 cells. The finest squares are the chunks of the map. Each coarser level
/// joins 2 x 2 squares and keeps every second point, until one square holds the whole map. A point has the same height in
/// every level, so levels can meet without a gap.
/// </summary>
internal sealed class TerrainTiles
{
    /// <summary>Cells along the side of a tile. It has one point more, which it shares with its neighbor.</summary>
    internal const int Cells = 64, Points = Cells + 1;
    internal const int WorkPoints = TerrainChunkSplatData.ControlSamplesPerSide;
    /// <summary>Ground that lies lower than its surroundings at this distance is wet.</summary>
    private const float WetReachMeters = 56;

    private readonly TerrainChunk[] _chunks;
    private readonly float[] _heights;
    private readonly int _pointsX, _pointsZ;
    private readonly TerrainPresentationProfile _profile;
    private readonly bool _detailed;
    private readonly TerrainSplatBorders _borders;

    /// <param name="heights">Lowest and highest ground that shares the scale of the heights, or nothing.</param>
    /// <param name="detailed">False if the ground is drawn without rows and wetness.</param>
    internal TerrainTiles(TerrainWorld world, TerrainPresentationProfile profile, Vector2? heights = null, bool detailed = true)
    {
        (_profile, _detailed) = (profile, detailed);
        ChunkMeters = world.Settings.ChunkSizeMeters;
        int minX = world.Chunks.Min(static c => c.Coordinate.X), minZ = world.Chunks.Min(static c => c.Coordinate.Z);
        ChunksX = world.Chunks.Max(static c => c.Coordinate.X) - minX + 1;
        ChunksZ = world.Chunks.Max(static c => c.Coordinate.Z) - minZ + 1;
        if ((long)ChunksX * ChunksZ > 4096) throw new ArgumentOutOfRangeException(nameof(world), "A terrain world may span at most 4,096 chunks.");
        if (world.Chunks.Count != ChunksX * ChunksZ) throw new ArgumentException("A terrain world needs a chunk everywhere between its borders.", nameof(world));
        Origin = new Vector2(minX, minZ) * ChunkMeters;
        CellMeters = ChunkMeters / Cells;
        (_pointsX, _pointsZ) = (ChunksX * Cells + 1, ChunksZ * Cells + 1);
        _chunks = new TerrainChunk[ChunksX * ChunksZ];
        foreach (TerrainChunk chunk in world.Chunks) _chunks[(chunk.Coordinate.Z - minZ) * ChunksX + chunk.Coordinate.X - minX] = chunk;
        LowestHeight = MathF.Min(world.WorldBounds.Minimum.Y, heights?.X ?? float.PositiveInfinity);
        HeightRange = MathF.Max(MathF.Max(world.WorldBounds.Maximum.Y, heights?.Y ?? float.NegativeInfinity) - LowestHeight, .001f);
        CoarseLevels = Math.Max(1, BitOperations.Log2((uint)Math.Max(ChunksX, ChunksZ) * 2 - 1));
        _heights = new float[checked(_pointsX * _pointsZ)];
        Parallel.For(0, _chunks.Length, CopyHeights);
        Blocks = new(this);
        const int step = Cells / (WorkPoints - 1);
        _borders = new(profile, _chunks, (chunk, x, z) => Normal((chunk.Coordinate.X - minX) * Cells + x * step, (chunk.Coordinate.Z - minZ) * Cells + z * step, 1));
    }

    /// <summary>The corner of the map with the lowest coordinates.</summary>
    internal Vector2 Origin { get; }
    internal Vector2 Size => new Vector2(ChunksX, ChunksZ) * ChunkMeters;
    internal int ChunksX { get; }
    internal int ChunksZ { get; }
    internal float ChunkMeters { get; }
    /// <summary>Distance between two points of the finest level.</summary>
    internal float CellMeters { get; }
    /// <summary>Levels above the chunks. The last one is a single tile.</summary>
    internal int CoarseLevels { get; }
    internal float LowestHeight { get; }
    internal float HeightRange { get; }
    internal TerrainHeightBlocks Blocks { get; }
    internal int ChunkCount => _chunks.Length;
    internal TerrainChunk Chunk(int index) => _chunks[index];

    internal int TilesX(int level) => ChunksX + (1 << level) - 1 >> level;
    internal int TilesZ(int level) => ChunksZ + (1 << level) - 1 >> level;

    /// <summary>Height at a point of the finest grid. Points beyond the map repeat its border.</summary>
    internal float Height(int x, int z) => _heights[Math.Clamp(z, 0, _pointsZ - 1) * _pointsX + Math.Clamp(x, 0, _pointsX - 1)];

    /// <summary>
    /// Whether a road can lie here, so that coarse ground must not hide it. There is none at the edge of the sea, and water
    /// would look deeper wherever the depth of the ground is moved back.
    /// </summary>
    internal bool MayHaveRoad(int x, int z) => _profile.Water?.Coast is not { } coast || coast.Inland(Origin.X + x * CellMeters, Origin.Y + z * CellMeters) > ShoreMeters;
    private const float ShoreMeters = 56;

    private void CopyHeights(int index)
    {
        (int chunkZ, int chunkX) = Math.DivRem(index, ChunksX);
        TerrainHeightfield field = _chunks[index].Heightfield;
        // The shared points belong to the neighbor with the higher coordinates, so every point is written once.
        int lastX = chunkX == ChunksX - 1 ? Cells : Cells - 1;
        int lastZ = chunkZ == ChunksZ - 1 ? Cells : Cells - 1;
        for (int z = 0; z <= lastZ; z++)
        for (int x = 0; x <= lastX; x++)
            _heights[(chunkZ * Cells + z) * _pointsX + chunkX * Cells + x] = field.SamplesPerSide == Points ? field.GetHeight(x, z)
                : field.SampleHeight(x * ChunkMeters / Cells, z * ChunkMeters / Cells);
    }

    /// <summary>Slope of the ground around a point, measured over a number of cells in every direction.</summary>
    private Vector3 Normal(int x, int z, int reach)
    {
        int left = Math.Max(x - reach, 0), right = Math.Min(x + reach, _pointsX - 1), back = Math.Max(z - reach, 0), front = Math.Min(z + reach, _pointsZ - 1);
        left = Math.Min(left, right - 1); back = Math.Min(back, front - 1);
        return Vector3.Normalize(new((Height(left, z) - Height(right, z)) / ((right - left) * CellMeters), 1,
            (Height(x, back) - Height(x, front)) / ((front - back) * CellMeters)));
    }

    private byte[] Surface(int level, int tileX, int tileZ)
    {
        int step = 1 << level;
        var pixels = new byte[Points * Points * 4];
        for (int z = 0; z < Points; z++)
        for (int x = 0; x < Points; x++)
        {
            int px = Math.Min((tileX * Cells + x) * step, _pointsX - 1), pz = Math.Min((tileZ * Cells + z) * step, _pointsZ - 1);
            TerrainTexels.Surface(pixels.AsSpan((z * Points + x) * 4, 4), (Height(px, pz) - LowestHeight) / HeightRange, Normal(px, pz, step), tileX * Cells + x, tileZ * Cells + z);
        }
        return pixels;
    }

    internal TerrainFineTile BuildFine(int index)
    {
        TerrainChunk chunk = _chunks[index];
        (int chunkZ, int chunkX) = Math.DivRem(index, ChunksX);
        return new(Surface(0, chunkX, chunkZ), TerrainSplatMapBuilder.Build(chunk, _profile, _borders), WorkTexels(chunkX, chunkZ));
    }

    /// <summary>True if puddles can stand somewhere on the tile, see ApplyTerrainWater in TerrainSurface.hlsli.</summary>
    internal static bool HoldsWater(TerrainFineTile tile)
    {
        for (int i = 3; tile.Work is { } work && i < work.Length; i += 4)
            if (work[i] >= 128 + 12) return true;
        ReadOnlySpan<byte> weights = tile.Splat.Mips[0].Pixels;
        for (int slot = 0; slot < TerrainChunkSplatData.LayerCount; slot++)
        {
            if (tile.Splat.Palette[slot] != TerrainMaterialSlot.Mud) continue;
            for (int i = slot; i < weights.Length; i += 4)
                if (weights[i] >= 255 / 4) return true;
        }
        return false;
    }

    private byte[]? WorkTexels(int chunkX, int chunkZ)
    {
        if (!_detailed) return null;
        const int step = Cells / (WorkPoints - 1);
        var pixels = new byte[WorkPoints * WorkPoints * 4];
        bool any = false;
        for (int z = 0; z < WorkPoints; z++)
        for (int x = 0; x < WorkPoints; x++)
        {
            TerrainWork work = Work(chunkX * Cells + x * step, chunkZ * Cells + z * step);
            any |= work != TerrainWork.None;
            TerrainTexels.Work(pixels.AsSpan((z * WorkPoints + x) * 4, 4), work);
        }
        return any ? pixels : null;
    }

    private TerrainWork Work(int x, int z)
    {
        Vector2 point = Origin + new Vector2(x, z) * CellMeters;
        float height = Height(x, z);
        Vector3 rows = _profile.FieldRows.Sample(point);
        // Water gathers where the ground lies lower than its surroundings, and runs off slopes.
        const float dry = .12f, full = 1;
        int reach = Math.Max(1, (int)MathF.Round(WetReachMeters / CellMeters));
        float around = (Height(x - reach, z) + Height(x + reach, z) + Height(x, z - reach) + Height(x, z + reach)) / 4;
        float wet = Math.Clamp((around - height - dry) / (full - dry), 0, 1) * Math.Clamp(1 - (1 - Normal(x, z, 1).Y) * 12, 0, 1);
        wet = MathF.Max(wet, _profile.Water?.Wetness(point.X, point.Y, height) ?? 0);
        return new(new(rows.X, rows.Y), Math.Clamp(wet - rows.Z, -1, 1));
    }

    /// <summary>
    /// The coarser levels. Their color is what the finest level shows on average, so that both look the same where one
    /// takes the place of the other.
    /// </summary>
    internal TerrainCoarseTile[][] BuildCoarse(IReadOnlyList<TerrainFineTile> fine, ReadOnlySpan<Vector3> materialColors)
    {
        const int perChunk = WorkPoints - 1;
        int width = ChunksX * perChunk + 1, depth = ChunksZ * perChunk + 1;
        var colors = new Vector4[width * depth];
        Vector3[] materials = materialColors.ToArray();
        Parallel.For(0, ChunksZ, chunkZ =>
        {
            for (int chunkX = 0; chunkX < ChunksX; chunkX++)
            {
                TerrainFineTile tile = fine[chunkZ * ChunksX + chunkX];
                int lastX = chunkX == ChunksX - 1 ? perChunk : perChunk - 1;
                int lastZ = chunkZ == ChunksZ - 1 ? perChunk : perChunk - 1;
                for (int z = 0; z <= lastZ; z++)
                for (int x = 0; x <= lastX; x++)
                {
                    int at = z * WorkPoints + x;
                    TerrainWork work = tile.Work is { } pixels ? TerrainTexels.ReadWork(pixels.AsSpan(at * 4, 4)) : TerrainWork.None;
                    colors[(chunkZ * perChunk + z) * width + chunkX * perChunk + x] =
                        TerrainTexels.DistantColor(tile.Splat.Palette, tile.Splat.Mips[0].Pixels.AsSpan(at * 4, 4), work, materials);
                }
            }
        });
        var levels = new TerrainCoarseTile[CoarseLevels][];
        for (int level = 1; level <= CoarseLevels; level++)
        {
            if (level > 1) (colors, width, depth) = Halve(colors, width, depth);
            var tiles = new TerrainCoarseTile[TilesX(level) * TilesZ(level)];
            (Vector4[] source, int sourceWidth, int sourceDepth, int at, int across) = (colors, width, depth, level, TilesX(level));
            Parallel.For(0, tiles.Length, index =>
            {
                (int tileZ, int tileX) = Math.DivRem(index, across);
                var pixels = new byte[Points * Points * 4];
                for (int z = 0; z < Points; z++)
                for (int x = 0; x < Points; x++)
                    TerrainTexels.Color(pixels.AsSpan((z * Points + x) * 4, 4),
                        source[Math.Min(tileZ * Cells + z, sourceDepth - 1) * sourceWidth + Math.Min(tileX * Cells + x, sourceWidth - 1)]);
                tiles[index] = new(Surface(at, tileX, tileZ), pixels);
            });
            levels[level - 1] = tiles;
        }
        return levels;
    }

    /// <summary>Every second point, with half of the weight on its neighbors.</summary>
    private static (Vector4[] Colors, int Width, int Depth) Halve(Vector4[] source, int width, int depth)
    {
        int nextWidth = width / 2 + 1, nextDepth = depth / 2 + 1;
        var result = new Vector4[nextWidth * nextDepth];
        Parallel.For(0, nextDepth, z =>
        {
            for (int x = 0; x < nextWidth; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    sum += source[Math.Clamp(z * 2 + dz, 0, depth - 1) * width + Math.Clamp(x * 2 + dx, 0, width - 1)] * ((2 - Math.Abs(dx)) * (2 - Math.Abs(dz)) / 16f);
                result[z * nextWidth + x] = sum;
            }
        });
        return (result, nextWidth, nextDepth);
    }
}

/// <summary>
/// Lowest and highest ground of squares with 16 cells, and of 2 x 2 squares in each further level. Also how much too high
/// the coarse ground of a square is drawn.
/// </summary>
internal sealed class TerrainHeightBlocks
{
    internal const int Cells = 16;
    private readonly (int Width, int Depth, Vector2[] Ranges)[] _levels;
    private readonly float[][] _rises;

    internal TerrainHeightBlocks(TerrainTiles tiles)
    {
        const int perChunk = TerrainTiles.Cells / Cells;
        int width = tiles.ChunksX * perChunk, depth = tiles.ChunksZ * perChunk;
        var levels = new List<(int, int, Vector2[])>();
        var ranges = new Vector2[width * depth];
        Parallel.For(0, depth, z =>
        {
            for (int x = 0; x < width; x++)
            {
                Vector2 range = new(float.PositiveInfinity, float.NegativeInfinity);
                for (int pz = 0; pz <= Cells; pz++)
                for (int px = 0; px <= Cells; px++)
                {
                    float height = tiles.Height(x * Cells + px, z * Cells + pz);
                    range = new(MathF.Min(range.X, height), MathF.Max(range.Y, height));
                }
                ranges[z * width + x] = range;
            }
        });
        levels.Add((width, depth, ranges));
        while (width > 1 || depth > 1)
        {
            (int nextWidth, int nextDepth) = (width + 1 >> 1, depth + 1 >> 1);
            var next = new Vector2[nextWidth * nextDepth];
            for (int z = 0; z < nextDepth; z++)
            for (int x = 0; x < nextWidth; x++)
            {
                Vector2 range = new(float.PositiveInfinity, float.NegativeInfinity);
                for (int child = 0; child < 4; child++)
                {
                    int cx = x * 2 + (child & 1), cz = z * 2 + (child >> 1);
                    if (cx >= width || cz >= depth) continue;
                    Vector2 inner = ranges[cz * width + cx];
                    range = new(MathF.Min(range.X, inner.X), MathF.Max(range.Y, inner.Y));
                }
                next[z * nextWidth + x] = range;
            }
            (ranges, width, depth) = (next, nextWidth, nextDepth);
            levels.Add((width, depth, ranges));
        }
        _levels = [.. levels];
        _rises = new float[_levels.Length][];
        for (int level = 1; level < _levels.Length; level++)
        {
            (int across, int at) = (_levels[level].Width, level);
            var rises = _rises[level] = new float[_levels[level].Ranges.Length];
            Parallel.For(0, rises.Length, index => rises[index] = MeasureRise(tiles, at, index % across, index / across));
        }
    }

    /// <summary>
    /// Large cells cut off hollows, so their ground lies above the real one there and would hide a road in it. These are the
    /// meters by which it does at most. Terrain.vs.hlsl moves the depth of the ground back by as much.
    /// </summary>
    internal float Rise(int level, int x, int z) => level < 1 ? 0 : _rises[level][z * _levels[level].Width + x];

    private static float MeasureRise(TerrainTiles tiles, int level, int x, int z)
    {
        // Up to 8 x 8 points of a cell are enough, because the ground between them is smooth.
        int size = 1 << level, step = Math.Max(1, size / 8);
        float most = 0;
        for (int cz = z * Cells * size; cz < (z + 1) * Cells * size; cz += size)
        for (int cx = x * Cells * size; cx < (x + 1) * Cells * size; cx += size)
        {
            if (!tiles.MayHaveRoad(cx, cz)) continue;
            float corner = tiles.Height(cx, cz), right = tiles.Height(cx + size, cz), front = tiles.Height(cx, cz + size), far = tiles.Height(cx + size, cz + size);
            for (int pz = 0; pz <= size; pz += step)
            for (int px = 0; px <= size; px += step)
            {
                float u = px / (float)size, v = pz / (float)size;
                float drawn = u + v <= 1 ? corner + (right - corner) * u + (front - corner) * v : far + (front - far) * (1 - u) + (right - far) * (1 - v);
                most = MathF.Max(most, drawn - tiles.Height(cx + px, cz + pz));
            }
        }
        return most;
    }

    /// <summary>The level whose only square is the whole map.</summary>
    internal int Top => _levels.Length - 1;

    /// <summary>False beyond the map.</summary>
    internal bool TryGet(int level, int x, int z, out Vector2 range)
    {
        var (width, depth, ranges) = _levels[level];
        range = x < width && z < depth ? ranges[z * width + x] : new(1, 0);
        return range.X <= range.Y;
    }
}

/// <summary>Direction of field rows with twice its angle, as long as they are strong. Wetness above zero, stubble below it.</summary>
internal readonly record struct TerrainWork(Vector2 Rows, float Wet)
{
    internal static TerrainWork None => new(Vector2.Zero, 0);
    /// <summary>Only ground beyond the border has its own brightness and haze. Where there is haze, there are no rows.</summary>
    internal float Brightness { get; init; } = 1;
    internal float Haze { get; init; }
}

/// <summary>How the values of the ground are packed. Terrain.hlsli reads them.</summary>
internal static class TerrainTexels
{
    internal const float MaximumBrightness = 2;

    /// <summary>
    /// 16 bits of height, then the slope along x and z. Its square root keeps enough steps for flat ground. On a hill a step of it still
    /// changes the light by about one percent, which shows as level stripes along the slope. So neighboring points round up at different
    /// values, and the mean of a few of them is right.
    /// </summary>
    /// <param name="x">Number of the point in the grid of its level, the same in every tile that has it.</param>
    internal static void Surface(Span<byte> pixel, float height, Vector3 normal, int x, int z)
    {
        int code = (int)MathF.Round(Math.Clamp(height, 0, 1) * 65535);
        pixel[0] = (byte)(code >> 8); pixel[1] = (byte)code;
        pixel[2] = Slope(normal.X, Threshold(x, z)); pixel[3] = Slope(normal.Z, Threshold(x + 47, z + 17));

        static byte Slope(float value, float threshold) =>
            (byte)(128 + MathF.Floor(Math.Clamp(MathF.CopySign(MathF.Sqrt(MathF.Abs(value)), value), -1, 1) * 127 + threshold));

        // Spreads evenly over every few points. Never one, so level ground stays level.
        static float Threshold(int x, int z)
        {
            double part = .06711056 * x + .00583715 * z;
            part = 52.9829189 * (part - Math.Floor(part));
            return Math.Clamp((float)(part - Math.Floor(part)), .01f, .99f);
        }
    }

    internal static float ReadHeight(ReadOnlySpan<byte> pixel) => BinaryPrimitives.ReadUInt16BigEndian(pixel) / 65535f;

    internal static void Work(Span<byte> pixel, TerrainWork work)
    {
        float strength = MathF.Min(1, work.Rows.Length());
        // Neighbors of a field keep a strength of zero, so their direction never counts.
        pixel[0] = (byte)((int)MathF.Round(MathF.Atan2(work.Rows.Y, work.Rows.X) * (256 / MathF.Tau)) & 255);
        pixel[1] = (byte)MathF.Round(Math.Clamp(work.Brightness / MaximumBrightness, 0, 1) * 254);
        pixel[2] = work.Haze > 0 ? (byte)(128 + MathF.Round(Math.Clamp(work.Haze, 0, 1) * 127)) : (byte)MathF.Round(strength * 127);
        pixel[3] = Signed(work.Wet);
    }

    internal static TerrainWork ReadWork(ReadOnlySpan<byte> pixel)
    {
        (float sine, float cosine) = MathF.SinCos(pixel[0] * (MathF.Tau / 256));
        return new(pixel[2] < 128 ? new Vector2(cosine, sine) * (pixel[2] / 127f) : Vector2.Zero, (pixel[3] - 128) / 127f)
        { Brightness = pixel[1] / 254f * MaximumBrightness, Haze = pixel[2] < 128 ? 0 : (pixel[2] - 128) / 127f };
    }

    /// <summary>Color of the ground in its smallest mip, with everything that is still visible from far away. W: share of natural ground.</summary>
    internal static Vector4 DistantColor(IReadOnlyList<TerrainMaterialSlot> palette, ReadOnlySpan<byte> weights, TerrainWork work, ReadOnlySpan<Vector3> materials)
    {
        Span<float> shares = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        shares.Clear();
        bool soil = false;
        for (int layer = 0; layer < palette.Count; layer++)
        {
            shares[(int)palette[layer]] = weights[layer] / 255f;
            soil |= palette[layer] == TerrainMaterialSlot.Dirt;
        }
        // The same steps as in TerrainSurface.hlsli, without noise and single rows.
        float strength = Smooth(.45f, .8f, work.Rows.Length()), stubble = MathF.Max(0, -work.Wet);
        ref float grass = ref shares[(int)TerrainMaterialSlot.GrassGround], dirt = ref shares[(int)TerrainMaterialSlot.Dirt];
        if (soil)
        {
            float turned = grass * MathF.Max(strength * .85f, Smooth(.85f, 1.2f, work.Wet) * .7f);
            grass -= turned; dirt += turned;
        }
        Vector3 color = Vector3.Zero;
        float natural = 0;
        for (int slot = 0; slot < shares.Length; slot++)
        {
            color += materials[slot] * shares[slot];
            natural += shares[slot] * (slot < (int)TerrainMaterialSlot.IndustrialGround ? 1 : .25f);
        }
        float mud = shares[(int)TerrainMaterialSlot.Mud], open = .35f + .65f * (dirt + mud);
        color = Vector3.Lerp(color, new(.34f, .26f, .125f), strength * (grass + dirt + mud) * stubble * .42f * .6f);
        float wet = Math.Clamp(MathF.Max(work.Wet, mud * .45f), 0, 1);
        color *= 1 - .24f * Smooth(.05f, .7f, wet) * open;
        float puddle = Smooth(-.25f, .35f, wet * .95f - .42f) * Smooth(.45f, .8f, open);
        color = Vector3.Lerp(color, color * .5f + new Vector3(.012f, .013f, .013f), puddle);
        return new(color * work.Brightness, natural);
    }

    /// <summary>Stored like a picture: the card turns it back into linear color.</summary>
    internal static void Color(Span<byte> pixel, Vector4 color)
    {
        pixel[0] = Encode(color.X); pixel[1] = Encode(color.Y); pixel[2] = Encode(color.Z);
        pixel[3] = (byte)MathF.Round(Math.Clamp(color.W, 0, 1) * 255);

        static byte Encode(float value)
        {
            value = Math.Clamp(value, 0, 1);
            return (byte)MathF.Round((value <= .0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - .055f) * 255);
        }
    }

    internal static GraphicsTextureData Texture(byte[] pixels, int side, bool color = false) =>
        new(new(side, side, GraphicsTextureFormat.Rgba8Unorm, color ? GraphicsTextureColorSpace.Srgb : GraphicsTextureColorSpace.Linear, 1) { DeferUploadWait = true },
            [new(side, side, side * 4, pixels)]);

    private static byte Signed(float value) => (byte)(128 + MathF.Round(Math.Clamp(value, -1, 1) * 127));

    private static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
