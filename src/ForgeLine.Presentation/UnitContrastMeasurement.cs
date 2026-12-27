using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>How far units stand out from one ground. Differences are in CIELAB, where one step is just visible.</summary>
/// <param name="Lightness">Difference in lightness alone, 0 to 100. Below zero, units are darker than the ground.</param>
/// <param name="Color">Average difference of a unit's pixels from the ground, in lightness and hue together.</param>
/// <param name="WeakestColor">The same for the unit that stands out least.</param>
public readonly record struct UnitContrast(string Ground, int Units, float Lightness, float Color, float WeakestColor);

/// <summary>Compares the pixels of units with the ground around them in a finished picture.</summary>
internal static class UnitContrastMeasurement
{
    private const float UnitShare = .55f, InnerRing = 1.15f, OuterRing = 1.6f;

    /// <summary>Units whose surroundings are not completely inside the picture are left out, as are those under a panel.</summary>
    internal static UnitContrast[] Measure(ReadOnlySpan<byte> rgba, int width, int height, in Matrix4x4 viewProjection,
        IEnumerable<(string Ground, AxisAlignedBounds Bounds)> units, ReadOnlySpan<(int Left, int Top, int Right, int Bottom)> panels)
    {
        if (rgba.Length != checked(width * height * 4)) throw new ArgumentException("The picture does not match its size.", nameof(rgba));
        var found = new Dictionary<string, List<(float Lightness, float Color)>>(StringComparer.Ordinal);
        foreach (var (ground, bounds) in units)
        {
            if (!TryProject(bounds, viewProjection, width, height, out Vector2 center, out Vector2 half)) continue;
            Vector2 low = center - half * OuterRing, high = center + half * OuterRing;
            if (low.X < 0 || low.Y < 0 || high.X > width - 1 || high.Y > height - 1) continue;
            bool covered = false;
            foreach (var panel in panels)
                covered |= low.X < panel.Right && high.X > panel.Left && low.Y < panel.Bottom && high.Y > panel.Top;
            if (covered) continue;
            var pixels = Pixels(rgba, width, low, high, center, half);
            Vector3 unit = Vector3.Zero, around = Vector3.Zero;
            int unitPixels = 0, groundPixels = 0;
            foreach (var (color, inside) in pixels)
            {
                if (inside) { unit += color; unitPixels++; }
                else { around += color; groundPixels++; }
            }
            if (unitPixels == 0 || groundPixels == 0) continue;
            Vector3 surroundings = ToLab(around / groundPixels);
            // Pixel by pixel, because a bright rim on a dark hull must not cancel out.
            float sum = 0;
            foreach (var (color, inside) in pixels)
                if (inside) sum += Vector3.Distance(ToLab(color), surroundings);
            if (!found.TryGetValue(ground, out var list)) found.Add(ground, list = []);
            list.Add((ToLab(unit / unitPixels).X - surroundings.X, sum / unitPixels));
        }
        return [.. found.Select(static entry => new UnitContrast(entry.Key, entry.Value.Count, entry.Value.Average(static value => value.Lightness),
            entry.Value.Average(static value => value.Color), entry.Value.Min(static value => value.Color)))];
    }

    // An ellipse in the middle belongs to the unit, a ring around it to the ground.
    private static List<(Vector3 Color, bool Inside)> Pixels(ReadOnlySpan<byte> rgba, int width, Vector2 low, Vector2 high, Vector2 center, Vector2 half)
    {
        var pixels = new List<(Vector3, bool)>();
        for (int y = (int)low.Y; y <= (int)high.Y; y++)
        for (int x = (int)low.X; x <= (int)high.X; x++)
        {
            float distance = ((new Vector2(x + .5f, y + .5f) - center) / half).Length();
            bool inside = distance <= UnitShare;
            if (!inside && distance is < InnerRing or > OuterRing) continue;
            int offset = (y * width + x) * 4;
            pixels.Add((ToLinear(rgba[offset], rgba[offset + 1], rgba[offset + 2]), inside));
        }
        return pixels;
    }

    private static bool TryProject(in AxisAlignedBounds bounds, in Matrix4x4 viewProjection, int width, int height, out Vector2 center, out Vector2 half)
    {
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector4 clip = Vector4.Transform(new Vector4((corner & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X,
                (corner & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y, (corner & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z, 1), viewProjection);
            if (clip.W <= 0) { center = half = default; return false; }
            Vector2 position = new((clip.X / clip.W * .5f + .5f) * width, (.5f - clip.Y / clip.W * .5f) * height);
            low = Vector2.Min(low, position); high = Vector2.Max(high, position);
        }
        center = (low + high) / 2;
        half = Vector2.Max((high - low) / 2, new(1.5f));
        return true;
    }

    private static Vector3 ToLinear(byte red, byte green, byte blue)
    {
        return new(Decode(red), Decode(green), Decode(blue));
        static float Decode(byte value)
        {
            float share = value / 255f;
            return share <= .04045f ? share / 12.92f : MathF.Pow((share + .055f) / 1.055f, 2.4f);
        }
    }

    internal static Vector3 ToLab(Vector3 linear)
    {
        float x = Curve(Vector3.Dot(linear, new(.4124f, .3576f, .1805f)) / .9505f);
        float y = Curve(Vector3.Dot(linear, new(.2126f, .7152f, .0722f)));
        float z = Curve(Vector3.Dot(linear, new(.0193f, .1192f, .9505f)) / 1.089f);
        return new(116 * y - 16, 500 * (x - y), 200 * (y - z));
        static float Curve(float value) => value > .008856f ? MathF.Cbrt(value) : 7.787f * value + 16 / 116f;
    }
}
