using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

// Draws the objects that moved since the last picture once more and writes how far they went. Everything else only
// moves with the camera, which the graphics device works out by itself.
public sealed partial class SimpleInstanceRenderer
{
    private const int MotionStride = 128;
    private readonly IGraphicsPipeline? _motionPipeline;
    private readonly Dictionary<int, FrameInstanceBuffer> _motionBuffers = [];
    // Where every moving piece was drawn last, and where it is now.
    private Dictionary<MotionKey, Matrix4x4> _earlierMotion = [], _currentMotion = [];
    private readonly List<MotionInstance> _motionInstances = [];
    private readonly List<(InstanceBatch Batch, int First, int Count)> _motionDraws = [];
    private double? _motionSeconds;

    /// <summary>Pieces that the last call of <see cref="RenderMotion"/> drew.</summary>
    public int MotionInstances { get; private set; }

    /// <summary>Call after <see cref="Render"/> of the same frame, between the calls that begin and end the motion pass.</summary>
    public void RenderMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(context);
        CollectMotion();
        if (_motionInstances.Count > 0) DrawMotion(context, camera);
        KeepMotion();
        _decorations?.RenderMotion(context, camera);
    }

    /// <summary>Remembers the positions of this frame when there is nothing to compare them with.</summary>
    public void SkipMotion() { CollectMotion(); KeepMotion(); _decorations?.SkipMotion(); }

    private void CollectMotion()
    {
        _motionInstances.Clear(); _motionDraws.Clear();
        MotionInstances = 0;
        ListMotionParts();
        for (int index = 0; index < _activeBatchCount; index++)
        {
            InstanceBatch batch = _batches[index];
            if (batch.Kind is not (InstanceBatchKind.World or InstanceBatchKind.Foreground)) continue;
            int first = _motionInstances.Count;
            foreach (PartAddress address in batch.MotionParts.Items)
            {
                SelectionBlock block = _blocks[address.Block];
                MovingPart moving = block.Moving[block.Parts[address.Index].Moving];
                Matrix4x4 world = block.Data[address.Index].World;
                if (!moving.Swaying) _currentMotion[moving.Key] = world;
                Matrix4x4 earlier = moving.Earlier;
                if (!moving.Swaying && !_earlierMotion.TryGetValue(moving.Key, out earlier) || earlier == world) continue;
                _motionInstances.Add(new(world, earlier));
            }
            if (_motionInstances.Count > first) _motionDraws.Add((batch, first, _motionInstances.Count - first));
        }
    }

    // Planned ranges are not listed in Batch.Parts. Reconstruct only the moving addresses after the worker join,
    // keeping the ordinary upload path unchanged. Posed meshes already have an explicit, render-owned batch.
    private void ListMotionParts()
    {
        for (int index = 0; index < _activeBatchCount; index++) _batches[index].MotionParts.Clear();
        ReadOnlySpan<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        for (int blockIndex = 0; blockIndex < _activeBlocks; blockIndex++)
        {
            SelectionBlock block = _blocks[blockIndex];
            if (block.Moving.Count == 0) continue;
            ReadOnlySpan<SelectedPart> parts = block.Parts.Items;
            for (int index = 0; index < parts.Length; index++)
            {
                ref readonly SelectedPart part = ref parts[index];
                if (part.Moving < 0 || part.SkinDetail >= 0 || (part.Views & 1 << _gatherView) == 0) continue;
                ref readonly PartGroup group = ref groups[block.Groups[part.Group].Group];
                InstanceBatch? batch = _gatherForeground && part.Foreground && !block.IsDecal(part.Group) ? group.ForegroundBatch : group.Batch;
                if (batch is { Planned: > 0 }) batch.MotionParts.Add(new(blockIndex, index, part.Root));
            }
        }
        for (int index = 0; index < _activeBatchCount; index++)
            foreach (PartAddress address in _batches[index].Parts.Items)
                if (_blocks[address.Block].Parts[address.Index].Moving >= 0) _batches[index].MotionParts.Add(address);
    }

    private void DrawMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera)
    {
        if (_motionPipeline is null) throw new NotSupportedException("Motion was not configured at construction.");
        MotionInstances = _motionInstances.Count;
        IGraphicsBuffer buffer = GetMotionBuffer(context.FrameIndex, _motionInstances.Count);
        buffer.SetData<MotionInstance>(CollectionsMarshal.AsSpan(_motionInstances));
        Span<float> constants = stackalloc float[InstanceMotionPipeline.RootConstantCount];
        WriteMatrix(camera.ViewProjection, constants);
        WriteMatrix(camera.EarlierViewProjection, constants[16..]);
        context.SetPipeline(_motionPipeline);
        context.SetVertexConstants(constants);
        foreach ((InstanceBatch batch, int first, int count) in _motionDraws)
        {
            context.SetVertexBuffer(batch.UsesRuntimeMesh ? batch.RuntimeMesh.VertexBuffer : _vertexBuffer,
                batch.UsesRuntimeMesh ? batch.RuntimeMesh.VertexStride : FallbackVertexStride);
            context.SetIndexBuffer(batch.UsesRuntimeMesh ? batch.RuntimeMesh.IndexBuffer : _indexBuffer,
                batch.UsesRuntimeMesh ? GraphicsIndexFormat.ThirtyTwoBit : GraphicsIndexFormat.SixteenBit);
            context.SetVertexBuffer(buffer, MotionStride, checked(first * MotionStride), inputSlot: 1);
            context.DrawIndexedInstanced(batch.UsesRuntimeMesh ? batch.RuntimeMesh.IndexCount : 36, count,
                startIndex: batch.UsesRuntimeMesh ? batch.RuntimeMesh.FirstIndex : 0);
        }
    }

    private void KeepMotion()
    {
        (_earlierMotion, _currentMotion) = (_currentMotion, _earlierMotion);
        _currentMotion.Clear();
        _motionSeconds = _selectionInput.PresentationSeconds;
    }

    private IGraphicsBuffer GetMotionBuffer(int slot, int count)
    {
        if (!_motionBuffers.TryGetValue(slot, out FrameInstanceBuffer? entry)) _motionBuffers.Add(slot, entry = new());
        if (entry.Buffer is { } buffer && entry.Capacity >= count) return buffer;
        int capacity = Math.Max(entry.Capacity, MinimumInstanceCapacity);
        while (capacity < count) capacity = checked(capacity * 2);
        IGraphicsBuffer replacement = _graphics.CreateBuffer(new(checked((ulong)capacity * MotionStride), GraphicsBufferMemory.Upload));
        entry.Buffer?.Dispose();
        entry.Buffer = replacement; entry.Capacity = capacity;
        return replacement;
    }

    private void ReleaseMotion()
    {
        foreach (FrameInstanceBuffer entry in _motionBuffers.Values) entry.Buffer?.Dispose();
        _motionBuffers.Clear();
        _motionPipeline?.Dispose();
    }

    // A change of the detail level brings other meshes, and those start without a past. The order tells equal wheels apart.
    private readonly record struct MotionKey(EntityId Entity, uint Identity, AssetId Mesh, int Part, int Order);
    private readonly record struct MovingPart(MotionKey Key, bool Swaying, Matrix4x4 Earlier);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct MotionInstance(Matrix4x4 World, Matrix4x4 Earlier);
}
