using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Sun, sky light, exposure and haze of the four match presets. Clear day keeps the settings it is given.</summary>
public static class MatchDaylightPresets
{
    // The moon stands high and the exposure is raised, so that dark units stay readable on dark ground.
    private static readonly Preset Night = new(new(.42f, .72f, -.55f), .65f, new(.6f, .73f, 1), .28f, new(.42f, .55f, .86f), 1.75f, .6f,
        new(.05f, .07f, .11f), .0005f) { UnitLight = .07f };
    private static readonly Preset Dusk = new(new(.82f, .4f, -.41f), 2.5f, new(1, .57f, .31f), .55f, new(.5f, .52f, .74f), 1.25f, .5f,
        new(.6f, .48f, .44f), .0007f);
    private static readonly Preset Overcast = new(new(.45f, .85f, -.3f), .9f, new(.88f, .94f, 1), .72f, new(.64f, .7f, .78f), 1.15f, .5f,
        new(.6f, .64f, .68f), .0009f);

    public static SceneLightingSettings Lighting(MatchDaylight daylight, SceneLightingSettings clearDay)
    {
        if (daylight == MatchDaylight.ClearDay) return clearDay;
        Preset preset = Get(daylight);
        return clearDay with
        {
            DirectionToLight = Vector3.Normalize(preset.Direction), DirectionalIntensity = preset.Sun, DirectionalColor = preset.SunColor,
            AmbientIntensity = preset.Ambient, AmbientColor = preset.AmbientColor, GroundAmbientFactor = preset.Ground,
            UnitLight = preset.UnitLight,
            // Keeps the brightness that the player set.
            Exposure = clearDay.Exposure * preset.Exposure / SceneLightingSettings.Default.Exposure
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
        float Ground, Vector3 Haze, float HazeDensity)
    {
        public float UnitLight { get; init; }
    }
}
