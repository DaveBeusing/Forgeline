using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class GraphicsAdviceTests
{
    private const ulong Gigabyte = 1UL << 30;

    private static GraphicsDeviceInfo Device(string name, ulong memory) => new(name, memory, false, "12_1", false);

    [Theory]
    [InlineData(.4f, 0, 1920, 1080, 60, RenderQuality.Low, null, 0)]
    [InlineData(4, 4, 1920, 1080, 60, RenderQuality.Medium, null, 0)]
    [InlineData(4, 4, 1920, 1080, 144, RenderQuality.Medium, null, 90)]
    [InlineData(11.3f, 8, 1920, 1080, 144, RenderQuality.High, null, 141)]
    [InlineData(22.6f, 16, 1920, 1080, 60, RenderQuality.Ultra, null, 0)]
    [InlineData(22.6f, 16, 3840, 2160, 60, RenderQuality.High, .75f, 0)]
    [InlineData(45, 24, 3840, 2160, 120, RenderQuality.Ultra, .75f, 90)]
    [InlineData(22.6f, 2, 1920, 1080, 60, RenderQuality.Low, null, 0)]
    [InlineData(0, 16, 1920, 1080, 60, RenderQuality.Low, null, 0)]
    public void SpeedMemoryAndPixelsDecide(float teraflops, int gigabytes, int width, int height, int refresh, RenderQuality quality, float? scale, int limit)
    {
        GraphicsAdvice advice = GraphicsAdvice.For(new("Card", teraflops, (ulong)gigabytes * Gigabyte), width, height, refresh);
        Assert.Equal((quality, scale), (advice.Quality, advice.ResolutionScale));
        Assert.Contains(advice.FrameLimit, FramePresentationSettings.FrameLimits.Prepend(0));
        Assert.Equal(limit, advice.FrameLimit);
    }

    [Fact]
    public void SmallDifferencesBetweenTenStartsGiveTheSameAdvice()
    {
        // A kept measurement never changes. Even without it, noise of a few percent leads to the same step.
        var advice = Enumerable.Range(0, 10).Select(start =>
            GraphicsAdvice.For(MachineMeasurement.From(Device("Card", 8 * Gigabyte), 11.3f * (1 + (start - 5) * .02f)), 2560, 1440, 144)).ToArray();
        Assert.Single(advice.Distinct());
    }

    [Fact]
    public void AdviceReplacesTheLevelButKeepsTheLook()
    {
        var before = new RenderQualitySettings
        {
            Quality = RenderQuality.Ultra, Shadows = DirectionalShadowQuality.High, Environment = new() { Daylight = .4f }, OverloadRelief = false
        };
        RenderQualitySettings after = new GraphicsAdvice(RenderQuality.Medium, .75f, 60).Apply(before);
        after.Validate();
        Assert.Equal((RenderQuality.Medium, .75f, null, false), (after.Quality, after.ResolutionScale, after.Shadows, after.OverloadRelief));
        Assert.Equal(before.Environment, after.Environment);
    }

    [Fact]
    public void UnusableMeasurementsAreRefused()
    {
        MachineMeasurement.From(Device("Card", 1), null).Validate();
        Assert.Equal(0, MachineMeasurement.From(Device("Card", 1), null).Teraflops);
        Assert.Throws<InvalidDataException>(() => new MachineMeasurement("", 1, 1).Validate());
        Assert.Throws<InvalidDataException>(() => new MachineMeasurement("Card", float.NaN, 1).Validate());
        Assert.Throws<InvalidDataException>(() => new MachineMeasurement("Card", -1, 1).Validate());
    }
}
