using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class GraphicsQualityPolicyTests
{
    [Theory]
    [InlineData(RenderQuality.Low, 1024, .8f, TextureDetailQuality.Quarter, false, AmbientOcclusionQuality.Disabled)]
    [InlineData(RenderQuality.Medium, 2048, 1f, TextureDetailQuality.Full, true, AmbientOcclusionQuality.Low)]
    [InlineData(RenderQuality.High, 2048, 1.1f, TextureDetailQuality.Full, true, AmbientOcclusionQuality.High)]
    [InlineData(RenderQuality.Ultra, 3072, 1.25f, TextureDetailQuality.Full, true, AmbientOcclusionQuality.Ultra)]
    public void PresetsHaveBoundedDistinctPolicies(RenderQuality quality, int shadow, float lod, TextureDetailQuality textures, bool wind,
        AmbientOcclusionQuality occlusion)
    {
        var settings = new RenderQualitySettings { Quality = quality };
        var profile = settings.Resolve(true, false, 1920, 1080, 3);
        Assert.Equal(quality, profile.Active);
        Assert.Equal(shadow, profile.Shadows.Resolution);
        Assert.Equal(lod, profile.LodDiameterScale);
        Assert.Equal(textures, profile.Textures);
        Assert.Equal(wind, profile.VegetationMotion);
        Assert.Equal(quality != RenderQuality.Low, profile.SoldierMotion);
        Assert.Equal(quality != RenderQuality.Low, profile.FallenSoldiers);
        Assert.Equal(quality != RenderQuality.Low, profile.MovingFittings);
        Assert.Equal(quality != RenderQuality.Low, profile.MovingClouds);
        Assert.Equal((quality != RenderQuality.Low, quality == RenderQuality.Low ? 0 : .5f), (profile.PostProcessing.InSteps, profile.PostProcessing.Glow));
        Assert.Equal(occlusion, profile.AmbientOcclusion.Quality);
        Assert.Equal(quality >= RenderQuality.High, profile.Reflections);
        Assert.Equal(quality >= RenderQuality.High, profile.AmbientOcclusion.ContactShadows);
        Assert.Equal(quality != RenderQuality.Low, profile.Environment.FineSurfaces);
        Assert.False((settings with { SurfaceDetail = false }).Resolve(true, false, 1920, 1080, 3).Environment.FineSurfaces);
        Assert.Equal(settings, profile.RequestedSettings);
        Assert.Equal((ParticleQuality)((int)quality + 1), profile.Particles.Quality);
        Assert.Equal(quality == RenderQuality.Low ? RenderQualitySettings.LowResolutionScale : 1, profile.ResolutionScale);
        Assert.Equal(quality is RenderQuality.Low or RenderQuality.Ultra, profile.PostProcessing.Temporal);
        Assert.True(profile.RelievesOverload);
        Assert.InRange(profile.Particles.Capacity, 16_384, 262_144);
    }

    [Fact]
    public void EveryPresetStaysWithinItsDocumentedMemoryAndCostsMoreThanTheOneBefore()
    {
        double before = 0;
        int time = 0;
        foreach (RenderQuality quality in Enum.GetValues<RenderQuality>())
        {
            double megabytes = new RenderQualitySettings { Quality = quality }.Resolve(true, false, 1920, 1080, 3).MemoryBytes(1920, 1080, 3) / 1048576.0;
            RenderQualityCosts costs = RenderQualityCosts.Of(quality);
            TestContext.Current.TestOutputHelper?.WriteLine($"{quality}: {megabytes:F0} MB of {costs.MemoryMegabytes}");
            Assert.InRange(megabytes, before, costs.MemoryMegabytes);
            Assert.InRange(costs.MemoryMegabytes, megabytes, megabytes * 1.35);
            Assert.True(costs.TimePercent > time);
            (before, time) = (megabytes, costs.TimePercent);
        }
        Assert.Equal(1, new RenderQualitySettings { Quality = RenderQuality.Low }.Resolve(true, true, 1920, 1080, 3).ResolutionScale);
        Assert.False(new RenderQualitySettings { OverloadRelief = false }.Resolve(true, false, 1920, 1080, 3).RelievesOverload);
    }

    [Fact]
    public void LightInTheAirFollowsThePresetAndNeedsHazeShadowsAndTheSteps()
    {
        AirLightQuality Air(RenderQualitySettings settings, bool software = false) => settings.Resolve(true, software, 1920, 1080, 3).AirLight;
        Assert.Equal([AirLightQuality.Off, AirLightQuality.Normal, AirLightQuality.High, AirLightQuality.High],
            Enum.GetValues<RenderQuality>().Select(quality => Air(new() { Quality = quality })));
        Assert.Equal(AirLightQuality.Off, Air(new() { AirLight = AirLightQuality.Off }));
        Assert.Equal(AirLightQuality.High, Air(new() { AirLight = AirLightQuality.High }));
        Assert.Equal(AirLightQuality.Normal, Air(new() { Quality = RenderQuality.Low, Atmosphere = AtmosphereQuality.Height, AirLight = AirLightQuality.Normal }));
        Assert.Equal(AirLightQuality.Off, Air(new() { Quality = RenderQuality.Low, AirLight = AirLightQuality.Normal }));
        Assert.Equal(AirLightQuality.Off, Air(new() { Atmosphere = AtmosphereQuality.Disabled }));
        Assert.Equal(AirLightQuality.Off, Air(new() { Shadows = DirectionalShadowQuality.Disabled }));
        Assert.Equal(AirLightQuality.Off, Air(new() { AirLight = AirLightQuality.High }, software: true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RenderQualitySettings { AirLight = (AirLightQuality)9 }.Validate());
    }

    [Fact]
    public void GlowAndSharpnessWorkInEveryPresetButNotWithoutAGraphicsCard()
    {
        var low = new RenderQualitySettings { Quality = RenderQuality.Low };
        Assert.True((low with { Glow = .75f }).Resolve(true, false, 1920, 1080, 3).PostProcessing is { InSteps: true, Glow: .75f, Sharpness: .5f });
        Assert.True((low with { Sharpness = .25f }).Resolve(true, false, 1920, 1080, 3).PostProcessing is { InSteps: true, Glow: 0, Sharpness: .25f });
        Assert.False((low with { Glow = 0 }).Resolve(true, false, 1920, 1080, 3).PostProcessing.InSteps);
        Assert.False(new RenderQualitySettings { Glow = 1 }.Resolve(true, true, 1920, 1080, 3).PostProcessing.InSteps);
        Assert.Throws<ArgumentOutOfRangeException>(() => (low with { Glow = 1.5f }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (low with { Sharpness = float.NaN }).Validate());
    }

    [Fact]
    public void ExplicitFeaturesAreIndependentAndCannotBypassFallback()
    {
        var settings = new RenderQualitySettings
        {
            Quality = RenderQuality.Ultra, ResolutionScale = .75f, Antialiasing = AntialiasingMode.Disabled,
            Shadows = DirectionalShadowQuality.Low, Textures = TextureDetailQuality.Half,
            ObjectDetail = RenderQuality.Low, SurfaceDetail = false, VegetationMotion = false, SoldierMotion = false, FallenSoldiers = false,
            Atmosphere = AtmosphereQuality.Distance, Particles = ParticleQuality.Disabled,
            AmbientOcclusion = AmbientOcclusionQuality.Low
        };
        var profile = settings.Resolve(true, false, 1920, 1080, 3);
        Assert.Equal(.75f, profile.ResolutionScale);
        Assert.Equal(AntialiasingMode.Disabled, profile.PostProcessing.Antialiasing);
        Assert.Equal(1024, profile.Shadows.Resolution);
        Assert.Equal(TextureDetailQuality.Half, profile.Textures);
        Assert.Equal(.8f, profile.LodDiameterScale);
        Assert.False(profile.TerrainDetail.Enabled);
        Assert.False(profile.VegetationMotion);
        Assert.False(profile.SoldierMotion);
        Assert.False(profile.FallenSoldiers);
        Assert.Equal(AtmosphereQuality.Distance, profile.Atmosphere);
        Assert.Equal(0, profile.Particles.Capacity);
        Assert.Equal(AmbientOcclusionQuality.Low, profile.AmbientOcclusion.Quality);
        var exhausted = settings.Resolve(true, false, 1920, 1080, 3, 1);
        Assert.False(exhausted.LinearScene);
        Assert.Equal(1, exhausted.ResolutionScale);
        Assert.False(exhausted.Shadows.Enabled);
        Assert.False(exhausted.AmbientOcclusion.Enabled);
        Assert.Equal(AtmosphereQuality.Disabled, exhausted.Atmosphere);
        Assert.Equal(GraphicsPostProcessingSettings.Neutral, exhausted.PostProcessing);
        Assert.Equal(settings, exhausted.RequestedSettings);
    }

    [Theory]
    [InlineData(RenderQuality.Low)]
    [InlineData(RenderQuality.Ultra)]
    public void PressureCapsExplicitHighOverridesAndUnsupportedParticles(RenderQuality requested)
    {
        var settings = new RenderQualitySettings
        {
            Quality = requested, Shadows = DirectionalShadowQuality.High,
            Particles = ParticleQuality.High, Antialiasing = AntialiasingMode.High, Textures = TextureDetailQuality.Full,
            AmbientOcclusion = AmbientOcclusionQuality.High
        };
        var software = settings.Resolve(true, true, 320, 240, 3);
        Assert.Equal(RenderQuality.Low, software.Active);
        Assert.Equal(1024, software.Shadows.Resolution);
        Assert.Equal(16_384, software.Particles.Capacity);
        Assert.Equal(TextureDetailQuality.Quarter, software.Textures);
        Assert.Equal(AntialiasingMode.Disabled, software.PostProcessing.Antialiasing);
        RenderQualitySettings temporal = settings with { Antialiasing = AntialiasingMode.Temporal, Quality = RenderQuality.Ultra };
        Assert.True(temporal.Resolve(true, false, 1920, 1080, 3).PostProcessing.Temporal);
        Assert.False(temporal.Resolve(true, true, 1920, 1080, 3).PostProcessing.Temporal);
        Assert.False(software.AmbientOcclusion.Enabled);
        Assert.False(software.Reflections);
        Assert.False(settings.Resolve(true, false, 320, 240, 3, occlusionSupported: false).AmbientOcclusion.Enabled);
        Assert.Contains("Software", software.FallbackReason);
        Assert.Equal(settings, software.RequestedSettings);
        var unsupported = settings.Resolve(true, false, 320, 240, 3, particlesSupported: false);
        Assert.Equal(0, unsupported.Particles.Capacity);
        Assert.Contains("unsupported", unsupported.FallbackReason);
        Assert.False(settings.Resolve(false, false, 320, 240, 3).LinearScene);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(.49f)]
    [InlineData(1.01f)]
    public void InvalidScaleIsRejectedBeforeResolution(float scale) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RenderQualitySettings { ResolutionScale = scale }.Validate());
}
