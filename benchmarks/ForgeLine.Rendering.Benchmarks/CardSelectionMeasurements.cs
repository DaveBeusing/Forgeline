using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>
/// What objects cost the render thread in a growing world, if the graphics card chooses them and if the processor does.
/// The camera always sees the same battle, everything else lies around it. A tick begins with every third frame.
/// </summary>
internal static class CardSelectionMeasurements
{
    private const int Units = 1000, FramesPerTick = 3;
    private const float MetersPerObject = 12;

    internal static void Run(string outputPath, int frames = 600)
    {
        var runs = new List<object>();
        foreach (int objects in new[] { 1_000, 5_000, 10_000, 50_000, 100_000 })
            foreach (bool card in new[] { false, true })
                runs.Add(Measure(objects, card, frames));
        File.WriteAllText(outputPath, JsonSerializer.Serialize(new { schemaVersion = 1, processors = Environment.ProcessorCount, unit = "ms", units = Units, framesPerTick = FramesPerTick, runs }));
    }

    private static object Measure(int objects, bool card, int frames)
    {
        using var graphics = new ComputeDevice { DirectionalShadows = new(DirectionalShadowQuality.High) };
        using var renderer = new SimpleInstanceRenderer(graphics, PresentationBenchmarks.LoadRuntimeAssets()) { SelectsOnCard = card, WritesFromTables = true };
        var battle = new Battle(objects);
        var camera = new RtsCamera(new() { InitialDistance = 260 });
        GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows);
        var context = new ComputeContext();
        var milliseconds = new double[frames];
        long allocated = 0;
        for (int frame = -150; frame < frames; frame++)
        {
            // As in the game, another thread prepares the snapshot.
            if (frame % FramesPerTick == 0) Task.Run(battle.Tick).GetAwaiter().GetResult();
            float alpha = (float)(((frame % FramesPerTick) + FramesPerTick) % FramesPerTick) / FramesPerTick;
            double seconds = (frame + 200) / 60d;
            long before = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp();
            battle.Show();
            renderer.Prepare(camera, battle.World, new(context.Width, context.Height, alpha, shadow, 8192, seconds));
            for (int i = 0; i < shadow.Count; i++) renderer.RenderShadow(context, camera, battle.World, alpha, shadow[i], 8192, 256, seconds);
            renderer.Render(context, camera, battle.World, alpha, seconds);
            renderer.Submit(); renderer.Retire();
            graphics.PresentedFrameCount++;
            if (frame < 0) continue;
            milliseconds[frame] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Array.Sort(milliseconds);
        double Percentile(double share) => Math.Round(milliseconds[(int)Math.Ceiling(share * frames) - 1], 4);
        return new
        {
            objects, chosenBy = card ? "graphics card" : "processor", p50 = Percentile(.5), p95 = Percentile(.95), p99 = Percentile(.99),
            allocatedBytesPerFrame = allocated / frames, uploadedBytesPerFrame = renderer.SubmissionMetrics.FrameUploadBytes, partsFromProcessor = renderer.WorkMetrics.UploadedParts
        };
    }

    private sealed class Battle
    {
        private readonly InstanceListBuilder _builder = new();
        private readonly PresentationSnapshotBuffer _snapshots = new();
        private readonly RenderInstance[] _instances;
        private ulong _tick;
        internal RenderWorld World { get; } = new();

        internal Battle(int count)
        {
            var random = new Random(602);
            UnitId[] units = [UnitIds.MainBattleTank, UnitIds.ScoutVehicle, UnitIds.CargoTruck, UnitIds.RifleSquad];
            float half = MathF.Sqrt(count) * MetersPerObject / 2, front = MathF.Min(half, MathF.Sqrt(Units) * MetersPerObject / 2);
            _instances = new RenderInstance[count];
            for (int i = 0; i < count; i++)
            {
                bool unit = i < Units / 2 || i < Units && count > Units;
                float reach = unit ? front : half;
                var root = new RenderInstance(new EntityId((uint)i + 1, 1), new(new(Next(reach), 0, Next(reach)), Quaternion.CreateFromAxisAngle(Vector3.UnitY, Next(3)),
                    unit ? new(4, 3, 7) : new(5, 6, 5)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
                _instances[i] = unit ? root with { UnitFeature = new(units[i % units.Length], UnitPresentationDamageState.Intact, .3f), Selectable = new(new PlayerId(1 + (ulong)i % 2), ControllableEntityCategory.Unit) }
                    : (i % 10) switch
                    {
                        0 => root with { BuildingFeature = new(BuildingIds.PowerPlant, BuildingPresentationState.Operational) },
                        1 or 2 => root with { WorldFeature = new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false) },
                        3 => root with { InfrastructureFeature = new(InfrastructurePresentationKind.RoadSegment, InfrastructurePresentationState.Operational) },
                        _ => root with { WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false) }
                    };
            }
            Tick(); Show();

            float Next(float reach) => (random.NextSingle() * 2 - 1) * reach;
        }

