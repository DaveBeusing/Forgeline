using System.Globalization;
using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal static class ClientGraphicsOverrides
{
    internal static RenderQualitySettings Read(RenderQualitySettings saved, Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var settings = saved with
        {
            Quality = EnumValue<RenderQuality>("FORGELINE_RENDER_QUALITY") ?? saved.Quality,
            Antialiasing = EnumValue<AntialiasingMode>("FORGELINE_ANTIALIASING") ?? saved.Antialiasing,
            Shadows = EnumValue<DirectionalShadowQuality>("FORGELINE_SHADOW_QUALITY") ?? saved.Shadows,
            AmbientOcclusion = EnumValue<AmbientOcclusionQuality>("FORGELINE_AMBIENT_OCCLUSION") ?? saved.AmbientOcclusion,
            Textures = EnumValue<TextureDetailQuality>("FORGELINE_TEXTURE_QUALITY") ?? saved.Textures,
            ObjectDetail = EnumValue<RenderQuality>("FORGELINE_OBJECT_DETAIL") ?? saved.ObjectDetail,
            Atmosphere = EnumValue<AtmosphereQuality>("FORGELINE_ATMOSPHERE_QUALITY") ?? saved.Atmosphere,
            Particles = EnumValue<ParticleQuality>("FORGELINE_PARTICLE_QUALITY") ?? saved.Particles,
            LocalLights = BooleanValue("FORGELINE_LOCAL_LIGHTS") ?? saved.LocalLights,
            SurfaceDetail = BooleanValue("FORGELINE_SURFACE_DETAIL") ?? saved.SurfaceDetail,
            VegetationMotion = BooleanValue("FORGELINE_VEGETATION_MOTION") ?? saved.VegetationMotion,
            GroundCover = EnumValue<GroundCoverDensity>("FORGELINE_GROUND_COVER") ?? saved.GroundCover,
            UnitBrightening = BooleanValue("FORGELINE_UNIT_BRIGHTENING") ?? saved.UnitBrightening,
            SoldierMotion = BooleanValue("FORGELINE_SOLDIER_MOTION") ?? saved.SoldierMotion,
            MovingClouds = BooleanValue("FORGELINE_MOVING_CLOUDS") ?? saved.MovingClouds,
            FallenSoldiers = BooleanValue("FORGELINE_FALLEN_SOLDIERS") ?? saved.FallenSoldiers,
            AirLight = EnumValue<AirLightQuality>("FORGELINE_AIR_LIGHT") ?? saved.AirLight,
            Glow = FloatValue("FORGELINE_GLOW") ?? saved.Glow,
            Sharpness = FloatValue("FORGELINE_SHARPNESS") ?? saved.Sharpness
        };
        settings = settings with
        {
            OverloadRelief = BooleanValue("FORGELINE_OVERLOAD_RELIEF") ?? saved.OverloadRelief,
            HeldFrameRate = FloatValue("FORGELINE_HELD_FRAME_RATE") is { } rate ? (int)rate : saved.HeldFrameRate,
            SmallestResolutionScale = FloatValue("FORGELINE_SMALLEST_RENDER_SCALE") ?? saved.SmallestResolutionScale
        };
        string? scale = read("FORGELINE_RENDER_SCALE");
        if (!string.IsNullOrEmpty(scale))
        {
            if (!float.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                throw new ArgumentException("FORGELINE_RENDER_SCALE requires a finite value from 0.5 through 1.");
            settings = settings with { ResolutionScale = value };
        }
        settings = settings with
        {
            Environment = saved.Environment with
            {
                Daylight = FloatValue("FORGELINE_WORLD_DAYLIGHT") ?? saved.Environment.Daylight,
                CloudCover = FloatValue("FORGELINE_CLOUD_COVER") ?? saved.Environment.CloudCover,
                Wetness = FloatValue("FORGELINE_WORLD_WETNESS") ?? saved.Environment.Wetness
            },
            Vegetation = saved.Vegetation with
            {
                Density = FloatValue("FORGELINE_VEGETATION_DENSITY") ?? saved.Vegetation.Density,
                MaximumDistanceMeters = FloatValue("FORGELINE_VEGETATION_DISTANCE") ?? saved.Vegetation.MaximumDistanceMeters
            }
        };
        settings.Validate();
        return settings;

        float? FloatValue(string name)
        {
            string? text = read(name);
            if (string.IsNullOrEmpty(text)) return null;
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                throw new ArgumentException($"{name} requires an invariant decimal value.");
            return value;
        }

        T? EnumValue<T>(string name) where T : struct, Enum
        {
            string? text = read(name);
            if (string.IsNullOrEmpty(text)) return null;
            if (!Enum.TryParse(text, true, out T value) || !Enum.IsDefined(value))
                throw new ArgumentException($"{name} requires one of: {string.Join(", ", Enum.GetNames<T>())}.");
            return value;
        }
        bool? BooleanValue(string name)
        {
            string? text = read(name);
            if (string.IsNullOrEmpty(text)) return null;
            if (!bool.TryParse(text, out bool value)) throw new ArgumentException($"{name} requires true or false.");
            return value;
        }
    }
}
