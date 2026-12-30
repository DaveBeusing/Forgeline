using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

[Collection("Exclusive native and timing qualification")]
public sealed class SpeedTestTests
{
    [Fact]
    public void OnlyTheDifferenceBetweenLittleAndMuchWorkCounts()
    {
        // 4096 rounds of 64 calculations with four numbers and two steps each on 512 x 512 points.
        double operations = 3072.0 * 64 * 4096 * 64 / 2;
        float expected = (float)(operations / 6 / 1e9);
        Assert.Equal(expected, SpeedTest.Evaluate([3, 9, 4], [9, 30, 12], 4096)!.Value, expected * .001);
        Assert.Equal(expected, SpeedTest.Evaluate([103, 109], [109, 140], 4096)!.Value, expected * .001);
        Assert.Null(SpeedTest.Evaluate([5], [4], 4096));
    }

    [Fact]
    public void ItMeasuresBesideTheMenuAndEndsByItself()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Speed Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        {
            EnableDebugLayer = false, EnableVSync = false, AllowSoftwareAdapterFallback = true
        });
        if (graphics.Diagnostics.Device.IsSoftwareAdapter) Assert.Null(SpeedTest.TryCreate(graphics));
        using SpeedTest speed = SpeedTest.TryCreate(graphics, allowSoftware: true)!;
        int pictures = 0;
        while (!speed.Finished)
        {
            Assert.InRange(++pictures, 1, 240);
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                speed.Record(context);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            speed.Submitted();
        }
        graphics.WaitForIdle();
        TestContext.Current.TestOutputHelper?.WriteLine($"{speed.Teraflops} trillion calculations per second after {pictures} pictures");
        if (graphics.Diagnostics.GpuTimingAvailable) Assert.True(speed.Teraflops > 0);
    }
}