        internal void Tick()
        {
            _tick++;
            _builder.Begin(_tick * .05);
            for (int i = 0; i < _instances.Length; i++)
            {
                if (_instances[i].UnitFeature.IsSpecified && i % 2 == 0)
                    _instances[i] = _instances[i] with
                    {
                        Transform = _instances[i].Transform with { Position = _instances[i].Transform.Position + new Vector3(MathF.Sin(_tick * .02f), 0, MathF.Cos(_tick * .02f)) * .3f },
                        MechanicalPose = new(true, _tick * .3, 1.6, 1.6, 1.55, .15f, 0)
                    };
                _builder.Add(_instances[i]);
            }
            _builder.EndSection();
            (RenderInstanceList instances, InstanceChanges changes) = _builder.Finish();
            _snapshots.Publish(new(new SimulationTick(_tick), TimeSpan.FromMilliseconds(50), instances.Length, instances) { Changes = changes });
        }

        internal void Show() => World.Update(_snapshots);
    }

    /// <summary>Accepts everything and does nothing, so that only the work of the processor is left.</summary>
    private sealed class ComputeDevice : IGraphicsDevice
    {
        private readonly PresentationBenchmarks.NullGraphicsDevice _inner = new();
        public GraphicsDirectionalShadowSettings DirectionalShadows { get; init; }
        public bool SupportsCompute => true;
        public bool MayUseEarlierFrames => true;
        public ulong PresentedFrameCount { get; set; }
        public GraphicsDiagnostics Diagnostics => throw new NotSupportedException();
        public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description) => _inner.CreateGraphicsPipeline(description);
        public IGraphicsComputePipeline CreateComputePipeline(GraphicsComputePipelineDescription description) => new ComputePipeline(description);
        public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description) => new HostBuffer(description);
        public IGraphicsTexture CreateTexture(GraphicsTextureData texture) => _inner.CreateTexture(texture);
        public IGraphicsMaterial CreateMaterial(GraphicsMaterialDescription description) => ((IGraphicsDevice)_inner).CreateMaterial(description);
        public void RenderFrame(GraphicsColor clearColor, Action<IGraphicsCommandContext>? recordCommands = null) => throw new NotSupportedException();
        public void Resize(int width, int height) { }
        public void WaitForIdle() { }
        public void Dispose() => _inner.Dispose();
    }

    private sealed class ComputePipeline(GraphicsComputePipelineDescription description) : IGraphicsComputePipeline
    {
        public GraphicsComputePipelineDescription Description => description;
        public void Dispose() { }
    }

    private sealed class HostBuffer(GraphicsBufferDescription description) : IGraphicsBuffer
    {
        private readonly byte[]? _memory = description.Memory == GraphicsBufferMemory.Upload ? new byte[description.SizeInBytes] : null;
        public GraphicsBufferDescription Description => description;
        public Memory<byte> MapForWriting(int sizeInBytes) => _memory.AsMemory(0, _memory is null ? 0 : sizeInBytes);
        public void SetData<T>(ReadOnlySpan<T> data, int offsetInBytes = 0) where T : unmanaged { }
        public void GetData<T>(Span<T> destination, int offsetInBytes = 0) where T : unmanaged => destination.Clear();
        public void Dispose() { }
    }

    private sealed class ComputeContext : IGraphicsCommandContext
    {
        public int Width => 1920;
        public int Height => 1080;
        public int FrameIndex => 0;
        public bool MayUseEarlierFrames => true;
        public void SetViewport(float x, float y, float width, float height) { }
        public void SetScissor(int left, int top, int right, int bottom) { }
        public void SetPipeline(IGraphicsPipeline pipeline) { }
        public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0) { }
        public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) { }
        public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) { }
        public void SetVertexConstants(ReadOnlySpan<float> values) { }
        public void Draw(int vertexCount, int startVertex = 0) { }
        public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) { }
        public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0) { }
        public void DrawIndexedIndirect(IGraphicsBuffer arguments, int maximumDraws = 1, int offsetInBytes = 0, IGraphicsBuffer? count = null, int countOffsetInBytes = 0) { }
        public void SetComputePipeline(IGraphicsComputePipeline pipeline) { }
        public void SetComputeConstants(ReadOnlySpan<uint> values) { }
        public void SetComputeBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) { }
        public void SetComputeWritableBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) { }
        public void Dispatch(int groupsX, int groupsY = 1, int groupsZ = 1) { }
        public void ClearBuffer(IGraphicsBuffer buffer, uint value = 0) { }
        public void CopyBuffer(IGraphicsBuffer source, IGraphicsBuffer target, int sizeInBytes, int sourceOffsetInBytes = 0, int targetOffsetInBytes = 0) { }
    }
}
