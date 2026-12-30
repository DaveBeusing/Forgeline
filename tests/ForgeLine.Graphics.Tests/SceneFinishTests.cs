using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

[Collection("Native postprocessing")]
public sealed class SceneFinishTests : IDisposable
{
    private const int Width = 320, Height = 200;
    private const string Vertex = """
        cbuffer C : register(b0) { float4 Kind; float4 First; float4 Second; };
        struct Output { float4 Position : SV_Position; float2 Place : TEXCOORD0; nointerpolation float4 Kind : TEXCOORD1; nointerpolation float4 First : TEXCOORD2; nointerpolation float4 Second : TEXCOORD3; };
        Output VSMain(uint id : SV_VertexID) {
            float2 place = float2((id << 1) & 2, id & 2);
            Output o; o.Place = place; o.Position = float4(place * float2(2, -2) + float2(-1, 1), .05, 1);
            o.Kind = Kind; o.First = First; o.Second = Second; return o;
        }
        """;
    // 0: from the first color to the second. 1: all hues, from dark to very bright. 2: bright squares on the first color. 3: thin lines.
    private const string Pixel = """
        struct Input { float4 Position : SV_Position; float2 Place : TEXCOORD0; nointerpolation float4 Kind : TEXCOORD1; nointerpolation float4 First : TEXCOORD2; nointerpolation float4 Second : TEXCOORD3; };
        float4 PSMain(Input input) : SV_Target0 {
            float2 place = input.Place;
            if (input.Kind.x < .5) return float4(lerp(input.First.rgb, input.Second.rgb, place.x), 1);
            if (input.Kind.x < 1.5) {
                float3 hue = saturate(abs(frac(place.x + float3(0, 2, 1) / 3) * 6 - 3) - 1);
                float pale = frac(place.y * 4);
                return float4(lerp(hue, 1, pale) * exp2(-9 + 12 * place.y), 1);
            }
            if (input.Kind.x < 2.5) {
                float2 cell = frac(place * float2(input.Kind.y, input.Kind.z)) - .5;
                float2 pixels = abs(cell) * float2(320, 200) / float2(input.Kind.y, input.Kind.z);
                return float4(all(pixels < input.Kind.w) ? input.Second.rgb : input.First.rgb, 1);
            }
            return float4(uint(input.Position.x) % 8 == 3 ? input.Second.rgb : input.First.rgb, 1);
        }
        """;

    private static readonly GraphicsColorLook Night = new() { Contrast = 1.9f, Saturation = .85f, ShadowTint = new(.95f, .98f, 1.1f), HighlightTint = new(.95f, .99f, 1.08f) };
    private readonly WindowsPlatform _platform = new();
    private readonly IWindow _window;
    private readonly D3D12GraphicsDevice _graphics;
    private readonly IGraphicsPipeline _paint;
    private GraphicsAtmosphereView? _haze;
    private bool _part;

