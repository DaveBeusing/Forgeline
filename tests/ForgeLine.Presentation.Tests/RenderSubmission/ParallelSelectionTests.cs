using System.Numerics;
using System.Security.Cryptography;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionReferenceTests;

namespace ForgeLine.Presentation.Tests.RenderSubmission;

/// <summary>The number of threads may change how long a frame takes, but nothing in it.</summary>
[Collection("Instance submission allocations")]
public sealed class ParallelSelectionTests
{
    private const int Roots = 6000;
    private static readonly PlayerId Player = new(1);
    private static readonly Lazy<RuntimeAssetCatalog> Assets = new(() => RuntimeAssetCatalog.Load(Path.Combine(RepositoryRoot(), "assets/runtime")));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EveryTeamDrawsTheSameFrames(bool assets, bool highlights)
    {
        List<string> expected = Draw(1, assets, highlights, mapped: false, out _);
        Assert.Contains(expected, line => line.StartsWith("draw", StringComparison.Ordinal));
        foreach (int size in new[] { 1, 4, 8, 24 })
        {
            Assert.Equal(expected, Draw(size, assets, highlights, mapped: true, out int mappedWrites));
            Assert.True(mappedWrites > 0);
        }
        Assert.Equal(expected, Draw(8, assets, highlights, mapped: false, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryTeamDrawsTheSameMotionFrames(bool highlights)
    {
        List<string> expected = Draw(1, assets: true, highlights, mapped: false, out _, temporal: true);
        Assert.Contains(expected, line => line.StartsWith("motion ", StringComparison.Ordinal) && line != "motion 0");
        foreach (int size in new[] { 1, 4, 8 })
        {
            Assert.Equal(expected, Draw(size, assets: true, highlights, mapped: true, out int writes, temporal: true));
            Assert.True(writes > 0);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void LimitOfEffectsCountsOverAllBlocks(int size)
    {
        using var team = new WorkerTeam(size - 1);
        using var graphics = Device(mapped: false);
        using var renderer = new SimpleInstanceRenderer(graphics, workers: team);
        RtsCamera camera = Camera(90);
        RenderInstance[] effects = Enumerable.Range(0, PresentationExtractor.MaximumSnapshotEffects + 900).Select(i =>
            Root(i, camera.Target + new Vector3(i % 71 - 35, 0, i / 71 - 35) * .3f) with
            { VfxFeature = new(VfxEffectKind.MuzzleInfantry, (ulong)i + 1, 1, true, 1) }).ToArray();
        renderer.Render(new FakeGraphicsCommandContext(), camera, CreateWorld(effects), 1);
        // Without particles only the first 128 effects are drawn as meshes.
        Assert.Equal(128, renderer.SubmissionMetrics.SubmittedInstances);
    }

    [Fact]
    public void WarmFramesOfATeamDoNotAllocate()
    {
        using var team = new WorkerTeam(3);
        using var graphics = Device(mapped: false, capture: false);
        using var renderer = new SimpleInstanceRenderer(graphics, workers: team);
        RtsCamera camera = Camera(900);
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        Publish(buffer, world, 1);
        Publish(buffer, world, 2);
        GraphicsShadowCascades shadow = Shadow(camera, graphics);
        var context = new FakeGraphicsCommandContext();
        for (int i = 0; i < 48; i++) Frame(i);
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < 16; i++) Frame(i);
        // The helpers count too. The test host itself allocates now and then.
        Assert.InRange((GC.GetTotalAllocatedBytes(precise: true) - before) / 16, 0, 4096);

        void Frame(int index)
        {
            float alpha = index % 8 / 8f;
            renderer.Prepare(camera, world, new(1600, 900, alpha, shadow, 2000, alpha));
            for (int cascade = 0; cascade < shadow.Count; cascade++)
                renderer.RenderShadow(context, camera, world, alpha, shadow[cascade], 2000, 100000, alpha);
            renderer.Render(context, camera, world, alpha, alpha);
            renderer.Submit();
            renderer.Retire();
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 20)]
    [InlineData(700, 10000)]
    [InlineData(5000, 9000)]
    [InlineData(5000, 400)]
    [InlineData(5000, 1)]
    public void ShadowBudgetTakesRootsInTheOrderOfTheirPriority(int roots, int parts)
    {
        PresentationSnapshot snapshot = CreateWorld(Enumerable.Range(0, roots).Select(i => Root(i * 7, Vector3.Zero)).ToArray()).CurrentSnapshot!;
        using var budget = new ShadowRootBudget(snapshot);
        for (int i = 0; i < roots; i++)
            for (int part = 0; part < i % 4; part++) budget.IncludePart(i, i % 11 != 0, 10);
        int expected = 0, left = parts;
        var chosen = new HashSet<int>();
        foreach (int root in Enumerable.Range(0, roots).OrderBy(i => Priority((uint)i * 7 + 1)).ThenBy(i => i))
        {
            if (root % 4 == 0 || root % 11 == 0 || root % 4 > left) continue;
            left -= root % 4; expected++; chosen.Add(root);
        }
        Assert.Equal(expected, budget.Select(parts));
        for (int i = 0; i < roots; i++) Assert.Equal(chosen.Contains(i), budget.Selected(i));

        static uint Priority(uint index)
        {
            uint identity = index * 16777619u ^ 1;
            identity ^= identity >> 16; identity *= 0x7feb352d; identity ^= identity >> 15; identity *= 0x846ca68b; return (identity ^ identity >> 16) >> 16;
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(4, 1)]
    [InlineData(6, 3)]
    [InlineData(8, 5)]
    [InlineData(24, 7)]
    [InlineData(128, 7)]
    public void HelpersLeaveProcessorsForTheRestOfTheGame(int processors, int helpers) =>
        Assert.Equal(helpers, SimpleInstanceRenderer.HelpersFor(processors));

    private static List<string> Draw(int size, bool assets, bool highlights, bool mapped, out int mappedWrites, bool temporal = false)
    {
        using var team = new WorkerTeam(size - 1);
        using FakeGraphicsDevice graphics = Device(mapped);
        graphics.TemporalAntialiasing = temporal;
        using var renderer = new SimpleInstanceRenderer(graphics, assets ? Assets.Value : null, clusterCulling: !temporal, unitHighlights: highlights, workers: team);
        Assert.Equal(size, team.Size);
        RtsCamera camera = Camera(120);
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        var trace = new List<string>();
        var textures = new Dictionary<IGraphicsTexture, int>(ReferenceEqualityComparer.Instance);
        bool posedMotion = false, mechanicalMotion = false;
        int frame = 0;
        for (int tick = 1; tick <= 3; tick++)
        {
            Publish(buffer, world, tick, temporal);
            foreach (float distance in temporal ? new[] { 90f, 90f, 420f, 1100f } : new[] { 90f, 420f, 1100f })
            {
                float alpha = frame % 4 / 4f;
                double seconds = (tick + alpha) * .05;
                camera.ApplyState(camera.CaptureState() with { Distance = distance });
                GraphicsShadowCascades shadow = Shadow(camera, graphics);
                int budget = frame % 2 == 0 ? 100000 : 500;
                if (highlights)
                    renderer.ConfigureHighlights(new(Player, Selected: [new(1, 1), new(2049, 1), new(4097, 1)]), new TacticalDisplaySettings(), 1);
                renderer.Prepare(camera, world, new(1600, 900, alpha, shadow, budget, seconds));
                for (int cascade = 0; cascade <= shadow.Count; cascade++)
                {
                    bool shadowPass = cascade < shadow.Count;
                    var context = new FakeGraphicsCommandContext { CaptureDraws = true, FrameIndex = frame % 3 };
                    if (shadowPass) renderer.RenderShadow(context, camera, world, alpha, shadow[cascade], budget, 100000, seconds);
                    else
                    {
                        renderer.Render(context, camera, world, alpha, seconds);
                        if (temporal)
                        {
                            posedMotion |= renderer.SubmissionMetrics.SkinEvaluatedPoses > 0;
                            mechanicalMotion |= renderer.SubmissionMetrics.MechanicalPartInstances > 0;
                            if (highlights) Assert.True(renderer.LastDiagnostics.HighlightInstances > 0);
                            renderer.RenderMotion(context, new GraphicsMotionCamera(camera.GetMatrices(1600, 900).ViewProjection, Matrix4x4.Identity));
                            trace.Add($"motion {renderer.MotionInstances}");
                        }
                    }
                    trace.Add($"pass {shadowPass} {context.IndexedDrawCalls} {context.TotalInstances}");
                    foreach (DrawRecord draw in context.Draws)
                    {
                        string bound = string.Join(',', draw.Textures.OrderBy(pair => pair.Key).Select(pair =>
                        {
                            if (!textures.TryGetValue(pair.Value, out int number)) textures.Add(pair.Value, number = textures.Count);
                            return $"{pair.Key}:{number}";
                        }));
                        trace.Add($"draw {draw.IndexCount} {draw.StartIndex} {draw.InstanceCount} {draw.InstanceOffset} {bound} " + Convert.ToHexString(SHA256.HashData(
                            ((FakeGraphicsBuffer)draw.Instances).LastUpload.AsSpan(draw.InstanceOffset, draw.InstanceCount * draw.InstanceStride))));
                        if (draw.Joints is null) continue;
                        for (int squad = 0; squad < draw.InstanceCount; squad++)
                            trace.Add("joints " + Convert.ToHexString(SHA256.HashData([.. draw.PoseOf(squad, 68), .. draw.PoseOf(squad, 68, earlier: true)])));
                    }
                }
                trace.Add($"{renderer.LastDiagnostics}");
                trace.Add($"{renderer.LastShadowDiagnostics}");
                trace.Add($"{renderer.WorkMetrics}");
                renderer.Submit();
                renderer.Retire();
                frame++;
            }
        }
        mappedWrites = graphics.MappedWrites;
        if (temporal)
        {
            Assert.True(posedMotion, "The motion fixture must include posed infantry.");
            Assert.True(mechanicalMotion, "The motion fixture must include mechanical parts.");
        }
        return trace;
    }

    private static FakeGraphicsDevice Device(bool mapped, bool capture = true) =>
        new() { CaptureUploads = capture, MapsUploads = mapped, DirectionalShadows = new(DirectionalShadowQuality.Medium) };

    private static RtsCamera Camera(float distance) =>
        new(new() { InitialTarget = new(256, 0, 256), InitialDistance = distance, MaximumDistance = 8000 });

    private static GraphicsShadowCascades Shadow(RtsCamera camera, FakeGraphicsDevice graphics) =>
        DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows);

    private static void Publish(PresentationSnapshotBuffer buffer, RenderWorld world, int tick, bool temporal = false)
    {
        UnitId[] units = [UnitIds.MainBattleTank, UnitIds.RifleSquad, UnitIds.CargoTruck, UnitIds.ScoutVehicle];
        RenderInstance[] roots = Enumerable.Range(0, Roots).Select(i =>
        {
            var position = new Vector3(i * 37 % 613 - 50 + tick * .4f * (i % 3), 0, i * 71 % 607 - 50 + tick * .2f);
            RenderInstance root = Root(i, position) with
            { Transform = new(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * .1f + tick * .02f), new(2 + i % 5)) };
            return (i % 8) switch
            {
                0 or 1 => root with
                {
                    Selectable = new(new PlayerId((ulong)(1 + i / 8 % 2)), ControllableEntityCategory.Unit),
                    UnitFeature = new(units[(temporal ? i / 8 : i / 2) % units.Length], i % 7 == 0 ? UnitPresentationDamageState.Wreck : UnitPresentationDamageState.Intact, .1f * tick),
                    MechanicalPose = new(true, tick * .3, 1, 1, .9, .1f, 0) { Infantry = new(true, InfantryAction.Walk, i % 5 / 5d, true) }
                },
                2 => root with { InfrastructureFeature = new(InfrastructurePresentationKind.RoadSegment, InfrastructurePresentationState.Operational) },
                3 => root with { WorldFeature = new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false) },
                4 when i % 5 == 0 => root with { VfxFeature = new(VfxEffectKind.MuzzleInfantry, (ulong)i + 1, 1, true, 1) },
                5 => root with { WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false) },
                6 => root with { BuildingFeature = new(BuildingIds.PowerPlant, BuildingPresentationState.Operational) },
                _ => root
            };
        }).ToArray();
        buffer.Publish(new(new SimulationTick((ulong)tick), TimeSpan.FromMilliseconds(50), roots.Length, roots));
        Assert.True(world.Update(buffer));
    }

    private static string RepositoryRoot()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
            if (File.Exists(Path.Combine(path.FullName, "ForgeLine.sln"))) return path.FullName;
        throw new DirectoryNotFoundException("ForgeLine.sln was not found.");
    }
}
