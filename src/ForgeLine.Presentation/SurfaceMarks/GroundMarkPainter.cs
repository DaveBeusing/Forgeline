using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.SurfaceMarks;

/// <summary>
/// Paints all marks and tracks of one square of the map into a texture. The first channel says how much soil shows and the
/// second one that share times the brightness of the soil, so that small pictures of it stay right. The craters are those of
/// Crater.hlsli, with the light of the sun painted in. Works on any thread.
/// </summary>
internal sealed class GroundMarkPainter
{
    internal const int Texels = 512, Mips = 7;
    internal const float SquareMeters = GroundMarkField.ChunkSizeMeters, TexelMeters = SquareMeters / Texels;
    /// <summary>The brightest soil that the second channel can hold, see SurfaceMarks.hlsli.</summary>
    internal const float Brightest = 1.6f;
    private const float WheelHalfWidth = .24f, ChainHalfWidth = .34f, TrackCover = .62f, TrackShade = .85f;
    private static readonly Vector4[] Shapes =
    [
        new(.30f, .50f, 1.00f, 0), new(.24f, .42f, 1.28f, 5), new(.34f, .58f, .92f, 9), new(.16f, .30f, 1.10f, 0),
        new(.28f, .52f, 1.04f, 13), new(.22f, .46f, 1.18f, 3), new(.38f, .44f, .96f, 7), new(.20f, .56f, 1.08f, 11)
    ];

    private readonly float[] _cover = new float[Texels * Texels], _shade = new float[Texels * Texels];
    private readonly Vector2 _corner;
    private readonly Vector3 _sun;

    /// <param name="sun">Direction to the sun.</param>
    internal GroundMarkPainter(int x, int z, Vector3 sun) => (_corner, _sun) = (new(x * SquareMeters, z * SquareMeters), Vector3.Normalize(sun));

    internal (float Cover, float Shade) At(Vector2 place)
    {
        Vector2 texel = (place - _corner) / TexelMeters;
        int index = Math.Clamp((int)texel.Y, 0, Texels - 1) * Texels + Math.Clamp((int)texel.X, 0, Texels - 1);
        return (_cover[index], _cover[index] == 0 ? 0 : _shade[index] / _cover[index]);
    }

    internal void Paint(in GraphicsSurfaceMark mark)
    {
        (int left, int top, int right, int bottom) = Texels4(new(mark.Position.X - mark.Size, mark.Position.Z - mark.Size), new(mark.Position.X + mark.Size, mark.Position.Z + mark.Size));
        if (left > right || top > bottom) return;
        Vector3 along = Vector3.Normalize(Vector3.Cross(mark.Normal, Vector3.UnitZ)), across = Vector3.Cross(along, mark.Normal);
        // Small marks would fall between the texels.
        int samples = mark.Size < 5 ? 2 : 1;
        for (int row = top; row <= bottom; row++)
        for (int column = left; column <= right; column++)
        {
            float cover = 0, shade = 0;
            for (int i = 0; i < samples * samples; i++)
            {
                float x = _corner.X + (column + (i % samples + .5f) / samples) * TexelMeters - mark.Position.X;
                float z = _corner.Y + (row + (i / samples + .5f) / samples) * TexelMeters - mark.Position.Z;
                Vector3 from = new(x, -(mark.Normal.X * x + mark.Normal.Z * z) / mark.Normal.Y, z);
                Vector2 place = new Vector2(Vector3.Dot(from, along), Vector3.Dot(from, across)) / mark.Size;
                if (place.LengthSquared() >= 1) continue;
                (float alpha, float bright) = mark.Kind < .5f ? Crater(mark, place, along, across) : Scorch(mark, place);
                cover += alpha; shade += alpha * bright;
            }
            if (cover <= 0) continue;
            cover *= mark.Strength / (samples * samples); shade *= mark.Strength / (samples * samples);
            int index = row * Texels + column;
            _cover[index] = _cover[index] * (1 - cover) + cover;
            _shade[index] = _shade[index] * (1 - cover) + MathF.Min(shade, cover * Brightest);
        }
    }

