using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Client.Tests;

[Collection("Native graphics settings")]
public sealed class HeldFrameRateTests
{
    [Theory]
    [InlineData(500, true)]
    [InlineData(24, false)]
    public void MeasuredTimesOfRealFramesChooseTheSize(int rate, bool tooSlow)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Held Frame Rate", 320, 180));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        RenderQualityProfile profile = new RenderQualitySettings { HeldFrameRate = rate, SmallestResolutionScale = .6f }.Resolve(true, false, 320, 180, 3);
        graphics.ConfigureSceneOutput(new(true, 1, true, profile.ResolutionScale, profile.VariableScale));
        graphics.ConfigurePostProcessing(profile.PostProcessing);
        var held = new HeldFrameRate(graphics, profile);
        var sizes = new List<float>();
        for (int frame = 0; frame < 40; frame++)
        {
            // A frame without a measurement, as after a lost query, must not stop the control.
            if (frame == 5) for (int i = 0; i < 4; i++) graphics.RenderFrame(GraphicsColor.ForgeLineClear, static _ => { });
            held.Choose();
            sizes.Add(graphics.WorldScale);
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, static _ => { });
            held.Submitted();
        }
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(' ', sizes));
        Assert.Equal(1, sizes[0]);
        if (tooSlow) Assert.InRange(sizes[^1], .59f, .9f);
        Assert.All(sizes, size => Assert.InRange(size, .6f, 1));
    }
}
