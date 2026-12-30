using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>The camera of one frame, as temporal antialiasing needs it.</summary>
/// <param name="CameraDistance">Distance from the camera to its target in meters.</param>
/// <param name="Scene">Changes when another match is shown. Older pictures are then worthless.</param>
public readonly record struct GraphicsTemporalView(Matrix4x4 ViewProjection, Vector2 DepthRange, Vector3 CameraPosition, float CameraDistance, ulong Scene)
{
    public const int Shifts = 8;

    public void Validate()
    {
        if (!Matrix4x4.Invert(ViewProjection, out Matrix4x4 inverse) || !float.IsFinite(inverse.M11 + inverse.M22 + inverse.M33 + inverse.M44) ||
            !float.IsFinite(DepthRange.X) || !float.IsFinite(DepthRange.Y) || DepthRange.Y <= 0 ||
            !float.IsFinite(CameraPosition.LengthSquared()) || !float.IsFinite(CameraDistance) || CameraDistance <= 0)
            throw new ArgumentException("Temporal antialiasing needs a perspective camera with reversed depth.");
    }

    /// <summary>True if the camera jumped, so that the two pictures have little in common.</summary>
    public bool IsCutFrom(in GraphicsTemporalView earlier)
    {
        float ratio = CameraDistance / earlier.CameraDistance;
        return Scene != earlier.Scene || ratio is > 1.5f or < 1 / 1.5f ||
            Vector3.Distance(CameraPosition, earlier.CameraPosition) > Math.Min(CameraDistance, earlier.CameraDistance) * 0.5f ||
            Vector3.Dot(Forward, earlier.Forward) < 0.9f;
    }

    private Vector3 Forward => Vector3.Normalize(new(ViewProjection.M14, ViewProjection.M24, ViewProjection.M34));

    /// <summary>A smaller world needs more shifts, so that each pixel of the window gets as many as at full size.</summary>
    public static int ShiftsFor(float scale) => (int)MathF.Ceiling(Shifts / (scale * scale));

    /// <summary>Shift of a picture in pixels, between minus and plus one half. The shifts cover a pixel evenly.</summary>
    public static Vector2 ShiftOf(int frame, int shifts = Shifts)
    {
        int index = (int)((uint)frame % (uint)shifts) + 1;
        return new(Radical(index, 2) - 0.5f, Radical(index, 3) - 0.5f);

        static float Radical(int value, int digits)
        {
            float result = 0, share = 1;
            for (; value > 0; value /= digits) result += value % digits * (share /= digits);
            return result;
        }
    }

    /// <summary>Turns clip positions of this picture into those of the earlier one. Uses doubles, because maps are several kilometers wide.</summary>
    public Matrix4x4 To(in GraphicsTemporalView earlier)
    {
        if (ViewProjection == earlier.ViewProjection) return Matrix4x4.Identity;
        // Solves ViewProjection * X = earlier with Gauss-Jordan elimination.
        Span<double> rows = stackalloc double[32];
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
            {
                rows[row * 8 + column] = ViewProjection[row, column];
                rows[row * 8 + 4 + column] = earlier.ViewProjection[row, column];
            }
        for (int column = 0; column < 4; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < 4; row++) if (Math.Abs(rows[row * 8 + column]) > Math.Abs(rows[pivot * 8 + column])) pivot = row;
            for (int i = 0; i < 8; i++) (rows[column * 8 + i], rows[pivot * 8 + i]) = (rows[pivot * 8 + i], rows[column * 8 + i]);
            double scale = 1 / rows[column * 8 + column];
            for (int i = 0; i < 8; i++) rows[column * 8 + i] *= scale;
            for (int row = 0; row < 4; row++)
            {
                double factor = rows[row * 8 + column];
                if (row == column || factor == 0) continue;
                for (int i = 0; i < 8; i++) rows[row * 8 + i] -= factor * rows[column * 8 + i];
            }
        }
        var result = new Matrix4x4();
        for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++) result[row, column] = (float)rows[row * 8 + 4 + column];
        return result;
    }
}

/// <summary>The cameras of this picture and of the one before.</summary>
public readonly record struct GraphicsMotionCamera(Matrix4x4 ViewProjection, Matrix4x4 EarlierViewProjection);

public readonly record struct GraphicsTemporalDiagnostics(bool Enabled, bool Applied, int BlendedFrames, long Resets, long TargetBytes);