    public SceneFinishTests()
    {
        _window = _platform.CreateWindow(new("FORGELINE Finish Test", Width, Height));
        _graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        _graphics.ConfigureSceneOutput(new(true, 1.2f, true));
        var compiler = new DxcShaderCompiler();
        _paint = _graphics.CreateGraphicsPipeline(new(compiler.Compile(Vertex, GraphicsShaderStage.Vertex, "VSMain", "FinishTestVertex.hlsl"),
            compiler.Compile(Pixel, GraphicsShaderStage.Pixel, "PSMain", "FinishTestPixel.hlsl"))
            { TargetFormat = GraphicsFrameTargetFormat.Rgba16Float, CullMode = GraphicsCullMode.None, DepthEnabled = true, VertexRootConstantCount = 12 });
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(1, false, true)]
    [InlineData(.75f, true, true)]
    public void WithoutGlowTheStepsShowTheSameColorsAsTheSinglePass(float scale, bool haze, bool occlusion)
    {
        _graphics.ConfigureSceneOutput(new(true, 1.2f, true, scale));
        if (haze)
        {
            _graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = AtmosphereQuality.Distance, Density = .004f, StartDistance = 0, LocalHaze = new(new(0, 0, 0), 60, .01f) });
            Matrix4x4 view = Matrix4x4.CreateLookAt(new(0, 0, 40), Vector3.Zero, Vector3.UnitY) * GraphicsDepth.CreatePerspectiveFieldOfView(.6f, Width / (float)Height, .5f, 500);
            Assert.True(Matrix4x4.Invert(view, out Matrix4x4 inverse));
            _haze = new(inverse, new(0, 0, 40), 40);
        }
        if (occlusion) _graphics.ConfigureAmbientOcclusion(new(AmbientOcclusionQuality.Low));
        foreach (GraphicsColorLook look in (GraphicsColorLook[])[GraphicsColorLook.Neutral, Night])
        {
            var plain = new GraphicsPostProcessingSettings { Look = look, Glow = 0, Sharpness = 0, WhiteBalance = .03f, Contrast = 1.02f };
            _part = true;
            _graphics.ConfigurePostProcessing(plain);
            byte[] single = Capture(1);
            _graphics.ConfigurePostProcessing(plain with { InSteps = true });
            byte[] steps = Capture(1);
            Assert.Equal(steps, Capture(1));
            int worst = 0; long sum = 0;
            for (int i = 0; i < single.Length; i++)
            {
                int apart = Math.Abs(single[i] - steps[i]);
                sum += apart; worst = Math.Max(worst, apart);
                // The empty background is a color of the interface. It must not change at all.
                if (i / 4 % Width > Width * 3 / 4 + 4) Assert.True(apart == 0, $"The background changed by {apart} at {i / 4 % Width}, {i / 4 / Width}.");
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"scale {scale} haze {haze} occlusion {occlusion}: worst {worst}, mean {sum / (double)single.Length:F3}");
            Assert.InRange(worst, 1, 5);
            Assert.InRange(sum / (double)single.Length, 0, .6);
        }
    }

    [Fact]
    public void SlowGradientsHaveNoVisibleSteps()
    {
        // Night haze: a few levels across the whole width, so one level is a band of dozens of pixels.
        float[] first = [.004f, .006f, .011f, 1], second = [.009f, .012f, .02f, 1];
        _graphics.ConfigurePostProcessing(new() { Glow = 0, Sharpness = 0 });
        double before = Unevenness(Capture(0, first, second));
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = 0, Sharpness = 0 });
        double after = Unevenness(Capture(0, first, second));
        TestContext.Current.TestOutputHelper?.WriteLine($"unevenness {before:F3} -> {after:F3}");
        // Without noise a border between two bands is a whole level, and the average is off by up to a half.
        Assert.InRange(before, .4, 1);
        // The ten bits before the last step leave a quarter of a level.
        Assert.InRange(after, 0, .25);

        // Largest distance of small areas from a smooth curve through their neighborhood.
        static double Unevenness(byte[] picture)
        {
            const int cell = 8, reach = 4;
            var means = new double[Width / cell];
            double worst = 0;
            for (int channel = 0; channel < 3; channel++)
            {
                for (int x = 0; x < means.Length; x++)
                {
                    long sum = 0;
                    for (int y = 0; y < Height; y++) for (int inner = 0; inner < cell; inner++) sum += picture[(y * Width + x * cell + inner) * 4 + channel];
                    means[x] = sum / (double)(Height * cell);
                }
                for (int x = reach; x < means.Length - reach; x++)
                    worst = Math.Max(worst, Math.Abs(means[x] - (means[x - reach] + means[x + reach]) / 2));
            }
            return worst;
        }
    }

    [Fact]
    public void BrightPlacesGlowAndManyOfThemStayBelowTheLimit()
    {
        float[] ground = [.06f, .07f, .05f, 1], fire = [14, 8, 3, 1];
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = 0, Sharpness = 0 });
        byte[] none = Capture(2, ground, fire, 1, 1, 8);
        byte[] manyNone = Capture(2, ground, fire, 10, 6, 5);
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = .5f, Sharpness = 0 });
        byte[] one = Capture(2, ground, fire, 1, 1, 8);
        byte[] many = Capture(2, ground, fire, 10, 6, 5);
        byte[] dim = Capture(2, ground, [.3f, .3f, .3f, 1], 1, 1, 8);
        int near = Added(one, none, 160 + 12), middle = Added(one, none, 160 + 30), far = Added(one, none, 160 + 120);
        TestContext.Current.TestOutputHelper?.WriteLine($"near {near} middle {middle} far {far}, between sixty fires {Added(many, manyNone, 160)}");
        Assert.InRange(near, 25, 140);
        Assert.True(near > middle && middle > far, $"{near} {middle} {far}");
        Assert.InRange(far, 0, 8);
        // Ordinary ground next to a slightly brighter wall does not glow.
        Assert.InRange(Added(dim, none, 160 + 12), 0, 3);
        // Sixty fires: the ground between them gets brighter, but far from white, so white and colored signs stand out.
        Assert.InRange(many[(100 * Width + 160) * 4 + 1], 0, 150);
        Assert.InRange(Added(many, manyNone, 160), 5, 110);

        static int Added(byte[] with, byte[] without, int x) => with[(100 * Width + x) * 4 + 1] - without[(100 * Width + x) * 4 + 1];
    }

    [Fact]
    public void SignsStayExactAndReadableAmongSixtyExplosions()
    {
        // The green of the own side and the red of the other one, on top of the ground between the fires.
        float[][] signs = [[.2f, .85f, .35f, 1], [.9f, .2f, .15f, 1]];
        float[] ground = [.06f, .07f, .05f, 1], fire = [14, 8, 3, 1];
        var compiler = new DxcShaderCompiler();
        using IGraphicsPipeline sign = _graphics.CreateGraphicsPipeline(new(compiler.Compile(Vertex, GraphicsShaderStage.Vertex, "VSMain", "FinishTestVertex.hlsl"),
            compiler.Compile(Pixel, GraphicsShaderStage.Pixel, "PSMain", "FinishTestPixel.hlsl")) { CullMode = GraphicsCullMode.None, VertexRootConstantCount = 12 });
        foreach (GraphicsColorLook look in (GraphicsColorLook[])[GraphicsColorLook.Neutral, Night])
        foreach (float[] color in signs)
        {
            // Even the strongest glow must not hide a sign.
            _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = 1, Look = look });
            byte[] picture = _graphics.CaptureFrame(new(0, 0, 0, 1), context =>
            {
                Draw(context, 2, ground, fire, 10, 6, 5);
                context.SetScissor(158, 96, 163, 104);
                context.SetPipeline(sign);
                context.SetVertexConstants([0, 0, 0, 0, .. color, .. color]);
                context.Draw(3);
            });
            int inside = (100 * Width + 160) * 4, beside = (100 * Width + 155) * 4;
            for (int channel = 0; channel < 3; channel++) Assert.InRange(picture[inside + channel] - color[channel] * 255, -1, 1);
            double apart = Math.Sqrt(Enumerable.Range(0, 3).Sum(channel => Math.Pow(picture[inside + channel] - picture[beside + channel], 2)));
            TestContext.Current.TestOutputHelper?.WriteLine($"sign {color[0]} {color[1]} next to {picture[beside]} {picture[beside + 1]} {picture[beside + 2]}: {apart:F0}");
            Assert.InRange(apart, 90, 442);
        }
    }

    [Fact]
    public void ExposureFollowsTheSceneSlowlyAndOnlyALittle()
    {
        var range = new GraphicsExposureRange(-3, .1f, .15f);
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Look = new() { Exposure = range } });
        _graphics.BrightnessStepSeconds = .1f;
        using IGraphicsBuffer copy = _graphics.CreateBuffer(new(16, GraphicsBufferMemory.Readback));
        // The first picture starts with what fits it. Nothing has to settle.
        (float stops, float measured) = Render(-3);
        Assert.InRange(measured, -3.05, -2.95);
        Assert.InRange(stops, -.03, .03);
        float last = stops, lowest = stops, highest = stops;
        foreach (float brightness in (float[])[-8, 2, -3])
        {
            for (int i = 0; i < 60; i++)
            {
                (stops, measured) = Render(brightness);
                Assert.InRange(measured, brightness - .1f, brightness + .1f);
                Assert.InRange(MathF.Abs(stops - last), 0, .02f);
                last = stops; lowest = MathF.Min(lowest, stops); highest = MathF.Max(highest, stops);
            }
            float expected = Math.Clamp((-3 - brightness) / 2, -.1f, .15f);
            Assert.InRange(stops, expected - .03f, expected + .03f);
        }
        // This is the most that a zoom from the ground to the whole map can ever change.
        Assert.InRange(highest - lowest, .2f, GraphicsExposureRange.MaximumStops);
        // A few fires do not darken the picture.
        for (int i = 0; i < 60; i++) (stops, measured) = Render(-3, fires: true);
        Assert.InRange(stops, -.03, .03);
        // Captures of the same moment are equal, whatever was seen before.
        byte[] capture = Capture(0, [.1f, .1f, .1f, 1], [.1f, .1f, .1f, 1]);
        for (int i = 0; i < 30; i++) Render(2);
        Assert.Equal(capture, Capture(0, [.1f, .1f, .1f, 1], [.1f, .1f, .1f, 1]));

        Assert.InRange(_graphics.Diagnostics.PostProcessing!.Value.FinishBytes, Width * Height * 4, Width * Height * 8 + 300_000);
        _graphics.ConfigurePostProcessing(new());
        Assert.Equal(0, _graphics.Diagnostics.PostProcessing!.Value.FinishBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => (range with { Brighter = .2f }).Validate());

        (float Stops, float Measured) Render(float brightness, bool fires = false)
        {
            float value = MathF.Pow(2, brightness);
            float[] color = [value, value, value, 1];
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                Draw(context, fires ? 2 : 0, color, fires ? [20, 12, 5, 1] : color, 10, 6, 5);
                context.CopyBuffer(_graphics.BrightnessBuffer!, copy, 16);
            });
            _graphics.WaitForIdle();
            Span<float> eye = stackalloc float[4];
            copy.GetData(eye);
            Assert.Equal(1, eye[2]);
            return (eye[0], eye[1]);
        }
    }

    [Theory]
    [InlineData(AntialiasingMode.Disabled)]
    [InlineData(AntialiasingMode.High)]
    public void SharpnessRaisesTheContrastOfFineDetailWithoutRims(AntialiasingMode mode)
    {
        float[] ground = [.10f, .11f, .09f, 1], line = [.12f, .13f, .11f, 1];
        byte[] soft = At(0), crisp = At(1);
        int before = Contrast(soft), after = Contrast(crisp);
        TestContext.Current.TestOutputHelper?.WriteLine($"{mode}: {before} -> {after}");
        Assert.InRange(after, before + 1, before + 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => _graphics.ConfigurePostProcessing(new() { Sharpness = 1.5f }));

        byte[] At(float sharpness)
        {
            _graphics.ConfigurePostProcessing(new() { InSteps = true, Antialiasing = mode, Glow = 0, Sharpness = sharpness });
            return Capture(3, ground, line);
        }
        static int Contrast(byte[] picture)
        {
            long lines = 0, between = 0;
            for (int y = 0; y < Height; y++) { lines += picture[(y * Width + 163) * 4 + 1]; between += picture[(y * Width + 164) * 4 + 1]; }
            return (int)Math.Round((lines - between) / (double)Height);
        }
    }

    private byte[] Capture(int kind, float[]? first = null, float[]? second = null, float columns = 1, float rows = 1, float size = 1)
    {
        // No part of the background lies halfway between two levels, where the last bit would decide.
        byte[] picture = _graphics.CaptureFrame(new(.25f, .51f, .125f, 1), context => Draw(context, kind, first ?? [0, 0, 0, 1], second ?? [0, 0, 0, 1], columns, rows, size));
        if (Environment.GetEnvironmentVariable("FORGELINE_POST_REGRESSION_OUTPUT") is { Length: > 0 } folder)
        {
            using var file = File.Create(Path.Combine(folder, $"finish-{TestContext.Current.TestMethod?.MethodName}-{kind}-{_graphics.PostProcessing.Glow}-{columns}.ppm"));
            file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{Width} {Height}\n255\n"));
            for (int i = 0; i < picture.Length; i += 4) file.Write(picture.AsSpan(i, 3));
        }
        return picture;
    }

    private void Draw(IGraphicsCommandContext context, int kind, float[] first, float[] second, float columns, float rows, float size)
    {
        context.BeginPass(GraphicsFramePass.World);
        if (_haze is { } haze) context.SetAtmosphereView(haze);
        if (_part) context.SetScissor(0, 0, _graphics.WorldWidth * 3 / 4, _graphics.WorldHeight);
        context.SetPipeline(_paint);
        context.SetVertexConstants([kind, columns, rows, size, .. first, .. second]);
        context.Draw(3);
        context.BeginPass(GraphicsFramePass.Overlay);
    }

    public void Dispose()
    {
        _paint.Dispose();
        _graphics.Dispose();
        _window.Dispose();
        _platform.Dispose();
    }
}
