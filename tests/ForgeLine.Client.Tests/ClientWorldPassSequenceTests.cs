using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class ClientWorldPassSequenceTests
{
    private static readonly GraphicsAtmosphereView Atmosphere = new(Matrix4x4.Identity, Vector3.Zero, 100);
    private static readonly GraphicsDirectionalShadowFrame Shadow = new(Matrix4x4.Identity, Vector3.Zero, 10, 20);
    private static readonly string[] ShadedWorldCalls = ["World", "atmosphere", "shadow.begin", "shadow.terrain:128",
        "shadow.instances:1022:254", "shadow.end", "terrain:480", "instances:480", "particles:480", "Overlay"];
    private static readonly string[] UnshadedWorldCalls = ["World", "terrain:480", "instances:480", "particles:480", "Overlay"];
    private static readonly string[] InvalidCasterCalls = ["World", "shadow.begin", "shadow.terrain:128", "shadow.end"];

    [Fact]
    public void FixedWorldSequenceUsesScaledWorldAndNativeOverlayWithBoundedShadows()
    {
        var trace = new List<string>();
        var context = new PassContext(trace);
        var recorder = new Recorder(trace);
        ClientWorldPassSequence.Record(context, Atmosphere, Shadow, new(DirectionalShadowQuality.Low), ref recorder);
        Assert.Equal(ShadedWorldCalls, trace);
        Assert.Equal(640, context.Width);
    }

    [Fact]
    public void DisabledEffectsDoNotSubmitMissingInputsOrShadowPasses()
    {
        var trace = new List<string>();
        var recorder = new Recorder(trace);
        ClientWorldPassSequence.Record(new PassContext(trace), null, null, default, ref recorder);
        Assert.Equal(UnshadedWorldCalls, trace);
    }

    [Fact]
    public void TheOcclusionGetsItsCameraBeforeTheWorldIsDrawn()
    {
        List<string> trace = [];
        var recorder = new Recorder(trace);
        ClientWorldPassSequence.Record(new PassContext(trace), null, null, default, ref recorder, new(new(1, 1), new(0, 1), 120));
        Assert.Single(trace, "occlusion");
        Assert.True(trace.IndexOf("occlusion") < trace.FindIndex(static entry => entry.StartsWith("terrain", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MotionFollowsTheObjectsAndIsRememberedWithoutAnEarlierPicture(bool earlier)
    {
        List<string> trace = [];
        var recorder = new Recorder(trace);
        ClientWorldPassSequence.Record(new PassContext(trace) { EarlierPicture = earlier }, null, null, default, ref recorder,
            temporal: new(Matrix4x4.Identity, new(0, 1), Vector3.Zero, 120, 1));
        string[] motion = earlier ? ["motion.begin", "motion:True", "motion.end"] : ["motion.begin", "motion:False"];
        Assert.Equal(["World", "temporal", "terrain:480", "instances:480", .. motion, "particles:480", "Overlay"], trace);
    }

    [Fact]
    public void MissingShadowInputFailsBeforeRecording()
    {
        var trace = new List<string>();
        var recorder = new Recorder(trace);
        Assert.Throws<ArgumentException>(() => ClientWorldPassSequence.Record(new PassContext(trace), null, null,
            new(DirectionalShadowQuality.Low), ref recorder));
        Assert.Empty(trace);
    }

    [Theory]
    [InlineData("shadow.terrain")]
    [InlineData("shadow.instances")]
    public void FaultingShadowAlwaysClosesItsScopeAndNeverContinuesIntoWorld(string failure)
    {
        var trace = new List<string>();
        var recorder = new Recorder(trace) { Failure = failure };
        Assert.Throws<InvalidOperationException>(() => ClientWorldPassSequence.Record(new PassContext(trace), null, Shadow,
            new(DirectionalShadowQuality.Low), ref recorder));
        Assert.Equal("shadow.end", trace[^1]);
        Assert.DoesNotContain("terrain:480", trace);
        Assert.DoesNotContain("Overlay", trace);
    }

    [Fact]
    public void AFullyFadedShadowClearsItsTargetWithoutCasters()
    {
        var trace = new List<string>();
        var recorder = new Recorder(trace);
        ClientWorldPassSequence.Record(new PassContext(trace), Atmosphere, Shadow with { Strength = 0 },
            new(DirectionalShadowQuality.Low), ref recorder);
        Assert.Equal(ShadedWorldCalls.Where(call => !call.StartsWith("shadow.terrain", StringComparison.Ordinal) &&
            !call.StartsWith("shadow.instances", StringComparison.Ordinal)), trace);
    }

    [Fact]
    public void AKeptShadowIsRenewedFirstAndThenOnlyGetsWhatMoves()
    {
        var trace = new List<string>();
        var recorder = new Recorder(trace) { Plan = new(Kept: 0b110, Renewed: 0b100) };
        var settings = new GraphicsDirectionalShadowSettings(DirectionalShadowQuality.Medium);
        GraphicsDirectionalShadowFrame view = Shadow;
        ClientWorldPassSequence.Record(new PassContext(trace), Atmosphere, new GraphicsShadowCascades([view, view, view]), settings, ref recorder);
        int casters = GraphicsDirectionalShadowSettings.KeptShare * settings.MaximumCasters, draws = settings.MaximumDraws;
        int first = trace.IndexOf("shadow.begin"), last = trace.IndexOf("shadow.end");
        Assert.Equal([
            "shadow.renew:2", "kept.terrain:128", $"Still.instances:{casters - 2}:{draws - 2}", "shadow.use:6",
            "shadow.terrain:128", $"shadow.instances:{casters - 2}:{draws - 2}",
            "shadow.view:1", $"Moving.instances:{casters}:{draws}", "shadow.view:2", $"Moving.instances:{casters}:{draws}"
        ], trace[(first + 1)..last]);
    }

    [Fact]
    public void InvalidCasterAccountingFailsClosedWithoutNegativeBudgets()
    {
        var trace = new List<string>();
        var recorder = new Recorder(trace) { TerrainDraws = 129 };
        Assert.Throws<InvalidOperationException>(() => ClientWorldPassSequence.Record(new PassContext(trace), null, Shadow,
            new(DirectionalShadowQuality.Low), ref recorder));
        Assert.Equal(InvalidCasterCalls, trace);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(100_000)]
    public void TheGroundTakesItsPiecesFromTheCastersOfTheView(int pieces)
    {
        var trace = new List<string>();
        var settings = new GraphicsDirectionalShadowSettings(DirectionalShadowQuality.High);
        // One draw call with many pieces of ground: a view full of objects would otherwise exceed the budget of the device.
        var recorder = new Recorder(trace) { TerrainDraws = 1, TerrainCasters = pieces };
        ClientWorldPassSequence.Record(new PassContext(trace), Atmosphere, Shadow, settings, ref recorder);
        int left = Math.Max(0, settings.MaximumCasters - pieces);
        Assert.Contains($"shadow.instances:{left}:{settings.MaximumDraws - 1}", trace);
    }

    private struct Recorder(List<string> trace) : IClientWorldPassRecorder
    {
        internal string? Failure { get; init; }
        internal int TerrainDraws { get; init; } = 2;
        internal int TerrainCasters { get; init; } = 2;
        internal KeptShadowPlan Plan { get; init; }
        public int TerrainShadow(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumDraws, bool kept, out int casters)
        {
            casters = TerrainCasters;
            Add("shadow.terrain", (kept ? "kept.terrain:" : "shadow.terrain:") + maximumDraws);
            return TerrainDraws;
        }
        public void InstanceShadows(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumCasters, int maximumDraws, ShadowPart part) =>
            Add("shadow.instances", $"{(part == ShadowPart.All ? "shadow" : part)}.instances:{maximumCasters}:{maximumDraws}");
        public KeptShadowPlan PlanShadows(IGraphicsCommandContext context, in GraphicsShadowCascades cascades) => Plan;
        public void Terrain(IGraphicsCommandContext context) => Add("terrain", $"terrain:{context.Width}");
        public void Instances(IGraphicsCommandContext context) => Add("instances", $"instances:{context.Width}");
        public void Motion(IGraphicsCommandContext context, GraphicsMotionCamera? camera) => Add("motion", $"motion:{camera.HasValue}");
        public void Particles(IGraphicsCommandContext context) => Add("particles", $"particles:{context.Width}");
        private void Add(string stage, string entry)
        {
            trace.Add(entry);
            if (Failure == stage) throw new InvalidOperationException("Injected " + stage);
        }
    }

    private sealed class PassContext(List<string> trace) : IGraphicsCommandContext
    {
        private GraphicsFramePass _pass;
        public int Width => _pass == GraphicsFramePass.World ? 480 : 640;
        public int Height => _pass == GraphicsFramePass.World ? 270 : 360;
        public int FrameIndex => 0;
        internal bool EarlierPicture { get; init; }
        public void SetTemporalView(GraphicsTemporalView view) => trace.Add("temporal");
        public GraphicsMotionCamera? BeginMotionPass()
        {
            trace.Add("motion.begin");
            return EarlierPicture ? new(Matrix4x4.Identity, Matrix4x4.Identity) : null;
        }
        public void EndMotionPass() => trace.Add("motion.end");
        public void BeginPass(GraphicsFramePass pass) { _pass = pass; trace.Add(pass.ToString()); }
        public void SetAtmosphereView(GraphicsAtmosphereView view) => trace.Add("atmosphere");
        public void SetAmbientOcclusionView(GraphicsAmbientOcclusionView view) => trace.Add("occlusion");
        public void BeginDirectionalShadowPass(GraphicsShadowCascades cascades) => trace.Add("shadow.begin");
        public void SelectShadowCascade(int cascade) => trace.Add($"shadow.view:{cascade}");
        public void RenewKeptShadow(int cascade) => trace.Add($"shadow.renew:{cascade}");
        public void UseKeptShadows(uint cascades) => trace.Add($"shadow.use:{cascades}");
        public void EndDirectionalShadowPass() => trace.Add("shadow.end");
        public void SetViewport(float x, float y, float width, float height) => throw new NotSupportedException();
        public void SetScissor(int left, int top, int right, int bottom) => throw new NotSupportedException();
        public void SetPipeline(IGraphicsPipeline pipeline) => throw new NotSupportedException();
        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0) => throw new NotSupportedException();
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) => throw new NotSupportedException();
        public void SetVertexConstants(ReadOnlySpan<float> values) => throw new NotSupportedException();
        public void Draw(int vertexCount, int startVertex = 0) => throw new NotSupportedException();
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) => throw new NotSupportedException();
        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0) => throw new NotSupportedException();
    }
}
