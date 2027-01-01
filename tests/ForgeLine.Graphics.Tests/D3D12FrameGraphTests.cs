using System.Diagnostics;
using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12FrameGraphTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DynamicBackgroundLeavesTemporalCameraAndMotionSubmissionAvailable(bool inSteps)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = Open(platform);
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, Configuration);
        Configure(graphics);
        graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal, InSteps = inSteps });
        Matrix4x4 projection = GraphicsDepth.CreatePerspectiveFieldOfView(.6f, 4f / 3, .5f, 500);
        for (int i = 0; i < 3; i++)
            graphics.CaptureFrame(new GraphicsColor(.125f, .25f, .5f, 1) { IsSceneLight = true }, context =>
            {
                context.SetTemporalView(new(projection, new(-projection.M33, projection.M43), Vector3.Zero, 20, 1));
                context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
                context.EndDirectionalShadowPass();
                if (context.BeginMotionPass().HasValue) context.EndMotionPass();
                context.BeginPass(GraphicsFramePass.Overlay);
                Assert.Throws<InvalidOperationException>(() => ((D3D12GraphicsCommandContext)context).DrawSceneBackground());
            });
        Assert.True(graphics.Diagnostics.Temporal.Applied);
        Assert.Equal(1, graphics.Diagnostics.Frame!.Value.BackgroundDrawCalls);
        Assert.Equal(0, graphics.Diagnostics.Debug.WarningCount);
        Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);
    }

    [Fact]
    public void HeldShadersGiveTheSamePictureAndFramesGoOnAfterwards()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = Open(platform);
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, Configuration with { EnableDebugLayer = false });
        Configure(graphics);
        byte[] before = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, static _ => { });
        // Whether it is possible depends on the driver and on the developer mode of Windows. Both answers are fine here.
        bool held = graphics.HoldShaders(true);
        Assert.Equal(before, graphics.CaptureFrame(GraphicsColor.ForgeLineClear, static _ => { }));
        Assert.Equal(held, graphics.HoldShaders(true));
        if (held) Assert.True(graphics.HoldShaders(false));
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        Assert.Equal(before, graphics.CaptureFrame(GraphicsColor.ForgeLineClear, static _ => { }));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ChangingSceneBackgroundKeepsTargetsAndProducesNoDebugWarnings(bool enhanced, bool share)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = Open(platform);
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            Configuration with { AllowEnhancedBarriers = enhanced, ShareTargetMemory = share });
        Configure(graphics);
        GameFrame frame = graphics.Frame;
        FrameTargetMemory memory = graphics.FrameMemory;
        GraphicsColor[] colors = [GraphicsColor.ForgeLineClear,
            new(.125f, .25f, .5f, 1) { IsSceneLight = true },
            new(.5f, .25f, .125f, .5f), new(2.5f, .25f, .125f, 1) { IsSceneLight = true }];
        byte[] first = graphics.CaptureFrame(colors[0], static _ => { });
        byte[] second = graphics.CaptureFrame(colors[1], static _ => { });
        Assert.False(first.AsSpan().SequenceEqual(second));
        Span<float> expected = stackalloc float[4];
        for (int i = 0; i < 8; i++)
        {
            GraphicsColor color = colors[i % colors.Length];
            GraphicsStageCapture capture = graphics.CaptureFrameDiagnostics(color, context =>
            {
                Draw(context);
                // A restricted viewport/scissor from this frame must not leak into the next background.
                context.SetViewport(0, 0, 1, 1);
                context.SetScissor(0, 0, 1, 1);
            }, GraphicsCaptureStages.SceneLinear | GraphicsCaptureStages.WorldDepth | GraphicsCaptureStages.FinalColor);
            GraphicsStageReadback scene = Assert.Single(capture.Stages, s => s.Stage == GraphicsCaptureStages.SceneLinear);
            byte[] pixels = GraphicsReadbackRows.LogicalBytes(scene.Layout!.Value, scene.RawBytes.Span);
            expected[0] = color.Red; expected[1] = color.Green; expected[2] = color.Blue;
            expected[3] = color.IsSceneLight ? color.Alpha : -1 - color.Alpha;
            for (int pixel = 0; pixel < pixels.Length; pixel += 8)
                for (int channel = 0; channel < 4; channel++)
                    Assert.Equal(BitConverter.HalfToUInt16Bits((Half)expected[channel]),
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(pixel + channel * 2)));
            GraphicsStageReadback depth = Assert.Single(capture.Stages, s => s.Stage == GraphicsCaptureStages.WorldDepth);
            Assert.All(GraphicsReadbackRows.LogicalBytes(depth.Layout!.Value, depth.RawBytes.Span), value => Assert.Equal(0, value));
            Assert.Equal(color == GraphicsColor.ForgeLineClear ? 0 : 1, graphics.Diagnostics.Frame!.Value.BackgroundDrawCalls);
        }
        Assert.Same(frame, graphics.Frame);
        Assert.Same(memory, graphics.FrameMemory);
        Assert.True(graphics.Diagnostics.Debug.Enabled);
        Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);
        Assert.Equal(0, graphics.Diagnostics.Debug.WarningCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothKindsOfBarriersAndSharedMemoryGiveTheSamePicture(bool inSteps)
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
                graphics.ConfigurePostProcessing(graphics.PostProcessing with { InSteps = inSteps, Look = new() { Exposure = new(-3, .1f, .1f) } });
                Assert.Equal(share, graphics.FrameMemory.TotalBytes < graphics.FrameMemory.SeparateBytes);
                Assert.True(enhanced || !graphics.UsesEnhancedBarriers);
                byte[] picture = [];
                // More frames than buffers, so every target is taken over several times.
                for (int i = 0; i < 5; i++)
                {
                    picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Draw);
                    // Only ordinary frames measure the brightness.
                    graphics.RenderFrame(GraphicsColor.ForgeLineClear, Draw);
                }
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
