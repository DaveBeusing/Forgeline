using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Presentation.RenderSubmission;

namespace ForgeLine.Presentation;

// Sorts the selected parts of one view into draw calls. Nothing is searched for here: every part already
// knows its mesh and material. Posed soldiers are the exception, because their vertices live in the memory
// of the current frame, which is only known while it is recorded.
public sealed partial class SimpleInstanceRenderer
{
    private readonly Dictionary<InstanceBatchKey, InstanceBatch> _batchLookup = [];
    private readonly List<InstanceBatch> _batches = [];
    private int _activeBatchCount;
    private InstanceRenderData[] _instanceStaging = [];
    private bool _stagingPooled;
    private SkinFrameCache? _skinFrames;

    private void BuildBatches(int view, int frameIndex, int cascade, bool highlighting, int width, int height)
    {
        long started = Stopwatch.GetTimestamp();
        ResetBatches();
        bool main = _views[view].IsMain;
        if (main) RetainLods();
        _skinFrames?.Begin(frameIndex, !main, cascade > 0);
        Span<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        foreach (ref PartGroup group in groups) group.Batch = group.ForegroundBatch = -1;
        ReadOnlySpan<SelectedPart> parts = _selectedParts.Items;
        ReadOnlySpan<InstanceRenderData> data = _partData.Items;
        int bit = 1 << view, highlightedRoot = -1;
        for (int index = 0; index < parts.Length; index++)
        {
            ref readonly SelectedPart part = ref parts[index];
            if ((part.Views & bit) == 0) continue;
            ref PartGroup group = ref groups[part.Group];
            bool foreground = highlighting && part.Foreground && group.Key.Kind == InstanceBatchKind.World;
            if (highlighting && part.Root != highlightedRoot) { highlightedRoot = part.Root; BeginHighlight(part.Root, width, height); }
            if (part.SkinDetail >= 0 && PosedBatch(group, part, frameIndex, cascade, main, foreground) is { } posed)
            {
                posed.Parts.Add(index);
                if (highlighting && part.Foreground) AddHighlights(true, posed.RuntimeMesh, posed.Key.RuntimeMeshId, posed.Key.PartIndex, data[index].World);
                continue;
            }
            ref int slot = ref foreground ? ref group.ForegroundBatch : ref group.Batch;
            if (slot < 0)
            {
                slot = _activeBatchCount;
                RentBatch(foreground ? group.Key with { Kind = InstanceBatchKind.Foreground } : group.Key, group.Mesh, group.Material);
            }
            _batches[slot].Parts.Add(index);
            if (highlighting && part.Foreground) AddHighlights(group.Key.UsesRuntimeMesh, group.Mesh, group.Key.RuntimeMeshId, group.Key.PartIndex, data[index].World);
        }
        double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _selectionMilliseconds += milliseconds;
        if (_decorationPass) DecorationCullingMilliseconds += milliseconds;
    }

    // The shadow pass comes first and uses the levels of the last main view, like the selection did.
    private void RetainLods()
    {
        CameraLodHistory history = _activeLodHistory!;
        (history.Previous, history.Current) = (history.Current, history.Previous);
        history.Current.Clear();
        foreach (SelectedLod lod in CollectionsMarshal.AsSpan(_selectedLods)) history.Current[lod.Object] = lod.Lod;
    }

    // Returns null if the soldiers keep their unposed mesh. They then share the draw call of all other copies.
    private InstanceBatch? PosedBatch(in PartGroup group, in SelectedPart part, int frameIndex, int cascade, bool main, bool foreground)
    {
        if (_skinFrames is null) { _skinFrames = new SkinFrameCache(_graphics); _skinFrames.Begin(frameIndex, !main, cascade > 0); }
        RuntimeMeshBuffers mesh = _skinFrames.Resolve(group.Key.RuntimeMeshId, group.Mesh,
            _preparedRoots.Get(_selectionInput.World, part.Root).Instance.MechanicalPose.Infantry, part.SkinDetail, out int variant);
        if (variant < 0) return null;
        InstanceBatchKey key = group.Key with { PartIndex = -2 - variant, Kind = foreground ? InstanceBatchKind.Foreground : group.Key.Kind };
        if (!_batchLookup.TryGetValue(key, out InstanceBatch? batch)) _batchLookup.Add(key, batch = RentBatch(key, mesh, group.Material));
        return batch;
    }

