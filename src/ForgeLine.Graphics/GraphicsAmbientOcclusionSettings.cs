using System.Numerics;

namespace ForgeLine.Graphics;

public enum AmbientOcclusionQuality { Disabled, Low, High, Ultra }

/// <summary>Darkens the sky light in corners and under objects. Glow and the interface never change, and direct light only with contact shadows.</summary>
public readonly record struct GraphicsAmbientOcclusionSettings(AmbientOcclusionQuality Quality)
{
    /// <summary>Also takes the sunlight from places right behind an edge, where the shadow maps are too coarse.</summary>
    public bool ContactShadows { get; init; }
    public bool Enabled => Quality != AmbientOcclusionQuality.Disabled;
    /// <summary>Planes through the view direction in which the horizon is searched.</summary>
    public int Slices => Quality switch { AmbientOcclusionQuality.Low => 2, AmbientOcclusionQuality.High => 3, AmbientOcclusionQuality.Ultra => 4, _ => 0 };
    /// <summary>Depth samples to either side of a pixel in every plane.</summary>
    public int Steps => Quality switch { AmbientOcclusionQuality.Low => 3, AmbientOcclusionQuality.High => 5, AmbientOcclusionQuality.Ultra => 8, _ => 0 };

    public void Validate()
    {
        if (!Enum.IsDefined(Quality)) throw new ArgumentOutOfRangeException(nameof(Quality));
        if (ContactShadows && !Enabled) throw new ArgumentException("Contact shadows come with the ambient occlusion.");
    }
}

/// <summary>What the occlusion needs to turn scene depth into positions.</summary>
/// <param name="Focal">Horizontal and vertical scale of the projection.</param>
/// <param name="DepthRange">-M33 and M43 of the projection.</param>
/// <param name="CameraDistance">Distance from the camera to its target in meters.</param>
public readonly record struct GraphicsAmbientOcclusionView(Vector2 Focal, Vector2 DepthRange, float CameraDistance)
{
    /// <summary>Towards the sun: right, up and away from the camera. Without it there are no contact shadows.</summary>
    public Vector3 ToLight { get; init; }

    public static GraphicsAmbientOcclusionView From(in Matrix4x4 projection, float cameraDistance) =>
        new(new(projection.M11, projection.M22), new(-projection.M33, projection.M43), cameraDistance);

    public static GraphicsAmbientOcclusionView From(in Matrix4x4 projection, float cameraDistance, in Matrix4x4 view, Vector3 directionToLight)
    {
        Vector3 seen = Vector3.Normalize(Vector3.TransformNormal(directionToLight, view));
        return From(projection, cameraDistance) with { ToLight = new(seen.X, seen.Y, -seen.Z) };
    }

    /// <summary>How far away an object may still darken a point, in meters. From high up only larger shapes are visible.</summary>
    public float Radius => Math.Clamp(CameraDistance * 0.025f, 2, 8);

    public void Validate()
    {
        if (!float.IsFinite(Focal.X) || Focal.X <= 0 || !float.IsFinite(Focal.Y) || Focal.Y <= 0 ||
            !float.IsFinite(DepthRange.X) || !float.IsFinite(DepthRange.Y) || DepthRange.Y <= 0 ||
            !float.IsFinite(CameraDistance) || CameraDistance <= 0 || !float.IsFinite(ToLight.X + ToLight.Y + ToLight.Z))
            throw new ArgumentException("The occlusion needs a perspective projection with reversed depth.");
    }
}

public readonly record struct GraphicsAmbientOcclusionDiagnostics(AmbientOcclusionQuality Quality, bool Applied, long TargetBytes);
