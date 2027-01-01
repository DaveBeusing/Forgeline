using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Sun, sky light, exposure, haze and color mood of the four match presets. Clear day keeps the light it is given.</summary>
public static class MatchDaylightPresets
{
    // Each look names the average brightness of its scenes, measured on the reference battlefield, and how far the exposure
    // may follow. At night it rather gets brighter, because dark units are the hardest to see.
    // The ground shows the time of day: at night it has about 60 %, under clouds about 80 % of its brightness on a clear day.
    // Units are darker than the ground. Contrast and saturation keep them readable on it, not a brighter picture.
    private static readonly Preset Night = new(new(.42f, .72f, -.55f), .93f, new(.70f, .79f, 1), .33f, new(.48f, .57f, .82f), 1.58f, .8f,
        new(.030f, .042f, .066f), .0005f, .0015f, .2f, .055f, new() { Contrast = 1.9f, Saturation = 1, ShadowTint = new(1, 1.02f, 1.14f), HighlightTint = new(.95f, .99f, 1.08f), Exposure = new(-4.08f, .05f, .15f) });
    private static readonly Preset Dusk = new(new(.82f, .4f, -.41f), 3.1f, new(1, .62f, .38f), .42f, new(.5f, .54f, .74f), 1.65f, .5f,
        new(.34f, .235f, .19f), .0007f, .002f, .3f, .05f, new() { Contrast = 1.8f, Saturation = .92f, ShadowTint = new(.92f, .98f, 1.12f), HighlightTint = new(1.02f, 1, .95f), Exposure = new(-3.6f, .1f, .12f) });
    private static readonly Preset Overcast = new(new(.45f, .85f, -.3f), 1, new(.94f, .96f, 1), .64f, new(.66f, .7f, .78f), 1, .5f,
        new(.42f, .45f, .48f), .0016f, .003f, .16f, .05f, new() { Contrast = 1.8f, Saturation = .92f, ShadowTint = new(.97f, .99f, 1.05f), Exposure = new(-3.13f, .1f, .1f) });
    private static readonly GraphicsColorLook ClearDayLook = new() { Contrast = 1.25f, Saturation = 1.03f, ShadowTint = new(.96f, .99f, 1.06f), HighlightTint = new(1.03f, 1, .96f), Exposure = new(-3.05f, .12f, .12f) };
    private const float ClearDayUnitLight = .04f, ClearDayCloudShadow = .3f;
    // The sky ends in the haze, and the land beyond the border fades into it.
    private static readonly Vector3 ClearDayHorizon = SceneAtmosphereSettings.Default.Graphics.Color;

    public static SceneLightingSettings Lighting(MatchDaylight daylight, SceneLightingSettings clearDay)
    {
        if (daylight == MatchDaylight.ClearDay) return clearDay with { UnitLight = ClearDayUnitLight, Look = ClearDayLook, Horizon = ClearDayHorizon, CloudShadow = ClearDayCloudShadow };
        Preset preset = Get(daylight);
        return clearDay with
        {
            DirectionToLight = Vector3.Normalize(preset.Direction), DirectionalIntensity = preset.Sun, DirectionalColor = preset.SunColor,
            AmbientIntensity = preset.Ambient, AmbientColor = preset.AmbientColor, GroundAmbientFactor = preset.Ground,
            UnitLight = preset.UnitLight, Look = preset.Look, Horizon = preset.Haze, LowFog = preset.LowFog, CloudShadow = preset.CloudShadow,
            // Keeps the brightness that the player set, up to the limit that all renderers accept.
            Exposure = MathF.Min(clearDay.Exposure * preset.Exposure / SceneLightingSettings.Default.Exposure, MathF.Max(4, clearDay.Exposure))
        };
    }

    public static SceneAtmosphereSettings Atmosphere(MatchDaylight daylight, SceneAtmosphereSettings clearDay)
    {
        if (daylight == MatchDaylight.ClearDay) return clearDay;
        Preset preset = Get(daylight);
        return clearDay with { ColorRed = preset.Haze.X, ColorGreen = preset.Haze.Y, ColorBlue = preset.Haze.Z, Density = preset.HazeDensity };
    }

    public static GraphicsAtmosphereSettings Atmosphere(MatchDaylight daylight, GraphicsAtmosphereSettings clearDay)
    {
        if (daylight == MatchDaylight.ClearDay) return clearDay;
        Preset preset = Get(daylight);
        return clearDay with { Color = preset.Haze, Density = preset.HazeDensity };
    }

    /// <summary>Light on smoke and dust against clear day. Their colors are chosen for clear day.</summary>
    internal static Vector3 CloudLight(in SceneLightingSettings lighting) =>
        Vector3.Clamp(Light(lighting) / Light(SceneLightingSettings.Default), Vector3.Zero, Vector3.One);

    private static Vector3 Light(in SceneLightingSettings lighting) => lighting.AmbientColor * lighting.AmbientIntensity +
        lighting.DirectionalColor * (lighting.DirectionalIntensity * MathF.Max(0, Vector3.Normalize(lighting.DirectionToLight).Y) / MathF.PI);

    private static Preset Get(MatchDaylight daylight) => daylight switch
    {
        MatchDaylight.Overcast => Overcast,
        MatchDaylight.Dusk => Dusk,
        MatchDaylight.Night => Night,
        _ => throw new ArgumentOutOfRangeException(nameof(daylight))
    };

    private sealed record Preset(Vector3 Direction, float Sun, Vector3 SunColor, float Ambient, Vector3 AmbientColor, float Exposure,
        float Ground, Vector3 Haze, float HazeDensity, float LowFog, float CloudShadow, float UnitLight, GraphicsColorLook Look);
}
