using System.Buffers.Binary;
using System.Numerics;
using ForgeLine.Presentation.TerrainResidency;
using Xunit;

namespace ForgeLine.Presentation.Tests.TerrainResidency;

/// <summary>
/// The ground of one draw as the graphics card forms it: the same steps as in TerrainPatch.hlsli, from the memory and the
/// textures that the renderer handed over.
/// </summary>
internal sealed class DrawnGround
{
    private const int Side = TerrainPatch.Points;
    private readonly List<TerrainTestTexture> _textures;
    private readonly Vector2 _scale, _end;
    private readonly Vector4 _levels;
    private readonly Vector4[][] _points;

    internal DrawnGround(TerrainTestDevice device, TerrainTestContext.PatchDraw draw)
    {
        _textures = device.Textures;
        Patches = draw.Patches;
        float[] c = draw.Constants;
        bool shadow = c.Length == TerrainMaterialPipeline.ShadowConstantCount;
        int at = shadow ? 16 : 34;
        _scale = new(c[at], c[at + 1]);
        _end = shadow ? new(c[18], c[19]) : new(c[40], c[41]);
        _levels = shadow ? new(c[20], c[21], c[22], c[23]) : new(c[36], c[37], c[38], c[39]);
        _points = [.. Patches.Select(patch => Enumerable.Range(0, Side * Side).Select(i => Point(patch, i % Side, i / Side)).ToArray())];
    }

    internal TerrainPatch[] Patches { get; }

    /// <summary>The largest cell that the point may have on the screen, as a share of its distance.</summary>
    internal float Reach => _levels.W;

    internal float Area => Patches.Sum(patch =>
    {
        Vector2 size = Vector2.Min(patch.Place + new Vector2(Size(patch)), _end) - patch.Place;
        return size.X * size.Y;
    });

    internal static float Size(TerrainPatch patch) => patch.CellMeters * TerrainPatch.Cells;

    /// <summary>Height of the drawn triangle at a place, or nothing where no ground is drawn. More than one patch fails.</summary>
    internal float? Height(Vector2 place) => At(place)?.X;

    /// <summary>Also the meters by which the depth of the ground is moved back there.</summary>
    internal Vector2? At(Vector2 place)
    {
        Vector2? result = null;
        for (int index = 0; index < Patches.Length; index++)
        {
            Vector2 corner = Patches[index].Place, end = Vector2.Min(corner + new Vector2(Size(Patches[index])), _end);
            if (place.X < corner.X || place.Y < corner.Y || place.X >= end.X || place.Y >= end.Y) continue;
            Assert.Null(result);
            result = Inside(_points[index], place) ?? throw new InvalidOperationException($"A hole at {place}.");
        }
        return result;
    }

    private static Vector2? Inside(Vector4[] points, Vector2 place)
    {
        for (int z = 0; z < Side - 1; z++)
        for (int x = 0; x < Side - 1; x++)
        {
            Vector4 a = points[z * Side + x], b = points[z * Side + x + 1], c = points[(z + 1) * Side + x], d = points[(z + 1) * Side + x + 1];
            if (Triangle(a, c, b, place) is { } first) return first;
            if (Triangle(b, c, d, place) is { } second) return second;
        }
        return null;
    }

    private static Vector2? Triangle(Vector4 a, Vector4 b, Vector4 c, Vector2 place)
    {
        float Cross(Vector4 from, Vector4 to, float x, float z) => (to.X - from.X) * (z - from.Z) - (to.Z - from.Z) * (x - from.X);
        float area = Cross(a, b, c.X, c.Z);
        if (MathF.Abs(area) < .0001f) return null;
        float wa = Cross(b, c, place.X, place.Y) / area, wb = Cross(c, a, place.X, place.Y) / area, wc = 1 - wa - wb;
        return wa >= -.0005f && wb >= -.0005f && wc >= -.0005f ? new Vector2(a.Y, a.W) * wa + new Vector2(b.Y, b.W) * wb + new Vector2(c.Y, c.W) * wc : null;
    }

