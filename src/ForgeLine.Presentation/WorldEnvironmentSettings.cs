using System.Globalization;
using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>Static visual inputs; never a simulation clock or gameplay weather model.</summary>
public readonly record struct WorldEnvironmentSettings
{
    // Dawn has its own light, so that tuning clear day does not change it.
    private const float DawnDirectionalIntensity = .825f;
    private const float DawnAmbientIntensity = .442f;
    private static readonly Vector3 DawnDirectionalColor = new(.95f, .75f, .52f);
    private static readonly Vector3 DawnAmbientColor = new(.58f, .66f, .76f);

    public WorldEnvironmentSettings() { }
    public float Daylight { get; init; } = 1;
    public float CloudCover { get; init; }
    public float Wetness { get; init; }

    /// <summary>Objects show what they are made of from near, with dust and damage. See <see cref="ForgeLine.Assets.FineSurfaces"/>.</summary>
    public bool FineSurfaces { get; init; }

    /// <summary>Set by the renderers when the device provides local lights; compiles them into the material shaders.</summary>
    internal bool ReceivesLocalLights { get; init; }

    /// <summary>Set by the renderers when the device provides marks: craters, stains and tracks are a part of the materials.</summary>
    internal bool ReceivesMarks { get; init; }

    internal bool ReadsFrameLists => ReceivesLocalLights || ShowsMarks;

    // Leaves are above the ground, and a mark does not lie on another one.
    private bool ShowsMarks => ReceivesMarks && !DrawsFoliage && !DrawsDecals;

    /// <summary>Set by <see cref="DecalMaterialPipeline"/>: the material shader keeps soft edges instead of a pixel raster.</summary>
    internal bool DrawsDecals { get; init; }

    /// <summary>Set for the pipeline of trees and shrubs. Their shader cuts out the leaves and lets light through them.</summary>
    internal bool DrawsFoliage { get; init; }

    public void Validate()
    {
        Range(Daylight, nameof(Daylight)); Range(CloudCover, nameof(CloudCover)); Range(Wetness, nameof(Wetness));
    }

    public SceneLightingSettings ResolveLighting(SceneLightingSettings lighting)
    {
        Validate(); lighting.Validate();
        if (Daylight == 1 && CloudCover == 0) return lighting;
        Vector3 direction = Vector3.Normalize(lighting.DirectionToLight);
        Vector3 horizontal = new(direction.X, 0, direction.Z);
        horizontal = horizontal.LengthSquared() < .0001f ? Vector3.UnitX : Vector3.Normalize(horizontal);
        float elevation = float.Lerp(.34f, MathF.Asin(Math.Clamp(direction.Y, .34f, 1)), Daylight);
        return lighting with
        {
            DirectionToLight = Daylight == 1 ? lighting.DirectionToLight : horizontal * MathF.Cos(elevation) + Vector3.UnitY * MathF.Sin(elevation),
            DirectionalIntensity = float.Lerp(DawnDirectionalIntensity, lighting.DirectionalIntensity, Daylight) * (1 - .15f * CloudCover),
            DirectionalColor = Vector3.Lerp(DawnDirectionalColor, lighting.DirectionalColor, Daylight),
            AmbientIntensity = float.Lerp(DawnAmbientIntensity, lighting.AmbientIntensity, Daylight),
            AmbientColor = Vector3.Lerp(DawnAmbientColor, lighting.AmbientColor, Daylight)
        };
    }

    internal string ShaderConstants()
    {
        Validate();
        string defines = ReceivesLocalLights ? "#define LOCAL_LIGHTS 1\n" : "";
        if (ShowsMarks) defines += "#define SURFACE_MARKS 1\n";
        if (DrawsDecals) defines += "#define DECAL 1\n";
        if (DrawsFoliage) defines += "#define FOLIAGE 1\n";
        return CloudCover == 0 && Wetness == 0 ? defines : defines + string.Create(CultureInfo.InvariantCulture,
            $"#define WORLD_ENVIRONMENT 1\nstatic const float WorldCloudCover={CloudCover:R};\nstatic const float WorldWetness={Wetness:R};\n");
    }

    private static void Range(float value, string name)
    {
        if (!float.IsFinite(value) || value is < 0 or > 1) throw new ArgumentOutOfRangeException(name);
    }
}