    /// <summary>The two tracks of a vehicle. Tracks on top of each other do not add up to a wide dark band.</summary>
    /// <param name="corner">Corner of the square that the piece belongs to.</param>
    /// <param name="strength">How soft the ground is, and how old the piece.</param>
    internal void Paint(in GroundTrack track, Vector2 corner, float strength, bool chains)
    {
        float length = track.Along.Length(), half = chains ? ChainHalfWidth : WheelHalfWidth, reach = track.ApartMeters + half + TexelMeters;
        if (length < .05f || strength <= .02f) return;
        Vector2 from = corner + track.From, way = track.Along / length, to = from + track.Along;
        (int left, int top, int right, int bottom) = Texels4(Vector2.Min(from, to) - new Vector2(reach), Vector2.Max(from, to) + new Vector2(reach));
        float most = strength * track.Strength * TrackCover;
        for (int row = top; row <= bottom; row++)
        for (int column = left; column <= right; column++)
        {
            int inside = 0;
            for (int i = 0; i < 4; i++)
            {
                Vector2 place = _corner + new Vector2(column + .25f + (i & 1) * .5f, row + .25f + (i >> 1) * .5f) * TexelMeters - from;
                float ahead = Vector2.Dot(place, way), side = MathF.Abs(place.X * way.Y - place.Y * way.X);
                // The pieces reach a little into each other, so that a curve has no gaps.
                if (ahead > -.3f && ahead < length + .3f && MathF.Abs(side - track.ApartMeters) <= half) inside++;
            }
            if (inside == 0) continue;
            int index = row * Texels + column;
            float cover = most * inside / 4 * (.75f + .25f * Hash(new(column, row))), old = _cover[index];
            if (cover <= old) continue;
            float share = (cover - old) / (1 - old);
            _cover[index] = cover;
            _shade[index] = _shade[index] * (1 - share) + TrackShade * share;
        }
    }

    private (int Left, int Top, int Right, int Bottom) Texels4(Vector2 low, Vector2 high)
    {
        low = (low - _corner) / TexelMeters; high = (high - _corner) / TexelMeters;
        return ((int)Math.Clamp(MathF.Floor(low.X), 0, Texels), (int)Math.Clamp(MathF.Floor(low.Y), 0, Texels),
            (int)Math.Clamp(MathF.Floor(high.X), -1, Texels - 1), (int)Math.Clamp(MathF.Floor(high.Y), -1, Texels - 1));
    }

    private (float Alpha, float Bright) Crater(in GraphicsSurfaceMark mark, Vector2 place, Vector3 right, Vector3 up)
    {
        uint look = (uint)(mark.Look + .5f);
        Vector4 shape = Shapes[look & 7];
        float wet = (look >> 3 & 7) / 7f, twin = (look >> 6) / 32f;
        Vector2 seed = mark.Turn * new Vector2(5.3f, 2.9f);
        (float sine, float cosine) = MathF.SinCos(mark.Turn);
        Vector2 at = new(place.X * cosine + place.Y * sine, place.Y * cosine - place.X * sine);
        Vector2 light = new(Vector3.Dot(_sun, right), Vector3.Dot(_sun, up));
        light = new(light.X * cosine + light.Y * sine, light.Y * cosine - light.X * sine);
        const float step = .03f;
        float edge = Distance(at, twin, shape, seed), height = Height(edge, shape);
        Vector2 slope = new(Height(Distance(at + new Vector2(step, 0), twin, shape, seed), shape) - height, Height(Distance(at + new Vector2(0, step), twin, shape, seed), shape) - height);
        float relief = -Vector2.Dot(slope, light) / step * (1 - twin) / 1.5f, fine = Billow(place * 9 + seed);
        float rays = shape.W > 0 ? .5f + .5f * MathF.Cos(MathF.Atan2(at.Y, at.X) * shape.W + 5 * Billow(at * 2 + new Vector2(seed.Y, seed.X))) : .55f;
        float thrown = Math.Clamp(1 - (edge - .8f) / (.25f + .45f * rays), 0, 1) * Smooth(.25f, .75f, fine + .35f * rays);
        float alpha = MathF.Max(1 - Smooth(.72f, .98f, edge + (fine - .5f) * .25f), thrown * .75f) * (1 - Smooth(.93f, 1, place.Length()));
        float bright = MathF.Max(.12f, (.78f + (fine - .5f) * .4f + relief * .75f) * (1 - .55f * (1 - Smooth(.1f, .55f, edge))));
        if (wet > 0)
        {
            float level = .52f * wet;
            bright = float.Lerp(bright * (1 - .35f * wet), .45f, (1 - Smooth(level - .05f, level + .02f, edge)) * .85f);
        }
        return (alpha, bright);
    }

    private static (float Alpha, float Bright) Scorch(in GraphicsSurfaceMark mark, Vector2 place)
    {
        Vector2 seed = mark.Turn * new Vector2(5.3f, 2.9f);
        bool burnt = mark.Look > .5f;
        float fine = Billow(place * 9 + seed), r = place.Length();
        float edge = burnt ? r * (.7f + .6f * Billow(place * 4.2f + seed)) : r * (.82f + .36f * Billow(place * 2.6f + seed));
        float alpha = (1 - Smooth(burnt ? .5f : .25f, .95f, edge)) * (.75f + .25f * fine) * (1 - Smooth(.93f, 1, r));
        float ash = burnt ? Smooth(.5f, .15f, edge) * Smooth(.45f, .8f, fine) : 0;
        return (alpha, float.Lerp(.22f + .2f * fine, 1.5f, ash * .6f));
    }

