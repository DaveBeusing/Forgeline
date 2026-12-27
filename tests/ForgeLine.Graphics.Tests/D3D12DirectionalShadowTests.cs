using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12DirectionalShadowTests
{
    [Fact]
    public void DepthTargetsReuseDescriptorsAndRejectRecordingConfigurationChanges()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Shadow Lifecycle Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        Assert.Equal(0, graphics.Diagnostics.DirectionalShadows!.Value.TexturePayloadBytes);
        foreach (DirectionalShadowQuality quality in new[] { DirectionalShadowQuality.Low, DirectionalShadowQuality.Medium, DirectionalShadowQuality.Low })
        {
            graphics.ConfigureDirectionalShadows(new(quality));
            Assert.Equal(1, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
            for (int i = 0; i < 5; i++) graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                Assert.Throws<InvalidOperationException>(() => graphics.ConfigureDirectionalShadows(default));
                context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
                context.EndDirectionalShadowPass();
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            graphics.WaitForIdle();
            Assert.Equal(graphics.Diagnostics.DirectionalShadows!.Value.TexturePayloadBytes, graphics.Diagnostics.Frame!.Value.Plan.Shadow!.Value.PayloadBytes);
            if (graphics.Diagnostics.GpuTimingAvailable) Assert.NotNull(graphics.Diagnostics.DirectionalShadows!.Value.GpuMilliseconds);
        }
        graphics.ConfigureDirectionalShadows(default);
        Assert.Equal(0, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
        Assert.Equal(1, graphics.Diagnostics.Resources.PeakShaderResourceDescriptorsUsed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MissingEndReversedAndRecordingFailuresNeverPublishSubmission(int failure)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Shadow Fault Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        Assert.Throws<InvalidOperationException>(() => graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            if (failure == 1) context.BeginPass(GraphicsFramePass.Overlay);
            context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
            if (failure == 2)
            {
                context.EndDirectionalShadowPass();
                throw new InvalidOperationException("Controlled recording failure.");
            }
        }));
        Assert.Equal(0UL, graphics.Diagnostics.Surface.SubmittedFrameCount);
        Assert.Equal(1, graphics.Diagnostics.Health.SubmissionFaultCount);
        Assert.Null(graphics.Diagnostics.DirectionalShadows!.Value.CpuMilliseconds);
        Assert.Equal(0UL, graphics.Diagnostics.DirectionalShadows.Value.CpuSubmission);
    }

    [Fact]
    public void LocalLightsNeedACompletedShadowPassAndStayInsideTheirLimit()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Local Light Order Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        graphics.ConfigureLocalLights(new(1));
        var lights = new GraphicsLocalLightFrame();
        lights.Begin(Vector2.Zero, 1);
        lights.Add(new(new(4, 0, 4), 2, Vector3.One));
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            Assert.Throws<InvalidOperationException>(() => context.SetLocalLights(lights));
            context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
            Assert.Throws<InvalidOperationException>(() => context.SetLocalLights(lights));
            context.EndDirectionalShadowPass();
            context.SetLocalLights(lights);
            lights.Add(new(new(9, 0, 9), 2, Vector3.One));
            Assert.Throws<ArgumentException>(() => context.SetLocalLights(lights));
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        Assert.Equal(new GraphicsLocalLightDiagnostics(1, 1), graphics.Diagnostics.LocalLights);
        graphics.ConfigureDirectionalShadows(default);
        Assert.False(graphics.LocalLights.Enabled);
    }
}
