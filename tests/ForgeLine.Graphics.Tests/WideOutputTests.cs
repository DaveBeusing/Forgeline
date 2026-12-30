using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

[Collection("Native postprocessing")]
public sealed class WideOutputTests : IDisposable
{
    private const int Width = 320, Height = 200;
    private const string Vertex = """
        cbuffer C : register(b0) { float4 First; float4 Second; float4 Area; };
        struct Output { float4 Position : SV_Position; float2 Place : TEXCOORD0; nointerpolation float4 First : TEXCOORD1; nointerpolation float4 Second : TEXCOORD2; };
        Output VSMain(uint id : SV_VertexID) {
            float2 place = float2(id % 2, id / 2 % 2); if (id >= 3) place = 1 - float2((id - 3) % 2, (id - 3) / 2 % 2);
            Output o; o.Place = place; float2 at = lerp(Area.xy, Area.zw, place);
            o.Position = float4(at * float2(2, -2) + float2(-1, 1), .05, 1);
            o.First = First; o.Second = Second; return o;
        }
        """;
    private const string Pixel = """
        struct Input { float4 Position : SV_Position; float2 Place : TEXCOORD0; nointerpolation float4 First : TEXCOORD1; nointerpolation float4 Second : TEXCOORD2; };
        float4 PSMain(Input input) : SV_Target0 { return lerp(input.First, input.Second, input.Place.x); }
        """;
    private readonly WindowsPlatform _platform = new();
    private readonly IWindow _window;
    private readonly D3D12GraphicsDevice _graphics;
    private readonly IGraphicsPipeline _scene, _interface;

