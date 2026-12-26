using System.Numerics;

namespace ForgeLine.Graphics;

public enum AmbientOcclusionQuality { Disabled, Low, High }

/// <summary>Darkens the sky light in corners and under objects. Direct light, glow and the interface never change.</summary>
public readonly record struct GraphicsAmbientOcclusionSettings(AmbientOcclusionQuality Quality)
{
    public bool Enabled => Quality != AmbientOcclusionQuality.Disabled;
    /// <summary>Planes through the view direction in which the horizon is searched.</summary>
    public int Slices => Quality switch { AmbientOcclusionQuality.Low => 2, AmbientOcclusionQuality.High => 3, _ => 0 };
    /// <summary>Depth samples to either side of a pixel in every plane.</summary>
    public int Steps => Quality switch { AmbientOcclusionQuality.Low => 3, AmbientOcclusionQuality.High => 5, _ => 0 };

    public void Validate()
    {
        if (!Enum.IsDefined(Quality)) throw new ArgumentOutOfRangeException(nameof(Quality));
    }
}

/// <summary>What the occlusion needs to turn scene depth into positions.</summary>
/// <param name="Focal">Horizontal and vertical scale of the projection.</param>
/// <param name="DepthRange">-M33 and M43 of the projection.</param>
/// <param name="CameraDistance">Distance from the camera to its target in meters.</param>
public readonly record struct GraphicsAmbientOcclusionView(Vector2 Focal, Vector2 DepthRange, float CameraDistance)
{
    public static GraphicsAmbientOcclusionView From(in Matrix4x4 projection, float cameraDistance) =>
        new(new(projection.M11, projection.M22), new(-projection.M33, projection.M43), cameraDistance);

    /// <summary>How far away an object may still darken a point, in meters. From high up only larger shapes are visible.</summary>
    public float Radius => Math.Clamp(CameraDistance * 0.02f, 1.5f, 6);

    public void Validate()
    {
        if (!float.IsFinite(Focal.X) || Focal.X <= 0 || !float.IsFinite(Focal.Y) || Focal.Y <= 0 ||
            !float.IsFinite(DepthRange.X) || !float.IsFinite(DepthRange.Y) || DepthRange.Y <= 0 ||
            !float.IsFinite(CameraDistance) || CameraDistance <= 0)
            throw new ArgumentException("The occlusion needs a perspective projection with reversed depth.");
    }
}

public readonly record struct GraphicsAmbientOcclusionDiagnostics(AmbientOcclusionQuality Quality, bool Applied, long TargetBytes);
