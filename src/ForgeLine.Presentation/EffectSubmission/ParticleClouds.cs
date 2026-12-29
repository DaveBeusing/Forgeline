using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>Lets the graphics card create the particles of a picture from the batches of the visible effects.</summary>
internal sealed class ParticleClouds : IDisposable
{
    private const int GroupSize = 64, SmallestRoom = 16_384, ConstantCount = 9;
    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsComputePipeline? _pipeline;
    private readonly UploadArena _uploads;
    private readonly ParticleHeights? _ground;
    private readonly int _capacity;
    private IGraphicsBuffer? _heights, _particles;

    internal ParticleClouds(IGraphicsDevice graphics, int capacity, ParticleHeights? ground)
    {
        (_graphics, _capacity, _ground) = (graphics, capacity, ground);
        _uploads = new(graphics);
        if (!graphics.SupportsCompute) return;
        try
        {
            _pipeline = CreatePipeline(graphics);
            if (ground is null) return;
            ReadOnlySpan<byte> heights = MemoryMarshal.AsBytes(ground.Content);
            _heights = graphics.CreateInitializedStaticBuffer(new((ulong)heights.Length, StaticGraphicsBufferUsage.Vertex), heights);
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Tests decide with it who creates the particles. Otherwise only captures leave it to the processor.</summary>
    internal bool? OnCard { get; set; }
    internal long BufferBytes => _uploads.RetainedBytes + (long)(_heights?.Description.SizeInBytes ?? 0) + (long)(_particles?.Description.SizeInBytes ?? 0);
    internal IGraphicsBuffer? Particles => _particles;

    internal static IGraphicsComputePipeline CreatePipeline(IGraphicsPipelineFactory graphics) => graphics.CreateComputePipeline(new(
        GraphicsShaders.Default.Compile(PresentationShaders.Text("ParticleClouds.cs.hlsl"), GraphicsShaderStage.Compute, "CSMain", "ParticleClouds.cs.hlsl"))
    { ConstantCount = ConstantCount, BufferCount = 2, WritableBufferCount = 1 });

    /// <summary>Returns the particles for the drawing that follows. Buffers and pipelines have to be set again afterwards.</summary>
    internal GraphicsParticleCloud Create(IGraphicsCommandContext context, ParticleEffectSubmission effects)
    {
        int count = effects.ParticleCount;
        if (count == 0) return default;
        if (_pipeline is null || !(OnCard ?? context.MayUseEarlierFrames))
        {
            _uploads.Begin(context.FrameIndex);
            ReadOnlySpan<GraphicsParticle> particles = effects.Particles;
            if (particles.IsEmpty) return default;
            (IGraphicsBuffer complete, int place) = _uploads.Write(particles);
            return new(complete, place, particles.Length);
        }
        return Create(context, effects.Batches, count) with { SmokeStart = effects.SmokeStart, SmokeCount = effects.SmokeCount };
    }

    internal GraphicsParticleCloud Create(IGraphicsCommandContext context, ReadOnlySpan<ParticleBatch> described, int count)
    {
        ulong needed = (ulong)count * GraphicsParticle.SizeInBytes;
        if (_particles is null || _particles.Description.SizeInBytes < needed)
        {
            _particles?.Dispose();
            _particles = null;
            int room = Math.Min(_capacity, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(count, SmallestRoom)));
            _particles = _graphics.CreateBuffer(new((ulong)room * GraphicsParticle.SizeInBytes) { Writable = true });
        }
        _uploads.Begin(context.FrameIndex);
        (IGraphicsBuffer batches, int offset) = _uploads.Write(described);
        context.SetComputePipeline(_pipeline!);
        context.SetComputeConstants([(uint)described.Length, (uint)count, (uint)(_ground?.PointsX ?? 0), (uint)(_ground?.PointsZ ?? 0),
            Bits(_ground?.Origin.X ?? 0), Bits(_ground?.Origin.Y ?? 0), Bits(_ground?.CellMeters ?? 1), Bits(_ground?.Lowest ?? 0), Bits(_ground?.Step ?? 0)]);
        context.SetComputeBuffer(0, batches, offset);
        context.SetComputeBuffer(1, _heights ?? batches);
        context.SetComputeWritableBuffer(0, _particles);
        context.Dispatch((count + GroupSize - 1) / GroupSize);
        return new(_particles, 0, count);
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    public void Dispose()
    {
        _particles?.Dispose();
        _heights?.Dispose();
        _uploads.Dispose();
        _pipeline?.Dispose();
    }
}
