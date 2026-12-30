using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

[Collection("Native postprocessing")]
public sealed class AmbientOcclusionTests
{
    private const int Width = 640, Height = 480;
    private static readonly GraphicsAmbientOcclusionView View = new(new(1.275f, 1.7f), new(0, 1), 17);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReusedOcclusionTargetsKeepTheirDescriptorsAndSynchronizeAllAccesses(bool enhanced, bool share)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new("FORGELINE Occlusion Lifetime Test", 320, 240));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, new()
        {
            ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = true, EnableGpuValidation = true,
            AllowEnhancedBarriers = enhanced, ShareTargetMemory = share
        });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        // Keep the sampled depth view alive independently of ambient occlusion, so only its two SRVs change.
        graphics.ConfigureParticleDepth(true);
        int descriptors = graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed;
        int work = graphics.Diagnostics.Resources.WorkDescriptorsUsed;
        for (int cycle = 0; cycle < 3; cycle++)
        {
            graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
            Assert.Equal(descriptors + 3, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
            Assert.Equal(work + 3, graphics.Diagnostics.Resources.WorkDescriptorsUsed);
            graphics.ConfigureAmbientOcclusion(new(AmbientOcclusionQuality.Low));
            Assert.Equal(share, graphics.FrameMemory.TotalBytes < graphics.FrameMemory.SeparateBytes);
            for (int picture = 0; picture < 12; picture++)
            {
                // Include omitted camera/world/overlay work and more frames than the buffer count.
                graphics.RenderFrame(GraphicsColor.ForgeLineClear, picture % 3 == 0 ? null : context =>
                {
                    context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
                    context.EndDirectionalShadowPass();
                    context.SetAmbientOcclusionView(View);
                    if (picture % 2 == 0) context.BeginPass(GraphicsFramePass.Overlay);
                });
            }
            graphics.WaitForIdle();
            Assert.Equal(descriptors + 5, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
            Assert.Equal(work + 5, graphics.Diagnostics.Resources.WorkDescriptorsUsed);
            graphics.Resize(320 + cycle * 8, 240 + cycle * 8);
            Assert.Equal(descriptors + 5, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
            Assert.Equal(work + 5, graphics.Diagnostics.Resources.WorkDescriptorsUsed);
            graphics.ConfigureAmbientOcclusion(default);
            Assert.Equal(descriptors + 3, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
            Assert.Equal(work + 3, graphics.Diagnostics.Resources.WorkDescriptorsUsed);
            graphics.ConfigurePostProcessing(GraphicsPostProcessingSettings.Neutral);
            Assert.Equal(descriptors, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);
            Assert.Equal(work, graphics.Diagnostics.Resources.WorkDescriptorsUsed);
        }
        Assert.True(enhanced || !graphics.UsesEnhancedBarriers);
        Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);
        Assert.Equal(0, graphics.Diagnostics.Debug.WarningCount);
        TestContext.Current.TestOutputHelper?.WriteLine($"enhanced={graphics.UsesEnhancedBarriers}; shared={share}; work={work}; descriptors={descriptors}");
    }

    // A box of 4 m on flat ground, seen from above. Sky light on the left half of the picture, only direct light on the right.
    private const string BoxOnGround = """
        struct Result { float4 Color : SV_Target0; float Depth : SV_Depth; };
        Result PSMain(float4 p : SV_Position) {
            float2 clip = p.xy / float2(640, 480) * float2(2, -2) + float2(-1, 1);
            float3 eye = float3(0, 12, -12), forward = normalize(float3(0, -1, 1)), up = normalize(float3(0, 1, 1));
            float3 ray = forward + float3(clip.x / 1.275, 0, 0) + up * clip.y / 1.7;
            float hit = eye.y / max(-ray.y, 1e-4);
            float3 a = (float3(-2, 0, -2) - eye) / ray, b = (float3(2, 4, 2) - eye) / ray;
            float3 near3 = min(a, b), far3 = max(a, b);
            float enter = max(near3.x, max(near3.y, near3.z)), leave = min(far3.x, min(far3.y, far3.z));
            if (enter < leave) hit = min(hit, enter);
            Result result;
            result.Color = float4(0.4.xxx, p.x < 320 ? 1 : 0);
            result.Depth = 1 / hit; // The ray advances one meter along the view direction per unit.
            return result;
        }
        """;

    [Theory]
    [InlineData(AmbientOcclusionQuality.Low, false)]
    [InlineData(AmbientOcclusionQuality.High, false)]
    [InlineData(AmbientOcclusionQuality.Low, true)]
    public void ABoxDarkensTheSkyLightAtItsFootAndNothingElse(AmbientOcclusionQuality quality, bool atmosphere)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new("FORGELINE Ambient Occlusion Test", Width, Height));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        Assert.Throws<InvalidOperationException>(() => graphics.ConfigureAmbientOcclusion(new(quality)));
        graphics.ConfigureSceneOutput(new(true, 1, false));
        if (atmosphere) graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = AtmosphereQuality.Height });
        using var scene = CreateFullscreen(graphics, BoxOnGround, scene: true);
        using var overlay = CreateFullscreen(graphics, "float4 PSMain():SV_Target0 { return float4(.1,.8,.3,1); }", scene: false);

        byte[] before = Capture(null);
        graphics.ConfigureAmbientOcclusion(new(quality));
        Assert.Equal(quality, graphics.AmbientOcclusion.Quality);
        // Without a camera nothing changes.
        Assert.Equal(before, Capture(null));
        Assert.False(graphics.Diagnostics.AmbientOcclusion.Applied);
        byte[] after = Capture(View);
        Assert.True(graphics.Diagnostics.AmbientOcclusion.Applied);
        Assert.Equal(Width * Height * 2, graphics.Diagnostics.AmbientOcclusion.TargetBytes);
        Assert.Equal(after, Capture(View));
        if (Environment.GetEnvironmentVariable("FORGELINE_POST_REGRESSION_OUTPUT") is { Length: > 0 } folder)
        {
            using var file = File.Create(Path.Combine(folder, $"occlusion-{quality}.ppm"));
            file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{Width} {Height}\n255\n"));
            for (int i = 0; i < after.Length; i += 4) file.Write(after.AsSpan(i, 3));
        }

        for (int y = 0; y < Height; y++)
            Assert.True(before.AsSpan((y * Width + Width / 2) * 4, Width * 2).SequenceEqual(after.AsSpan((y * Width + Width / 2) * 4, Width * 2)),
                $"Direct light or the overlay changed in row {y}.");
        // The front of the box meets the ground here.
        (int x, int foot) = Project(new(-1, 0, -2));
        Assert.InRange(Share(x, foot + 6), 0.45, 0.92);
        Assert.InRange(Share(x, foot - 6), 0.45, 0.95);
        // Open ground stays as it is, and so does the far ground right behind the upper edge of the box.
        (int openX, int openY) = Project(new(-7, 0, -3));
        Assert.InRange(Share(openX, openY), 0.985, 1.001);
        // Nothing is known outside the picture, so its border must not darken.
        Assert.InRange(Share(0, Height / 2), 0.95, 1.001);
        Assert.InRange(Share(100, 0), 0.9, 1.001);
        (int edgeX, int edge) = Project(new(-1, 4, 2));
        Assert.InRange(Share(edgeX, edge - 4), 0.93, 1.001);
        Assert.InRange(Share(edgeX, edge + 12), 0.97, 1.001);

        graphics.ConfigureAmbientOcclusion(default);
        Assert.Equal(before, Capture(null));

        double Share(int px, int py) => after[(py * Width + px) * 4] / (double)before[(py * Width + px) * 4];
        byte[] Capture(GraphicsAmbientOcclusionView? view)
        {
            byte[] pixels = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => Draw(context, view));
            // Without occlusion the picture passes on the alpha of the scene. Nobody sees it.
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
        void Draw(IGraphicsCommandContext context, GraphicsAmbientOcclusionView? view)
        {
            if (view is { } camera) context.SetAmbientOcclusionView(camera);
            context.SetPipeline(scene); context.Draw(3);
            context.BeginPass(GraphicsFramePass.Overlay);
            context.SetScissor(400, 40, 500, 90);
            context.SetPipeline(overlay); context.Draw(3);
        }
    }

    private static IGraphicsPipeline CreateFullscreen(D3D12GraphicsDevice graphics, string pixel, bool scene)
    {
        var compiler = new DxcShaderCompiler();
        var vertex = compiler.Compile("float4 VSMain(uint id:SV_VertexID):SV_Position { float2 uv=float2((id<<1)&2,id&2); return float4(uv*float2(2,-2)+float2(-1,1),.5,1); }",
            GraphicsShaderStage.Vertex, "VSMain", "OcclusionSceneVertex.hlsl");
        return graphics.CreateGraphicsPipeline(new(vertex, compiler.Compile(pixel, GraphicsShaderStage.Pixel, "PSMain", "OcclusionScenePixel.hlsl"))
        {
            TargetFormat = scene ? GraphicsFrameTargetFormat.Rgba16Float : GraphicsFrameTargetFormat.Rgba8Unorm, CullMode = GraphicsCullMode.None, DepthEnabled = scene
        });
    }

    [Theory]
    [InlineData(AntialiasingMode.Disabled)]
    [InlineData(AntialiasingMode.Temporal)]
    public void SunlightStopsRightBehindTheFootOfABox(AntialiasingMode antialiasing)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new("FORGELINE Contact Shadow Test", Width, Height));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        graphics.ConfigurePostProcessing(new() { Antialiasing = antialiasing });
        // The left half is ground in the sun, the right half something that glows without any light from the sky.
        using var scene = CreateFullscreen(graphics, BoxOnGround.Replace("p.x < 320 ? 1 : 0", "p.x < 320 ? .2 : 0", StringComparison.Ordinal), scene: true);
        graphics.ConfigureAmbientOcclusion(new(AmbientOcclusionQuality.High));
        // The camera looks down at 45 degrees along +Z. The sun stands low behind the box.
        Vector3 forward = Vector3.Normalize(new(0, -1, 1)), up = Vector3.Normalize(new(0, 1, 1)), sun = Vector3.Normalize(new(0, 1, 1));
        GraphicsAmbientOcclusionView lit = View with { ToLight = new(sun.X, Vector3.Dot(sun, up), Vector3.Dot(sun, forward)) };
        byte[] without = Capture(lit);
        graphics.ConfigureAmbientOcclusion(new(AmbientOcclusionQuality.High) { ContactShadows = true });
        Assert.Equal(Width * Height * 3, graphics.Diagnostics.AmbientOcclusion.TargetBytes);
        // Without a direction to the sun there is nothing to follow.
        Assert.Equal(without, Capture(View));
        byte[] with = Capture(lit);

        (int x, int foot) = Project(new(-1, 0, -2));
        Assert.InRange(Share(x, foot + 4), .2, .85);
        // The shadow ends after a short way, which is the task of the shadow maps.
        (int endX, int end) = Project(new(-1, 0, -4));
        Assert.InRange(Share(endX, end), .985, 1.001);
        (int openX, int openY) = Project(new(-7, 0, -3));
        Assert.InRange(Share(openX, openY), .985, 1.001);
        for (int y = 0; y < Height; y++)
            for (int px = Width / 2 + 4; px < Width; px++)
                Assert.InRange(with[(y * Width + px) * 4] - without[(y * Width + px) * 4], -1, 1);
        // From far away the shadow is smaller than a pixel.
        Assert.Throws<ArgumentException>(() => new GraphicsAmbientOcclusionSettings(AmbientOcclusionQuality.Disabled) { ContactShadows = true }.Validate());

        double Share(int px, int py) => with[(py * Width + px) * 4] / (double)without[(py * Width + px) * 4];
        byte[] Capture(GraphicsAmbientOcclusionView view)
        {
            byte[] pixels = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.SetAmbientOcclusionView(view);
                if (antialiasing == AntialiasingMode.Temporal)
                    context.SetTemporalView(new(Matrix4x4.CreateLookAt(new(0, 12, -12), Vector3.Zero, Vector3.UnitY) *
                        new Matrix4x4(View.Focal.X, 0, 0, 0, 0, View.Focal.Y, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0), View.DepthRange, new(0, 12, -12), 17, 1));
                context.SetPipeline(scene); context.Draw(3);
            });
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
    }

    private static (int X, int Y) Project(Vector3 point)
    {
        Vector3 forward = Vector3.Normalize(new(0, -1, 1)), up = Vector3.Normalize(new(0, 1, 1)), to = point - new Vector3(0, 12, -12);
        float distance = Vector3.Dot(to, forward);
        return ((int)((to.X * View.Focal.X / distance + 1) * Width / 2), (int)((1 - Vector3.Dot(to, up) * View.Focal.Y / distance) * Height / 2));
    }

    [Fact]
    public void TheRadiusGrowsWithTheCameraDistanceWithinLimits()
    {
        Assert.Equal(2, (View with { CameraDistance = 40 }).Radius);
        Assert.Equal(3, (View with { CameraDistance = 120 }).Radius, 3);
        Assert.Equal(8, (View with { CameraDistance = 1000 }).Radius);
        Assert.Throws<ArgumentException>(() => (View with { CameraDistance = float.NaN }).Validate());
        Assert.Throws<ArgumentException>(() => (View with { DepthRange = default }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsAmbientOcclusionSettings((AmbientOcclusionQuality)9).Validate());
        Assert.Equal((0, 0), (default(GraphicsAmbientOcclusionSettings).Slices, default(GraphicsAmbientOcclusionSettings).Steps));
    }
}