    private static float Height(float r, Vector4 shape)
    {
        float rim = (r - .66f) / .13f;
        return shape.X * MathF.Exp(-rim * rim) - shape.Y * (1 - Smooth(.05f, .62f, r));
    }

    private static float Distance(Vector2 at, float apart, Vector4 shape, Vector2 seed)
    {
        float bowl = (1 - apart) / 1.5f;
        Vector2 first = (at - new Vector2(apart, 0)) / bowl, second = (at + new Vector2(apart, 0)) / bowl;
        float r = (first * new Vector2(1, shape.Z)).Length();
        if (apart > 0)
        {
            float other = (second * new Vector2(shape.Z, 1)).Length(), share = Math.Clamp(.5f + .5f * (other - r) / .3f, 0, 1);
            r = float.Lerp(other, r, share) - .3f * share * (1 - share);
        }
        return r * (.82f + .36f * Billow(at * 3.9f + seed));
    }

    private static float Hash(Vector2 cell)
    {
        float value = MathF.Sin(cell.X * 127.1f + cell.Y * 311.7f) * 43758.5453f;
        return value - MathF.Floor(value);
    }

    private static float Billow(Vector2 p)
    {
        Vector2 cell = new(MathF.Floor(p.X), MathF.Floor(p.Y)), part = p - cell;
        part = part * part * (new Vector2(3) - 2 * part);
        return float.Lerp(float.Lerp(Hash(cell), Hash(cell + Vector2.UnitX), part.X), float.Lerp(Hash(cell + Vector2.UnitY), Hash(cell + Vector2.One), part.X), part.Y);
    }

    private static float Smooth(float low, float high, float value)
    {
        float share = Math.Clamp((value - low) / (high - low), 0, 1);
        return share * share * (3 - 2 * share);
    }

    /// <summary>The finished picture with its smaller versions.</summary>
    internal GraphicsTextureData Finish()
    {
        var mips = new GraphicsTextureMipData[Mips];
        byte[] cover = new byte[Texels * Texels], shade = new byte[Texels * Texels];
        for (int i = 0; i < cover.Length; i++)
        {
            if (_cover[i] <= 0) continue;
            cover[i] = (byte)Math.Clamp(_cover[i] * 255 + .5f, 0, 255);
            shade[i] = (byte)Math.Clamp(_shade[i] * (255 / Brightest) + .5f, 0, 255);
        }
        for (int level = 0, size = Texels; level < Mips; level++, size /= 2)
        {
            if (level > 0) (cover, shade) = (Halve(cover, size), Halve(shade, size));
            var blocks = new byte[size * size];
            for (int block = 0; block < blocks.Length / 16; block++)
            {
                int start = block / (size / 4) * 4 * size + block % (size / 4) * 4;
                Encode(cover, start, size, blocks.AsSpan(block * 16, 8));
                Encode(shade, start, size, blocks.AsSpan(block * 16 + 8, 8));
            }
            mips[level] = new(size, size, size * 4, blocks);
        }
        return new(new(Texels, Texels, GraphicsTextureFormat.Bc5Unorm, GraphicsTextureColorSpace.Linear, Mips) { DeferUploadWait = true }, mips);
    }

    private static byte[] Halve(byte[] finer, int size)
    {
        var pixels = new byte[size * size];
        for (int y = 0; y < size; y++)
        {
            ReadOnlySpan<byte> upper = finer.AsSpan(y * 4 * size, size * 2), lower = finer.AsSpan((y * 2 + 1) * size * 2, size * 2);
            Span<byte> row = pixels.AsSpan(y * size, size);
            for (int x = 0; x < row.Length; x++) row[x] = (byte)((upper[x * 2] + upper[x * 2 + 1] + lower[x * 2] + lower[x * 2 + 1] + 2) >> 2);
        }
        return pixels;
    }

    // One channel of a block of BC5: the largest and the smallest value, and for each texel one of eight steps between them.
    internal static void Encode(ReadOnlySpan<byte> pixels, int start, int stride, Span<byte> block)
    {
        int low = 255, high = 0;
        for (int row = 0; row < 4; row++)
        for (int column = 0; column < 4; column++)
        {
            int value = pixels[start + row * stride + column];
            low = Math.Min(low, value); high = Math.Max(high, value);
        }
        block.Clear();
        (block[0], block[1]) = ((byte)high, (byte)low);
        if (high == low) return;
        ulong steps = 0;
        for (int i = 0; i < 16; i++)
        {
            int value = pixels[start + i / 4 * stride + i % 4], step = ((high - value) * 14 + (high - low)) / (2 * (high - low));
            // Zero is the largest value, one is the smallest, and the others lie in between from two to seven.
            steps |= (ulong)(step == 0 ? 0 : step == 7 ? 1 : step + 1) << i * 3;
        }
        for (int i = 0; i < 6; i++) block[2 + i] = (byte)(steps >> i * 8);
    }
}
