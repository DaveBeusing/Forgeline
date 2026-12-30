using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.WorldTables;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.RenderSubmission;

[Collection("Native scene output")]
public sealed class WorldTableTests
{
    private const int Width = 640, Height = 360, RowWords = 28;

    [Fact]
    public void TheGraphicsCardWritesTheInstancesOfTheProcessorAndKeepsTheSameTables()
    {
        using var stage = new Stage();
        using var workers = new WorkerTeam(3, "World Table Test");
        using SimpleInstanceRenderer tables = stage.CreateRenderer(fromTables: true, workers), rows = stage.CreateRenderer(fromTables: false);
        var battle = new Battle(1500);
        long sent = 0, whole = 0;
        for (int step = 0; step < 48; step++)
        {
            // Some ticks are shown several times, and some snapshots are never drawn.
            if (step % 3 == 0) battle.Tick();
            if (step % 11 == 10) battle.Tick();
            float alpha = step % 3 / 3f + .2f;
            double seconds = 3 + step * .37;
            stage.Move(step);
            float[][] expected = stage.Draw(rows, battle.World, alpha, seconds), actual = stage.Draw(tables, battle.World, alpha, seconds);
            Assert.True(expected[0].Length > 100 * RowWords && expected[1].Length > 100 * RowWords);
            for (int view = 0; view < expected.Length; view++) AssertSame(expected[view], actual[view], step);
            stage.AssertTables(tables);
            Assert.Equal(battle.World.InstanceCount, tables.Tables.ObjectCount);
            if (step < 6) continue;
            sent += tables.SubmissionMetrics.FrameUploadBytes; whole += rows.SubmissionMetrics.FrameUploadBytes;
        }
        Assert.InRange(sent, 1, whole / 5);
    }

    [Fact]
    public void AStillPictureSendsNothingAndAnotherMatchStartsEmpty()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(fromTables: true);
        var battle = new Battle(3000);
        battle.Tick();
        stage.Draw(renderer, battle.World, .5f, 2);
        Assert.True(renderer.SubmissionMetrics.FrameUploadBytes > 100_000);
        // The wind goes on, but no object has changed.
        for (int picture = 0; picture < 4; picture++)
        {
            stage.Draw(renderer, battle.World, .5f, 2 + picture * .1);
            Assert.Equal(0, renderer.SubmissionMetrics.FrameUploadBytes);
        }
        // Between two ticks everything drives on. Only the list changes, when something enters or leaves the picture.
        for (int picture = 1; picture < 5; picture++)
        {
            int drawn = stage.Draw(renderer, battle.World, .5f + picture * .1f, 3).Sum(static view => view.Length) / RowWords;
            Assert.InRange(renderer.SubmissionMetrics.FrameUploadBytes, 0, drawn * 8);
        }

