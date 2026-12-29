using System.Numerics;
using ForgeLine.Assets;

namespace ForgeLine.AssetCompiler;

/// <summary>A texture of a source material with smaller copies.</summary>
internal sealed record ViewTexture(IReadOnlyList<TextureData> Levels);

/// <summary>The textures of a source material.</summary>
internal sealed record ViewMaterial(ViewTexture Color, ViewTexture? Normal, ViewTexture? Surface, Vector4 Factor, bool Foliage);

/// <summary>The channels of a sheet: colors for every material, normals with the depth in their alpha, and the surface.</summary>
internal sealed record ViewPictures(IReadOnlyList<TextureData> Colors, TextureData Normals, TextureData Surfaces, IReadOnlyList<(Vector3 Center, float Half)> Cards);

/// <summary>Photographs meshes from many directions without a graphics card, so that every computer can compile the assets.</summary>
internal static class ViewBaker
{
    // Samples along each side of a pixel.
    private const int Samples = 4;
    // The plants carry two specks that pin their bounds. They are no part of the picture.
    private const float SmallestTriangle = 2e-4f;
    // How dark the gaps between leaves become. The value gives cards the same brightness as the crowns that they replace.
    private const float GapShadow = 2.1f;

    internal static ViewPictures Bake(ViewSheet sheet, IReadOnlyList<RuntimeMeshData> meshes, IReadOnlyList<ViewMaterial> materials)
    {
        int size = checked(sheet.Width * sheet.Height * 4);
        var colors = new byte[materials.Count][];
        for (int i = 0; i < colors.Length; i++) colors[i] = new byte[size];
        byte[] normals = new byte[size], surfaces = new byte[size];
        var cards = new (Vector3, float)[meshes.Count];
        Parallel.For(0, meshes.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, number =>
        {
            var bakery = new Bakery(sheet, meshes[number], materials, colors, normals, surfaces);
            cards[number] = bakery.Run(sheet.CornerOf(number));
        });
        return new([.. colors.Select(pixels => new TextureData(sheet.Width, sheet.Height, pixels))], new(sheet.Width, sheet.Height, normals), new(sheet.Width, sheet.Height, surfaces), cards);
    }

    private sealed class Bakery(ViewSheet sheet, RuntimeMeshData mesh, IReadOnlyList<ViewMaterial> materials, byte[][] colors, byte[] normals, byte[] surfaces)
    {
        private readonly int _side = sheet.Picture * Samples;
        private readonly float[] _nearest = new float[sheet.Picture * Samples * sheet.Picture * Samples];
        private readonly (int Triangle, float B, float C)[] _hits = new (int, float, float)[sheet.Picture * Samples * sheet.Picture * Samples];
        private readonly Vector3[] _points = new Vector3[mesh.Vertices.Count];
        private readonly List<int> _triangles = [];
        // Color of every material, normal, surface, depth and coverage of a pixel.
        private readonly int _channels = materials.Count * 3 + 8;

        internal (Vector3 Center, float Half) Run((int X, int Y) corner)
        {
            Vector3 lowest = new(float.PositiveInfinity), highest = new(float.NegativeInfinity);
            foreach (RuntimeMeshVertex vertex in mesh.Vertices) { lowest = Vector3.Min(lowest, Place(vertex)); highest = Vector3.Max(highest, Place(vertex)); }
            Vector3 center = (lowest + highest) / 2;
            float reach = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                Vector3 a = Place(Vertex(i)), b = Place(Vertex(i + 1)), c = Place(Vertex(i + 2));
                if (Vector3.Cross(b - a, c - a).Length() / 2 < SmallestTriangle) continue;
                _triangles.Add(i);
                reach = MathF.Max(reach, MathF.Max(Vector3.Distance(a, center), MathF.Max(Vector3.Distance(b, center), Vector3.Distance(c, center))));
            }
            if (!(reach > 0)) throw new InvalidDataException("A mesh of a view sheet has no visible triangles.");
            // One pixel stays empty at every edge.
            float half = reach * sheet.Picture / (sheet.Picture - 2);
            for (int pitch = 0; pitch < sheet.Pitches; pitch++)
                for (int yaw = 0; yaw < sheet.Yaws; yaw++)
                {
                    Photograph(center, half, ViewCard.Direction(yaw, pitch, sheet.Yaws, sheet.Pitches));
                    Develop(half, corner.X + yaw * sheet.Picture, corner.Y + pitch * sheet.Picture);
                }
            return (center, half);
        }

