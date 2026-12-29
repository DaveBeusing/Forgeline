using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

public enum AtmosphereQuality { Disabled, Distance, Height }

/// <summary>Visual extinction only; contains no intelligence or gameplay visibility.</summary>
public readonly record struct GraphicsAtmosphereSettings(
    AtmosphereQuality Quality, Vector3 Color, float Density, float StartDistance,
    float BaseHeight, float HeightFalloff, float MaximumOpacity, float ZoomCompensation)
{
    public GraphicsLocalHazeSettings? LocalHaze { get; init; }
    /// <summary>Light in the air on top of the haze. It only shows with shadows and a finish in steps, and never in recorded evidence.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public AirLightQuality Air { get; init; }
    internal bool LightsAir => Enabled && Air != AirLightQuality.Off;
    public bool Enabled => Quality != AtmosphereQuality.Disabled;
    public static GraphicsAtmosphereSettings Default => new(AtmosphereQuality.Disabled,
        new(0.58f, 0.66f, 0.76f), 0.0005f, 100, 0, 0.02f, 0.5f, 0.75f);

    /// <summary>
    /// Density for one zoom distance. Beyond the tactical range it falls with the distance, so
    /// the map keeps the haze it has there instead of disappearing behind it.
    /// </summary>
    public float EffectiveDensity(float cameraDistance)
    {
        const float TacticalRange = 1200;
        float compensation = Math.Clamp(420 / cameraDistance, 0.35f, 2);
        float density = Density * float.Lerp(1, compensation, ZoomCompensation);
        return cameraDistance > TacticalRange ? density * (TacticalRange / cameraDistance) : density;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Quality)) throw new ArgumentOutOfRangeException(nameof(Quality));
        if (!Enum.IsDefined(Air)) throw new ArgumentOutOfRangeException(nameof(Air));
        Range(Color.X, 0, 4, nameof(Color)); Range(Color.Y, 0, 4, nameof(Color)); Range(Color.Z, 0, 4, nameof(Color));
        Range(Density, 0, 0.01f, nameof(Density)); Range(StartDistance, 0, 2000, nameof(StartDistance));
        Range(BaseHeight, -1000, 10000, nameof(BaseHeight)); Range(HeightFalloff, 0, 0.1f, nameof(HeightFalloff));
        Range(MaximumOpacity, 0, 0.65f, nameof(MaximumOpacity)); Range(ZoomCompensation, 0, 1, nameof(ZoomCompensation));
        LocalHaze?.Validate();
    }

    private static void Range(float value, float min, float max, string name)
    {
        if (!float.IsFinite(value) || value < min || value > max) throw new ArgumentOutOfRangeException(name);
    }
}

public readonly record struct GraphicsAtmosphereView(Matrix4x4 InverseViewProjection, Vector3 CameraPosition, float CameraDistance)
{
    public void Validate()
    {
        Matrix4x4 matrix = InverseViewProjection;
        foreach (float value in MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref matrix, 1)))
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(InverseViewProjection));
        if (!Matrix4x4.Invert(matrix, out _) || !float.IsFinite(CameraPosition.X) ||
            !float.IsFinite(CameraPosition.Y) || !float.IsFinite(CameraPosition.Z) ||
            !float.IsFinite(CameraDistance) || CameraDistance <= 0 || CameraDistance > 100000)
            throw new ArgumentOutOfRangeException(nameof(CameraPosition));
    }
}

public readonly record struct GraphicsAtmosphereDiagnostics(AtmosphereQuality Quality, bool Applied,
    int DepthDescriptors, long AdditionalTargetBytes, float EffectiveDensity, ulong CpuSubmission,
    ulong GpuSubmissionFence, double? CompositionGpuMilliseconds, string? UnavailableReason)
{
    public long RequiredScenePayloadBytes { get; init; }
    public GraphicsLocalHazeSettings? LocalHaze { get; init; }
    public int MaximumLocalDensityEvaluations { get; init; }
}
