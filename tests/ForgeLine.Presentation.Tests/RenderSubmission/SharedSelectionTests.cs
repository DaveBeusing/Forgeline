using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionReferenceTests;

namespace ForgeLine.Presentation.Tests.RenderSubmission;

// Garbage collections of tests that run next to this one would empty the shared pools and count as allocations.
[Collection("Instance submission allocations")]
public sealed class SharedSelectionTests
{
    [Theory]
    [InlineData(12f)]
    [InlineData(120f)]
    [InlineData(420f)]
    [InlineData(900f)]
    public void PreparedSelectionDrawsTheSameAsSelectingForEveryPass(float distance)
    {
        using var preparedGraphics = Device();
        using var separateGraphics = Device();
        using var prepared = new SimpleInstanceRenderer(preparedGraphics);
        using var separate = new SimpleInstanceRenderer(separateGraphics);
        RtsCamera camera = Camera(distance);
        RtsCamera separateCamera = Camera(distance);
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        int drawnInstances = 0;
        for (int tick = 1; tick <= 6; tick++)
        {
            Publish(buffer, world, tick);
            foreach (float alpha in new[] { 0f, .4f, .8f })
            {
                foreach (RtsCamera moved in new[] { camera, separateCamera })
                    moved.ApplyState(moved.CaptureState() with { Distance = distance * (1 + .04f * ((tick * 3 + (int)(alpha * 10)) % 7)) });
                GraphicsDirectionalShadowFrame shadow = Shadow(camera, preparedGraphics);
                int budget = tick % 3 == 0 ? 40 : 100000;
                double seconds = tick * .05 + alpha * .05;
                prepared.Prepare(camera, world, new(1600, 900, alpha, shadow, budget, seconds));
                List<string> expected = [], actual = [];
                Record(separate, separateCamera, world, alpha, seconds, shadow, budget, expected);
                Record(prepared, camera, world, alpha, seconds, shadow, budget, actual);
                prepared.Submit();
                prepared.Retire();
                Assert.Equal(expected, actual);
                Assert.Equal(separate.LastDiagnostics, prepared.LastDiagnostics);
                Assert.Equal(separate.LastShadowDiagnostics, prepared.LastShadowDiagnostics);
                drawnInstances += prepared.SubmissionMetrics.SubmittedInstances;
            }
        }
        Assert.True(drawnInstances > 0);
    }

    [Fact]
    public void PreparedPassesDoNotSelectAgainAndChangedInputsDo()
    {
        using var graphics = Device();
        using var renderer = new SimpleInstanceRenderer(graphics);
        RtsCamera camera = Camera(120);
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        Publish(buffer, world, 1);
        Publish(buffer, world, 2);
        GraphicsDirectionalShadowFrame shadow = Shadow(camera, graphics);
        var context = new FakeGraphicsCommandContext();

        renderer.Prepare(camera, world, new(1600, 900, .5f, shadow, 100000, 1));
        Assert.Equal(1, renderer.Selections);
        renderer.RenderShadow(context, camera, world, .5f, shadow, 100000, 100000, 1);
        renderer.Render(context, camera, world, .5f, 1);
        Assert.Equal(1, renderer.Selections);
        renderer.Submit();
        renderer.Retire();

        renderer.Prepare(camera, world, new(1600, 900, .5f, shadow, 100000, 1));
        Assert.Equal(2, renderer.Selections);
        renderer.Render(context, camera, world, .75f, 1);
        Assert.Equal(3, renderer.Selections);
    }

    [Fact]
    public void OneIndexQueryAnswersEveryViewLikeItsOwnQuery()
    {
        RenderInstance[] roots = Enumerable.Range(0, 2_000).Select(i => Root(i, new((i % 50) * 40, 0, i / 50 * 40))).ToArray();
        RenderWorld world = CreateWorld(roots);
        ViewFrustum[] views = Enumerable.Range(0, SpatialSubmissionIndex.MaximumViews).Select(i =>
            ViewFrustum.FromViewProjection(Camera(60 + i * 150, new(i * 230, 0, i * 170)).GetMatrices(1600, 900).ViewProjection)).ToArray();
        var shared = new SpatialSubmissionIndex();
        shared.Update(world);
        shared.Query(views, roots.Length);
        var union = new HashSet<int>();
        int rejected = 0;
        for (int view = 0; view < views.Length; view++)
        {
            var single = new SpatialSubmissionIndex();
            single.Update(world);
            single.Query(views[view], roots.Length);
            Assert.Equal(single.RejectedClustersOf(0), shared.RejectedClustersOf(view));
            Assert.Equal(single.RejectedRootsOf(0), shared.RejectedRootsOf(view));
            rejected += single.RejectedRootsOf(0);
            for (int root = 0; root < roots.Length; root++)
            {
                Assert.Equal(single.IsCandidate(root), (shared.CandidateViews(root) & 1 << view) != 0);
                if (single.IsCandidate(root)) union.Add(root);
            }
        }
        Assert.True(rejected > 0);
        var visited = new List<int>();
        var candidates = shared.Candidates();
        while (candidates.MoveNext()) visited.Add(candidates.Current);
        Assert.Equal(union.Order(), visited);
        Assert.Throws<ArgumentOutOfRangeException>(() => shared.Query(new ViewFrustum[SpatialSubmissionIndex.MaximumViews + 1], roots.Length));
    }

