using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

public enum SceneToneMappingMode : byte
{
    None = 0,
    AcesFitted = 1
}

public readonly record struct SceneLightingSettings(
    Vector3 DirectionToLight,
    float DirectionalIntensity,
    Vector3 DirectionalColor,
    float AmbientIntensity,
    Vector3 AmbientColor,
    float Exposure,
    float GroundAmbientFactor,
    SceneToneMappingMode ToneMapping)
{
    internal const int ShaderConstantCount = 14;

    /// <summary>Extra sky light on units only, so that dark vehicles stand out from dark ground at night.</summary>
    public float UnitLight { get; init; }

    /// <summary>Color mood of the finished picture. Only linear scenes can show it.</summary>
    public GraphicsColorLook Look { get; init; } = GraphicsColorLook.Neutral;

    public static SceneLightingSettings Default =>
        new(
            Vector3.Normalize(
                new Vector3(
                    0.64f,
                    0.62f,
                    -0.45f)),
            3.00f,
            new Vector3(
                1.00f,
                0.88f,
                0.70f),
            0.36f,
            new Vector3(
                0.46f,
                0.60f,
                0.88f),
            1.20f,
            0.40f,
            SceneToneMappingMode.AcesFitted);

    /// <summary>Color of the sky at the horizon, up to 1. Without it the sky has the same light everywhere.</summary>
    public Vector3? Horizon { get; init; }

    /// <summary>How much snow lies on everything that faces up, from 0 to 1. The ground has its own materials for it.</summary>
    public float Snow { get; init; }
    /// <summary>How much moss grows on houses and walls, from 0 to 1.</summary>
    public float Moss { get; init; }
    /// <summary>Everything under the open sky is wet, and rain falls.</summary>
    public bool Rain { get; init; }

    /// <summary>Fog on low ground between hills, per meter. Only lit air shows it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public float LowFog { get; init; }

    /// <summary>Share of the sun that the middle of a passing cloud takes away. Zero leaves the sky open.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public float CloudShadow { get; init; }

    public void Validate()
    {
        if (!(Snow is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Snow));
        if (!(Moss is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Moss));
        if (Horizon is { } horizon)
        {
            ValidateColor(horizon, nameof(Horizon));
            if (MathF.Max(horizon.X, MathF.Max(horizon.Y, horizon.Z)) > 1) throw new ArgumentOutOfRangeException(nameof(Horizon));
        }
        ValidateNonNegative(UnitLight, nameof(UnitLight));
        ValidateNonNegative(LowFog, nameof(LowFog));
        ValidateNonNegative(CloudShadow, nameof(CloudShadow));
        Look.Validate();

        if (!IsFinite(
                DirectionToLight) ||
            DirectionToLight.LengthSquared() <
                1e-6f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DirectionToLight),
                "Scene light direction must be finite and non-zero.");
        }

        ValidateColor(
            DirectionalColor,
            nameof(DirectionalColor));
        ValidateColor(
            AmbientColor,
            nameof(AmbientColor));
        ValidateNonNegative(
            DirectionalIntensity,
            nameof(DirectionalIntensity));
        ValidateNonNegative(
            AmbientIntensity,
            nameof(AmbientIntensity));

        if (!float.IsFinite(
                Exposure) ||
            Exposure <= 0.0f ||
            Exposure > 16.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Exposure),
                "Scene exposure must be finite and in the range (0, 16].");
        }

        if (!float.IsFinite(
                GroundAmbientFactor) ||
            GroundAmbientFactor < 0.0f ||
            GroundAmbientFactor > 1.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(GroundAmbientFactor),
                "Ground ambient factor must be finite and in the range [0, 1].");
        }

        if (!Enum.IsDefined(
                ToneMapping))
        {
            throw new ArgumentOutOfRangeException(
                nameof(ToneMapping),
                ToneMapping,
                "Unsupported scene tone-mapping mode.");
        }
    }

    internal void WriteShaderConstants(
        Span<float> destination)
    {
        if (destination.Length <
            ShaderConstantCount)
        {
            throw new ArgumentException(
                $"Scene lighting constants require at least {ShaderConstantCount} floats.",
                nameof(destination));
        }

        Validate();

        Vector3 direction =
            Vector3.Normalize(
                DirectionToLight);

        destination[0] =
            direction.X;
        destination[1] =
            direction.Y;
        destination[2] =
            direction.Z;
        destination[3] =
            DirectionalIntensity;

        destination[4] =
            DirectionalColor.X;
        destination[5] =
            DirectionalColor.Y;
        destination[6] =
            DirectionalColor.Z;
        destination[7] =
            AmbientIntensity;

        destination[8] =
            AmbientColor.X;
        destination[9] =
            AmbientColor.Y;
        destination[10] =
            AmbientColor.Z;
        destination[11] =
            Exposure;

        destination[12] =
            GroundAmbientFactor + 2 * SkyLight.PackCover(Snow, Moss, Rain);
        destination[13] =
            (float)ToneMapping + 2 * SkyLight.Pack(Horizon);
    }

    private static void ValidateColor(
        in Vector3 color,
        string parameterName)
    {
        if (!IsFinite(
                color) ||
            color.X < 0.0f ||
            color.Y < 0.0f ||
            color.Z < 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Scene-lighting colors must contain finite, non-negative components.");
        }
    }

    private static void ValidateNonNegative(
        float value,
        string parameterName)
    {
        if (!float.IsFinite(
                value) ||
            value < 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Scene-lighting intensity values must be finite and non-negative.");
        }
    }

    private static bool IsFinite(
        in Vector3 value) =>
        float.IsFinite(
            value.X) &&
        float.IsFinite(
            value.Y) &&
        float.IsFinite(
            value.Z);
}