    public WideOutputTests()
    {
        _window = _platform.CreateWindow(new("FORGELINE Wide Output Test", Width, Height));
        _graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false, KeepsInterfaceShare = true });
        _graphics.ConfigureSceneOutput(new(true, 1, true));
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = 0, Sharpness = 0 });
        var compiler = new DxcShaderCompiler();
        GraphicsShaderBytecode vertex = compiler.Compile(Vertex, GraphicsShaderStage.Vertex, "VSMain", "WideTestVertex.hlsl"), pixel = compiler.Compile(Pixel, GraphicsShaderStage.Pixel, "PSMain", "WideTestPixel.hlsl");
        _scene = _graphics.CreateGraphicsPipeline(new(vertex, pixel) { TargetFormat = GraphicsFrameTargetFormat.Rgba16Float, CullMode = GraphicsCullMode.None, DepthEnabled = true, VertexRootConstantCount = 12 });
        _interface = _graphics.CreateGraphicsPipeline(new(vertex, pixel) { CullMode = GraphicsCullMode.None, AlphaBlendEnabled = true, VertexRootConstantCount = 12 });
        _graphics.AssumedDisplay = new(GraphicsHdrState.Available, false, 1000, .01f);
    }

    [Fact]
    public void LightAboveWhiteFollowsTheDisplayAndEverythingElseStays()
    {
        // Brightness doubles every sixteenth of the picture, from almost black to far above white.
        Use(new(true));
        double[] wide = Nits(Capture(Ramp));
        double[] small = AtPeak(400);
        double[] ordinary = Ordinary();
        int first = -1;
        for (int x = 0; x < Width; x++)
        {
            double light = SceneLight(x);
            if (light < .95) { Assert.InRange(wide[x], ordinary[x] * .97 - .3, ordinary[x] * 1.03 + .3); continue; }
            if (first < 0) first = x;
            Assert.True(wide[x] >= wide[x - 1] * .985, $"{x}: {wide[x - 1]:F1} {wide[x]:F1}");
            Assert.InRange(wide[x], ordinary[x] * .97, 1000);
            Assert.InRange(small[x], ordinary[x] * .97, 401);
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"brightest {wide[^1]:F0} and {small[^1]:F0} nits, ordinary {ordinary[^1]:F0}");
        Assert.InRange(wide[^1], 500, 1000);
        Assert.InRange(small[^1], 260, 400);

        double[] AtPeak(float peak) { Use(new(true, peak)); return Nits(Capture(Ramp)); }
        double[] Ordinary()
        {
            byte[] picture = _graphics.CaptureFrame(new(0, 0, 0, 1), Ramp);
            return [.. Enumerable.Range(0, Width).Select(x => Linear(picture[(Height / 2 * Width + x) * 4 + 1] / 255.0) * GraphicsHdrSettings.PaperWhite)];
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(.75f, false)]
    [InlineData(.75f, true)]
    public void TheInterfaceKeepsItsOwnBrightnessOverAnyScene(float scale, bool temporal)
    {
        _graphics.ConfigureSceneOutput(new(true, 1, true, scale));
        _graphics.ConfigurePostProcessing(new() { InSteps = true, Glow = 0, Sharpness = 0, Antialiasing = temporal ? AntialiasingMode.Temporal : AntialiasingMode.Disabled });
        foreach (float white in (float[])[100, 203, 400])
        {
            Use(new(true, 1000, white));
            uint[] signal = Capture(context =>
            {
                Draw(context, _scene, [30, 30, 30, 1], [30, 30, 30, 1], 0, 0, 1, 1);
                context.BeginPass(GraphicsFramePass.Overlay);
                Draw(context, _interface, [1, 1, 1, 1], [1, 1, 1, 1], 0, 0, .25f, 1);
                Draw(context, _interface, [0, 0, 0, .5f], [0, 0, 0, .5f], .25f, 0, .5f, 1);
                Draw(context, _interface, [0, 0, 0, 0], [0, 0, 0, 0], .5f, 0, .75f, 1);
            });
            double[] nits = Nits(signal);
            TestContext.Current.TestOutputHelper?.WriteLine($"white {white}: sign {nits[40]:F0} shade {nits[120]:F0} clear {nits[200]:F0} scene {nits[280]:F0}");
            Assert.InRange(nits[40], white * .98, white * 1.02);
            Assert.InRange(nits[280], 500, 1000);
            // Half black covers as much light as in the ordinary picture, and an invisible sign changes nothing.
            Assert.InRange(nits[120] / nits[280], .17, .27);
            Assert.InRange(nits[200], nits[280] * .98, nits[280] * 1.02);
        }
    }

    [Fact]
    public void KnownColorsGiveKnownSignals()
    {
        Use(new(true, 1000, 100));
        // Menus have no scene. Values from the definition of the signal: 100 nits are 519.8 of 1023.
        Expect([1, 1, 1, 1], 519.8, 519.8, 519.8);
        Expect([0, 0, 0, 1], 0, 0, 0);
        // Pure red, green and blue of an ordinary display inside the wide colors.
        Expect([1, 0, 0, 1], 472.7, 277.6, 180.7);
        Expect([0, 1, 0, 1], 410.6, 511.2, 296.4);
        Expect([0, 0, 1, 1], 243.3, 160.2, 508.5);

        void Expect(float[] color, double red, double green, double blue)
        {
            const double apart = 1;
            uint[] signal = Capture(context => { context.BeginPass(GraphicsFramePass.Overlay); Draw(context, _interface, color, color, 0, 0, 1, 1); });
            double[] mean = [.. Enumerable.Range(0, 3).Select(channel => signal.Average(value => (double)(value >> (10 * channel) & 1023)))];
            TestContext.Current.TestOutputHelper?.WriteLine(string.Join(' ', mean.Select(value => value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))));
            Assert.InRange(mean[0], red - apart, red + apart); Assert.InRange(mean[1], green - apart, green + apart); Assert.InRange(mean[2], blue - apart, blue + apart);
        }
    }

    [Fact]
    public void TheOrdinaryPictureStaysTheSameThroughEverySwitch()
    {
        byte[] before = Picture();
        for (int round = 0; round < 3; round++)
        {
            Use(new(false)); Use(new(true));
            Assert.True(_graphics.Display.Active);
            byte[] during = Picture();
            // Captures keep the ordinary range. Only the noise against visible steps falls differently.
            for (int i = 0; i < before.Length; i++) if (i % 4 != 3) Assert.InRange(during[i] - before[i], -1, 1);
            _graphics.Resize(Width / 2, Height / 2); Render(); _graphics.Resize(Width, Height); Render();
            Assert.True(_graphics.Display.Active);
            // The display changes, not the setting.
            _graphics.AssumedDisplay = new(GraphicsHdrState.OffInWindows, false, 0, 0);
            Use(new(false)); Use(new(true));
            Assert.Equal(new(GraphicsHdrState.OffInWindows, false, 0, 0), _graphics.Display);
            Assert.Equal(before, Picture());
            _graphics.AssumedDisplay = new(GraphicsHdrState.Available, false, 0, 0);
        }
        Use(new(false));
        Assert.False(_graphics.Display.Active);
        Assert.Equal(before, Picture());

        byte[] Picture() => _graphics.CaptureFrame(new(.1f, .2f, .3f, 1), context =>
        {
            Ramp(context); context.BeginPass(GraphicsFramePass.Overlay); Draw(context, _interface, [.9f, .2f, .1f, .3f], [.1f, .8f, .2f, .9f], .2f, .2f, .8f, .8f);
        });
    }

    [Fact]
    public void TheCalibrationPictureShowsTheChosenPeakOnlyInItsPlace()
    {
        Use(new(true, 600));
        _graphics.ShowHdrCalibration(new(100, 50, 100, 100));
        double[] row = Nits(Capture(context => context.BeginPass(GraphicsFramePass.Overlay)));
        Assert.InRange(row[150], 580, 620);
        Assert.InRange(row[118], 9000, 10_000);
        Assert.InRange(row[102], 0, .1);
        double around = row[20];
        _graphics.ShowHdrCalibration(null);
        row = Nits(Capture(context => context.BeginPass(GraphicsFramePass.Overlay)));
        Assert.InRange(row[150], around * .9 - .1, around * 1.1 + .1);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsHdrSettings(true, 100).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsHdrSettings(true, 0, 20).Validate());
    }

    private void Use(GraphicsHdrSettings settings)
    {
        _graphics.ConfigurePresentation(new(false, false) { Hdr = settings });
        Render();
    }

    private void Render() => _graphics.RenderFrame(new(0, 0, 0, 1), static _ => { });

    private uint[] Capture(Action<IGraphicsCommandContext> commands) { for (int i = 0; i < 2; i++) _graphics.RenderFrame(new(0, 0, 0, 1), commands); return _graphics.CaptureWide(new(0, 0, 0, 1), commands); }

    private static double SceneLight(int x) => Math.Pow(2, -8 + 13 * Math.Clamp((x + .5) / Width, 0, 1));

    private void Ramp(IGraphicsCommandContext context)
    {
        context.BeginPass(GraphicsFramePass.World);
        for (int part = 0; part < Width / 4; part++)
        {
            float value = (float)SceneLight(part * 4 + 1);
            Draw(context, _scene, [value, value, value, 1], [value, value, value, 1], part * 4f / Width, 0, (part + 1) * 4f / Width, 1);
        }
    }

    private static void Draw(IGraphicsCommandContext context, IGraphicsPipeline pipeline, float[] first, float[] second, float left, float top, float right, float bottom)
    {
        context.SetPipeline(pipeline);
        context.SetVertexConstants([.. first, .. second, left, top, right, bottom]);
        context.Draw(6);
    }

    // Green of the middle row in nits. Grey has the same value in all colors.
    private static double[] Nits(uint[] signal) => [.. Enumerable.Range(0, Width).Select(x =>
        Enumerable.Range(Height / 2 - 8, 16).Average(y => Light((signal[y * Width + x] >> 10 & 1023) / 1023.0)))];

    private static double Light(double signal)
    {
        double value = Math.Pow(signal, 1 / 78.84375);
        return 10000 * Math.Pow(Math.Max(value - .8359375, 0) / (18.8515625 - 18.6875 * value), 1 / .1593017578125);
    }

    private static double Linear(double value) => value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);

    public void Dispose() { _scene.Dispose(); _interface.Dispose(); _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
}
