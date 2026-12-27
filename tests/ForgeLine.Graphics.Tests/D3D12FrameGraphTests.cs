using System.Diagnostics;
using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12FrameGraphTests
{
    [Fact]
    public void BothKindsOfBarriersAndSharedMemoryGiveTheSamePicture()
    {
        byte[]? expected = null;
        foreach (bool enhanced in new[] { false, true })
            foreach (bool share in new[] { false, true })
            {
                using var platform = new WindowsPlatform();
                using IWindow window = Open(platform);
                using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
                    Configuration with { AllowEnhancedBarriers = enhanced, ShareTargetMemory = share });
                if (!graphics.SupportsAtmosphere) return;
                Configure(graphics);
                Assert.Equal(share, graphics.FrameMemory.TotalBytes < graphics.FrameMemory.SeparateBytes);
                Assert.True(enhanced || !graphics.UsesEnhancedBarriers);
                byte[] picture = [];
                // More frames than buffers, so every target is taken over several times.
                for (int i = 0; i < 5; i++) picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Draw);
                expected ??= picture;
                Assert.Equal(expected, picture);
                Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);
                Assert.Equal(0, graphics.Diagnostics.Debug.WarningCount);
                TestContext.Current.TestOutputHelper?.WriteLine($"enhanced {graphics.UsesEnhancedBarriers}, " +
                    $"{graphics.FrameMemory.TotalBytes} of {graphics.FrameMemory.SeparateBytes} bytes");
            }
    }

    [Fact]
    public void FramesMayLeaveOutPassesInAnyMixture()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = Open(platform);
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, Configuration);
        if (!graphics.SupportsAtmosphere) return;
        Configure(graphics);
        byte[] expected = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Draw);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, static context => context.BeginPass(GraphicsFramePass.Overlay));
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, Draw);
        graphics.CaptureFrameDiagnostics(GraphicsColor.ForgeLineClear, Draw, GraphicsCaptureStages.All);
        Assert.Equal(expected, graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Draw));
    }

    [Fact]
    public void AnUnchangedFrameKeepsItsGraph()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = Open(platform);
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, Configuration);
        if (!graphics.SupportsAtmosphere) return;
        Configure(graphics);
        GameFrame frame = graphics.Frame;
        for (int i = 0; i < 4; i++) graphics.RenderFrame(GraphicsColor.ForgeLineClear, Draw);
        Assert.Same(frame, graphics.Frame);
        graphics.ConfigureSceneOutput(graphics.SceneOutput with { Exposure = 2 });
        Assert.Same(frame, graphics.Frame);
        graphics.ConfigureDirectionalShadows(default);
        Assert.NotSame(frame, graphics.Frame);
        Assert.Equal(-1, graphics.Frame.IndexOf(GameFramePass.Shadows));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PassesAllocateNextToNothing(bool enhanced)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = Open(platform);
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            Configuration with { EnableDebugLayer = false, EnableGpuValidation = false, AllowEnhancedBarriers = enhanced });
        if (!graphics.SupportsAtmosphere) return;
        Configure(graphics);
        for (int i = 0; i < 30; i++) graphics.RenderFrame(GraphicsColor.ForgeLineClear, Draw);
        const int frames = 60;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < frames; i++) graphics.RenderFrame(GraphicsColor.ForgeLineClear, Draw);
        long perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / frames;
        TestContext.Current.TestOutputHelper?.WriteLine($"enhanced {graphics.UsesEnhancedBarriers}: {perFrame} bytes per frame");
        Assert.True(perFrame < 1024, $"One frame allocated {perFrame} bytes.");
    }

    private static GraphicsConfiguration Configuration => new()
    { EnableVSync = false, ForceSoftwareAdapter = true, EnableDebugLayer = true, EnableGpuValidation = true };

    private static IWindow Open(WindowsPlatform platform) =>
        platform.CreateWindow(new WindowConfiguration("FORGELINE Frame Graph Test", 320, 240));

    private static void Configure(D3D12GraphicsDevice graphics)
    {
        graphics.ConfigureSceneOutput(new(true, 1.15f, true, .75f));
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = AtmosphereQuality.Height });
        graphics.ConfigureParticleDepth(true);
    }

    private static void Draw(IGraphicsCommandContext context)
    {
        context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
        context.EndDirectionalShadowPass();
        var native = (D3D12GraphicsCommandContext)context;
        native.BeginParticlePass();
        native.EndParticlePass();
        context.BeginPass(GraphicsFramePass.Overlay);
    }
}