    /// <summary>Two patches that meet have to share the whole line between them. Otherwise the background shines through.</summary>
    internal int AssertNoGaps()
    {
        var lines = new Dictionary<(bool AlongX, float Place), List<(int Patch, Vector2[] Line)>>();
        for (int index = 0; index < Patches.Length; index++)
        for (int side = 0; side < 4; side++)
        {
            bool alongX = side < 2;
            int fixedAt = side % 2 == 0 ? 0 : Side - 1;
            Vector4[] points = [.. Enumerable.Range(0, Side).Select(i => _points[index][alongX ? fixedAt * Side + i : i * Side + fixedAt])];
            float place = alongX ? points[0].Z : points[0].X;
            Assert.All(points, point => Assert.Equal(place, alongX ? point.Z : point.X));
            if (!lines.TryGetValue((alongX, place), out var line)) lines.Add((alongX, place), line = []);
            line.Add((index, [.. points.Select(point => new Vector2(alongX ? point.X : point.Z, point.Y))]));
        }
        int compared = 0;
        foreach (var line in lines.Values)
        foreach (var (patch, points) in line)
        foreach (var (other, border) in line)
        {
            if (patch == other) continue;
            foreach (Vector2 point in points)
            {
                if (point.X < border[0].X || point.X > border[^1].X) continue;
                Assert.InRange(MathF.Abs(point.Y - At(border, point.X)), 0, .002f);
                compared++;
            }
        }
        return compared;

        static float At(Vector2[] line, float place)
        {
            for (int i = 1; i < line.Length; i++)
                if (place <= line[i].X)
                    return line[i].X == line[i - 1].X ? line[i].Y : float.Lerp(line[i - 1].Y, line[i].Y, (place - line[i - 1].X) / (line[i].X - line[i - 1].X));
            return line[^1].Y;
        }
    }

    private Vector4 Point(TerrainPatch patch, int column, int row)
    {
        Vector2 place = Vector2.Min(patch.Place + new Vector2(column, row) * patch.CellMeters, _end);
        float height = PointHeight(patch, place);
        float blend = Math.Clamp((MathF.Sqrt((place - new Vector2(_levels.X, _levels.Y)).LengthSquared() + _levels.Z) / (_levels.W * patch.CellMeters) - .72f) / .26f, 0, 1);
        if (blend > 0)
        {
            Vector2 kept = Vector2.Min(patch.Place + new Vector2(column & ~1, row & ~1) * patch.CellMeters, _end);
            height = float.Lerp(height, PointHeight(patch, kept), blend);
            // Like the card, which leaves a coordinate alone where both are the same.
            place += (kept - place) * blend;
        }
        return new(place.X, height, place.Y, float.Lerp(patch.Rise, patch.NextRise, blend));
    }

    private float PointHeight(TerrainPatch patch, Vector2 place)
    {
        Vector2 share = (place - patch.TilePlace) / patch.TileMeters;
        float height = TextureHeight(patch.Textures.Surface, share * patch.TileCells, (int)patch.TileCells);
        if (patch.Missing == 0 || patch.Flags.HasFlag(TerrainPatchFlags.Coarse)) return height;
        float Corner(int index) => (patch.Missing >> (index * 8) & 255) / 255f;
        float missing = float.Lerp(float.Lerp(Corner(0), Corner(1), share.X), float.Lerp(Corner(2), Corner(3), share.X), share.Y);
        Vector2 next = patch.Flags.HasFlag(TerrainPatchFlags.NextIsSame) ? share
            : (share + new Vector2(patch.Flags.HasFlag(TerrainPatchFlags.NextRight) ? 1 : 0, patch.Flags.HasFlag(TerrainPatchFlags.NextFront) ? 1 : 0)) * .5f;
        return float.Lerp(height, TextureHeight(patch.Textures.NextSurface, next * patch.TileCells, (int)patch.TileCells), missing);
    }

    private float TextureHeight(uint texture, Vector2 texel, int cells)
    {
        TerrainTestTexture source = _textures[(int)texture];
        Assert.Equal(0, source.DisposeCount);
        ReadOnlySpan<byte> pixels = source.Data.Mips[0].Pixels;
        int side = source.Description.Width;
        Assert.Equal(cells + 1, side);
        int x = Math.Clamp((int)MathF.Floor(texel.X), 0, cells), z = Math.Clamp((int)MathF.Floor(texel.Y), 0, cells);
        int right = Math.Min(x + 1, cells), front = Math.Min(z + 1, cells);
        float a = Load(pixels, x, z), b = Load(pixels, right, z), c = Load(pixels, x, front), d = Load(pixels, right, front);
        return float.Lerp(float.Lerp(a, b, texel.X - x), float.Lerp(c, d, texel.X - x), texel.Y - z);

        float Load(ReadOnlySpan<byte> bytes, int px, int pz) => _scale.X + BinaryPrimitives.ReadUInt16BigEndian(bytes[((pz * side + px) * 4)..]) / 65535f * _scale.Y;
    }
}
