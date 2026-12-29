using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

/// <summary>A wall 100 meters away, the sun above, and a roof that keeps the sun from the left half.</summary>
[Collection("Native postprocessing")]
public sealed class AirLightTests : IDisposable
{
    private const int Width = 320, Height = 200;
    private const float Distance = 100;
    private readonly WindowsPlatform _platform = new();
    private readonly IWindow _window;
    private readonly D3D12GraphicsDevice _graphics;
    private readonly IGraphicsPipeline _wall, _roof;
    private readonly GraphicsLocalLightFrame _lights = new();

    public AirLightTests()
    {
        _window = _platform.CreateWindow(new("FORGELINE Air Test", Width, Height));
        _graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        _graphics.ConfigureSceneOutput(new(true, 1.2f, true));
        _graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        _graphics.ConfigureLocalLights(new(4));
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = 0, Sharpness = 0 });
        Configure(AirLightQuality.Normal);
        const string vertex = """
            cbuffer C : register(b0) { float4 Color; float4 Area; };
            struct Output { float4 Position : SV_Position; nointerpolation float4 Color : COLOR; };
            Output VSMain(uint id : SV_VertexID) {
                float2 corner = float2(id == 1 || id == 3 || id == 4, id == 2 || id >= 4);
                Output o; o.Position = float4(lerp(Area.x, Area.y, corner.x), corner.y * 2 - 1, Area.z, 1); o.Color = Color; return o;
            }
            """;
        var compiler = new DxcShaderCompiler();
        var corners = compiler.Compile(vertex, GraphicsShaderStage.Vertex, "VSMain", "AirTestVertex.hlsl");
        _wall = _graphics.CreateGraphicsPipeline(new(corners, compiler.Compile("float4 PSMain(float4 p : SV_Position, nointerpolation float4 color : COLOR) : SV_Target0 { return color; }",
            GraphicsShaderStage.Pixel, "PSMain", "AirTestWall.hlsl"))
            { TargetFormat = GraphicsFrameTargetFormat.Rgba16Float, CullMode = GraphicsCullMode.None, DepthEnabled = true, VertexRootConstantCount = 8 });
        _roof = _graphics.CreateGraphicsPipeline(new(corners, compiler.Compile("void PSMain(float4 p : SV_Position, nointerpolation float4 color : COLOR) { }",
            GraphicsShaderStage.Pixel, "PSMain", "AirTestRoof.hlsl"))
            { TargetFormat = GraphicsFrameTargetFormat.Depth32Float, CullMode = GraphicsCullMode.None, DepthEnabled = true, VertexRootConstantCount = 8 });
    }

    [Fact]
    public void ShadowsDarkenTheAirAndTheSunnySideStaysAsItWas()
    {
        byte[] none = Capture(null);
        byte[] air = Capture(Frame());
        Assert.Equal(air, Capture(Frame()));
        // Away from the border of the shadow, which has a width of a few cells.
        for (int y = 10; y < Height - 10; y += 20)
        {
            Assert.InRange(At(air, 60, y) / (double)At(none, 60, y), .5, .93);
            Assert.InRange(At(air, 260, y) - At(none, 260, y), -3, 6);
        }
        Configure(AirLightQuality.High);
        byte[] high = Capture(Frame());
        Assert.InRange(At(high, 60, 100) - At(air, 60, 100), -3, 3);
        // The setting decides alone whether the plain haze is all there is.
        Configure(AirLightQuality.Off);
        Assert.Equal(none, Capture(null));
        Assert.Equal(0, GraphicsAirFrame.BytesFor(AirLightQuality.Off));
        Assert.InRange(GraphicsAirFrame.BytesFor(AirLightQuality.Normal), 1, 24_000_000);
    }

    [Fact]
    public void FromHighAboveNothingChangesAndSmallLightsAndDustShowUpClose()
    {
        byte[] none = Capture(null);
        GraphicsAirFrame far = Frame();
        far.CameraDistance = GraphicsAirFrame.FadeEnd;
        far.Add(new(new(20, 0, 0), 30, .05f));
        Assert.Equal(none, Capture(far));
        byte[] plain = Capture(Frame());
        GraphicsAirFrame dusty = Frame();
        dusty.Add(new(new(20, 0, 30), 15, .01f));
        byte[] dust = Capture(dusty);
        byte[] fire = Capture(dusty, new GraphicsLocalLight(new(20, 0, 30), 20, new(6, 2, .5f)));
        (int x, int y) = (230, 100);
        TestContext.Current.TestOutputHelper?.WriteLine($"plain {At(plain, x, y)}, dust {At(dust, x, y)}, fire {At(fire, x, y)}");
        Assert.InRange(At(dust, x, y) - At(plain, x, y), 4, 60);
        Assert.InRange(At(fire, x, y) - At(dust, x, y), 2, 80);
        Assert.InRange(At(fire, 10, 10) - At(plain, 10, 10), -1, 1);
    }

    [Fact]
    public void HoweverDenseTheAirUnitsKeepMostOfTheirContrast()
    {
        GraphicsAirFrame thick = Frame();
        thick.LowFogDensity = 1; thick.LowFogHeight = 1000;
        for (int i = 0; i < GraphicsAirFrame.MaximumClouds; i++) thick.Add(new(new(0, 0, 50), 80, 1));
        float[] dark = [.03f, .035f, .025f, 1], bright = [.2f, .2f, .18f, 1];
        int before = At(Capture(null, null, bright), 260, 100) - At(Capture(null, null, dark), 260, 100);
        int after = At(Capture(thick, null, bright), 260, 100) - At(Capture(thick, null, dark), 260, 100);
        TestContext.Current.TestOutputHelper?.WriteLine($"contrast {before} -> {after}");
        Assert.InRange(after, before * .45, before * 1.1);
        Assert.Throws<InvalidOperationException>(() => thick.Add(new(default, 1, 1)));
    }

    [Fact]
    public void TheAirStaysCalmWhileTheCameraRestsAndWhileItMoves()
    {
        var size = _graphics.AirSum!.Description;
        using IGraphicsBuffer copy = _graphics.CreateBuffer(new((ulong)(size.CopyBytes(0) + 511) / 512 * 512, GraphicsBufferMemory.Readback));
        float[]? last = null, before = null;
        double resting = 0, moving = 0;
        for (int i = 0; i < 90; i++)
        {
            GraphicsAirFrame frame = Frame(i < 60 ? 0 : (i - 60) * .25f);
            frame.LowFogDensity = .004f; frame.LowFogHeight = 0;
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                Draw(context, frame, null, null);
                context.CopyTexture(_graphics.AirSum!, 0, copy);
            });
            _graphics.WaitForIdle();
            float[] now = Green();
            if (last is not null && before is not null && i > 40 && i is not (60 or 61))
            {
                // Flicker goes back and forth, while a shadow that passes by does not. As a share of a middle gray after the exposure.
                double worst = 0;
                for (int k = 0; k < now.Length; k++)
                {
                    float first = last[k] - before[k], second = now[k] - last[k];
                    if (first * second < 0) worst = Math.Max(worst, Math.Min(Math.Abs(first), Math.Abs(second)) * 1.2 / .18);
                }
                if (i < 60) resting = Math.Max(resting, worst); else moving = Math.Max(moving, worst);
            }
            (before, last) = (last, now);
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"resting {resting:F4}, moving {moving:F4}");
        Assert.InRange(resting, 0, .03);
        Assert.InRange(moving, 0, .06);

        // The slice that the wall stands in: above the added light, below what still shows through.
        float[] Green()
        {
            var bytes = new byte[size.CopyBytes(0)];
            copy.GetData<byte>(bytes);
            const int slice = 30, columns = 8, wide = 160, high = 90;
            var values = new float[wide * high];
            for (int y = 0; y < high; y++)
                for (int x = 0; x < wide; x++)
                    values[y * wide + x] = (float)BitConverter.ToHalf(bytes, (slice / columns * high + y) * size.CopyRowPitch(0) + (slice % columns * wide + x) * 8 + (y < high / 2 ? 2 : 6));
            return values;
        }
    }

    [Fact]
    public void WrongInputsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new GraphicsAirFrame { ViewProjection = default }.Validate());
        GraphicsAirFrame frame = Frame();
        frame.SunColor = new(float.NaN);
        Assert.Throws<ArgumentException>(frame.Validate);
        frame = Frame();
        frame.Add(new(default, 0, .1f));
        Assert.Throws<ArgumentException>(frame.Validate);
        _graphics.ConfigurePostProcessing(new());
        Assert.False(_graphics.LightsAir);
        Assert.Throws<ArgumentOutOfRangeException>(() => (GraphicsAtmosphereSettings.Default with { Air = (AirLightQuality)7 }).Validate());
    }

    private void Configure(AirLightQuality quality) => _graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with
        { Quality = AtmosphereQuality.Distance, Density = .001f, StartDistance = 0, Air = quality });

    private static Matrix4x4 View(float x) => Matrix4x4.CreateLookAt(new(x, 0, Distance), new(x, 0, 0), Vector3.UnitY) *
        GraphicsDepth.CreatePerspectiveFieldOfView(.6f, Width / (float)Height, .5f, 1000);

    private static GraphicsAirFrame Frame(float x = 0) => new()
    {
        ViewProjection = View(x), CameraPosition = new(x, 0, Distance), CameraDistance = Distance, DirectionToSun = Vector3.UnitY,
        SunColor = new(.4f), SkyColor = new(.2f), HazeContrast = 10, SmallLights = .5f, MostLight = .11f / 1.2f
    };

    private byte[] Capture(GraphicsAirFrame? air, GraphicsLocalLight? light = null, float[]? color = null) =>
        _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => Draw(context, air, light, color));

    private void Draw(IGraphicsCommandContext context, GraphicsAirFrame? air, GraphicsLocalLight? light, float[]? color)
    {
        Matrix4x4 view = air?.ViewProjection ?? View(0);
        Vector3 camera = air?.CameraPosition ?? new(0, 0, Distance);
        if (!Matrix4x4.Invert(view, out Matrix4x4 inverse)) inverse = Matrix4x4.Identity;
        context.BeginPass(GraphicsFramePass.World);
        context.SetAtmosphereView(new(inverse, camera, Distance));
        Matrix4x4 sun = Matrix4x4.CreateLookAt(new(0, 200, 0), Vector3.Zero, -Vector3.UnitZ) * Matrix4x4.CreateOrthographic(400, 400, 0, 400);
        context.BeginDirectionalShadowPass(new GraphicsDirectionalShadowFrame(sun, Vector3.Zero, 200, 400));
        context.SetPipeline(_roof);
        context.SetVertexConstants([0, 0, 0, 0, -1, 0, .1f, 0]);
        context.Draw(6);
        context.EndDirectionalShadowPass();
        _lights.Begin(view);
        if (light is { } fire) _lights.Add(fire);
        context.SetLocalLights(_lights);
        if (air is not null) context.LightAir(air);
        Vector4 wall = Vector4.Transform(new Vector4(camera.X, 0, 0, 1), view);
        context.SetPipeline(_wall);
        context.SetVertexConstants([.. color ?? [.1f, .1f, .1f, 1], -1, 1, wall.Z / wall.W, 0]);
        context.Draw(6);
        context.BeginPass(GraphicsFramePass.Overlay);
    }

    private static int At(byte[] picture, int x, int y) => picture[(y * Width + x) * 4 + 1];

    public void Dispose()
    {
        _wall.Dispose();
        _roof.Dispose();
        _graphics.Dispose();
        _window.Dispose();
        _platform.Dispose();
    }
}
