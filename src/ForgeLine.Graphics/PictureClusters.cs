using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>
/// Balls in the clusters of the picture: tiles, and slices by distance that cover only the part of the view that holds balls.
/// The same as LocalLightClusters.cs.hlsl, for frames that cannot compute, and for tests.
/// </summary>
internal readonly ref struct PictureClusters
{
    internal const int TilesX = GraphicsLocalLightFrame.TilesX, TilesY = GraphicsLocalLightFrame.TilesY, Slices = GraphicsLocalLightFrame.Slices;
    internal const int WordsPerCluster = GraphicsLocalLightFrame.WordsPerCluster;
    private const float PictureShare = .9375f;
    private readonly ReadOnlySpan<float> _balls;
    private readonly int _stride;
    private readonly Matrix4x4 _view;

    /// <param name="balls">Place and radius are the first four numbers of each.</param>
    /// <param name="stride">Numbers from one ball to the next.</param>
    internal PictureClusters(in Matrix4x4 view, ReadOnlySpan<float> balls, int stride)
    {
        _view = view;
        _balls = balls;
        _stride = stride;
        (Scale, Nearest) = (0, 1);
        if (balls.IsEmpty) return;
        float low = float.MaxValue, high = 0;
        for (int i = 0; i < Count; i++)
        {
            float distance = Row(Place(i), 4), reach = Reach(i);
            low = MathF.Min(low, distance - reach);
            high = MathF.Max(high, distance + reach);
        }
        low = MathF.Max(low, .5f);
        high = MathF.Max(high, low * 1.01f);
        (Scale, Nearest) = (Slices / MathF.Log2(high / low) * .9999f, low);
    }

    /// <summary>Slices per doubling of the distance.</summary>
    internal float Scale { get; }
    internal float Nearest { get; }
    internal int Count => _balls.Length / _stride;

    private Vector3 Place(int number) => new(_balls.Slice(number * _stride, 3));
    private float Reach(int number) => _balls[number * _stride + 3] * 1.002f + .01f;

    private float Row(Vector3 at, int column) => column switch
    {
        1 => at.X * _view.M11 + at.Y * _view.M21 + at.Z * _view.M31 + _view.M41,
        2 => at.X * _view.M12 + at.Y * _view.M22 + at.Z * _view.M32 + _view.M42,
        _ => at.X * _view.M14 + at.Y * _view.M24 + at.Z * _view.M34 + _view.M44
    };

    internal void Write(Span<uint> clusters)
    {
        clusters[..(GraphicsLocalLightFrame.ClusterCount * WordsPerCluster)].Clear();
        (float scale, float nearest) = (Scale, Nearest);
        var stretch = new Vector2(new Vector3(_view.M11, _view.M21, _view.M31).Length(), new Vector3(_view.M12, _view.M22, _view.M32).Length());
        for (int number = 0; number < Count; number++)
        {
            Vector3 position = Place(number);
            float radius = Reach(number), distance = Row(position, 4);
            float low = MathF.Max(distance - radius, nearest), high = distance + radius;
            if (high < low) continue;
            var center = new Vector2(Row(position, 1), Row(position, 2));
            int last = Slice(high);
            for (int slice = Slice(low); slice <= last; slice++)
            {
                float near = Math.Clamp(nearest * MathF.Pow(2, slice / scale), low, high), far = Math.Clamp(nearest * MathF.Pow(2, (slice + 1) / scale), low, high);
                float away = distance - Math.Clamp(distance, near, far);
                Vector2 reach = MathF.Sqrt(MathF.Max(radius * radius - away * away, 0)) * stretch, left = center - reach, right = center + reach;
                int left2 = TileX(left.X / (left.X < 0 ? near : far)), right2 = TileX(right.X / (right.X < 0 ? far : near));
                int top = TileY(right.Y / (right.Y < 0 ? far : near)), bottom = TileY(left.Y / (left.Y < 0 ? near : far));
                for (int y = top; y <= bottom; y++)
                for (int x = left2; x <= right2; x++)
                {
                    Span<uint> cluster = clusters.Slice(((slice * TilesY + y) * TilesX + x) * WordsPerCluster, WordsPerCluster);
                    cluster[0] |= 1u << (number / 32);
                    cluster[1 + number / 32] |= 1u << (number % 32);
                }
            }
        }

        int Slice(float at) => (int)Math.Clamp(MathF.Floor(MathF.Log2(at / nearest) * scale), 0, Slices - 1);
        static int TileX(float at) => (int)Math.Clamp(MathF.Floor((at * PictureShare * .5f + .5f) * TilesX), 0, TilesX - 1);
        static int TileY(float at) => (int)Math.Clamp(MathF.Floor((.5f - at * PictureShare * .5f) * TilesY), 0, TilesY - 1);
    }

    /// <summary>The cluster in which a shader looks for the balls around a place, or -1.</summary>
    internal int At(Vector3 position)
    {
        if (Count == 0) return -1;
        float distance = Row(position, 4), slice = MathF.Log2(MathF.Max(distance / Nearest, 1e-6f)) * Scale;
        if (slice is < 0 or >= Slices) return -1;
        int x = (int)Math.Clamp((Row(position, 1) / distance * PictureShare * .5f + .5f) * TilesX, 0, TilesX - 1);
        int y = (int)Math.Clamp((.5f - Row(position, 2) / distance * PictureShare * .5f) * TilesY, 0, TilesY - 1);
        return ((int)slice * TilesY + y) * TilesX + x;
    }
}
