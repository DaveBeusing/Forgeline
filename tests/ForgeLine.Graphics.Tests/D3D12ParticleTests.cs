using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12ParticleTests
{
    [Fact]
    public void SmokeUsesTheCurrentLocalLightFrameAndClearsItOnTheNextFrame()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Smoke Lighting", 320, 240));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        graphics.ConfigureLocalLights(new(1));
        using var renderer = new GpuParticleRenderer(graphics, 32);
        var lights = new GraphicsLocalLightFrame();
        byte[] dark = Capture(false);
        byte[] lit = Capture(true);
        int center = (120 * 320 + 160) * 4;
        Assert.True(lit[center] > dark[center] + 30);
        Assert.Equal(dark, Capture(false));
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);

        byte[] Capture(bool fire)
        {
            lights.Begin(Matrix4x4.Identity);
            if (fire) lights.Add(new(new(0, 0, .7f), 5, new(3, .5f, .1f)));
            GraphicsParticle[] data = [new(new(0, 0, .7f, .25f), new(0, 0, 0, 1), new(.2f, .2f, .2f, 1), new(.5f, 0, 0, 0))];
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1));
                context.EndDirectionalShadowPass();
                context.SetLocalLights(lights);
                renderer.Render(context, data, Matrix4x4.Identity, Vector3.UnitX, Vector3.UnitY, 0, 1, 1, false, false);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
        }
    }

    [Fact]
    public void AProceduralRendererAllocatesNoTexturesAndLeavesMissingSheetPicturesInvisible()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Procedural Particle Contract", 320, 240));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        int textures = graphics.Diagnostics.Resources.LoadedTextureCount;
        using var renderer = new GpuParticleRenderer(graphics, 512);
        Assert.Equal(textures, graphics.Diagnostics.Resources.LoadedTextureCount);
        byte[] empty = Capture([]);
        GraphicsParticle picture = new(new(0, 0, .25f, .25f), new(0, 0, 0, 1), new(0, 1, 0, 1), new(.5f, 0, new ParticlePicture(0, 2).Kind, 0));
        Assert.Equal(empty, Capture([picture]));
        byte[] procedural = Capture([picture with { Shape = new(.5f, 0, 2, 0) }]);
        Assert.True(procedural[(120 * 320 + 160) * 4 + 1] > 128);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);

        byte[] Capture(GraphicsParticle[] particles)
        {
            bool recorded = false;
            ulong submitted = graphics.Diagnostics.Surface.SubmittedFrameCount;
            byte[] image = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                recorded = true;
                renderer.Render(context, particles, Matrix4x4.Identity, Vector3.UnitX, Vector3.UnitY, 1, -1, 1, false, false);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            Assert.True(recorded);
            Assert.Equal(submitted + 1, graphics.Diagnostics.Surface.SubmittedFrameCount);
            return image;
        }
    }

    [Fact]
    public void PerspectiveDepthBecomesDistanceAndRetainsVisibleForegroundParticles()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Perspective Particle Depth", 320, 240));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        using var renderer = new GpuParticleRenderer(graphics, 512);
        Matrix4x4 projection = GraphicsDepth.CreatePerspectiveFieldOfView(MathF.PI / 3, 320f / 240, .25f, 1000);
        Matrix4x4 view = Matrix4x4.CreateLookAt(new(0, 0, 10), Vector3.Zero, Vector3.UnitY);
        Vector4 plane = Vector4.Transform(new Vector4(0, 0, -20, 1), projection);
        float depth = plane.Z / plane.W;
        var compiler = new DxcShaderCompiler();
        var vertex = compiler.Compile("""
            float4 VSMain(uint id : SV_VertexID) : SV_Position {
                float2 uv = float2((id<<1)&2,id&2);
                return float4(uv*float2(2,-2)+float2(-1,1),PLANE_DEPTH,1);
            }
            """.Replace("PLANE_DEPTH", depth.ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
            GraphicsShaderStage.Vertex, "VSMain", "PerspectiveParticlePlane.hlsl");
        var pixel = compiler.Compile("float4 PSMain() : SV_Target0 { return float4(.1,.2,.3,1); }",
            GraphicsShaderStage.Pixel, "PSMain", "PerspectiveParticlePlanePixel.hlsl");
        using var opaque = graphics.CreateGraphicsPipeline(new(vertex, pixel) { DepthEnabled = true, CullMode = GraphicsCullMode.None });
        byte[] Capture(Matrix4x4 depthRange, float distance = 10)
        {
            GraphicsParticle[] particles = [new(new(0, 0, 10 - distance, .25f), new(0, 0, 0, 1), new(0, 1, 0, 1), new(1, 0, 2, 0))];
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.SetPipeline(opaque); context.Draw(3);
                renderer.Render(context, particles, view * projection, Vector3.UnitX, Vector3.UnitY,
                    -depthRange.M33, depthRange.M43, 1, false, false);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
        }
        // Read with the opposite depth direction, the plane seems to stand in front of the particle.
        byte[] incorrect = Capture(Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, 320f / 240, .25f, 1000));
        byte[] correct = Capture(projection);
        var surface = graphics.Diagnostics.Surface;
        int center = (surface.Height / 2 * surface.Width + surface.Width / 2) * 4;
        Assert.True(correct[center + 1] > incorrect[center + 1] + 50);
        byte[] near = Capture(projection, .3f);
        byte[] middle = Capture(projection, .75f);
        byte[] beyondFade = Capture(projection, 1.5f);
        Assert.True(middle[center + 1] > near[center + 1] + 20);
        Assert.True(beyondFade[center + 1] > middle[center + 1] + 20);
        Assert.Equal(correct, Capture(projection));
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpritesUseOpaqueDepthWithoutWritingItAndSurviveResize(bool linear)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Particle Depth", 320, 240));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        graphics.ConfigureSceneOutput(new(linear,1,false));
        using var particles = new GpuParticleRenderer(graphics,512);
        var compiler = new DxcShaderCompiler();
        var vs = compiler.Compile("""
            float4 VSMain(uint id : SV_VertexID) : SV_Position {
                float2 uv = float2((id<<1)&2,id&2);
                return float4(uv*float2(2,-2)+float2(-1,1),.4,1);
            }
            """,GraphicsShaderStage.Vertex,"VSMain","ParticleDepthPlaneVertex.hlsl");
        var ps = compiler.Compile("float4 PSMain() : SV_Target0 { return float4(.1,.2,.3,1); }",GraphicsShaderStage.Pixel,"PSMain","ParticleDepthPlanePixel.hlsl");
        using var ground = graphics.CreateGraphicsPipeline(new(vs,ps) { DepthEnabled=true,CullMode=GraphicsCullMode.None,
            TargetFormat=linear ? GraphicsFrameTargetFormat.Rgba16Float : GraphicsFrameTargetFormat.Rgba8Unorm });
        byte[] Capture(float depth)
        {
            GraphicsParticle[] data = [new(new(0,0,depth,.25f),new(0,0,0,1),new(0,1,0,1),new(.2f,0,2,0))];
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear,context =>
            {
                context.SetPipeline(ground); context.Draw(3);
                particles.Render(context,data,Matrix4x4.Identity,Vector3.UnitX,Vector3.UnitY,0,1,1,false,linear);
                context.SetPipeline(ground);
                Assert.Throws<InvalidOperationException>(()=>context.Draw(3));
                context.BeginPass(GraphicsFramePass.Overlay);
            });
        }
        byte[] behind=Capture(.3f), front=Capture(.7f), intersection=Capture(.41f);
        Assert.Equal(behind,Capture(.3f));
        int center=(120*320+160)*4;
        Assert.True(front[center+1]>behind[center+1]);
        Assert.InRange(intersection[center+1],behind[center+1],front[center+1]);
        Assert.Equal(1,graphics.Diagnostics.Particles!.Value.DepthDescriptors);
        Assert.NotNull(graphics.Diagnostics.Particles.Value.UpdateAndRenderGpuMilliseconds);
        Assert.Equal(0,graphics.Diagnostics.Resources.TextureBindingFailureCount);
        graphics.Resize(0,0); graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        Assert.True(graphics.Diagnostics.Surface.IsSuspended);
        graphics.Resize(640,400); graphics.RenderFrame(GraphicsColor.ForgeLineClear); byte[] resized=Capture(.7f);
        Assert.Equal(640*400*4,resized.Length);
        particles.Dispose(); ground.Dispose(); graphics.WaitForIdle();
        graphics.ConfigureParticleDepth(false);
        Assert.Equal(0,graphics.Diagnostics.Particles.Value.DepthDescriptors);
        Assert.Equal(0,graphics.Diagnostics.Health.PendingRetirementCount);
    }

    // The shifted picture of temporal antialiasing may leave the last column without color and depth.
    [Fact]
    public void GroundMarksReachAnOutermostColumnWithoutDepth()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Particle Border", 320, 240));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        using var renderer = new GpuParticleRenderer(graphics, 512);
        Matrix4x4 projection = GraphicsDepth.CreatePerspectiveFieldOfView(MathF.PI / 3, 320f / 240, .25f, 1000);
        var eye = new Vector3(0, 10, 0);
        Matrix4x4 view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, -Vector3.UnitZ);
        float depth = -projection.M33 + projection.M43 / 10;
        var compiler = new DxcShaderCompiler();
        var vertex = compiler.Compile("""
            float4 VSMain(uint id : SV_VertexID) : SV_Position {
                float2 uv = float2((id<<1)&2,id&2);
                return float4(uv*float2(2,-2)+float2(-1,1),PLANE_DEPTH,1);
            }
            """.Replace("PLANE_DEPTH", depth.ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
            GraphicsShaderStage.Vertex, "VSMain", "ParticleBorderPlane.hlsl");
        var pixel = compiler.Compile("float4 PSMain(float4 position : SV_Position) : SV_Target0 { clip(319 - position.x); return float4(.6,.6,.6,1); }",
            GraphicsShaderStage.Pixel, "PSMain", "ParticleBorderPlanePixel.hlsl");
        using var ground = graphics.CreateGraphicsPipeline(new(vertex, pixel) { DepthEnabled = true, CullMode = GraphicsCullMode.None });
        byte[] Capture(bool marked) => graphics.CaptureFrame(new GraphicsColor(.6f, .6f, .6f, 1), context =>
        {
            context.SetPipeline(ground); context.Draw(3);
            GraphicsParticle[] marks = marked ? [new(new(0, 0, 0, 0), new(0, 1, 0, 1), new(.05f, .05f, .05f, 1), new(16, 0, 10, 0))] : [];
            renderer.Render(context, marks, view * projection, Vector3.UnitX, -Vector3.UnitZ, -projection.M33, projection.M43, 1, false, false, eye);
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        byte[] clean = Capture(false), marked = Capture(true);
        int Darkening(int column) => Enumerable.Range(0, 240).Sum(row => clean[(row * 320 + column) * 4] - marked[(row * 320 + column) * 4]);
        Assert.True(Darkening(318) > 240 * 20);
        Assert.InRange(Darkening(319), Darkening(318) * .9, Darkening(318) * 1.1);
    }

    [Fact]
    public void SheetPicturesPlayTheirFramesMirroredAndLit()
    {
        const int side = 256, frame = side / ParticlePicture.SheetColumns;
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Particle Sheet", 320, 240));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        // The first frame is empty. The second one covers its left half and takes light from the right side alone.
        using var renderer = new GpuParticleRenderer(graphics, 512,
        [
            Sheet((x, y) => x is >= frame and < frame + frame / 2 && y < frame ? [255, 0, 0, 255] : [0, 0, 0, 0]),
            Sheet((_, _) => [0, 0, 0, 0]),
            Sheet((_, _) => [128, 128, 0, 0])
        ]);
        Matrix4x4 projection = GraphicsDepth.CreatePerspectiveFieldOfView(MathF.PI / 3, 320f / 240, .25f, 1000);
        var eye = new Vector3(0, 0, 10);
        Matrix4x4 view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        (int Left, int Right) Capture(float age, Vector3 light, float angle = 0)
        {
            GraphicsParticle[] particles = [new(new(0, 0, 0, age), new(0, 0, 0, 2), new(.6f, .6f, .6f, 1), new(4, 0, new ParticlePicture(0, 2).Kind, angle))];
            byte[] picture = graphics.CaptureFrame(new GraphicsColor(0, 0, 0, 1), context =>
            {
                renderer.Render(context, particles, view * projection, Vector3.UnitX, Vector3.UnitY, -projection.M33, projection.M43, 1, false, false,
                    eye, light);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            return (picture[(120 * 320 + 130) * 4], picture[(120 * 320 + 190) * 4]);
        }

        // Before the fade at the end of its life the picture has reached most of the second frame.
        var lit = Capture(1.4f, Vector3.UnitX);
        Assert.True(lit.Left > lit.Right + 40);
        Assert.True(Capture(.4f, Vector3.UnitX).Left < lit.Left - 20);
        // A mirrored picture shows the other half, and its light still comes from the same side of the world.
        var mirrored = Capture(1.4f, Vector3.UnitX, ParticlePicture.Mirrored);
        Assert.True(mirrored.Right > mirrored.Left);
        Assert.True(mirrored.Right < lit.Left - 20);
        Assert.InRange(Capture(1.4f, -Vector3.UnitX, ParticlePicture.Mirrored).Right, lit.Left - 6, lit.Left + 6);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);

        static GraphicsTextureData Sheet(Func<int, int, byte[]> color)
        {
            var pixels = new byte[side * side * 4];
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++) color(x, y).CopyTo(pixels, (y * side + x) * 4);
            return new(new GraphicsTextureDescription(side, side, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1),
                [new GraphicsTextureMipData(side, side, side * 4, pixels)]);
        }
    }

    [Fact]
    public void PipelineBudgetAndParticleCapacityRejectInvalidPaths()
    {
        Assert.Throws<ArgumentException>(()=>new GraphicsParticle(new(0,0,0,float.NaN),new(0,0,0,1),Vector4.One,new(1,0,0,0)).Validate());
        var compiler=new DxcShaderCompiler();
        var vs=compiler.Compile("float4 VSMain() : SV_Position { return float4(0,0,0,1); }",GraphicsShaderStage.Vertex,"VSMain","ParticleContractVertex.hlsl");
        var ps=compiler.Compile("float4 PSMain() : SV_Target0 { return 1; }",GraphicsShaderStage.Pixel,"PSMain","ParticleContractPixel.hlsl");
        Assert.Throws<ArgumentException>(()=>new GraphicsPipelineDescription(vs,ps) { SceneDepthReceiver=true,AlphaBlendEnabled=true,DepthEnabled=true }.Validate());
        Assert.Throws<ArgumentException>(()=>new GraphicsPipelineDescription(vs,ps) { SceneDepthReceiver=true,AlphaBlendEnabled=true,VertexRootConstantCount=64 }.Validate());
        Assert.Throws<NotSupportedException>(()=>new GraphicsPipelineDescription(vs,ps) { AlphaBlendEnabled=true,TargetFormat=GraphicsFrameTargetFormat.Rgba16Float }.Validate());
        Assert.Throws<ArgumentException>(()=>new GraphicsPipelineDescription(vs,ps) { DepthTest=GraphicsDepthTest.HiddenReadOnly }.Validate());
        new GraphicsPipelineDescription(vs,ps) { DepthEnabled=true,DepthTest=GraphicsDepthTest.HiddenReadOnly,TargetFormat=GraphicsFrameTargetFormat.Rgba16Float }.Validate();
    }
}