    [Fact]
    public void WarmFramesWithShadowsDoNotAllocate()
    {
        using var graphics = Device(captureUploads: false);
        using var renderer = new SimpleInstanceRenderer(graphics);
        RtsCamera camera = Camera(420);
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        Publish(buffer, world, 1);
        Publish(buffer, world, 2);
        GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows);
        Assert.Equal(3, shadow.Count);
        var context = new FakeGraphicsCommandContext();
        void Frame(int index)
        {
            float alpha = index % 8 / 8f;
            renderer.Prepare(camera, world, new(1600, 900, alpha, shadow, 100000, alpha));
            for (int view = 0; view < shadow.Count; view++) renderer.RenderShadow(context, camera, world, alpha, shadow[view], 100000, 100000, alpha);
            renderer.Render(context, camera, world, alpha, alpha);
            renderer.Submit();
            renderer.Retire();
        }
        for (int i = 0; i < 64; i++) Frame(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 32; i++) Frame(i);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static FakeGraphicsDevice Device(bool captureUploads = true) =>
        new() { CaptureUploads = captureUploads, DirectionalShadows = new(DirectionalShadowQuality.Medium) };

    private static RtsCamera Camera(float distance, Vector3? target = null) =>
        new(new() { InitialTarget = target ?? new(128, 0, 128), InitialDistance = distance, MaximumDistance = 8000 });

    private static GraphicsDirectionalShadowFrame Shadow(RtsCamera camera, FakeGraphicsDevice graphics) =>
        DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows)[0];

    private static void Record(SimpleInstanceRenderer renderer, RtsCamera camera, RenderWorld world, float alpha, double seconds,
        GraphicsDirectionalShadowFrame shadow, int budget, List<string> trace)
    {
        foreach (bool shadowPass in new[] { true, false })
        {
            var context = new FakeGraphicsCommandContext { CaptureDraws = true };
            if (shadowPass) renderer.RenderShadow(context, camera, world, alpha, shadow, budget, 100000, seconds);
            else renderer.Render(context, camera, world, alpha, seconds);
            trace.Add($"{shadowPass} {context.IndexedDrawCalls} {context.TotalInstances}");
            foreach (DrawRecord draw in context.Draws)
                trace.Add($"{draw.IndexCount} {draw.StartIndex} {draw.InstanceCount} {draw.InstanceOffset} " + Convert.ToHexString(
                    ((FakeGraphicsBuffer)draw.Instances).LastUpload.AsSpan(draw.InstanceOffset, draw.InstanceCount * draw.InstanceStride)));
        }
    }

    private static void Publish(PresentationSnapshotBuffer buffer, RenderWorld world, int tick)
    {
        UnitId[] units = [UnitIds.MainBattleTank, UnitIds.ScoutVehicle, UnitIds.CargoTruck];
        RenderInstance[] roots = Enumerable.Range(0, 600).Select(i =>
        {
            var position = new Vector3(i * 37 % 521 - 130 + tick * .4f * (i % 3), 0, i * 71 % 509 - 130 + tick * .2f);
            RenderInstance root = Root(i, position) with
            {
                Transform = new(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * .1f + tick * .02f), new(2 + i % 5))
            };
            return (i % 6) switch
            {
                0 => root with { UnitFeature = new(units[i % units.Length], UnitPresentationDamageState.Intact, .1f * tick) },
                1 => root with { InfrastructureFeature = new(InfrastructurePresentationKind.RoadSegment, InfrastructurePresentationState.Operational) },
                2 => root with { WorldFeature = new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false) },
                3 => root with { VfxFeature = new(VfxEffectKind.MuzzleInfantry, (ulong)i + 1, 1, true, 1) },
                4 => root with { ConveyorFeature = new(new(ConveyorModule.Standard, position, default, 1), "flowing") },
                _ => root
            };
        }).ToArray();
        buffer.Publish(new(new SimulationTick((ulong)tick), TimeSpan.FromMilliseconds(50), roots.Length, roots));
        Assert.True(world.Update(buffer));
    }
}
