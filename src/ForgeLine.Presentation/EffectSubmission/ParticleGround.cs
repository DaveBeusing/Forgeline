using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation.EffectSubmission;

internal readonly record struct ParticleGroundSample(Vector3 Color, Vector3 Normal, float Height);

/// <summary>Static ground below an effect: the lit color of its material, its slope and its height.</summary>
internal sealed class ParticleGround(TerrainWorld terrain, TerrainPresentationProfile materials, SceneLightingSettings lighting)
{
    // Below the surface lies soil. It makes up half of what an explosion throws up.
    private const float SoilShare = .5f, SoilShareUnderSnow = .8f;
    private static readonly Vector3 Soil = new(.23f, .165f, .1f);
    private readonly Vector3 _light = lighting.AmbientColor * lighting.AmbientIntensity +
        lighting.DirectionalColor * (lighting.DirectionalIntensity * MathF.Max(0, Vector3.Normalize(lighting.DirectionToLight).Y) / MathF.PI);

    /// <summary>Drops and foam scatter nearly all light.</summary>
    private static readonly Vector3 Spray = new(.62f, .68f, .7f);

    /// <summary>The ground on which clods, splinters and cartridge cases land.</summary>
    internal ParticleHeights Heights { get; } = new(terrain);

    internal bool IsWater(Vector3 position) => materials.Water?.Depth(position.X, position.Z) > .05f;

    /// <summary>One where the ground is as low as the next water, and nothing from this height above it on.</summary>
    internal float Wetness(Vector3 position, float heightMeters) =>
        materials.Water is { } water && water.SurfaceHeight(position.X, position.Z) is var surface && float.IsFinite(surface)
            ? Math.Clamp(1 - (position.Y - surface) / heightMeters, 0, 1) : 0;

    internal bool TrySample(Vector3 position, out ParticleGroundSample sample)
    {
        sample = default;
        if (!terrain.TrySampleHeight(position.X, position.Z, out float height) ||
            !terrain.TrySampleNormal(position.X, position.Z, out Vector3 normal)) return false;
        if (materials.Water is { } water && water.SurfaceHeight(position.X, position.Z) is var surface && surface > height + .05f)
        {
            sample = new(Spray * _light, Vector3.UnitY, surface);
            return true;
        }
        Vector4 color = materials.SampleBaseColor(new(position.X, height, position.Z), normal);
        sample = new(Vector3.Lerp(new(color.X, color.Y, color.Z), Soil, lighting.Snow > 0 ? SoilShareUnderSnow : SoilShare) * _light, normal, height);
        return true;
    }
}
