using System.Numerics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

[Collection("Native postprocessing")]
public sealed class TemporalAntialiasingTests
{
    private const int Width = 320, Height = 200;
    private const float WallDistance = 20, BlockDistance = 12;
    private static readonly Matrix4x4 Projection = GraphicsDepth.CreatePerspectiveFieldOfView(0.6f, Width / (float)Height, 0.5f, 500);

    // A dark wall with slanted wires that are thinner than a pixel. Position and depth come from the constants.
    private const string Vertex = """
        cbuffer C : register(b0) { float4 Rectangle; float4 World; float4 Look; };
        struct Output { float4 Position : SV_Position; float2 World : TEXCOORD0; nointerpolation float4 Look : TEXCOORD1; };
        Output VSMain(uint id : SV_VertexID) {
            uint index = id < 3 ? id : 6 - id; // 0 1 2, 3 2 1
            float2 corner = float2(index & 1, index >> 1);
            Output o; o.Position = float4(lerp(Rectangle.xy, Rectangle.zw, corner), World.z, 1);
            o.World = World.xy + corner * float2(World.w, World.w * 200 / 320); o.Look = Look; return o;
        }
        """;
    private const string Wires = """
        struct Input { float4 Position : SV_Position; float2 World : TEXCOORD0; nointerpolation float4 Look : TEXCOORD1; };
        float4 PSMain(Input input) : SV_Target0 {
            float across = frac((input.World.x + input.World.y * 0.13) / 0.5) * 0.5;
            return float4(across < 0.02 ? float3(0.8, 0.8, 0.7) : float3(0.05, 0.06, 0.05) + input.Look.x, 0);
        }
        """;
    private const string Flat = """
        struct Input { float4 Position : SV_Position; float2 World : TEXCOORD0; nointerpolation float4 Look : TEXCOORD1; };
        float4 PSMain(Input input) : SV_Target0 { return input.Look; }
        """;

