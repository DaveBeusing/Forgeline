using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>Whether sun, shadows and small lights light the air. It needs <see cref="GraphicsAtmosphereSettings"/>, shadows and a finish in steps.</summary>
public enum AirLightQuality { Off, Normal, High }

/// <summary>A round cloud of dust or smoke that thickens the air.</summary>
/// <param name="Density">Share of the light that it takes away per meter in its middle.</param>
public readonly record struct GraphicsAirCloud(Vector3 Center, float Radius, float Density);

/// <summary>What lights the air of one frame, and what is in it besides the haze of the atmosphere.</summary>
public sealed class GraphicsAirFrame
{
    public const int MaximumClouds = 32;
    /// <summary>Between these distances of the camera from its target the effect fades out, so that the overview stays clear.</summary>
    public const float FadeStart = 700, FadeEnd = 1800;

    private readonly GraphicsAirCloud[] _clouds = new GraphicsAirCloud[MaximumClouds];
    private int _count;

    public Matrix4x4 ViewProjection { get; set; } = Matrix4x4.Identity;
    public Vector3 CameraPosition { get; set; }
    /// <summary>Distance from the camera to its target in meters.</summary>
    public float CameraDistance { get; set; } = 1;
    /// <summary>Changes when another match is shown. Air of earlier frames is then worthless.</summary>
    public ulong Scene { get; set; }
    /// <summary>Moves the fog on low ground.</summary>
    public float Seconds { get; set; }
    public Vector3 DirectionToSun { get; set; } = Vector3.UnitY;
    /// <summary>Light that fog, dust and smoke send to the camera, against how much they take away.</summary>
    public Vector3 SunColor { get; set; }
    /// <summary>The same for the light of the sky.</summary>
    public Vector3 SkyColor { get; set; }
    /// <summary>How much the haze shows the difference between sun and shadow. It never makes the haze as a whole brighter.</summary>
    public float HazeContrast { get; set; } = 1;
    public float SmallLights { get; set; }
    /// <summary>Fog below a height, per meter. It thins out above by <see cref="LowFogFalloff"/> per meter.</summary>
    public float LowFogDensity { get; set; }
    public float LowFogHeight { get; set; }
    public float LowFogFalloff { get; set; } = .1f;
    /// <summary>However dense the air, it never adds more light than this.</summary>
    public float MostLight { get; set; } = .2f;
    /// <summary>However dense the air, it never hides more than this share.</summary>
    public float MostCover { get; set; } = .3f;

    /// <summary>Memory of the air on the card: the cells of this frame and of the one before, and their sum.</summary>
    public static long BytesFor(AirLightQuality quality) =>
        quality == AirLightQuality.Off ? 0 : 3L * D3D12GraphicsDevice.AirSize.Of(quality).TextureWidth * D3D12GraphicsDevice.AirSize.Of(quality).TextureHeight * 8;

    public ReadOnlySpan<GraphicsAirCloud> Clouds => _clouds.AsSpan(0, _count);

    public void ClearClouds() => _count = 0;

    public void Add(in GraphicsAirCloud cloud)
    {
        if (_count == MaximumClouds) throw new InvalidOperationException("The limit of clouds in the air is reached.");
        _clouds[_count++] = cloud;
    }

    public float Strength
    {
        get
        {
            float share = Math.Clamp((CameraDistance - FadeStart) / (FadeEnd - FadeStart), 0, 1);
            return 1 - share * share * (3 - 2 * share);
        }
    }

    internal void Validate()
    {
        if (!Matrix4x4.Invert(ViewProjection, out Matrix4x4 inverse) || !float.IsFinite(inverse.M11 + inverse.M22 + inverse.M33 + inverse.M44) ||
            !float.IsFinite(CameraPosition.LengthSquared()) || !(CameraDistance > 0) || !float.IsFinite(CameraDistance))
            throw new ArgumentException("Lit air needs a perspective camera.");
        if (!float.IsFinite(DirectionToSun.LengthSquared()) || DirectionToSun.LengthSquared() < .5f || !IsLight(SunColor) || !IsLight(SkyColor) || !IsAmount(SmallLights) || !IsAmount(HazeContrast) ||
            !IsAmount(LowFogDensity) || !float.IsFinite(LowFogHeight) || !IsAmount(LowFogFalloff) || !float.IsFinite(Seconds) || !(MostLight > 0) || !(MostCover is > 0 and <= 1))
            throw new ArgumentException("The light of the air needs finite values that are not negative.");
        foreach (ref readonly GraphicsAirCloud cloud in Clouds)
            if (!float.IsFinite(cloud.Center.LengthSquared()) || !(cloud.Radius > 0) || !float.IsFinite(cloud.Radius) || !IsAmount(cloud.Density))
                throw new ArgumentException("A cloud in the air needs a finite place, a radius and a density.");
    }

    private static bool IsAmount(float value) => float.IsFinite(value) && value >= 0;
    private static bool IsLight(Vector3 value) => IsAmount(value.X) && IsAmount(value.Y) && IsAmount(value.Z);
}
