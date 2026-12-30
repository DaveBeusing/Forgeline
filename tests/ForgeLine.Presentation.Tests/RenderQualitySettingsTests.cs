using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RenderQualitySettingsTests
{
    [Fact]
    public void ProfilesRemainBoundedAndPressureOnlyDegradesAtResolution()
    {
        var requested=new RenderQualitySettings { Quality=RenderQuality.High };
        var high=requested.Resolve(true,false,1280,720,3);
        Assert.Equal(RenderQuality.High,high.Active);
        Assert.Equal(2048,high.Shadows.Resolution);
        Assert.Equal(4,high.Shadows.CascadeCount);
        Assert.Equal(131_072,high.Particles.Capacity);
        Assert.Equal(AntialiasingMode.High,high.PostProcessing.Antialiasing);
        var reduced=requested.Resolve(true,false,1280,720,3,175_000_000);
        Assert.Equal(RenderQuality.Medium,reduced.Active);
        Assert.NotNull(reduced.FallbackReason);
        var exhausted=requested.Resolve(true,false,1280,720,3,1);
        Assert.False(exhausted.LinearScene);
        Assert.Equal(DirectionalShadowQuality.Disabled,exhausted.Shadows.Quality);
        Assert.Equal(AtmosphereQuality.Disabled,exhausted.Atmosphere);
        Assert.Equal(AntialiasingMode.Disabled,exhausted.PostProcessing.Antialiasing);
        Assert.False(requested.Resolve(false,false,1280,720,3).LinearScene);
        Assert.Equal(RenderQuality.Low,requested.Resolve(true,true,1280,720,3).Active);
        Assert.Equal(AtmosphereQuality.Disabled,requested.Resolve(true,true,1280,720,3).Atmosphere);
        Assert.Equal(RenderQuality.High,requested.Quality);
        Assert.Throws<ArgumentOutOfRangeException>(()=>new RenderQualitySettings { Quality=(RenderQuality)255 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(()=>requested.Resolve(true,false,0,720,3));
    }

    [Fact]
    public void AHeldFrameRateSmoothsOverTimeAndOnlyVariesBetweenItsLimits()
    {
        var settings = new RenderQualitySettings { Quality = RenderQuality.High, HeldFrameRate = 60 };
        RenderQualityProfile held = settings.Resolve(true, false, 1280, 720, 3);
        Assert.True(held.VariableScale);
        Assert.Equal((60, .5f, 1f), (held.HeldFrameRate, held.SmallestResolutionScale, held.ResolutionScale));
        Assert.Equal(AntialiasingMode.Temporal, held.PostProcessing.Antialiasing);
        Assert.Equal(AntialiasingMode.Temporal, (settings with { Antialiasing = AntialiasingMode.Low }).Resolve(true, false, 1280, 720, 3).PostProcessing.Antialiasing);
        // The size of the world is the upper limit.
        held = (settings with { ResolutionScale = .67f, SmallestResolutionScale = .75f }).Resolve(true, false, 1280, 720, 3);
        Assert.False(held.VariableScale);
        Assert.Equal(.67f, held.SmallestResolutionScale);
        // Without smoothing over time nothing may change.
        Assert.False(settings.Resolve(true, true, 1280, 720, 3).VariableScale);
        Assert.False(settings.Resolve(false, false, 1280, 720, 3).VariableScale);
        Assert.False((settings with { HeldFrameRate = 0 }).Resolve(true, false, 1280, 720, 3).VariableScale);
        // Smaller pictures without a choice of smoothing.
        var small = new RenderQualitySettings { Quality = RenderQuality.High, ResolutionScale = .67f };
        Assert.Equal(AntialiasingMode.Temporal, small.Resolve(true, false, 1280, 720, 3).PostProcessing.Antialiasing);
        Assert.Equal(AntialiasingMode.Low, (small with { Antialiasing = AntialiasingMode.Low }).Resolve(true, false, 1280, 720, 3).PostProcessing.Antialiasing);
        Assert.Throws<ArgumentOutOfRangeException>(() => (settings with { HeldFrameRate = 5 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (settings with { SmallestResolutionScale = .3f }).Validate());
    }
}
