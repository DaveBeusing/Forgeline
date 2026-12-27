using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly struct ViewFrustum
{
    private readonly Plane _left;
    private readonly Plane _right;
    private readonly Plane _bottom;
    private readonly Plane _top;
    // Either may be the near plane: scene depth runs backwards, the depth of shadow maps does not.
    private readonly Plane _zero;
    private readonly Plane _one;

    private ViewFrustum(
        Plane left,
        Plane right,
        Plane bottom,
        Plane top,
        Plane zero,
        Plane one)
    {
        _left = left;
        _right = right;
        _bottom = bottom;
        _top = top;
        _zero = zero;
        _one = one;
    }

    public static ViewFrustum FromViewProjection(Matrix4x4 matrix) =>
        new(
            Normalize(
                new Plane(
                    matrix.M11 + matrix.M14,
                    matrix.M21 + matrix.M24,
                    matrix.M31 + matrix.M34,
                    matrix.M41 + matrix.M44)),
            Normalize(
                new Plane(
                    -matrix.M11 + matrix.M14,
                    -matrix.M21 + matrix.M24,
                    -matrix.M31 + matrix.M34,
                    -matrix.M41 + matrix.M44)),
            Normalize(
                new Plane(
                    matrix.M12 + matrix.M14,
                    matrix.M22 + matrix.M24,
                    matrix.M32 + matrix.M34,
                    matrix.M42 + matrix.M44)),
            Normalize(
                new Plane(
                    -matrix.M12 + matrix.M14,
                    -matrix.M22 + matrix.M24,
                    -matrix.M32 + matrix.M34,
                    -matrix.M42 + matrix.M44)),
            Normalize(
                new Plane(
                    matrix.M13,
                    matrix.M23,
                    matrix.M33,
                    matrix.M43)),
            Normalize(
                new Plane(
                    matrix.M14 - matrix.M13,
                    matrix.M24 - matrix.M23,
                    matrix.M34 - matrix.M33,
                    matrix.M44 - matrix.M43)));

    internal const int PlaneCount = 6;

    /// <summary>The sides, which come first, reject most.</summary>
    internal void CopyPlanes(Span<Plane> planes)
    {
        planes[0] = _left; planes[1] = _right; planes[2] = _bottom; planes[3] = _top; planes[4] = _near; planes[5] = _far;
    }

    public bool Intersects(AxisAlignedBounds bounds) =>
        IsInside(_left, bounds) &&
        IsInside(_right, bounds) &&
        IsInside(_bottom, bounds) &&
        IsInside(_top, bounds) &&
        IsInside(_zero, bounds) &&
        IsInside(_one, bounds);

    private static bool IsInside(Plane plane, AxisAlignedBounds bounds)
    {
        Vector3 positive = new(
            plane.Normal.X >= 0.0f
                ? bounds.Maximum.X
                : bounds.Minimum.X,
            plane.Normal.Y >= 0.0f
                ? bounds.Maximum.Y
                : bounds.Minimum.Y,
            plane.Normal.Z >= 0.0f
                ? bounds.Maximum.Z
                : bounds.Minimum.Z);

        return Vector3.Dot(plane.Normal, positive) + plane.D >= 0.0f;
    }

    private static Plane Normalize(Plane plane)
    {
        float length = plane.Normal.Length();
        if (!float.IsFinite(length) || length <= float.Epsilon)
        {
            throw new ArgumentException(
                "View-projection matrix produced an invalid frustum plane.");
        }

        float inverseLength = 1.0f / length;
        return new Plane(
            plane.Normal * inverseLength,
            plane.D * inverseLength);
    }
}
