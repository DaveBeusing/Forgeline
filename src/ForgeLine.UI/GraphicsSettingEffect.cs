using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.UI;

public enum SpeedEffect : byte { None, Small, Medium, Large }

/// <summary>What a graphics setting is expected to do to the speed, and how much graphics memory its current choice takes.</summary>
public static class GraphicsSettingEffect
{
    /// <summary>Null for settings that are not about graphics.</summary>
    public static SpeedEffect? Speed(FrontendSettingsField field) => field switch
    {
        FrontendSettingsField.RenderQuality or FrontendSettingsField.ResolutionScale or FrontendSettingsField.HeldFrameRate or
            FrontendSettingsField.SmallestResolutionScale or FrontendSettingsField.Shadows => SpeedEffect.Large,
        FrontendSettingsField.GroundCover or FrontendSettingsField.SurfaceDetail or FrontendSettingsField.ObjectDetail or
            FrontendSettingsField.Particles or FrontendSettingsField.OverloadRelief => SpeedEffect.Medium,
        FrontendSettingsField.Antialiasing or FrontendSettingsField.AmbientOcclusion or FrontendSettingsField.Atmosphere or FrontendSettingsField.AirLight or
            FrontendSettingsField.Glow or FrontendSettingsField.MovingClouds or FrontendSettingsField.VegetationMotion or
            FrontendSettingsField.SoldierMotion or FrontendSettingsField.FallenSoldiers => SpeedEffect.Small,
        FrontendSettingsField.Textures or FrontendSettingsField.Sharpness or FrontendSettingsField.UnitBrightening => SpeedEffect.None,
        _ => null
    };

    /// <summary>Megabytes that the current choice takes more than the cheapest one. For the quality level it is everything that depends on the settings.</summary>
    public static int Megabytes(FrontendSettingsField field, RenderQualitySettings settings, int width, int height)
    {
        RenderQualitySettings? cheapest = field switch
        {
            FrontendSettingsField.ResolutionScale => settings with { ResolutionScale = .5f },
            FrontendSettingsField.HeldFrameRate => settings with { HeldFrameRate = null },
            FrontendSettingsField.Antialiasing => settings with { Antialiasing = AntialiasingMode.Disabled },
            FrontendSettingsField.Shadows => settings with { Shadows = DirectionalShadowQuality.Disabled },
            FrontendSettingsField.AmbientOcclusion => settings with { AmbientOcclusion = AmbientOcclusionQuality.Disabled },
            FrontendSettingsField.Textures => settings with { Textures = TextureDetailQuality.Quarter },
            FrontendSettingsField.AirLight => settings with { AirLight = AirLightQuality.Off },
            FrontendSettingsField.Particles => settings with { Particles = ParticleQuality.Disabled },
            _ => null
        };
        if (field != FrontendSettingsField.RenderQuality && cheapest is null) return 0;
        double bytes = Memory(settings) - (cheapest is { } other ? Memory(other) : 0);
        return (int)Math.Round(Math.Max(0, bytes) / (1024 * 1024));

        double Memory(RenderQualitySettings choice) => choice.Resolve(true, false, width, height, 3).MemoryBytes(width, height, 3);
    }

    /// <summary>One line for the menu in the language of the player, or an empty text.</summary>
    public static string Describe(FrontendSettingsField field, RenderQualitySettings settings, int width, int height)
    {
        if (Speed(field) is not { } speed) return string.Empty;
        int megabytes = Megabytes(field, settings, width, height);
        string text = GraphicsSettingsText.Get("EffectOnSpeed") + ": " + (field == FrontendSettingsField.RenderQuality
            ? GraphicsSettingsText.Get("EffectOfLevel").Replace("{0}", $"{RenderQualityCosts.Of(settings.Quality).TimePercent}", StringComparison.Ordinal)
            : GraphicsSettingsText.Get("Effect" + speed));
        return $"{text}   {GraphicsSettingsText.Get("EffectOnMemory")}: {(megabytes == 0 ? GraphicsSettingsText.Get("EffectNone") : $"{megabytes} MB")}";
    }
}