    private void SelectShadowBudget(PresentationSnapshot snapshot, int view, int maximumCasters, int maximumDraws)
    {
        ReadOnlySpan<SelectedPart> parts = _selectedParts.Items;
        if (_activeBatchCount > maximumDraws) OrderBatchesBySize(parts);
        using var budget = new ShadowRootBudget(snapshot);
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex];
            for (int i = 0; i < batch.Parts.Count; i++) budget.IncludePart(parts[batch.Parts[i]].Root, batchIndex < maximumDraws, parts[batch.Parts[i]].Diameter);
        }
        int drawnRoots = budget.Select(maximumCasters);
        for (int batchIndex = 0; drawnRoots != _views[view].BatchedRoots && batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex]; int write = 0;
            for (int i = 0; i < batch.Parts.Count; i++)
                if (budget.Selected(parts[batch.Parts[i]].Root)) batch.Parts[write++] = batch.Parts[i];
            batch.Parts.Truncate(write);
        }
        WorkMetrics = WorkMetrics with { DrawnRoots = drawnRoots };
    }

    // If there are too many draw calls, the ones with the largest object come first.
    private void OrderBatchesBySize(ReadOnlySpan<SelectedPart> parts)
    {
        Span<InstanceBatch> batches = CollectionsMarshal.AsSpan(_batches)[.._activeBatchCount];
        for (int index = 0; index < batches.Length; index++)
        {
            InstanceBatch batch = batches[index];
            batch.Order = index; batch.LargestDiameter = 0;
            foreach (int part in batch.Parts.Items) batch.LargestDiameter = Math.Max(batch.LargestDiameter, parts[part].Diameter);
        }
        batches.Sort(static (left, right) =>
            right.LargestDiameter.CompareTo(left.LargestDiameter) is not 0 and int size ? size : left.Order.CompareTo(right.Order));
    }

    private Span<InstanceRenderData> CollectInstances(int count)
    {
        if (_instanceStaging.Length < count)
        {
            int capacity = Math.Max(MinimumInstanceCapacity, _instanceStaging.Length);
            while (capacity < count) capacity = checked(capacity * 2);
            if (_stagingPooled) ArrayPool<InstanceRenderData>.Shared.Return(_instanceStaging);
            _stagingPooled = capacity > MaximumRetainedScratchInstances;
            _instanceStaging = _stagingPooled ? ArrayPool<InstanceRenderData>.Shared.Rent(capacity) : new InstanceRenderData[capacity];
        }
        Span<InstanceRenderData> staging = _instanceStaging.AsSpan(0, count);
        ReadOnlySpan<InstanceRenderData> data = _partData.Items;
        int write = 0;
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex];
            batch.InstanceOffset = write;
            foreach (int part in batch.Parts.Items) staging[write++] = data[part];
            batch.Copies.Items.CopyTo(staging[write..]);
            write += batch.Copies.Count;
        }
        return staging;
    }

    private void ResetBatches()
    {
        // Only the render owner uses scratch; no span escapes synchronous SetData.
        _batchLookup.Clear();
        long retained = 0;
        foreach (InstanceBatch batch in _batches) { retained += batch.Capacity; batch.Reset(); }
        if (retained > MaximumRetainedScratchInstances) foreach (InstanceBatch batch in _batches) batch.Release();
        // Empty metadata slots are cheap; retain a bounded escape band around 256
        // without retaining their payload leases or native resource references.
        if (_batches.Count > MaximumRetainedBatchSlots) { _batches.Clear(); _batches.TrimExcess(); _batchLookup.TrimExcess(); }
        if (_stagingPooled)
        {
            ArrayPool<InstanceRenderData>.Shared.Return(_instanceStaging);
            _instanceStaging = []; _stagingPooled = false;
        }
        _activeBatchCount = 0;
    }

    private void ReleaseBatches()
    {
        ResetBatches();
        foreach (InstanceBatch batch in _batches) batch.Release();
        _batches.Clear();
        _instanceStaging = [];
    }

    private InstanceBatch RentBatch(in InstanceBatchKey key, in RuntimeMeshBuffers mesh, in RuntimeMaterialResources material)
    {
        if (_activeBatchCount == _batches.Count) _batches.Add(new InstanceBatch());
        InstanceBatch batch = _batches[_activeBatchCount++];
        batch.Key = key; batch.RuntimeMesh = mesh; batch.RuntimeMaterial = material;
        return batch;
    }

    private readonly record struct InstanceBatchKey(
        bool UsesRuntimeMesh,
        AssetId RuntimeMeshId,
        bool UsesRuntimeMaterial,
        AssetId RuntimeMaterialId,
        int PartIndex = -1,
        InstanceBatchKind Kind = InstanceBatchKind.World);

    private sealed class InstanceBatch
    {
        internal InstanceBatchKey Key;
        internal RuntimeMeshBuffers RuntimeMesh;
        internal RuntimeMaterialResources RuntimeMaterial;
        internal int InstanceOffset, Order;
        internal float LargestDiameter;
        /// <summary>Positions of the drawn parts in the selection.</summary>
        internal PooledSubmissionList<int> Parts { get; } = new();
        /// <summary>Extra copies for silhouettes and outlines. A batch has either parts or copies.</summary>
        internal PooledSubmissionList<InstanceRenderData> Copies { get; } = new();
        internal InstanceBatchKind Kind => Key.Kind;
        internal bool UsesRuntimeMesh => Key.UsesRuntimeMesh;
        internal bool UsesRuntimeMaterial => Key.UsesRuntimeMaterial;
        internal int Count => Parts.Count + Copies.Count;
        internal int Capacity => Parts.Capacity + Copies.Capacity;

        internal void Reset()
        {
            Parts.Clear(); Copies.Clear();
            Key = default; RuntimeMesh = default; RuntimeMaterial = default; InstanceOffset = 0;
        }
        internal void Release() { Parts.Release(); Copies.Release(); }
    }

    private static InstanceRenderData CreateInstanceRenderData(
        Matrix4x4 world,
        Vector4 color,
        bool usesRuntimeMaterial,
        in RuntimeMaterialResources material,
        float unitLight) =>
        usesRuntimeMaterial
            ? new InstanceRenderData(
                world,
                color,
                new Vector4(
                    material.UvScale.X,
                    material.UvScale.Y,
                    material.RoughnessFactor,
                    material.MetallicFactor),
                new Vector4(
                    material.EmissiveMultiplier,
                    material.UvOffset.X,
                    material.UvOffset.Y,
                    unitLight))
            : new InstanceRenderData(
                world,
                color,
                new Vector4(
                    1.0f,
                    1.0f,
                    1.0f,
                    0.0f),
                Vector4.Zero);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct InstanceRenderData(
        Matrix4x4 World,
        Vector4 Color,
        Vector4 Material0,
        Vector4 Material1);
}
