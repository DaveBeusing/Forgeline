using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12PresentationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PresentationSettingsCanChangeWhileFramesAreShownAndSurviveResizing(bool verticalSync)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Presentation Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = verticalSync, ForceSoftwareAdapter = true });
        Assert.Equal(new(verticalSync, false), graphics.Presentation);
        ulong presented = 0;
        foreach (GraphicsPresentationSettings settings in new GraphicsPresentationSettings[] { new(false, true), new(true, true), new(false, false), new(true, false) })
        {
            graphics.ConfigurePresentation(settings);
            Assert.Equal(settings, graphics.Presentation);
            Assert.Equal(settings.VerticalSync, graphics.Diagnostics.Surface.PresentMode == "VSync");
            for (int frame = 0; frame < 6; frame++)
            {
                // Some callers do not wait. Their signals must not let later frames pile up or stop them.
                if (frame % 3 != 2) graphics.WaitForPresentation();
                graphics.WaitForPresentation();
                graphics.RenderFrame(GraphicsColor.ForgeLineClear);
                Assert.True(graphics.PresentationWaitMilliseconds < 200, $"{settings} frame {frame} waited {graphics.PresentationWaitMilliseconds} ms.");
            }
            presented += 6;
            Assert.Equal(presented, graphics.PresentedFrameCount);
            graphics.Resize(320 + (int)presented, 240);
        }
        graphics.Resize(0, 0);
        graphics.WaitForPresentation();
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        Assert.Equal(presented, graphics.PresentedFrameCount);
        graphics.Resize(400, 300);
        graphics.WaitForPresentation();
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, _ =>
        {
            Assert.Throws<InvalidOperationException>(graphics.WaitForPresentation);
            Assert.Throws<InvalidOperationException>(() => graphics.ConfigurePresentation(default));
        });
        Assert.Equal(presented + 1, graphics.PresentedFrameCount);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
    }

    [Fact]
    public void LowDelayPreparesOnePictureLess()
    {
        Assert.Equal(1, new GraphicsPresentationSettings(true, LowDelay: true).MaximumLatency);
        Assert.Equal(2, new GraphicsPresentationSettings(true, LowDelay: false).MaximumLatency);
    }
}
