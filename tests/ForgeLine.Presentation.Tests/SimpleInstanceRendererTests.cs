using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SimpleInstanceRendererTests : IDisposable
{
    private readonly FakeGraphicsDevice _graphics = new();

    [Fact]
    public void MissingResourceAssetsAreDiagnosedWithoutDebugCubesOrHiddenUploads()
    {
        var camera = new RtsCamera();
        var mineral = Instance(new(1, 1), camera.Target, new Vector3(4)) with
        {
            WorldFeature = new(WorldVisualId.ResourceFerrousOre, WorldPresentationKind.ResourceDeposit,
                ResourceDepositPresentationState.Untouched, true)
            { ResourceVariant = new("foreign-key", 12) }
        };
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 2,
            [mineral, mineral with { Entity = new(2, 1), Visibility = RenderVisibilityMask.None }]));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        using var renderer = new SimpleInstanceRenderer(_graphics);
        renderer.Render(new FakeGraphicsCommandContext(), camera, world, 1);
        Assert.Equal(1, renderer.ResourceDiagnostics.VisibleRequests);
        Assert.Equal(1, renderer.ResourceDiagnostics.InvalidSelections);
        Assert.Equal(1, renderer.ResourceDiagnostics.MissingResources);
        Assert.Equal(0, renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(0, renderer.LastDiagnostics.FallbackMeshInstances);
        Assert.Empty(renderer.GetResourceBatchDiagnostics());
    }

    [Fact]
    public void AnimatedVegetationKeepsOneBatchAndHiddenInstancesOutOfUploads()
    {
        _graphics.CaptureUploads = true;
        var camera = new RtsCamera(new() { InitialDistance = 30 });
        var tree = Instance(new EntityId(1, 1), camera.Target, new Vector3(6)) with
        {
            WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false)
        };
        var hidden = tree with { Entity = new(3, 1), Visibility = RenderVisibilityMask.Debug };
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 3,
            [tree, tree with { Entity = new(2, 1), Transform = tree.Transform with { Position = camera.Target + new Vector3(3, 0, 0) } }, hidden]));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        using var renderer = new SimpleInstanceRenderer(_graphics);
        var context = new FakeGraphicsCommandContext();
        renderer.Render(context, camera, world, 1, presentationSeconds: 1);
        byte[] first = _graphics.Buffers[^1].LastUpload;
        Assert.Equal(2, renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(1, renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(2, renderer.SubmissionMetrics.SubmittedInstances);
        Assert.Equal(2, renderer.LastDiagnostics.AnimatedVegetationInstances);
        renderer.Render(context, camera, world, 1, presentationSeconds: 2);
        Assert.NotEqual(first, _graphics.Buffers[^1].LastUpload);
        Assert.Equal(1, renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(tree.Transform, world.GetInterpolatedInstance(0, 1).Transform);
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Render(context, camera, world, 1, double.PositiveInfinity));
    }

    [Fact]
    public void CloseWreckReportsTheReducedLodUsedByItsMesh()
    {
        var camera = new RtsCamera(new RtsCameraSettings { InitialDistance = 12 });
        var instance = Instance(new EntityId(1, 1), camera.Target, new Vector3(4)) with
        {
            UnitFeature = new UnitFeaturePresentationMetadata(UnitIds.MainBattleTank, UnitPresentationDamageState.Wreck)
        };
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, [instance]));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        using var renderer = new SimpleInstanceRenderer(_graphics);
        renderer.Render(new FakeGraphicsCommandContext(), camera, world, 1);
        Assert.Equal(1, renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(0, renderer.LastDiagnostics.HighLodInstances);
        Assert.Equal(1, renderer.LastDiagnostics.ReducedLodInstances);
        Assert.Equal(1, renderer.LastDiagnostics.Lod2Instances);
    }

    [Fact]
    public void OversizedScratchIsReleasedBeforeNextSmallFrame()
    {
        var camera = new RtsCamera();
        using var renderer = new SimpleInstanceRenderer(_graphics);
        var context = new FakeGraphicsCommandContext();
        var buffer = new PresentationSnapshotBuffer();
        var large = new RenderInstance[65_537];
        for (int i = 0; i < large.Length; i++)
            large[i] = Instance(new EntityId((uint)i + 1, 1), camera.Target, Vector3.One);
        buffer.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), large.Length, large));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        renderer.Render(context, camera, world, 1.0f);
        Assert.Equal(large.Length, renderer.SubmissionMetrics.SubmittedInstances);
        buffer.Publish(new PresentationSnapshot(new SimulationTick(2), TimeSpan.FromMilliseconds(50), 1, large.AsSpan(0, 1)));
        Assert.True(world.Update(buffer));
        renderer.Render(context, camera, world, 1.0f);
        Assert.InRange(renderer.SubmissionMetrics.StagingCapacity, 1, 64);
        Assert.InRange(renderer.SubmissionMetrics.BatchInstanceCapacity, 1L, 64L);
        Assert.Equal(1, context.LastInstanceCount);
    }

    [Fact]
    public void FailedUploadGrowthRetainsPreviousBufferAndRecovers()
    {
        var camera = new RtsCamera();
        using var renderer = new SimpleInstanceRenderer(_graphics);
        var context = new FakeGraphicsCommandContext();
        var buffer = new PresentationSnapshotBuffer();
        var instance = Instance(new EntityId(1, 1), camera.Target, Vector3.One);
        buffer.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, new[] { instance }));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        renderer.Render(context, camera, world, 1.0f);
        var previous = _graphics.Buffers[^1];
        _graphics.FailBufferCreation = 4;
        buffer.Publish(new PresentationSnapshot(new SimulationTick(2), TimeSpan.FromMilliseconds(50), 128,
            Enumerable.Repeat(instance, 128).ToArray()));
        Assert.True(world.Update(buffer));
        Assert.Throws<InvalidOperationException>(() => renderer.Render(context, camera, world, 1.0f));
        Assert.Equal(0, previous.DisposeCount);
        _graphics.FailBufferCreation = 0;
        buffer.Publish(new PresentationSnapshot(new SimulationTick(3), TimeSpan.FromMilliseconds(50), 1, new[] { instance }));
        Assert.True(world.Update(buffer));
        renderer.Render(context, camera, world, 1.0f);
        Assert.Equal(1, context.LastInstanceCount);
        Assert.Equal(112, previous.LastWriteBytes);
    }

    [Fact]
    public void GrowthEmptyFramesAndRecoveryPreserveExactSubmission()
    {
        _graphics.CaptureUploads = true;
        var camera = new RtsCamera();
        using var renderer = new SimpleInstanceRenderer(_graphics);
        var context = new FakeGraphicsCommandContext();
        foreach (int count in new[] { 128, 1, 0, 257, 3 })
        {
            var instances = new RenderInstance[count];
            for (int i = 0; i < count; i++)
                instances[i] = Instance(new EntityId((uint)i + 1, 1), camera.Target, Vector3.One);
            var buffer = new PresentationSnapshotBuffer();
            buffer.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), count, instances));
            var world = new RenderWorld();
            Assert.True(world.Update(buffer));
            renderer.Render(context, camera, world, 1.0f);
            Assert.Equal(count, renderer.LastDiagnostics.VisibleInstances);
            Assert.Equal(count == 0 ? 0 : 1, renderer.LastDiagnostics.DrawCalls);
            if (count > 0)
            {
                Assert.Equal(count, context.LastInstanceCount);
                Assert.Equal(count * 112, _graphics.Buffers[^1].LastWriteBytes);
                using var referenceGraphics = new FakeGraphicsDevice { CaptureUploads = true };
                using var reference = new SimpleInstanceRenderer(referenceGraphics);
                reference.Render(new FakeGraphicsCommandContext(), camera, world, 1.0f);
                Assert.Equal(referenceGraphics.Buffers[^1].LastUpload, _graphics.Buffers[^1].LastUpload);
            }
        }
    }

    [Fact]
    public void WarmSubmissionDoesNotAllocatePerFrameScratch()
    {
        var camera = new RtsCamera();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1,
            new[] { Instance(new EntityId(1, 1), camera.Target, Vector3.One) }));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        using var renderer = new SimpleInstanceRenderer(_graphics);
        var context = new FakeGraphicsCommandContext();
        for (int i = 0; i < 32; i++) renderer.Render(context, camera, world, 1.0f);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++) renderer.Render(context, camera, world, 1.0f);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void PartialBufferInitializationReleasesPreviouslyCreatedResources()
    {
        _graphics.FailBufferCreation = 2;
        Assert.Throws<InvalidOperationException>(() => new SimpleInstanceRenderer(_graphics));
        Assert.Single(_graphics.Buffers);
        Assert.Equal(1, _graphics.Buffers[0].DisposeCount);
        Assert.Single(_graphics.Pipelines);
        Assert.Equal(1, _graphics.Pipelines[0].DisposeCount);
    }

    public void Dispose()
    {
        _graphics.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void RenderDiagnosticsMatchVisibleFixtureCounts()
    {
        var camera = new RtsCamera();
        Vector3 awayFromTarget =
            Vector3.Normalize(camera.Position - camera.Target);
        Vector3 behindCamera =
            camera.Position + awayFromTarget * 500.0f;

        RenderInstance[] instances =
        [
            Instance(
                new EntityId(1, 1),
                camera.Target,
                new Vector3(4.0f)),
            Instance(
                new EntityId(2, 1),
                behindCamera,
                new Vector3(4.0f))
        ];

        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(
            new PresentationSnapshot(
                new SimulationTick(1),
                TimeSpan.FromMilliseconds(50),
                instances.Length,
                instances));

        var world = new RenderWorld();
        Assert.True(world.Update(buffer));

        using var renderer =
            new SimpleInstanceRenderer(_graphics);
        var context = new FakeGraphicsCommandContext();

        renderer.Render(context, camera, world, 1.0f);

        Assert.Equal(2, renderer.LastDiagnostics.TotalInstances);
        Assert.Equal(1, renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(1, renderer.LastDiagnostics.CulledInstances);
        Assert.Equal(1, renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(1, context.IndexedDrawCalls);
    }

    [Fact]
    public void RepeatedVisibleInstancesShareOneInstancedDraw()
    {
        var camera =
            new RtsCamera();
        RenderInstance[] instances =
        [
            Instance(
                new EntityId(1, 1),
                camera.Target,
                new Vector3(4.0f)),
            Instance(
                new EntityId(2, 1),
                camera.Target +
                new Vector3(8.0f, 0.0f, 0.0f),
                new Vector3(4.0f))
        ];

        var buffer =
            new PresentationSnapshotBuffer();
        buffer.Publish(
            new PresentationSnapshot(
                new SimulationTick(1),
                TimeSpan.FromMilliseconds(50),
                instances.Length,
                instances));

        var world =
            new RenderWorld();
        Assert.True(
            world.Update(
                buffer));

        using var renderer =
            new SimpleInstanceRenderer(
                _graphics);
        var context =
            new FakeGraphicsCommandContext();

        renderer.Render(
            context,
            camera,
            world,
            1.0f);

        Assert.Equal(
            2,
            renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(
            1,
            renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(
            1,
            context.IndexedDrawCalls);
        Assert.Equal(
            2,
            context.LastInstanceCount);
    }

    [Fact]
    public void RepeatedDirectorateUnitsRemainSingleBatchAtRepresentativeCount()
    {
        const int Count = 256;

        var camera =
            new RtsCamera();
        var instances =
            new RenderInstance[Count];

        for (int index = 0; index < Count; index++)
        {
            int x =
                index % 16;
            int z =
                index / 16;
            Vector3 position =
                camera.Target +
                new Vector3(
                    (x - 7.5f) * 2.0f,
                    0.0f,
                    (z - 7.5f) * 2.0f);

            instances[index] =
                Instance(
                    new EntityId(
                        checked((uint)index + 1U),
                        1),
                    position,
                    new Vector3(
                        4.0f,
                        3.0f,
                        7.2f)) with
                {
                    UnitFeature =
                        new UnitFeaturePresentationMetadata(
                            UnitIds.MainBattleTank,
                            UnitPresentationDamageState.Intact)
                };
        }

        var buffer =
            new PresentationSnapshotBuffer();
        buffer.Publish(
            new PresentationSnapshot(
                new SimulationTick(1),
                TimeSpan.FromMilliseconds(50),
                instances.Length,
                instances));

        var world =
            new RenderWorld();
        Assert.True(
            world.Update(
                buffer));

        using var renderer =
            new SimpleInstanceRenderer(
                _graphics);
        var context =
            new FakeGraphicsCommandContext();

        renderer.Render(
            context,
            camera,
            world,
            1.0f);

        Assert.Equal(
            Count,
            renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(
            1,
            renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(
            1,
            context.IndexedDrawCalls);
        Assert.Equal(
            Count,
            context.LastInstanceCount);
    }

    [Fact]
    public void RepeatedDirectorateBuildingsUseSharedInstancingPath()
    {
        const int Count = 256;

        var camera =
            new RtsCamera();
        var instances =
            new RenderInstance[Count];

        for (int index = 0;
             index < Count;
             index++)
        {
            int x =
                index % 16;
            int z =
                index / 16;

            instances[index] =
                Instance(
                    new EntityId(
                        checked((uint)index + 1U),
                        1),
                    camera.Target +
                    new Vector3(
                        (x - 7.5f) * 3.0f,
                        0.0f,
                        (z - 7.5f) * 3.0f),
                    new Vector3(
                        20.0f,
                        12.0f,
                        20.0f)) with
                {
                    BuildingFeature =
                        new BuildingFeaturePresentationMetadata(
                            BuildingIds.CommandCore,
                            BuildingPresentationState.Operational)
                };
        }

        var buffer =
            new PresentationSnapshotBuffer();
        buffer.Publish(
            new PresentationSnapshot(
                new SimulationTick(
                    1),
                TimeSpan.FromMilliseconds(
                    50),
                Count,
                instances));

        var world =
            new RenderWorld();
        Assert.True(
            world.Update(
                buffer));

        using var renderer =
            new SimpleInstanceRenderer(
                _graphics);
        var context =
            new FakeGraphicsCommandContext();

        renderer.Render(
            context,
            camera,
            world,
            1.0f);

        Assert.Equal(
            Count,
            renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(
            1,
            renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(
            1,
            context.IndexedDrawCalls);
        Assert.Equal(
            Count,
            context.LastInstanceCount);
    }

    [Fact]
    public void RepeatedVfxWithoutRuntimeCatalogUsesBoundedSharedFallbackBatch()
    {
        const int Count = 512;

        var camera =
            new RtsCamera();
        var instances =
            new RenderInstance[Count];

        for (int index = 0;
             index < Count;
             index++)
        {
            int x =
                index % 32;
            int z =
                index / 32;

            instances[index] =
                Instance(
                    new EntityId(
                        checked((uint)index + 1U),
                        1),
                    camera.Target +
                    new Vector3(
                        (x - 15.5f) * 0.6f,
                        0.0f,
                        (z - 7.5f) * 0.6f),
                    new Vector3(
                        1.0f)) with
                {
                    VfxFeature =
                        new VfxFeaturePresentationMetadata(
                            VfxEffectKind.ExplosionSmall)
                };
        }

        var buffer =
            new PresentationSnapshotBuffer();
        buffer.Publish(
            new PresentationSnapshot(
                new SimulationTick(
                    1),
                TimeSpan.FromMilliseconds(
                    50),
                Count,
                instances));

        var world =
            new RenderWorld();
        Assert.True(
            world.Update(
                buffer));

        using var renderer =
            new SimpleInstanceRenderer(
                _graphics);
        var context =
            new FakeGraphicsCommandContext();

        renderer.Render(
            context,
            camera,
            world,
            1.0f);

        Assert.Equal(128, renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(
            1,
            renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(
            1,
            context.IndexedDrawCalls);
        Assert.Equal(128, context.LastInstanceCount);
    }

    [Fact]
    public void ClusterCullingMatchesReferenceUploadsAndSkipsOffscreenWork()
    {
        using var referenceGraphics = new FakeGraphicsDevice { CaptureUploads = true };
        _graphics.CaptureUploads = true;
        using var optimized = new SimpleInstanceRenderer(_graphics);
        using var reference = new SimpleInstanceRenderer(referenceGraphics, clusterCulling: false);
        var camera = new RtsCamera();
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        var instances = Enumerable.Range(1, 1024).Select(i => Instance(new EntityId((uint)i, 1),
            i < 257 ? camera.Target + new Vector3(i % 16 - 8, 0, i / 16 - 8) : new Vector3(1_000_000 + i), Vector3.One)).ToArray();
        // Current and previous snapshots exercise the cached identity lookup too.
        buffer.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        world.Update(buffer);
        buffer.Publish(new(new SimulationTick(2), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        world.Update(buffer);
        foreach (float distance in new[] { 120, 420, 900 })
        {
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            optimized.Render(new FakeGraphicsCommandContext(), camera, world, .5f);
            reference.Render(new FakeGraphicsCommandContext(), camera, world, .5f);
            Assert.Equal(reference.LastDiagnostics.VisibleInstances, optimized.LastDiagnostics.VisibleInstances);
            Assert.Equal(reference.LastDiagnostics.DrawCalls, optimized.LastDiagnostics.DrawCalls);
            Assert.Equal(referenceGraphics.Buffers[^1].LastUpload, _graphics.Buffers[^1].LastUpload);
            Assert.True(optimized.LastDiagnostics.ClusterCulledInstances >= 736);
            Assert.True(optimized.LastDiagnostics.InstanceBoundsTests < reference.LastDiagnostics.InstanceBoundsTests);
        }
    }

    [Fact]
    public void OnlyWhatMovedByItselfIsDrawnIntoTheMotion()
    {
        _graphics.CaptureUploads = true;
        _graphics.TemporalAntialiasing = true;
        var camera = new RtsCamera(new() { InitialDistance = 30 });
        var motion = new GraphicsMotionCamera(Matrix4x4.Identity, Matrix4x4.Identity);
        RenderInstance tank = Instance(new(1, 1), camera.Target, new Vector3(4)) with
        { UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact) };
        RenderInstance parked = tank with { Entity = new(2, 1), Transform = tank.Transform with { Position = camera.Target + new Vector3(6, 0, 0) } };
        RenderInstance wall = Instance(new(3, 1), camera.Target - new Vector3(6, 0, 0), new Vector3(3));
        RenderInstance tree = Instance(new(4, 1), camera.Target + new Vector3(0, 0, 6), new Vector3(6)) with
        { WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false) };
        using var renderer = new SimpleInstanceRenderer(_graphics);
        var world = new RenderWorld();
        Matrix4x4 before = tank.Transform.ToMatrix();

        Draw(1, 1, tank, parked, wall, tree);
        Assert.Equal(0, renderer.MotionInstances);

        // The tank drives, the wind moves the tree.
        tank = tank with { Transform = tank.Transform with { Position = camera.Target + new Vector3(1, 0, 0) } };
        Draw(2, 1.5, tank, parked, wall, tree);
        Assert.Equal(2, renderer.MotionInstances);
        Matrix4x4[] upload = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Matrix4x4>(_graphics.Buffers[^1].LastUpload).ToArray();
        Assert.Contains((tank.Transform.ToMatrix(), before), new[] { (upload[0], upload[1]), (upload[2], upload[3]) });

        // A paused match has no motion at all.
        Draw(3, 1.5, tank, parked, wall, tree);
        Assert.Equal(0, renderer.MotionInstances);

        // An object that was away has no earlier position.
        Draw(4, 1.5, parked, wall, tree);
        Draw(5, 1.5, tank with { Transform = tank.Transform with { Position = camera.Target } }, parked, wall, tree);
        Assert.Equal(0, renderer.MotionInstances);

        void Draw(ulong tick, double seconds, params RenderInstance[] instances)
        {
            var buffer = new PresentationSnapshotBuffer();
            buffer.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances));
            Assert.True(world.Update(buffer));
            var context = new FakeGraphicsCommandContext();
            renderer.Render(context, camera, world, 1, presentationSeconds: seconds);
            renderer.RenderMotion(context, motion);
        }
    }

    [Theory]
    [InlineData(0, GroundCoverDensity.Off)]
    [InlineData(3, GroundCoverDensity.Off)]
    [InlineData(7, GroundCoverDensity.Off)]
    [InlineData(0, GroundCoverDensity.Medium)]
    [InlineData(3, GroundCoverDensity.Medium)]
    [InlineData(7, GroundCoverDensity.Medium)]
    public void CropHeightMatchesCurrentAndEarlierWindAcrossBlocks(int helpers, GroundCoverDensity density)
    {
        _graphics.CaptureUploads = true;
        _graphics.TemporalAntialiasing = true;
        using var team = new WorkerTeam(helpers);
        using var referenceGraphics = new FakeGraphicsDevice { CaptureUploads = true };
        using var reference = new SimpleInstanceRenderer(referenceGraphics, clusterCulling: false, workers: team);
        using var renderer = new SimpleInstanceRenderer(_graphics, clusterCulling: false, workers: team);
        var cover = new GroundCoverSettings(density);
        renderer.DecorationSettings = new() { GroundCover = cover };
        var camera = new RtsCamera(new() { InitialDistance = 30 });
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        RenderInstance[] crops = Enumerable.Range(1, 1280).Select(index =>
            Instance(new((uint)index, 1), camera.Target + new Vector3(index % 16 * .1f, 0, index / 16 * .03f), new Vector3(4)) with
            {
                WorldFeature = new(WorldVisualId.VegetationGrassClump, WorldPresentationKind.Vegetation, default, false),
                Decoration = new((ulong)index, "mesh.world.vegetation.grass_clump", .5f, 1) { IsCrop = true }
            }).ToArray();
        FakeGraphicsBuffer? instances = null;
        Matrix4x4[] earlier = [];
        Draw(1, 1);
        Draw(2, 1.5);
        Draw(3, 1.5); // Pausing wind must not produce motion from a mismatched crop height.

        void Draw(ulong tick, double seconds)
        {
            buffer.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), crops.Length, crops));
            Assert.True(world.Update(buffer));
            var context = new FakeGraphicsCommandContext();
            reference.Render(new FakeGraphicsCommandContext(), camera, world, 1, seconds);
            renderer.Render(context, camera, world, 1, seconds);
            instances ??= _graphics.Buffers[^1];
            byte[] baseline = referenceGraphics.Buffers[^1].LastUpload;
            Assert.Equal(crops.Length * 112, instances.LastUpload.Length);
            if (density == GroundCoverDensity.Off) Assert.Equal(baseline, instances.LastUpload);
            var current = new Matrix4x4[crops.Length];
            for (int index = 0; index < crops.Length; index++)
            {
                Matrix4x4 fullHeight = System.Runtime.InteropServices.MemoryMarshal.Read<Matrix4x4>(baseline.AsSpan(index * 112));
                current[index] = System.Runtime.InteropServices.MemoryMarshal.Read<Matrix4x4>(instances.LastUpload.AsSpan(index * 112));
                Matrix4x4 crop = Matrix4x4.CreateScale(1, cover.CropHeight(Vector3.Distance(crops[index].Transform.Position, camera.Position)), 1);
                Assert.Equal(crop * fullHeight, current[index]);
            }
            renderer.RenderMotion(context, new GraphicsMotionCamera(Matrix4x4.Identity, Matrix4x4.Identity));
            Assert.Equal(tick == 2 ? crops.Length : 0, renderer.MotionInstances);
            if (tick == 2)
            {
                Matrix4x4[] motion = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Matrix4x4>(_graphics.Buffers[^1].LastUpload).ToArray();
                for (int index = 0; index < crops.Length; index++)
                {
                    Assert.Equal(current[index], motion[index * 2]);
                    Assert.Equal(earlier[index], motion[index * 2 + 1]);
                }
            }
            earlier = current;
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(7, false)]
    [InlineData(0, true)]
    [InlineData(3, true)]
    [InlineData(7, true)]
    public void MotionAcrossBlocksKeepsRootIdentityWithEveryWorkerTeam(int helpers, bool highlights)
    {
        _graphics.CaptureUploads = true;
        _graphics.TemporalAntialiasing = true;
        using var team = new WorkerTeam(helpers);
        using var renderer = new SimpleInstanceRenderer(_graphics, clusterCulling: false, unitHighlights: highlights, workers: team);
        var camera = new RtsCamera(new() { InitialDistance = 30 });
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        var motion = new GraphicsMotionCamera(Matrix4x4.Identity, Matrix4x4.Identity);
        RenderInstance[] before = Enumerable.Range(1, 1280).Select(index =>
            Instance(new((uint)index, 1), camera.Target + new Vector3(index % 16 * .1f, 0, index / 16 * .03f), Vector3.One) with
            {
                Selectable = new(new PlayerId(1), ControllableEntityCategory.Unit),
                UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact)
            }).ToArray();
        if (highlights) renderer.ConfigureHighlights(new(new PlayerId(1), Selected: [before[1].Entity]), new TacticalDisplaySettings(), 1);
        Draw(1, before);
        Assert.Equal(0, renderer.MotionInstances);
        RenderInstance[] after = before.Select(instance => instance with
        { Transform = instance.Transform with { Position = instance.Transform.Position + Vector3.UnitX } }).ToArray();
        after[0] = before[0]; // A parked root has no motion.
        after[^1] = after[^1] with { Entity = new(after[^1].Entity.Index, 2) }; // Reused IDs have no past.
        Draw(2, after);
        Assert.Equal(after.Length - 2, renderer.MotionInstances);
        Matrix4x4[] upload = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Matrix4x4>(_graphics.Buffers[^1].LastUpload).ToArray();
        Assert.Equal(2 * (after.Length - 2), upload.Length);
        for (int index = 1; index < after.Length - 1; index++)
        {
            Assert.Equal(after[index].Transform.ToMatrix(), upload[(index - 1) * 2]);
            Assert.Equal(before[index].Transform.ToMatrix(), upload[(index - 1) * 2 + 1]);
        }
        Draw(3, after);
        Assert.Equal(0, renderer.MotionInstances);
        Draw(4, []);
        Draw(5, before);
        Assert.Equal(0, renderer.MotionInstances);

        void Draw(ulong tick, RenderInstance[] instances)
        {
            buffer.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances));
            Assert.True(world.Update(buffer));
            var context = new FakeGraphicsCommandContext();
            renderer.Render(context, camera, world, 1);
            if (highlights && instances.Length > 0) Assert.True(renderer.LastDiagnostics.HighlightInstances > 0);
            renderer.RenderMotion(context, motion);
        }
    }

    [Fact]
    public void HighlightsAreDrawnBetweenTheWorldAndTheUnits()
    {
        _graphics.CaptureUploads = true;
        var camera = new RtsCamera();
        var player = new PlayerId(1);
        RenderInstance wall = Instance(new(1, 1), camera.Target, new Vector3(9));
        RenderInstance own = Unit(2, player), other = Unit(3, player), enemy = Unit(4, new PlayerId(2));
        RenderInstance wreck = Unit(5, player) with
        { UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Wreck) };
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 5, [own, wall, other, enemy, wreck]));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        using var renderer = new SimpleInstanceRenderer(_graphics, unitHighlights: true);

        // Nothing is configured, so that the frame equals one without the feature.
        var context = new FakeGraphicsCommandContext { RecordDraws = true };
        renderer.Render(context, camera, world, 1);
        Assert.Equal(1, context.IndexedDrawCalls);
        Assert.Equal(0, renderer.LastDiagnostics.HighlightInstances);

        renderer.ConfigureHighlights(new(player, Selected: [own.Entity]), new TacticalDisplaySettings(), 1);
        context = new FakeGraphicsCommandContext { RecordDraws = true };
        renderer.Render(context, camera, world, 1);
        // Wall, three silhouettes, eight outline copies, then all units and the wreck.
        Assert.Equal([1, 3, 8, 4], context.InstanceCounts);
        Assert.Equal([GraphicsDepthTest.Visible, GraphicsDepthTest.HiddenReadOnly, GraphicsDepthTest.VisibleReadOnly, GraphicsDepthTest.Visible],
            context.DepthTests);
        Assert.Equal(11, renderer.LastDiagnostics.HighlightInstances);
        Assert.Equal(2, renderer.LastDiagnostics.HighlightDrawCalls);
        Assert.Equal(2, renderer.LastDiagnostics.DrawCalls);
        Assert.Equal(5, renderer.LastDiagnostics.VisibleInstances);
        Assert.Equal(5, renderer.SubmissionMetrics.SubmittedInstances);

        renderer.ConfigureHighlights(new(player, Selected: [own.Entity]),
            new TacticalDisplaySettings { UnitHighlights = UnitHighlightMode.SelectedOnly }, 1);
        context = new FakeGraphicsCommandContext { RecordDraws = true };
        renderer.Render(context, camera, world, 1);
        Assert.Equal([1, 1, 8, 4], context.InstanceCounts);

        renderer.ConfigureHighlights(new(player, Selected: [own.Entity]),
            new TacticalDisplaySettings { UnitHighlights = UnitHighlightMode.Off }, 1);
        context = new FakeGraphicsCommandContext { RecordDraws = true };
        renderer.Render(context, camera, world, 1);
        Assert.Equal([5], context.InstanceCounts);

        RenderInstance Unit(uint index, PlayerId owner) => Instance(new(index, 1), camera.Target + new Vector3(index * 6, 0, 0), new Vector3(4)) with
        {
            Selectable = new(owner, ControllableEntityCategory.Unit),
            UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact)
        };
    }

    private static RenderInstance Instance(
        EntityId entity,
        Vector3 position,
        Vector3 scale) =>
        new(
            entity,
            new RenderTransform(
                position,
                Quaternion.Identity,
                scale),
            new RenderMeshHandle(1),
            RenderMaterialHandle.Default,
            RenderVisibilityMask.World,
            entity.Index);

    private sealed class FakeGraphicsDevice : IGraphicsDevice
    {
        public bool CaptureUploads { get; set; }
        public int FailBufferCreation { get; set; }
        public bool TemporalAntialiasing { get; set; }
        public List<FakeGraphicsBuffer> Buffers { get; } = [];
        public List<FakeGraphicsPipeline> Pipelines { get; } = [];
        public GraphicsDiagnostics Diagnostics =>
            throw new NotSupportedException();

        public IGraphicsPipeline CreateGraphicsPipeline(
            GraphicsPipelineDescription description)
        {
            var pipeline = new FakeGraphicsPipeline(description);
            Pipelines.Add(pipeline);
            return pipeline;
        }

        public IGraphicsBuffer CreateBuffer(
            GraphicsBufferDescription description)
        {
            if (FailBufferCreation == Buffers.Count + 1)
            {
                throw new InvalidOperationException("controlled buffer allocation failure");
            }
            var buffer = new FakeGraphicsBuffer(description) { CaptureUploads = CaptureUploads };
            Buffers.Add(buffer);
            return buffer;
        }

        public void RenderFrame(
            GraphicsColor clearColor,
            Action<IGraphicsCommandContext>? recordCommands = null)
        {
            recordCommands?.Invoke(
                new FakeGraphicsCommandContext());
        }

        public void Resize(int width, int height)
        {
        }

        public void WaitForIdle()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeGraphicsPipeline : IGraphicsPipeline
    {
        public int DisposeCount { get; private set; }
        public FakeGraphicsPipeline(
            GraphicsPipelineDescription description)
        {
            Description = description;
        }

        public GraphicsPipelineDescription Description { get; }

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class FakeGraphicsBuffer : IGraphicsBuffer
    {
        public bool CaptureUploads { get; init; }
        public byte[] LastUpload { get; private set; } = [];
        public int LastWriteBytes { get; private set; }
        public int DisposeCount { get; private set; }
        public FakeGraphicsBuffer(
            GraphicsBufferDescription description)
        {
            Description = description;
        }

        public GraphicsBufferDescription Description { get; }

        public void SetData<T>(
            ReadOnlySpan<T> data,
            int offsetInBytes = 0)
            where T : unmanaged
        {
            LastWriteBytes = data.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            if (CaptureUploads) LastUpload = System.Runtime.InteropServices.MemoryMarshal.AsBytes(data).ToArray();
        }

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    private sealed class FakeGraphicsCommandContext :
        IGraphicsCommandContext
    {
        public int Width => 1600;

        public int Height => 900;

        public int FrameIndex => 0;

        public int IndexedDrawCalls { get; private set; }

        public int LastInstanceCount { get; private set; }

        // Off by default: a growing list would count as renderer allocation.
        public bool RecordDraws { get; init; }

        public List<int> InstanceCounts { get; } = [];

        public List<GraphicsDepthTest> DepthTests { get; } = [];

        public void SetViewport(
            float x,
            float y,
            float width,
            float height)
        {
        }

        public void SetScissor(
            int left,
            int top,
            int right,
            int bottom)
        {
        }

        public void SetPipeline(IGraphicsPipeline pipeline)
        {
            if (RecordDraws) DepthTests.Add(((FakeGraphicsPipeline)pipeline).Description.DepthTest);
        }

        public void SetVertexBuffer(
            IGraphicsBuffer buffer,
            int strideInBytes,
            int offsetInBytes = 0,
            int inputSlot = 0)
        {
        }

        public void SetIndexBuffer(
            IGraphicsBuffer buffer,
            GraphicsIndexFormat format,
            int offsetInBytes = 0)
        {
        }

        public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) { }
        public void SetVertexConstants(
            ReadOnlySpan<float> values)
        {
        }

        public void Draw(
            int vertexCount,
            int startVertex = 0)
        {
        }

        public void DrawIndexed(
            int indexCount,
            int startIndex = 0,
            int baseVertex = 0)
        {
            IndexedDrawCalls++;
        }

        public void DrawIndexedInstanced(
            int indexCount,
            int instanceCount,
            int startIndex = 0,
            int baseVertex = 0,
            int startInstance = 0)
        {
            IndexedDrawCalls++;
            LastInstanceCount =
                instanceCount;
            if (RecordDraws) InstanceCounts.Add(instanceCount);
        }
    }
}
