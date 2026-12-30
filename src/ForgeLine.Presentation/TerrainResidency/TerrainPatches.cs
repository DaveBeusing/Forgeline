using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.World;

namespace ForgeLine.Presentation.TerrainResidency;

/// <summary>One patch as the graphics card reads it, see TerrainPatch.hlsli.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TerrainPatch
{
    internal const int SizeInBytes = 144;
    // Its cells are as many as those of a height block.
    internal const int Cells = 16, Points = Cells + 1, Indices = Cells * Cells * 6;

    internal Vector2 Place;
    internal float CellMeters;
    internal int Level;
    internal Vector2 TilePlace;
    internal float TileMeters, TileCells;
    internal TerrainPatchTextures Textures;
    internal TerrainPatchFlags Flags;
    /// <summary>One byte for each corner of the tile: how much of the next level shows there.</summary>
    internal uint Missing;
    internal uint Control, Work;
    internal TerrainPatchMaterials Materials;
    /// <summary>Meters by which this level and the next one lie above the real ground at most, see <see cref="TerrainHeightBlocks.Rise"/>.</summary>
    internal float Rise, NextRise;
    /// <summary>One more than the texture with the traces of the chunk, or zero.</summary>
    internal uint Traces;
}

[StructLayout(LayoutKind.Sequential)]
internal record struct TerrainPatchTextures(uint Surface, uint NextSurface, uint Color, uint NextColor);

/// <summary>The four materials of a chunk.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct TerrainPatchMaterials(
    uint Material0, uint Material1, uint Material2, uint Material3,
    Vector2 UvScale0, Vector2 UvScale1, Vector2 UvScale2, Vector2 UvScale3,
    uint Color0, uint Color1, uint Color2, uint Color3,
    uint PaletteSlots);

[Flags]
internal enum TerrainPatchFlags : uint
{
    None = 0,
    /// <summary>The tile lies in the right or in the front half of the tile of the next level.</summary>
    NextRight = 1, NextFront = 2,
    NextIsSame = 4,
    Coarse = 8,
    Border = 16, WallWest = 32, WallEast = 64, WallSouth = 128, WallNorth = 256,
    /// <summary>Nobody works this ground, and it is dry.</summary>
    Unworked = 512
}

/// <summary>From where the ground is seen. It decides how fine every place is drawn.</summary>
/// <param name="Camera">Place on the ground below the camera.</param>
/// <param name="Height">Height of the camera above the ground it looks at.</param>
/// <param name="CellReach">
/// A cell is used up to this many times its own size away. So all cells are about the same size on the screen.
/// </param>
internal readonly record struct TerrainView(Vector2 Camera, float Height, float CellReach)
{
    /// <summary>
    /// A level has to be blended into the next one before that begins, also across the corner of the largest neighbor.
    /// That needs 104 cells.
    /// </summary>
    private const float SmallestReach = 128, LargestReach = 400, PixelsPerCell = 6.8f;

    internal static TerrainView Create(RtsCamera camera, int width, int height)
    {
        CameraMatrices matrices = camera.GetMatrices(width, height);
        float pixels = height * .5f * MathF.Abs(matrices.Projection.M22);
        return new(new(camera.Position.X, camera.Position.Z), MathF.Max(1, camera.Position.Y - camera.GroundHeight),
            Math.Clamp(pixels / PixelsPerCell, SmallestReach, LargestReach));
    }

    /// <summary>Shortest distance of the camera to a square on the ground.</summary>
    internal float Distance(Vector2 corner, float size)
    {
        Vector2 away = Vector2.Max(Vector2.Max(corner - Camera, Camera - corner - new Vector2(size)), Vector2.Zero);
        return MathF.Sqrt(away.LengthSquared() + Height * Height);
    }

    internal Vector4 Constants => new(Camera, Height * Height, CellReach);
}

/// <summary>
/// Divides the map into patches. A patch near the camera is split into four until its cells are small enough, so their
/// number depends on the picture and not on the size of the map.
/// </summary>
internal sealed class TerrainPatchSelector(TerrainTiles tiles)
{
    /// <summary>Level 0 has the cells of the finest tiles. One level more halves them and rounds the ground between its points.</summary>
    internal const int FinestLevel = -1;
    /// <summary>A patch up to this level lies in one chunk. Each further level uses the tiles of one coarser level.</summary>
    internal const int LastChunkLevel = 2;

    internal readonly record struct Node(int Level, int X, int Z);

    private readonly Stack<Node> _open = new();

    internal int Top => tiles.Blocks.Top;
    internal float CellMeters(int level) => level < 0 ? tiles.CellMeters / 2 : tiles.CellMeters * (1 << level);

    /// <summary>How far the patch and its place in the next level lie above the real ground.</summary>
    internal (float Own, float Next) Rise(Node node) => (Rise(node.Level, node), Rise(node.Level + 1, node));

    /// <summary>The same for the patch of another level that holds this one.</summary>
    internal float Rise(int level, Node node)
    {
        int up = Math.Max(0, Math.Min(level, Top) - node.Level);
        return tiles.Blocks.Rise(Math.Min(level, Top), node.X >> up, node.Z >> up);
    }

    private bool TryGetHeights(Node node, out Vector2 heights) => node.Level < 0
        ? tiles.Blocks.TryGet(0, node.X >> 1, node.Z >> 1, out heights) : tiles.Blocks.TryGet(node.Level, node.X, node.Z, out heights);

    internal AxisAlignedBounds Bounds(Node node) => TryGetHeights(node, out Vector2 heights) ? Bounds(node, heights) : default;

    private AxisAlignedBounds Bounds(Node node, Vector2 heights)
    {
        float size = CellMeters(node.Level) * TerrainPatch.Cells;
        Vector2 corner = tiles.Origin + new Vector2(node.X, node.Z) * size, end = Vector2.Min(corner + new Vector2(size), tiles.Origin + tiles.Size);
        return new(new(corner.X, heights.X, corner.Y), new(end.X, heights.Y, end.Y));
    }

    /// <summary>All patches inside a view, whether the camera or the sun looks at them.</summary>
    internal void Select(in TerrainView view, in ViewFrustum frustum, List<Node> result)
    {
        _open.Push(new(Top, 0, 0));
        while (_open.TryPop(out Node node))
        {
            if (!TryGetHeights(node, out Vector2 heights) || !frustum.Intersects(Bounds(node, heights))) continue;
            float size = CellMeters(node.Level) * TerrainPatch.Cells;
            if (node.Level > FinestLevel &&
                view.Distance(tiles.Origin + new Vector2(node.X, node.Z) * size, size) < view.CellReach * CellMeters(node.Level - 1))
            {
                for (int child = 0; child < 4; child++) _open.Push(new(node.Level - 1, node.X * 2 + (child & 1), node.Z * 2 + (child >> 1)));
                continue;
            }
            result.Add(node);
        }
    }

    internal static uint[] CreateIndices()
    {
        var indices = new uint[TerrainPatch.Indices];
        int at = 0;
        for (uint z = 0; z < TerrainPatch.Cells; z++)
        for (uint x = 0; x < TerrainPatch.Cells; x++)
        {
            uint corner = z * TerrainPatch.Points + x, front = corner + TerrainPatch.Points;
            foreach (uint index in (ReadOnlySpan<uint>)[corner, front, corner + 1, corner + 1, front, front + 1]) indices[at++] = index;
        }
        return indices;
    }
}