        private RuntimeMeshVertex Vertex(int index) => mesh.Vertices[(int)mesh.Indices[index]];
        private static Vector3 Place(in RuntimeMeshVertex vertex) => new(vertex.X, vertex.Y, vertex.Z);

        // Finds the nearest triangle of every sample.
        private void Photograph(Vector3 center, float half, Vector3 direction)
        {
            (Vector3 right, Vector3 up) = ViewCard.Axes(direction);
            float scale = _side / (2 * half);
            for (int i = 0; i < _points.Length; i++)
            {
                Vector3 place = Place(mesh.Vertices[i]) - center;
                _points[i] = new(Vector3.Dot(place, right) * scale + _side * .5f, _side * .5f - Vector3.Dot(place, up) * scale, Vector3.Dot(place, direction));
            }
            Array.Fill(_nearest, float.NegativeInfinity);
            Array.Fill(_hits, (-1, 0, 0));
            foreach (int triangle in _triangles)
            {
                Vector3 a = _points[mesh.Indices[triangle]], b = _points[mesh.Indices[triangle + 1]], c = _points[mesh.Indices[triangle + 2]];
                float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (MathF.Abs(area) < 1e-6f) continue;
                ViewMaterial material = materials[0];
                RuntimeMeshVertex va = Vertex(triangle), vb = Vertex(triangle + 1), vc = Vertex(triangle + 2);
                int level = LevelOf(material.Color, va, vb, vc, area);
                int left = Math.Max((int)MathF.Min(a.X, MathF.Min(b.X, c.X)), 0), end = Math.Min((int)MathF.Max(a.X, MathF.Max(b.X, c.X)), _side - 1);
                int top = Math.Max((int)MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), 0), bottom = Math.Min((int)MathF.Max(a.Y, MathF.Max(b.Y, c.Y)), _side - 1);
                for (int y = top; y <= bottom; y++)
                    for (int x = left; x <= end; x++)
                    {
                        float px = x + .5f - a.X, py = y + .5f - a.Y;
                        float wb = (px * (c.Y - a.Y) - (c.X - a.X) * py) / area, wc = ((b.X - a.X) * py - px * (b.Y - a.Y)) / area, wa = 1 - wb - wc;
                        if (wa < 0 || wb < 0 || wc < 0) continue;
                        float depth = wa * a.Z + wb * b.Z + wc * c.Z;
                        ref float nearest = ref _nearest[y * _side + x];
                        if (depth <= nearest) continue;
                        // Smaller copies average the gaps between leaves away, see FoliageCoverage.hlsli.
                        if (material.Foliage && Read(material.Color, level, Uv(va, vb, vc, wb, wc)).W * (1 + level * .18f) < .5f) continue;
                        nearest = depth;
                        _hits[y * _side + x] = (triangle, wb, wc);
                    }
            }
        }

        // Leaves in the gaps of a crown lie in the shadow of the leaves around them. A card casts no shadow on itself, so its colors hold it.
        private float LightBetweenLeaves(int x, int y, float half)
        {
            float here = _nearest[y * _side + x], hidden = 0;
            float sample = 2 * half / _side;
            foreach (int reach in (ReadOnlySpan<int>)[4, 8, 16])
                foreach ((int dx, int dy) in ((int, int)[])[(4, 0), (3, 3), (0, 4), (-3, 3)])
                {
                    int sideX = dx * reach / 4, sideY = dy * reach / 4;
                    float before = Depth(x - sideX, y - sideY), after = Depth(x + sideX, y + sideY);
                    // Slopes count as open. Only leaves that lie deeper than both sides are hidden.
                    if (float.IsFinite(before) && float.IsFinite(after)) hidden += Math.Clamp(((before + after) / 2 - here) / (reach * sample), 0, 1);
                }
            return 1 - MathF.Min(hidden / 12 * GapShadow, .9f);

            float Depth(int left, int top) => left < 0 || top < 0 || left >= _side || top >= _side ? float.NegativeInfinity : _nearest[top * _side + left];
        }

        // Averages the samples of every pixel. Colors spread into the empty pixels, so that smaller copies keep their color at the edges.
        private void Develop(float half, int left, int top)
        {
            int size = sheet.Picture;
            var pixels = new float[size * size * _channels];
            for (int y = 0; y < size * Samples; y++)
                for (int x = 0; x < size * Samples; x++)
                {
                    (int triangle, float b, float c) = _hits[y * _side + x];
                    if (triangle < 0) continue;
                    Shade(triangle, b, c, _nearest[y * _side + x] / half, materials[0].Foliage ? LightBetweenLeaves(x, y, half) : 1, pixels.AsSpan((y / Samples * size + x / Samples) * _channels, _channels));
                }
            var all = new float[_channels];
            var covered = new float[size * size];
            for (int i = 0; i < covered.Length; i++)
            {
                Span<float> pixel = pixels.AsSpan(i * _channels, _channels);
                covered[i] = pixel[^1] / (Samples * Samples);
                for (int k = 0; k < _channels; k++) all[k] += pixel[k];
                if (pixel[^1] > 0) Divide(pixel);
            }
            if (all[^1] > 0) Divide(all); else all[materials.Count * 3 + 1] = 1;
            Spread(pixels, size);
            for (int i = 0; i < covered.Length; i++)
            {
                ReadOnlySpan<float> pixel = pixels.AsSpan(i * _channels, _channels);
                if (pixel[^1] <= 0) pixel = all;
                int at = ((top + i / size) * sheet.Width + left + i % size) * 4;
                for (int number = 0; number < materials.Count; number++)
                {
                    for (int k = 0; k < 3; k++) colors[number][at + k] = TextureImporter.LinearToSrgbByte(pixel[number * 3 + k]);
                    colors[number][at + 3] = Byte(covered[i]);
                }
                ReadOnlySpan<float> rest = pixel[(materials.Count * 3)..];
                Vector3 normal = new(rest[0], rest[1], rest[2]);
                normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
                for (int k = 0; k < 3; k++) { normals[at + k] = Byte(normal[k] * .5f + .5f); surfaces[at + k] = Byte(rest[3 + k]); }
                normals[at + 3] = Byte(rest[6] * .5f + .5f);
                surfaces[at + 3] = 255;
            }

            static void Divide(Span<float> values) { for (int k = 0; k < values.Length; k++) values[k] /= values[^1]; }
            static byte Byte(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
        }

        private void Spread(float[] pixels, int size)
        {
            var next = new List<(int Pixel, float[] Values)>();
            for (int step = 0; step < 2; step++)
            {
                next.Clear();
                for (int i = 0; i < size * size; i++)
                {
                    if (pixels[(i + 1) * _channels - 1] > 0) continue;
                    var sum = new float[_channels];
                    foreach ((int dx, int dy) in ((int, int)[])[(-1, 0), (1, 0), (0, -1), (0, 1)])
                    {
                        int x = i % size + dx, y = i / size + dy;
                        if (x < 0 || y < 0 || x >= size || y >= size) continue;
                        ReadOnlySpan<float> beside = pixels.AsSpan((y * size + x) * _channels, _channels);
                        if (beside[^1] > 0) for (int k = 0; k < _channels; k++) sum[k] += beside[k];
                    }
                    if (sum[^1] > 0) { for (int k = 0; k < _channels; k++) sum[k] /= sum[^1]; next.Add((i, sum)); }
                }
                if (next.Count == 0) return;
                foreach ((int pixel, float[] values) in next) values.CopyTo(pixels, pixel * _channels);
            }
        }

        private void Shade(int triangle, float wb, float wc, float depth, float light, Span<float> pixel)
        {
            RuntimeMeshVertex a = Vertex(triangle), b = Vertex(triangle + 1), c = Vertex(triangle + 2);
            Vector2 uv = Uv(a, b, c, wb, wc);
            Vector3 pa = _points[mesh.Indices[triangle]], pb = _points[mesh.Indices[triangle + 1]], pc = _points[mesh.Indices[triangle + 2]];
            float area = (pb.X - pa.X) * (pc.Y - pa.Y) - (pc.X - pa.X) * (pb.Y - pa.Y);
            for (int number = 0; number < materials.Count; number++)
            {
                Vector4 color = Read(materials[number].Color, LevelOf(materials[number].Color, a, b, c, area), uv) * materials[number].Factor;
                for (int k = 0; k < 3; k++) pixel[number * 3 + k] += color[k] * light;
            }
            float wa = 1 - wb - wc;
            Vector3 normal = Vector3.Normalize(wa * new Vector3(a.NormalX, a.NormalY, a.NormalZ) + wb * new Vector3(b.NormalX, b.NormalY, b.NormalZ) + wc * new Vector3(c.NormalX, c.NormalY, c.NormalZ));
            if (materials[0].Normal is { } bumps && mesh.HasTangents)
            {
                Vector3 tangent = wa * new Vector3(a.TangentX, a.TangentY, a.TangentZ) + wb * new Vector3(b.TangentX, b.TangentY, b.TangentZ) + wc * new Vector3(c.TangentX, c.TangentY, c.TangentZ);
                tangent -= normal * Vector3.Dot(normal, tangent);
                if (tangent.LengthSquared() > 1e-8f)
                {
                    tangent = Vector3.Normalize(tangent);
                    Vector4 bump = Read(bumps, LevelOf(bumps, a, b, c, area), uv) * 2 - Vector4.One;
                    normal = Vector3.Normalize(tangent * bump.X + Vector3.Cross(normal, tangent) * (a.TangentW < 0 ? -1 : 1) * bump.Y + normal * bump.Z);
                }
            }
            Vector4 surface = materials[0].Surface is { } maps ? Read(maps, LevelOf(maps, a, b, c, area), uv) : Vector4.One;
            Span<float> rest = pixel[(materials.Count * 3)..];
            for (int k = 0; k < 3; k++) { rest[k] += normal[k]; rest[3 + k] += surface[k]; }
            rest[6] += depth;
            rest[7]++;
        }

        private static Vector2 Uv(in RuntimeMeshVertex a, in RuntimeMeshVertex b, in RuntimeMeshVertex c, float wb, float wc) =>
            new(a.U + wb * (b.U - a.U) + wc * (c.U - a.U), a.V + wb * (b.V - a.V) + wc * (c.V - a.V));

        // The copy whose pixels are about as large as a sample.
        private static int LevelOf(ViewTexture texture, in RuntimeMeshVertex a, in RuntimeMeshVertex b, in RuntimeMeshVertex c, float area)
        {
            float covered = MathF.Abs((b.U - a.U) * (c.V - a.V) - (c.U - a.U) * (b.V - a.V)) * texture.Levels[0].Width * texture.Levels[0].Height;
            return covered <= MathF.Abs(area) ? 0 : Math.Min((int)MathF.Round(.5f * MathF.Log2(covered / MathF.Abs(area))), texture.Levels.Count - 1);
        }

        private static Vector4 Read(ViewTexture texture, int level, Vector2 uv)
        {
            TextureData map = texture.Levels[level];
            int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * map.Width), 0, map.Width - 1), y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * map.Height), 0, map.Height - 1);
            ReadOnlySpan<byte> pixel = map.Pixels.AsSpan((y * map.Width + x) * 4, 4);
            return map.Linear is { } table ? new(table[pixel[0]], table[pixel[1]], table[pixel[2]], pixel[3] / 255f) : new Vector4(pixel[0], pixel[1], pixel[2], pixel[3]) / 255;
        }
    }
}
