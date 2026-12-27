using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Presentation;

/// <summary>
/// One kind of cover on a square of ground, as the graphics card reads it. The blades themselves come from a shared
/// mesh; the patch says where they may stand and where they lie flat.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GroundCoverPatch
{
    internal const float SizeMeters = 4;
    /// <summary>A patch has 8 x 8 squares of half a meter. Each has one bit in <see cref="Present"/> and in <see cref="Flat"/>.</summary>
    internal const int Squares = 8;
    internal const float SquareMeters = SizeMeters / Squares;
    internal const int Stride = 64;

    internal Vector2 Origin;
    /// <summary>Direction of the rows of a field.</summary>
    internal float RowYaw;
    /// <summary>Moves the blades of the shared mesh, so that no two patches look the same.</summary>
    internal float Shift;
    /// <summary>Ground at the corners (0, 0), (1, 0), (0, 1) and (1, 1).</summary>
    internal Vector4 Heights;
    internal ulong Present;
    internal ulong Flat;
    /// <summary>Ground color at the same corners. The highest byte of the first one is the kind.</summary>
    internal uint Color0, Color1, Color2, Color3;

    internal readonly GroundCoverKind Kind => (GroundCoverKind)(Color0 >> 24);

    /// <summary>Colors are linear. The square root keeps enough steps for dark ground.</summary>
    internal static uint Pack(Vector3 color)
    {
        static uint Channel(float value) => (uint)MathF.Round(MathF.Sqrt(Math.Clamp(value, 0, 1)) * 255);
        return Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16;
    }
}

/// <summary>A square of 8 x 8 patches that is built, kept and culled as a whole.</summary>
internal sealed record GroundCoverCell(int X, int Z, GroundCoverPatch[] Patches, float LowestGround, float HighestGround)
{
    internal const int Side = 8;
    internal const float SizeMeters = Side * GroundCoverPatch.SizeMeters;
    internal World.AxisAlignedBounds Bounds => new(new(X * SizeMeters, LowestGround, Z * SizeMeters),
        new((X + 1) * SizeMeters, HighestGround + GroundCoverSettings.MaximumHeightMeters, (Z + 1) * SizeMeters));
}

/// <summary>A rotated rectangle on the ground. Yaw 0 points its depth to +Z.</summary>
internal readonly record struct GroundFootprint(Vector2 Center, float HalfWidth, float HalfDepth, float Yaw)
{
    internal bool Contains(Vector2 point)
    {
        (float sine, float cosine) = MathF.SinCos(Yaw);
        Vector2 offset = point - Center;
        return MathF.Abs(offset.X * cosine - offset.Y * sine) <= HalfWidth && MathF.Abs(offset.X * sine + offset.Y * cosine) <= HalfDepth;
    }

    internal Vector2 Extent
    {
        get
        {
            (float sine, float cosine) = MathF.SinCos(Yaw);
            return new(MathF.Abs(cosine) * HalfWidth + MathF.Abs(sine) * HalfDepth, MathF.Abs(sine) * HalfWidth + MathF.Abs(cosine) * HalfDepth);
        }
    }
}
