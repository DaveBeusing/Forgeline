using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>
/// Depth of the scene runs from one at the near plane to zero far away. Floating-point numbers are densest around
/// zero, so distant surfaces stay apart. Shadow maps use the usual direction, because their depth is linear.
/// The shader side is in Depth.hlsli.
/// </summary>
public static class GraphicsDepth
{
    public const float Near = 1;
    /// <summary>Also the value of pixels that show nothing.</summary>
    public const float Background = 0;

    public static Matrix4x4 CreatePerspectiveFieldOfView(float verticalRadians, float aspectRatio, float nearPlane, float farPlane)
    {
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(verticalRadians, aspectRatio, nearPlane, farPlane);
        projection.M33 = nearPlane / (farPlane - nearPlane);
        projection.M43 = farPlane * projection.M33;
        return projection;
    }
}