        var next = new Battle(400, session: 2);
        battle.Continue(next);
        float[][] shown = stage.Draw(renderer, battle.World, 1, 3);
        stage.AssertTables(renderer);
        Assert.Equal(400, renderer.Tables.ObjectCount);
        Assert.Equal(400, renderer.Tables.ObjectRecords.Length);
        using SimpleInstanceRenderer rows = stage.CreateRenderer(fromTables: false);
        AssertSame(stage.Draw(rows, battle.World, 1, 3)[0], shown[0], 0);
    }

    [Fact]
    public void WhatTheSideNoLongerSeesLeavesTheGraphicsMemory()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(fromTables: true);
        var battle = new Battle(600);
        battle.Tick();
        stage.Draw(renderer, battle.World, 1, 1);
        Assert.Contains(stage.ReadTables(renderer).Objects, static item => item.FirstPosition.Y == Battle.HiddenHeight);
        battle.HideMarked();
        battle.Tick();
        stage.Draw(renderer, battle.World, 1, 1);
        (ObjectRecord[] objects, PartRecord[] parts) = stage.ReadTables(renderer);

        Assert.Equal(battle.World.InstanceCount, renderer.Tables.ObjectCount);
        Assert.DoesNotContain(objects, static item => item.FirstPosition.Y == Battle.HiddenHeight || item.SecondPosition.Y == Battle.HiddenHeight);
        // Effects have a place but tell nothing about themselves.
        Assert.Equal(battle.World.CurrentSnapshot!.Instances.Count(static item => !item.VfxFeature.IsSpecified), objects.Count(static item => item.FirstScale != Vector3.Zero));
        Assert.DoesNotContain(parts, static part => part.Object == PartRecord.NoObject && part.Origin.Y == Battle.HiddenHeight);
    }

    [Fact]
    public void TheMotionOfThePictureComesFromTheSameTables()
    {
        using var stage = new Stage(motion: true);
        using SimpleInstanceRenderer tables = stage.CreateRenderer(fromTables: true), rows = stage.CreateRenderer(fromTables: false);
        var battle = new Battle(600);
        int moved = 0;
        for (int step = 0; step < 24; step++)
        {
            if (step % 3 == 0) battle.Tick();
            // One picture without the tables, as for a capture. The next one goes on as if nothing had happened.
            tables.WritesFromTables = step != 13;
            float alpha = step % 3 / 3f + .3f;
            float[][] expected = stage.Draw(rows, battle.World, alpha, null), actual = stage.Draw(tables, battle.World, alpha, null);
            Assert.Equal(rows.MotionInstances, tables.MotionInstances);
            Assert.Equal(expected.Length, actual.Length);
            moved += rows.MotionInstances;
            if (expected.Length < 3) continue;
            Assert.Equal(rows.MotionInstances * 32, expected[2].Length);
            Assert.Equal(expected[2].Length, actual[2].Length);
            for (int i = 0; i < expected[2].Length; i++) Assert.Equal(expected[2][i], actual[2][i], 1e-3f);
        }
        Assert.True(moved > 1000);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReassignedPartRunsStartWithoutMotionHistory(bool evidence, bool debugIdentityOnly)
    {
        using var stage = new Stage(motion: true);
        using SimpleInstanceRenderer tables = stage.CreateRenderer(fromTables: true), rows = stage.CreateRenderer(fromTables: false);
        tables.WritesFromTables = null; // Exercise the real recorded-frame admission rule.
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        RenderInstance instance = new(new(1, 1), new(new(0, 5, 0), Quaternion.Identity, new(8, 6, 9)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 1,
            UnitFeature: new(UnitIds.ScoutVehicle, UnitPresentationDamageState.Intact));
        Draw(1, expectedMotion: 0);
        int place = tables.Tables.PartsOf(0);
        instance = instance with { Transform = instance.Transform with { Position = new(1, 5, 0) } };
        Draw(2, expectedMotion: 1);
        instance = instance with
        {
            Entity = debugIdentityOnly ? instance.Entity : new(1, 2),
            DebugIdentity = debugIdentityOnly ? 2U : 1U,
            Transform = instance.Transform with { Position = new(20, 5, 0) }
        };
        Draw(3, expectedMotion: 0, evidence);
        Assert.Equal(place, tables.Tables.PartsOf(0)); // Prove actual reuse, rather than a fresh allocation.
        instance = instance with { Transform = instance.Transform with { Position = new(21, 5, 0) } };
        Draw(4, expectedMotion: 1);
        instance = instance with { Transform = instance.Transform with { Position = new(22, 5, 0) } };
        Draw(5, expectedMotion: 1);
        Draw(6, expectedMotion: 0);

        void Draw(ulong tick, int expectedMotion, bool recorded = false)
        {
            buffer.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), 1, new[] { instance }));
            Assert.True(world.Update(buffer));
            float[][] expected = stage.Draw(rows, world, 1, null), actual = stage.Draw(tables, world, 1, null, recorded);
            Assert.Equal(!recorded, stage.LastMayUseEarlierFrames);
            Assert.Equal(expectedMotion, rows.MotionInstances);
            Assert.Equal(expectedMotion, tables.MotionInstances);
            AssertSame(expected[0], actual[0], (int)tick);
            if (expectedMotion > 0)
            {
                Assert.Equal(32, actual[2].Length);
                for (int index = 0; index < 32; index++) Assert.Equal(expected[2][index], actual[2][index], 1e-3f);
            }
        }
    }

    [Theory]
    [InlineData(0, GroundCoverDensity.Off)]
    [InlineData(3, GroundCoverDensity.Off)]
    [InlineData(0, GroundCoverDensity.Medium)]
    [InlineData(3, GroundCoverDensity.Medium)]
    public void CropRowsAndPausedWindMatchOnBothPaths(int helpers, GroundCoverDensity density)
    {
        using var stage = new Stage(motion: true);
        using var workers = new WorkerTeam(helpers);
        using SimpleInstanceRenderer tables = stage.CreateRenderer(fromTables: true, workers), rows = stage.CreateRenderer(fromTables: false);
        tables.DecorationSettings = rows.DecorationSettings = new() { GroundCover = new(density) };
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        RenderInstance[] crops = Enumerable.Range(1, 1280).Select(index => new RenderInstance(new((uint)index, 1),
            new(new(index % 32 * .4f, 0, index / 32 * .3f), Quaternion.Identity, new(8, 9, 8)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World)
        {
            WorldFeature = new(WorldVisualId.VegetationGrassClump, WorldPresentationKind.Vegetation, default, false),
            Decoration = new((ulong)index, "mesh.world.vegetation.grass_clump", .5f, 1) { IsCrop = true }
        }).ToArray();
        double[] seconds = [1, 1.5, 1.5, 2];
        for (int frame = 0; frame < seconds.Length; frame++)
        {
            buffer.Publish(new(new SimulationTick((ulong)frame + 1), TimeSpan.FromMilliseconds(50), crops.Length, crops));
            Assert.True(world.Update(buffer));
            float[][] expected = stage.Draw(rows, world, 1, seconds[frame]), actual = stage.Draw(tables, world, 1, seconds[frame]);
            AssertSame(expected[0], actual[0], frame);
            AssertSame(expected[1], actual[1], frame);
            Assert.Equal(rows.MotionInstances, tables.MotionInstances);
            if (frame is 1 or 3)
            {
                Assert.True(tables.MotionInstances > 0);
                Assert.Equal(expected[2].Length, actual[2].Length);
                for (int index = 0; index < expected[2].Length; index++) Assert.Equal(expected[2][index], actual[2][index], 1e-3f);
            }
            else Assert.Equal(0, tables.MotionInstances);
        }
    }

    [Fact]
    public void RemovingEveryObjectErasesActualGpuTablesWithoutDrawing()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(fromTables: true);
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        RenderInstance instance = new(new(1, 1), new(new(0, 5, 0), Quaternion.Identity, new(8)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
        buffer.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, new[] { instance }, sessionId: new(1)));
        Assert.True(world.Update(buffer));
        stage.Draw(renderer, world, 1, null);
        Assert.Contains(stage.ReadTables(renderer).Objects, item => item.FirstScale != Vector3.Zero);
        buffer.Publish(new(new SimulationTick(2), TimeSpan.FromMilliseconds(50), 0, ReadOnlySpan<RenderInstance>.Empty, sessionId: new(1)));
        Assert.True(world.Update(buffer));
        Assert.All(stage.Draw(renderer, world, 1, null), Assert.Empty);
        Assert.True(renderer.SubmissionMetrics.FrameUploadBytes > 0);
        (ObjectRecord[] objects, PartRecord[] parts) = stage.ReadTables(renderer);
        Assert.All(objects, item => Assert.Equal(default, item));
        Assert.All(parts, item => Assert.Equal(default, item));
        Assert.All(stage.Draw(renderer, world, 1, null), Assert.Empty);
        Assert.Equal(0, renderer.SubmissionMetrics.FrameUploadBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e-4f)]
    [InlineData(.02f)]
    [InlineData(1.1f)]
    [InlineData(3.1f)]
    public void TurnsBetweenTicksMatchTheProcessor(float angle)
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(fromTables: true);
        Vector3 axis = Vector3.Normalize(new(.3f, 1, -.2f));
        RenderTransform before = new(new(1, 5, 2), Quaternion.CreateFromAxisAngle(axis, .4f), new(8, 6, 9));
        RenderTransform after = new(new(3, 6, -2), Quaternion.CreateFromAxisAngle(axis, .4f + angle), new(8, 6, 9));
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        for (uint tick = 1; tick <= 2; tick++)
        {
            RenderInstance[] instances = [new(new(1, 1), tick == 1 ? before : after, new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World)];
            buffer.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), 1, instances));
            Assert.True(world.Update(buffer));
        }
        foreach (float alpha in (float[])[0, .1f, .5f, .77f, 1])
        {
            Matrix4x4 expected = RenderTransform.Interpolate(before, after, alpha).ToMatrix();
            float[] row = stage.Draw(renderer, world, alpha, null)[0];
            for (int i = 0; i < 16; i++) Assert.Equal(expected[i / 4, i % 4], row[i], angle > 1 ? 1e-4f : 2e-5f);
        }
    }

    // Colors and numbers are the same bits. Places may differ by rounding: less than a thousandth of a meter.
    private static void AssertSame(float[] expected, float[] actual, int step)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            int word = i % RowWords;
            // Word 26 is the height of the object, which is measured from its place.
            bool same = word < 16 || word == 26 ? MathF.Abs(expected[i] - actual[i]) <= (word >= 12 ? 1e-3f : 1e-4f)
                : BitConverter.SingleToUInt32Bits(expected[i]) == BitConverter.SingleToUInt32Bits(actual[i]);
            Assert.True(same, $"step {step} row {i / RowWords} word {word}: {expected[i]:R} {actual[i]:R}");
        }
    }

    private sealed class Battle
    {
        internal const float HiddenHeight = 13;
        private readonly Random _random = new(601);
        private readonly InstanceListBuilder _builder = new();
        private PresentationSnapshotBuffer _snapshots = new();
        private readonly List<RenderInstance> _instances = [];
        private readonly SimulationSessionId _session;
        private uint _next = 1;
        private ulong _tick;
        internal RenderWorld World { get; private set; } = new();

        internal Battle(int count, ulong session = 1)
        {
            _session = new(session);
            for (int i = 0; i < count; i++) _instances.Add(Create());
            Publish();
        }

        /// <summary>The same renderer world goes on with another match.</summary>
        internal void Continue(Battle next) { next.World = World; next._snapshots = new(); next.Publish(); }

        internal void HideMarked() => _instances.RemoveAll(static item => item.Transform.Position.Y == HiddenHeight);

        internal void Tick()
        {
            for (int i = _instances.Count - 1; i >= 0; i--)
            {
                RenderInstance item = _instances[i];
                if (_random.Next(100) == 0) { _instances.RemoveAt(i); continue; }
                // Units drive for a while and stop again. All others stand still.
                if (!item.UnitFeature.IsSpecified || (item.Entity.Index + _tick / 4) % 3 != 0) continue;
                _instances[i] = item with
                {
                    Transform = item.Transform with
                    {
                        Position = item.Transform.Position + new Vector3(Next(-2, 2), 0, Next(-2, 2)),
                        Rotation = Quaternion.Normalize(item.Transform.Rotation * Quaternion.CreateFromYawPitchRoll(Next(-.5f, .5f), Next(-.05f, .05f), 0))
                    }
                };
            }
            for (int i = _random.Next(20); i > 0; i--) _instances.Add(Create());
            Publish();
        }

        private float Next(float from, float to) => from + _random.NextSingle() * (to - from);

        private RenderInstance Create()
        {
            uint number = _next++;
            bool marked = number % 40 == 0;
            var instance = new RenderInstance(new(number, 1), new(new(Next(-150, 150), marked ? HiddenHeight : Next(0, 6), Next(-150, 150)),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, Next(0, 6)), new(Next(2, 7), Next(2, 9), Next(2, 7))), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
            return (number % 5) switch
            {
                0 or 1 => instance with { UnitFeature = new(UnitIds.ScoutVehicle, UnitPresentationDamageState.Intact) },
                2 => instance with { WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false) },
                3 => instance with { InfrastructureFeature = new(InfrastructurePresentationKind.RoadBridge, InfrastructurePresentationState.Operational) },
                _ => number % 2 == 0 ? instance with { VfxFeature = new(VfxEffectKind.PersistentDust) } : instance
            };
        }

        private void Publish()
        {
            _tick++;
            _builder.Begin(_tick * .05);
            foreach (RenderInstance instance in _instances) _builder.Add(instance);
            _builder.EndSection();
            (RenderInstanceList instances, InstanceChanges changes) = _builder.Finish();
            _snapshots.Publish(new(new SimulationTick(_tick), TimeSpan.FromMilliseconds(50), instances.Length, instances, sessionId: _session) { Changes = changes });
            Assert.True(World.Update(_snapshots));
        }
    }

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly ForgeLine.Platform.IWindow _window;
        private readonly IGraphicsDevice _graphics;
        private readonly RtsCamera _camera = new(new() { InitialDistance = 150 });
        internal bool LastMayUseEarlierFrames { get; private set; }

        internal Stage(bool motion = false)
        {
            _window = _platform.CreateWindow(new("FORGELINE World Table Test", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            _graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
            if (!motion) return;
            _graphics.ConfigureSceneOutput(new(true, 1, false));
            _graphics.ConfigureParticleDepth(true);
            _graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        }

        internal SimpleInstanceRenderer CreateRenderer(bool fromTables, WorkerTeam? workers = null) => new(_graphics, workers: workers) { WritesFromTables = fromTables, SelectsOnCard = false, BlendsLevels = false };

        internal void Move(int step)
        {
            RtsCameraState state = _camera.CaptureState();
            _camera.ApplyState(state with { Target = new(step % 7, 0, step % 5), Distance = 150 + step % 9 * 10 });
        }

        /// <summary>Returns the instances that the main view, the shadow view and the motion have drawn from.</summary>
        internal float[][] Draw(SimpleInstanceRenderer renderer, RenderWorld world, float alpha, double? seconds, bool evidence = false)
        {
            GraphicsShadowCascades shadows = DirectionalShadowProjection.Create(_camera, Width, Height, SceneLightingSettings.Default, _graphics.DirectionalShadows);
            GraphicsDirectionalShadowFrame shadow = shadows[0];
            var copies = new List<(IGraphicsBuffer? Buffer, int Bytes)>();
            renderer.Prepare(_camera, world, new(Width, Height, alpha, shadow, 1024, seconds));
            void Record(IGraphicsCommandContext context)
            {
                LastMayUseEarlierFrames = context.MayUseEarlierFrames;
                context.BeginPass(GraphicsFramePass.World);
                if (_graphics.TemporalAntialiasing) context.SetTemporalView(CreateTemporalView());
                context.BeginDirectionalShadowPass(shadow);
                var watched = new Watch(context);
                renderer.RenderShadow(watched, _camera, world, alpha, shadow, 1024, 256, seconds);
                context.EndDirectionalShadowPass();
                Keep(context, watched);
                watched = new Watch(context);
                renderer.Render(watched, _camera, world, alpha, seconds);
                Keep(context, watched);
                if (_graphics.TemporalAntialiasing)
                {
                    GraphicsMotionCamera? camera = context.BeginMotionPass();
                    watched = new Watch(context);
                    if (camera is { } motion) renderer.RenderMotion(watched, motion); else renderer.SkipMotion();
                    if (watched.Bytes > 0) Keep(context, watched);
                    if (camera is not null) context.EndMotionPass();
                }
                if (_graphics.ParticleDepthEnabled) { context.BeginParticlePass(); context.EndParticlePass(); }
                context.BeginPass(GraphicsFramePass.Overlay);
            }
            if (evidence) _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Record);
            else _graphics.RenderFrame(GraphicsColor.ForgeLineClear, Record);
            renderer.Submit(); renderer.Retire();
            _graphics.WaitForIdle();
            float[][] rows = [Read<float>(copies[1]), Read<float>(copies[0]), .. copies.Skip(2).Select(Read<float>)];
            foreach ((IGraphicsBuffer? buffer, _) in copies) buffer?.Dispose();
            return rows;

            void Keep(IGraphicsCommandContext context, Watch watched)
            {
                if (watched.Bytes == 0) { copies.Add((null, 0)); return; }
                IGraphicsBuffer copy = _graphics.CreateBuffer(new((ulong)watched.Bytes, GraphicsBufferMemory.Readback));
                context.CopyBuffer(watched.Rows!, copy, watched.Bytes);
                copies.Add((copy, watched.Bytes));
            }
        }

        private GraphicsTemporalView CreateTemporalView()
        {
            CameraMatrices matrices = _camera.GetMatrices(Width, Height);
            return new(matrices.ViewProjection, new(-matrices.Projection.M33, matrices.Projection.M43), _camera.Position, _camera.Distance, 1);
        }

        internal (ObjectRecord[] Objects, PartRecord[] Parts) ReadTables(SimpleInstanceRenderer renderer)
        {
            WorldObjectTables tables = renderer.Tables;
            int objects = tables.ObjectRecords.Length * ObjectRecord.Bytes, parts = tables.PartRecords.Length * PartRecord.Bytes;
            using IGraphicsBuffer first = _graphics.CreateBuffer(new((ulong)objects, GraphicsBufferMemory.Readback)), second = _graphics.CreateBuffer(new((ulong)parts, GraphicsBufferMemory.Readback));
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.CopyBuffer(tables.Objects, first, objects);
                context.CopyBuffer(tables.Parts, second, parts);
            });
            _graphics.WaitForIdle();
            return (Read<ObjectRecord>((first, objects)), Read<PartRecord>((second, parts)));
        }

        internal void AssertTables(SimpleInstanceRenderer renderer)
        {
            (ObjectRecord[] objects, PartRecord[] parts) = ReadTables(renderer);
            Assert.True(MemoryMarshal.AsBytes(renderer.Tables.ObjectRecords).SequenceEqual(MemoryMarshal.AsBytes(objects.AsSpan())));
            Assert.True(MemoryMarshal.AsBytes(renderer.Tables.PartRecords).SequenceEqual(MemoryMarshal.AsBytes(parts.AsSpan())));
        }

        private static T[] Read<T>((IGraphicsBuffer? Buffer, int Bytes) copy) where T : unmanaged
        {
            if (copy.Bytes == 0) return [];
            var data = new T[copy.Bytes / Marshal.SizeOf<T>()];
            copy.Buffer!.GetData<T>(data);
            return data;
        }

        public void Dispose() { _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }

    /// <summary>Passes every call on and remembers which instances were drawn.</summary>
    private sealed class Watch(IGraphicsCommandContext inner) : IGraphicsCommandContext
    {
        private int _offset, _stride;
        internal IGraphicsBuffer? Rows { get; private set; }
        internal int Bytes { get; private set; }
        public int Width => inner.Width;
        public int Height => inner.Height;
        public int FrameIndex => inner.FrameIndex;
        public bool MayUseEarlierFrames => inner.MayUseEarlierFrames;
        public void SetViewport(float x, float y, float width, float height) => inner.SetViewport(x, y, width, height);
        public void SetScissor(int left, int top, int right, int bottom) => inner.SetScissor(left, top, right, bottom);
        public void SetPipeline(IGraphicsPipeline pipeline) => inner.SetPipeline(pipeline);
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) => inner.SetIndexBuffer(buffer, format, offsetInBytes);
        public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) => inner.SetVertexShaderBuffer(buffer, offsetInBytes);
        public void SetVertexConstants(ReadOnlySpan<float> values) => inner.SetVertexConstants(values);
        public void Draw(int vertexCount, int startVertex = 0) => inner.Draw(vertexCount, startVertex);
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) => inner.DrawIndexed(indexCount, startIndex, baseVertex);
        public void SetComputePipeline(IGraphicsComputePipeline pipeline) => inner.SetComputePipeline(pipeline);
        public void SetComputeConstants(ReadOnlySpan<uint> values) => inner.SetComputeConstants(values);
        public void SetComputeBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) => inner.SetComputeBuffer(slot, buffer, offsetInBytes);
        public void SetComputeWritableBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) => inner.SetComputeWritableBuffer(slot, buffer, offsetInBytes);
        public void Dispatch(int groupsX, int groupsY = 1, int groupsZ = 1) => inner.Dispatch(groupsX, groupsY, groupsZ);
        public void CopyBuffer(IGraphicsBuffer source, IGraphicsBuffer target, int sizeInBytes, int sourceOffsetInBytes = 0, int targetOffsetInBytes = 0) =>
            inner.CopyBuffer(source, target, sizeInBytes, sourceOffsetInBytes, targetOffsetInBytes);

        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0)
        {
            if (inputSlot == 1) { Rows = buffer; _offset = offsetInBytes; _stride = strideInBytes; }
            inner.SetVertexBuffer(buffer, strideInBytes, offsetInBytes, inputSlot);
        }

        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0)
        {
            Bytes = Math.Max(Bytes, _offset + instanceCount * _stride);
            inner.DrawIndexedInstanced(indexCount, instanceCount, startIndex, baseVertex, startInstance);
        }
    }
}