    [Fact]
    public void WiresAreCalmerWhileTheCameraMovesAndStandStillWithIt()
    {
        using var bench = new Bench();
        double before = Flicker(AntialiasingMode.Disabled), after = Flicker(AntialiasingMode.Temporal);
        TestContext.Current.TestOutputHelper?.WriteLine($"flicker {before:F4} -> {after:F4}");
        Assert.True(after < before * 0.4, $"{before:F4} -> {after:F4}");

        // A paused match converges, and every picture then looks like the one before.
        for (int i = 0; i < 64; i++) bench.Render(3);
        Assert.Equal(32, bench.Graphics.Diagnostics.Temporal.BlendedFrames);
        byte[] first = bench.Capture(3);
        for (int i = 0; i < 5; i++) bench.Render(3);
        byte[] later = bench.Capture(3);
        Assert.InRange(first.Zip(later, static (a, b) => Math.Abs(a - b)).Max(), 0, 16);
        // Captures of the same moment are equal to the last bit.
        Assert.Equal(later, bench.Capture(3));

        // Average change of a pixel from one picture to the next while the camera moves by a fifth of a pixel.
        double Flicker(AntialiasingMode mode)
        {
            bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = mode });
            for (int i = -20; i < 0; i++) bench.Render(i * 0.011f);
            byte[]? last = null;
            long changed = 0;
            for (int i = 0; i < 12; i++)
            {
                byte[] next = bench.Capture(i * 0.011f);
                bench.Render(i * 0.011f);
                for (int pixel = 1; last is not null && pixel < next.Length; pixel += 4) changed += Math.Abs(next[pixel] - last[pixel]);
                last = next;
            }
            Save(last!, $"wires-{mode}");
            return changed / (11.0 * Width * Height);
        }
    }

    private static void Save(byte[] picture, string name)
    {
        if (Environment.GetEnvironmentVariable("FORGELINE_POST_REGRESSION_OUTPUT") is not { Length: > 0 } folder) return;
        using var file = File.Create(Path.Combine(folder, $"temporal-{name}.ppm"));
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{Width} {Height}\n255\n"));
        for (int i = 0; i < picture.Length; i += 4) file.Write(picture.AsSpan(i, 3));
    }

    [Theory]
    [InlineData(.67f)]
    [InlineData(.5f)]
    public void SmallerPicturesBecomeOneOfFullSize(float scale)
    {
        using var bench = new Bench();
        bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        byte[] full = Settled();
        bench.Graphics.ConfigureSceneOutput(new(true, 1, false, scale));
        byte[] enlarged = Settled();
        Assert.True(bench.Graphics.EnlargesOverTime);
        bench.Graphics.ConfigurePostProcessing(GraphicsPostProcessingSettings.Neutral);
        byte[] single = Settled();
        Save(full, "full"); Save(enlarged, $"enlarged-{scale}"); Save(single, $"single-{scale}");
        double error = Error(enlarged, full), alone = Error(single, full);
        TestContext.Current.TestOutputHelper?.WriteLine($"scale {scale}: error {alone:F3} -> {error:F3}");
        Assert.True(error < alone * .5, $"{alone:F3} -> {error:F3}");

        byte[] Settled() { for (int i = 0; i < 120; i++) bench.Render(3); return bench.Capture(3); }
        static double Error(byte[] picture, byte[] reference)
        {
            double sum = 0;
            for (int i = 1; i < picture.Length; i += 4) sum += Math.Abs(picture[i] - reference[i]);
            return sum / (Width * Height);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(.67f)]
    public void ShortLightDoesNotLinger(float scale)
    {
        using var bench = new Bench();
        bench.Graphics.ConfigureSceneOutput(new(true, 1, false, scale));
        bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        for (int i = 0; i < 120; i++) bench.Render(3);
        double dark = Brightness();
        bench.Light = .3f;
        for (int i = 0; i < 6; i++) bench.Render(3);
        double lit = Brightness();
        bench.Light = 0;
        for (int i = 0; i < 12; i++) bench.Render(3);
        double after = Brightness();
        TestContext.Current.TestOutputHelper?.WriteLine($"light {scale}: {dark:F1} {lit:F1} {after:F1}");
        Assert.True(lit - dark > 40, $"{dark:F1} {lit:F1}");
        Assert.InRange(after - dark, -3, (lit - dark) * .12);

        double Brightness() => bench.Capture(3).Where(static (_, index) => index % 4 == 1).Average(static value => value);
    }

    [Fact]
    public void ASizeThatChangesCreatesNothingAndKeepsEarlierPictures()
    {
        using var bench = new Bench();
        bench.Graphics.ConfigureSceneOutput(new(true, 1, false, 1, VariableScale: true));
        bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        for (int i = 0; i < 120; i++) bench.Render(3);
        byte[] before = bench.Capture(3);
        long buffers = bench.Graphics.WorkTotals.BuffersCreated, memory = bench.Graphics.Diagnostics.Temporal.TargetBytes, resets = bench.Graphics.Diagnostics.Temporal.Resets;
        for (int step = 0; step <= 10; step++) { bench.Graphics.SetWorldScale(1 - step * .05f); bench.Render(3); }
        byte[] after = bench.Capture(3);
        Save(before, "variable-full"); Save(after, "variable-half");
        double change = before.Zip(after, static (a, b) => (double)Math.Abs(a - b)).Average();
        TestContext.Current.TestOutputHelper?.WriteLine($"change {change:F3}");
        Assert.InRange(change, 0, 1.5);
        Assert.Equal(resets, bench.Graphics.Diagnostics.Temporal.Resets);
        Assert.Equal(buffers, bench.Graphics.WorkTotals.BuffersCreated);
        Assert.Equal(memory, bench.Graphics.Diagnostics.Temporal.TargetBytes);
        Assert.Equal(.5f, bench.Graphics.WorldScale);
        Assert.Throws<ArgumentOutOfRangeException>(() => bench.Graphics.SetWorldScale(.4f));
        bench.Graphics.ConfigureSceneOutput(new(true, 1, false, .75f));
        Assert.Throws<InvalidOperationException>(() => bench.Graphics.SetWorldScale(.6f));
    }

    // Some graphics cards leave out the last column while the picture is shifted to the left.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PixelsThatTheShiftLeavesEmptyKeepTheirEarlierColorAndHaze(bool haze)
    {
        using var bench = new Bench { Haze = haze };
        if (haze) bench.Graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = AtmosphereQuality.Distance, Density = .01f, StartDistance = 0 });
        bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        for (int i = 0; i < 64; i++) bench.Render(3);
        byte[] complete = bench.Capture(3);
        for (int i = 0; i < 16; i++) { bench.EmptyColumn = i % 2 == 0; bench.Render(3); }
        bench.EmptyColumn = true;
        byte[] partial = bench.Capture(3);
        int worst = 0;
        for (int y = 0; y < Height; y++) for (int channel = 0; channel < 3; channel++)
        {
            int at = ((y + 1) * Width - 1) * 4 + channel;
            worst = Math.Max(worst, Math.Abs(complete[at] - partial[at]));
        }
        Assert.InRange(worst, 0, 18);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(.67f)]
    public void MovingBlocksAndSparksLeaveNoTrail(float scale)
    {
        using var bench = new Bench();
        bench.Graphics.ConfigureSceneOutput(new(true, 1, false, scale));
        bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        // Smaller pictures need longer until the wires are complete.
        int settling = (int)(40 / (scale * scale));
        for (int i = 0; i < settling; i++) bench.Render(0);
        byte[] empty = bench.Capture(0);
        // The block crosses the picture in steps of eight pixels.
        for (int i = 0; i < 20; i++) bench.Render(0, block: -0.5f + i * 0.05f, blockMotion: 0.05f);
        byte[] passing = bench.Capture(0, block: 0.5f, blockMotion: 0.05f);
        Save(empty, $"empty-{scale}"); Save(passing, $"block-{scale}");
        // Right behind the block the wires are new and not yet smooth, but nothing of its red is left.
        for (int y = 0; y < Height; y++) for (int x = 0; x < 239; x++)
            Assert.True(passing[(y * Width + x) * 4] - passing[(y * Width + x) * 4 + 1] < 24, $"The block left something at {x}, {y}.");
        int middle = (int)((0.6f + 1) / 2 * Width);
        Assert.InRange(passing[(100 * Width + middle) * 4], passing[(100 * Width + middle) * 4 + 1] + 60, 255);
        // A spark is as bright as without the blend and is gone in the next picture.
        byte[] spark = bench.Capture(0, spark: true);
        Assert.InRange(spark[(40 * Width + 40) * 4 + 2], 200, 255);
        bench.Render(0, spark: true);
        for (int i = 0; i < settling; i++) bench.Render(0);
        Save(bench.Capture(0), $"later-{scale}");
        Assert.InRange(Difference(bench.Capture(0), empty, 0, Width), 0, 20);
        bench.Render(0, spark: true);
        Assert.InRange(Difference(bench.Capture(0), empty, 20, 60), 0, 20);

        static int Difference(byte[] a, byte[] b, int left, int right)
        {
            int worst = 0;
            for (int y = 0; y < Height; y++) for (int x = left; x < right; x++)
                worst = Math.Max(worst, Math.Abs(a[(y * Width + x) * 4] - b[(y * Width + x) * 4]));
            return worst;
        }
    }

    [Fact]
    public void JumpsOtherMatchesResizesAndExposureStartOver()
    {
        using var bench = new Bench();
        bench.Graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        Run(); Blended(5);
        bench.Render(15); Blended(1);
        Run(15); bench.Scene++; bench.Render(15); Blended(1);
        Run(15); bench.Graphics.ConfigureSceneOutput(new(true, 1.3f, false)); bench.Render(15); Blended(1);
        Run(15); bench.Graphics.Resize(Width / 2, Height / 2); bench.Render(15); Blended(1);
        Run(15); bench.Graphics.ConfigureSceneOutput(new(true, 1.3f, false, 0.75f)); bench.Render(15); Blended(1);
        Run(15); bench.Graphics.ConfigurePostProcessing(GraphicsPostProcessingSettings.Neutral);
        bench.Render(15);
        Assert.False(bench.Graphics.Diagnostics.Temporal.Applied);
        Assert.Equal(0, bench.Graphics.Diagnostics.Temporal.TargetBytes);
        Assert.Equal(0, bench.Graphics.Diagnostics.Health.SubmissionFaultCount);

        void Run(float x = 0) { for (int i = 0; i < 5; i++) bench.Render(x); }
        void Blended(int frames) => Assert.Equal(frames, bench.Graphics.Diagnostics.Temporal.BlendedFrames);
    }

    [Fact]
    public void ShiftsCoverThePixelAndPositionsMatchTheEarlierCamera()
    {
        Vector2[] shifts = [.. Enumerable.Range(0, GraphicsTemporalView.Shifts).Select(static frame => GraphicsTemporalView.ShiftOf(frame))];
        Assert.Equal(shifts.Length, shifts.Distinct().Count());
        Assert.All(shifts, static shift => Assert.True(Math.Abs(shift.X) < .5f && Math.Abs(shift.Y) < .5f));
        Assert.InRange(shifts.Aggregate(Vector2.Zero, static (sum, shift) => sum + shift).Length() / shifts.Length, 0, .1);

        // A map far from the origin, where floats are coarse.
        GraphicsTemporalView now = View(new(3900, 60, 3800)), earlier = View(new(3900.4f, 60, 3799.7f));
        Matrix4x4 back = now.To(earlier);
        Vector3 point = new(3910, 2, 3700);
        Vector4 here = Vector4.Transform(new Vector4(point, 1), now.ViewProjection), before = Vector4.Transform(new Vector4(point, 1), earlier.ViewProjection);
        Vector4 found = Vector4.Transform(here / here.W, back);
        Assert.InRange(Vector2.Distance(new(found.X / found.W, found.Y / found.W), new(before.X / before.W, before.Y / before.W)), 0, 2e-4);
        Assert.InRange(found.W * here.W / before.W, .999f, 1.001f);
        Assert.False(now.IsCutFrom(earlier));
        Assert.True(now.IsCutFrom(earlier with { Scene = 9 }));
        Assert.True(now.IsCutFrom(earlier with { CameraDistance = 300 }));
        Assert.Throws<ArgumentException>(() => (now with { ViewProjection = default }).Validate());

        static GraphicsTemporalView View(Vector3 position) => new(Matrix4x4.CreateLookAt(position, position + new Vector3(0, -.5f, -1), Vector3.UnitY) * Projection,
            new(-Projection.M33, Projection.M43), position, 100, 1);
    }

    private sealed class Bench : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly IWindow _window;
        private readonly IGraphicsPipeline _wires, _block, _motion, _spark;
        internal D3D12GraphicsDevice Graphics { get; }
        internal ulong Scene { get; set; } = 1;
        internal bool EmptyColumn { get; set; }
        internal float Light { get; set; }
        internal bool Haze { get; init; }

        internal Bench()
        {
            _window = _platform.CreateWindow(new("FORGELINE Temporal Test", Width, Height));
            Graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            Graphics.ConfigureSceneOutput(new(true, 1, false));
            Graphics.ConfigureParticleDepth(true);
            var compiler = new DxcShaderCompiler();
            var vertex = compiler.Compile(Vertex, GraphicsShaderStage.Vertex, "VSMain", "TemporalTestVertex.hlsl");
            var flat = compiler.Compile(Flat, GraphicsShaderStage.Pixel, "PSMain", "TemporalTestFlat.hlsl");
            var solid = new GraphicsPipelineDescription(vertex, compiler.Compile(Wires, GraphicsShaderStage.Pixel, "PSMain", "TemporalTestWires.hlsl"))
                { TargetFormat = GraphicsFrameTargetFormat.Rgba16Float, CullMode = GraphicsCullMode.None, DepthEnabled = true, VertexRootConstantCount = 12 };
            _wires = Graphics.CreateGraphicsPipeline(solid);
            _block = Graphics.CreateGraphicsPipeline(solid with { PixelShader = flat });
            _motion = Graphics.CreateGraphicsPipeline(solid with { PixelShader = flat, TargetFormat = GraphicsFrameTargetFormat.Rg16Float, DepthTest = GraphicsDepthTest.VisibleReadOnly });
            _spark = Graphics.CreateGraphicsPipeline(solid with { PixelShader = flat, DepthEnabled = false, SceneDepthReceiver = true, AlphaBlendEnabled = true });
        }

        internal void Render(float x, float? block = null, float blockMotion = 0, bool spark = false) =>
            Graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => Draw(context, x, block, blockMotion, spark));
        internal byte[] Capture(float x, float? block = null, float blockMotion = 0, bool spark = false) =>
            Graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => Draw(context, x, block, blockMotion, spark));

        private void Draw(IGraphicsCommandContext context, float x, float? block, float blockMotion, bool spark)
        {
            context.BeginPass(GraphicsFramePass.World);
            var position = new Vector3(x, 0, 0);
            if (Graphics.TemporalAntialiasing)
                context.SetTemporalView(new(Matrix4x4.CreateLookAt(position, position - Vector3.UnitZ, Vector3.UnitY) * Projection,
                    new(-Projection.M33, Projection.M43), position, WallDistance, Scene));
            if (Haze)
            {
                Assert.True(Matrix4x4.Invert(Matrix4x4.CreateLookAt(position, position - Vector3.UnitZ, Vector3.UnitY) * Projection, out Matrix4x4 inverse));
                context.SetAtmosphereView(new(inverse, position, 100));
            }
            float half = WallDistance / Projection.M11;
            context.SetPipeline(_wires);
            float share = EmptyColumn ? 1 - 1f / Width : 1;
            context.SetVertexConstants([-1, -1, 2 * share - 1, 2 * share - 1, x - half, -half * Height / Width, DepthAt(WallDistance), half * 2 * share, Light, 0, 0, 0]);
            Quad(context);
            if (block is { } left)
            {
                context.SetPipeline(_block);
                context.SetVertexConstants([left, -.3f, left + .2f, .3f, 0, 0, DepthAt(BlockDistance), 0, .9f, .1f, .05f, 0]);
                Quad(context);
            }
            if (context.BeginMotionPass() is not null)
            {
                if (block is { } moved)
                {
                    context.SetPipeline(_motion);
                    context.SetVertexConstants([moved, -.3f, moved + .2f, .3f, 0, 0, DepthAt(BlockDistance) * 1.001f, 0, -blockMotion / 2, 0, 0, 0]);
                    Quad(context);
                }
                context.EndMotionPass();
            }
            context.BeginParticlePass();
            if (spark)
            {
                context.SetPipeline(_spark);
                context.SetVertexConstants([-.8f, .5f, -.7f, .7f, 0, 0, 1, 0, .2f, .4f, 1, 1]);
                Quad(context);
            }
            context.EndParticlePass();
            context.BeginPass(GraphicsFramePass.Overlay);
        }

        // Two triangles from four corners.
        private static void Quad(IGraphicsCommandContext context) => context.Draw(6);
        private static float DepthAt(float distance) => -Projection.M33 + Projection.M43 / distance;

        public void Dispose()
        {
            _wires.Dispose(); _block.Dispose(); _motion.Dispose(); _spark.Dispose();
            Graphics.Dispose(); _window.Dispose(); _platform.Dispose();
        }
    }
}
