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
    // Where every moving piece was drawn last. A piece keeps its number as long as its object looks the same.
    private ShownPart[] _shownParts = [];
    private long _motionPicture = 1;
    private readonly List<(InstanceBatch Batch, MotionInstance Instance, uint Place)> _motionFound = [];
    private readonly List<MotionInstance> _motionInstances = [];
    private readonly List<uint> _motionPlaces = [];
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
        if (_motionInstances.Count > 0 || _cardPlacesKept) DrawMotion(context, camera);
        KeepMotion();
        _decorations?.RenderMotion(context, camera);
    }

    /// <summary>Remembers the positions of this frame when there is nothing to compare them with.</summary>
    public void SkipMotion() { CollectMotion(); KeepMotion(); _decorations?.SkipMotion(); }

    private void CollectMotion()
    {
        _motionInstances.Clear(); _motionDraws.Clear(); _motionFound.Clear();
        MotionInstances = 0;
        int main = -1;
        for (int view = 0; view < _viewCount; view++) if (_views[view].IsMain) { main = view; break; }
        if (main < 0 || _motionPipeline is null) return;
        if (_shownParts.Length < _tables.PartCapacity) Array.Resize(ref _shownParts, _tables.PartCapacity);
        for (int index = 0; index < _activeBatchCount; index++) _batches[index].MotionCount = 0;

        // Most batches know only how many parts each block brings, so the blocks are asked for the parts.
        Span<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            if (block.Moving.Count == 0) continue;
            ReadOnlySpan<BlockGroup> members = CollectionsMarshal.AsSpan(block.Groups);
            ReadOnlySpan<SelectedPart> parts = block.Parts.Items;
            for (int index = 0; index < parts.Length; index++)
            {
                ref readonly SelectedPart part = ref parts[index];
                if (part.Moving < 0 || part.SkinDetail >= 0 || (part.Views & 1 << main) == 0) continue;
                ref PartGroup group = ref groups[members[part.Group].Group];
                AddMotion(part.Foreground && group.ForegroundBatch is { } foreground && !block.IsDecal(part.Group) ? foreground : group.Batch, block, index);
            }
        }
        // Posed soldiers are named one by one.
        for (int index = 0; index < _activeBatchCount; index++)
            foreach (PartAddress part in _batches[index].Parts.Items)
                if (PartAt(part).Moving >= 0) AddMotion(_batches[index], _blocks[part.Block], part.Index);

        // Pieces of one batch stand together, in the order in which they were found.
        CollectionsMarshal.SetCount(_motionInstances, _motionFound.Count);
        CollectionsMarshal.SetCount(_motionPlaces, _motionFound.Count);
        Span<MotionInstance> sorted = CollectionsMarshal.AsSpan(_motionInstances);
        Span<uint> places = CollectionsMarshal.AsSpan(_motionPlaces);
        int first = 0;
        for (int index = 0; index < _activeBatchCount; index++)
        {
            InstanceBatch batch = _batches[index];
            if (batch.MotionCount == 0) continue;
            _motionDraws.Add((batch, first, batch.MotionCount));
            batch.NextTarget = first; first += batch.MotionCount;
        }
        foreach ((InstanceBatch batch, MotionInstance instance, uint place) in _motionFound)
        {
            places[batch.NextTarget] = place;
            sorted[batch.NextTarget++] = instance;
        }
    }

    /// <summary>The graphics card still knows where this picture and the one before have drawn the parts.</summary>
    private bool UsesKeptPlaces => _placesKept && _earlierPlacesKept;

    private void AddMotion(InstanceBatch? batch, SelectionBlock block, int index)
    {
        if (batch?.Kind is not (InstanceBatchKind.World or InstanceBatchKind.Foreground)) return;
        MovingPart moving = block.Moving[block.Parts[index].Moving];
        Matrix4x4 world = block.Data[index].World;
        int place = block.Places[index];
        ref ShownPart shown = ref _shownParts[place];
        // A change of the detail level brings other meshes, and those start without a past.
        bool known = shown.Picture == _motionPicture - 1 && shown.Mesh == moving.Mesh && shown.Part == moving.Part;
        Matrix4x4 earlier = shown.World;
        shown = new() { Picture = _motionPicture, Mesh = moving.Mesh, Part = moving.Part, World = world };
        if (moving.Swaying && !UsesKeptPlaces)
        {
            // The wind of the last picture is known even if this plant was not in it.
            known = true; earlier = moving.Earlier;
        }
        if (!known || earlier == world) return;
        _motionFound.Add((batch, new(world, earlier), (uint)place));
        batch.MotionCount++;
    }

    private void DrawMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera)
    {
        if (_motionPipeline is null) throw new NotSupportedException("Motion was not configured at construction.");
        MotionInstances = _motionInstances.Count;
        IGraphicsBuffer? buffer = null;
        if (_motionInstances.Count == 0) { }
        else if (UsesKeptPlaces)
        {
            buffer = _tableViews!.WriteMotion(context, _arena, CollectionsMarshal.AsSpan(_motionPlaces));
            CountUpload((long)_motionPlaces.Count * sizeof(uint));
        }
        else
        {
            buffer = GetMotionBuffer(context.FrameIndex, _motionInstances.Count);
            buffer.SetData<MotionInstance>(CollectionsMarshal.AsSpan(_motionInstances));
            CountUpload((long)_motionInstances.Count * MotionStride);
        }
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
            context.SetVertexBuffer(buffer!, MotionStride, checked(first * MotionStride), inputSlot: 1);
            context.DrawIndexedInstanced(batch.UsesRuntimeMesh ? batch.RuntimeMesh.IndexCount : 36, count,
                startIndex: batch.UsesRuntimeMesh ? batch.RuntimeMesh.FirstIndex : 0);
        }
        if (_cardPlacesKept) DrawCardMotion(context);
    }

    private void KeepMotion()
    {
        _motionPicture++;
        if (_placesKept) _tableViews!.KeepPlaces();
        if (_cardPlacesKept) _selector!.KeepPlaces();
        _cardPlacesKept = false;
        (_placesKept, _earlierPlacesKept) = (false, _placesKept);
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

    private readonly record struct MovingPart(AssetId Mesh, int Part, bool Swaying, Matrix4x4 Earlier);

    private struct ShownPart
    {
        internal long Picture;
        internal AssetId Mesh;
        internal int Part;
        internal Matrix4x4 World;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct MotionInstance(Matrix4x4 World, Matrix4x4 Earlier);
}
