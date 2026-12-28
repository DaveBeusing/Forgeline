using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12DirectionalShadowTests
{
    [Theory]
    [InlineData(DirectionalShadowQuality.Medium, false, true)]
    [InlineData(DirectionalShadowQuality.High, false, true)]
    [InlineData(DirectionalShadowQuality.Medium, true, true)]
    [InlineData(DirectionalShadowQuality.High, true, true)]
    [InlineData(DirectionalShadowQuality.Medium, true, false)]
    [InlineData(DirectionalShadowQuality.High, true, false)]
    public void KeptMapIsLazyAndItsLogicalBytesRetireWithItsGeneration(DirectionalShadowQuality quality, bool debug, bool enhanced)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new("FORGELINE Kept Shadow Accounting", 320, 240));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = debug, AllowEnhancedBarriers = enhanced });
        long baselineBytes = graphics.ResourceMemory.LiveResourceBytes, baselineCount = graphics.ResourceMemory.LiveResourceCount;
        var settings = new GraphicsDirectionalShadowSettings(quality);
        graphics.ConfigureDirectionalShadows(settings);
        long beforeBytes = graphics.ResourceMemory.LiveResourceBytes, beforeCount = graphics.ResourceMemory.LiveResourceCount;
        var view = new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1);
        var views = new GraphicsShadowCascades(Enumerable.Repeat(view, settings.CascadeCount).ToArray());
        int generation = 0;
        Frame(context => generation = context.KeptShadowGeneration);
        Assert.Equal(beforeBytes, graphics.ResourceMemory.LiveResourceBytes);
        Frame(context => { context.RenewKeptShadow(1); context.UseKeptShadows(2); });
        Assert.Equal(beforeBytes + settings.PayloadBytes, graphics.ResourceMemory.LiveResourceBytes);
        Assert.Equal(beforeCount + 1, graphics.ResourceMemory.LiveResourceCount);
        int allocatedGeneration = ((D3D12GraphicsDevice)graphics).KeptShadowGeneration;
        Assert.Equal(generation + 1, allocatedGeneration);
        Frame(context => context.UseKeptShadows(2));
        Assert.Equal(beforeBytes + settings.PayloadBytes, graphics.ResourceMemory.LiveResourceBytes);
        graphics.ConfigureDirectionalShadows(default);
        Assert.Equal(baselineBytes, graphics.ResourceMemory.LiveResourceBytes);
        Assert.Equal(baselineCount, graphics.ResourceMemory.LiveResourceCount);
        Assert.Equal(allocatedGeneration + 1, ((D3D12GraphicsDevice)graphics).KeptShadowGeneration);
        graphics.ConfigureDirectionalShadows(settings);
        Frame(context =>
        {
            Assert.Equal(allocatedGeneration + 1, context.KeptShadowGeneration);
            context.RenewKeptShadow(1); context.UseKeptShadows(2);
            Assert.Equal(allocatedGeneration + 1, context.KeptShadowGeneration);
        });
        Assert.Equal(beforeBytes + settings.PayloadBytes, graphics.ResourceMemory.LiveResourceBytes);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        if (debug) Assert.True(graphics.Diagnostics.Debug.Enabled);
        Assert.Equal(0, graphics.Diagnostics.Debug.WarningCount);
        Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);

        void Frame(Action<IGraphicsCommandContext> action)
        {
            bool recorded = false;
            ulong submitted = graphics.Diagnostics.Surface.SubmittedFrameCount;
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                recorded = true;
                context.BeginDirectionalShadowPass(views);
                action(context);
                context.EndDirectionalShadowPass();
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            graphics.WaitForIdle();
            Assert.True(recorded);
            Assert.Equal(submitted + 1, graphics.Diagnostics.Surface.SubmittedFrameCount);
            Assert.False(graphics.Diagnostics.Surface.IsOccluded);
        }
    }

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
    public void KeptShadowsComeFirstAndLastUntilTheMapIsReplaced()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Kept Shadow Order Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        var view = new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1);
        var views = new GraphicsShadowCascades([view, view, view]);
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Medium));
        int generation = -1;
        Frame(context =>
        {
            Assert.True(context.CanKeepShadows);
            generation = context.KeptShadowGeneration;
            Assert.Throws<InvalidOperationException>(() => context.UseKeptShadows(2));
            Assert.Throws<ArgumentOutOfRangeException>(() => context.RenewKeptShadow(3));
            context.RenewKeptShadow(1); context.RenewKeptShadow(2);
            Assert.Equal(generation + 1, context.KeptShadowGeneration);
            Assert.Throws<InvalidOperationException>(() => context.SelectShadowCascade(1));
            Assert.Throws<InvalidOperationException>(context.EndDirectionalShadowPass);
            context.UseKeptShadows(6);
            Assert.Throws<InvalidOperationException>(() => context.RenewKeptShadow(1));
            context.SelectShadowCascade(1);
        });
        Frame(context =>
        {
            Assert.Equal(generation + 1, context.KeptShadowGeneration);
            context.UseKeptShadows(6);
        });
        graphics.WaitForIdle();
        // Another size needs another map.
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.High));
        Frame(context =>
        {
            Assert.Throws<InvalidOperationException>(() => context.UseKeptShadows(2));
            context.RenewKeptShadow(1);
            Assert.Equal(generation + 2, context.KeptShadowGeneration);
            context.UseKeptShadows(2);
        });
        // A captured frame has to show the same on every run.
        graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
        {
            Assert.False(context.CanKeepShadows);
            context.BeginDirectionalShadowPass(views);
            Assert.Throws<NotSupportedException>(() => context.RenewKeptShadow(1));
            context.EndDirectionalShadowPass();
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);

        void Frame(Action<IGraphicsCommandContext> record) => graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            context.BeginDirectionalShadowPass(views);
            record(context);
            context.EndDirectionalShadowPass();
            context.BeginPass(GraphicsFramePass.Overlay);
        });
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
        lights.Begin(Matrix4x4.Identity);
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
