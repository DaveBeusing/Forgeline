using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.RenderSubmission;

namespace ForgeLine.Presentation;

// Sorts the selected parts of one view into draw calls. Nothing is searched for here: every part already
// knows its mesh and material. Posed soldiers are named one by one, because each of them brings its joints.
public sealed partial class SimpleInstanceRenderer
{
    private readonly Dictionary<InstanceBatchKey, InstanceBatch> _batchLookup = [];
    private readonly List<InstanceBatch> _batches = [];
    private int _activeBatchCount;
    private InstanceRenderData[] _instanceStaging = [];
    private bool _stagingPooled;
    // The memory that the workers fill for the current view: the upload buffer itself, or staging memory.
    private Memory<byte> _gatherMemory;
    private InstanceRenderData[]? _gatherStaging;
    // Instead of whole instances only the numbers of the parts, if the graphics card knows them.
    private uint[]? _gatherList;
    private int _gatherView;
    private bool _gatherForeground;

    private void BuildBatches(int view, bool highlighting, int width, int height)
    {
        long started = Stopwatch.GetTimestamp();
        ResetBatches();
        if (_views[view].IsMain) RetainLods();
        Span<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        foreach (ref PartGroup group in groups) group.Batch = group.ForegroundBatch = null;
        // Whole groups of a block go into a batch without looking at their parts.
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            ReadOnlySpan<BlockGroup> members = CollectionsMarshal.AsSpan(block.Groups);
            for (int member = 0; member < members.Length; member++)
            {
                ref PartGroup group = ref groups[members[member].Group];
                PartRange world = block.Ranges[block.RangeIndex(member, view, false)], foreground = block.Ranges[block.RangeIndex(member, view, true)];
                if (world.Count > 0) BatchOf(ref group, false, Order(i, world.First)).Planned += world.Count;
                if (foreground.Count > 0) BatchOf(ref group, highlighting, Order(i, foreground.First)).Planned += foreground.Count;
            }
        }
        for (int i = 0; i < _activeBlocks; i++) AddSpecialParts(i, view, groups, highlighting, width, height);
        SortBatches();
        double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _selectionMilliseconds += milliseconds;
        if (_decorationPass) DecorationCullingMilliseconds += milliseconds;
    }

    private void AddSpecialParts(int blockIndex, int view, Span<PartGroup> groups, bool highlighting, int width, int height)
    {
        SelectionBlock block = _blocks[blockIndex];
        if (block.Special.Count == 0) return;
        ReadOnlySpan<SelectedPart> parts = block.Parts.Items;
        ReadOnlySpan<BlockGroup> members = CollectionsMarshal.AsSpan(block.Groups);
        int bit = 1 << view, highlightedRoot = -1;
        foreach (int index in CollectionsMarshal.AsSpan(block.Special))
        {
            ref readonly SelectedPart part = ref parts[index];
            if ((part.Views & bit) == 0 || part.SkinDetail < 0 && !highlighting) continue;
            ref PartGroup group = ref groups[members[part.Group].Group];
            long order = Order(blockIndex, index);
            int partIndex = group.Key.PartIndex;
            if (part.SkinDetail >= 0)
            {
                bool foreground = highlighting && part.Foreground && group.Key.Kind == InstanceBatchKind.World;
                InstanceBatch batch;
                if (PosedBatch(group, part.Root, foreground, order) is { } posed)
                {
                    batch = posed; partIndex = PosedPart;
                }
                else batch = BatchOf(ref group, foreground, order);
                batch.Parts.Add(new(blockIndex, index, part.Root));
            }
            if (!highlighting || !part.Foreground) continue;
            if (part.Root != highlightedRoot) { highlightedRoot = part.Root; BeginHighlight(part.Root, width, height); }
            AddHighlights(group.Key.UsesRuntimeMesh, group.Mesh, group.Key.RuntimeMeshId, partIndex, part.Root, block.Data.Items[index].World, order);
        }
    }

    private static long Order(int block, int part) => (long)block << 32 | (uint)part;

    private InstanceBatch BatchOf(ref PartGroup group, bool foreground, long order)
    {
        ref InstanceBatch? batch = ref foreground ? ref group.ForegroundBatch : ref group.Batch;
        if (batch is null) return batch = RentBatch(foreground ? group.Key with { Kind = InstanceBatchKind.Foreground } : group.Key, group.Mesh, group.Material, order);
        batch.Order = Math.Min(batch.Order, order);
        return batch;
    }

    // Draw calls follow the first part of each batch in the snapshot, whoever found it.
    private void SortBatches()
    {
        for (int i = 0; i < _activeBatchCount; i++) _batches[i].Sequence = i;
        _batches.Sort(0, _activeBatchCount, BatchOrder.Instance);
    }

    private sealed class BatchOrder : IComparer<InstanceBatch>
    {
        internal static readonly BatchOrder Instance = new();
        public int Compare(InstanceBatch? first, InstanceBatch? second)
        {
            int order = first!.Order.CompareTo(second!.Order);
            return order != 0 ? order : first.Sequence.CompareTo(second.Sequence);
        }
    }

    // The shadow pass comes first and uses the levels of the last main view, like the selection did.
    private void RetainLods()
    {
        CameraLodHistory history = _activeLodHistory!;
        (history.Previous, history.Current) = (history.Current, history.Previous);
        history.Current.Clear();
        for (int i = 0; i < _activeBlocks; i++)
            foreach (SelectedLod lod in CollectionsMarshal.AsSpan(_blocks[i].Lods)) history.Current[lod.Object] = lod.Fade;
    }

    // Returns null if the soldiers stand still. They then share the draw call of all other copies.
    private InstanceBatch? PosedBatch(in PartGroup group, int root, bool foreground, long order)
    {
        if (!group.Key.UsesRuntimeMaterial || _poses.Find(root) is null) return null;
        InstanceBatchKey key = group.Key with { PartIndex = PosedPart, Kind = foreground ? InstanceBatchKind.Foreground : group.Key.Kind };
        if (!_batchLookup.TryGetValue(key, out InstanceBatch? batch)) _batchLookup.Add(key, batch = RentBatch(key, group.Mesh, group.Material, order));
        return batch;
    }

    // Whole objects are left out, so here every part has to be known.
    private void SelectShadowBudget(PresentationSnapshot snapshot, int view, int maximumCasters, int maximumDraws)
    {
        ListPlannedParts(view);
        if (_activeBatchCount > maximumDraws) OrderBatchesBySize();
        using var budget = new ShadowRootBudget(snapshot);
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
            foreach (PartAddress part in _batches[batchIndex].Parts.Items) budget.IncludePart(part.Root, batchIndex < maximumDraws, _blocks[part.Block].Parts[part.Index].Diameter);
        int drawnRoots = budget.Select(maximumCasters);
        for (int batchIndex = 0; drawnRoots != _views[view].Counts.BatchedRoots && batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex]; int write = 0;
            foreach (PartAddress part in batch.Parts.Items)
                if (budget.Selected(part.Root)) batch.Parts[write++] = part;
            batch.Parts.Truncate(write);
        }
        WorkMetrics = WorkMetrics with { DrawnRoots = drawnRoots };
    }

    // Retain master's size priority when a cascade exceeds its draw-call budget.
    private void OrderBatchesBySize()
    {
        Span<InstanceBatch> batches = CollectionsMarshal.AsSpan(_batches)[.._activeBatchCount];
        for (int index = 0; index < batches.Length; index++)
        {
            InstanceBatch batch = batches[index];
            batch.Sequence = index; batch.LargestDiameter = 0;
            foreach (PartAddress part in batch.Parts.Items)
                batch.LargestDiameter = Math.Max(batch.LargestDiameter, _blocks[part.Block].Parts[part.Index].Diameter);
        }
        batches.Sort(static (left, right) =>
            right.LargestDiameter.CompareTo(left.LargestDiameter) is not 0 and int size ? size : left.Sequence.CompareTo(right.Sequence));
    }

    private void ListPlannedParts(int view)
    {
        Span<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            ReadOnlySpan<BlockGroup> members = CollectionsMarshal.AsSpan(block.Groups);
            ReadOnlySpan<SelectedPart> parts = block.Parts.Items;
            for (int index = 0; index < parts.Length; index++)
                if ((parts[index].Views & 1 << view) != 0 && parts[index].SkinDetail < 0)
                    groups[members[parts[index].Group].Group].Batch!.Parts.Add(new(i, index, parts[index].Root));
        }
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++) _batches[batchIndex].Planned = 0;
    }

    /// <summary>Writes the instances of all batches, directly into the upload buffer if the device allows it.</summary>
    private void WriteInstances(IGraphicsBuffer buffer, int count, int view, bool highlighting)
    {
        CountUpload((long)count * InstanceStride);
        int size = checked(count * InstanceStride);
        _gatherMemory = buffer.MapForWriting(size);
        _gatherStaging = _gatherMemory.IsEmpty ? RentStaging(count) : null;
        Gather(view, highlighting);

        Span<InstanceRenderData> target = GatherTarget();
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex];
            int write = batch.InstanceOffset + batch.Planned;
            foreach (PartAddress part in batch.Parts.Items) target[write++] = _blocks[part.Block].Data[part.Index];
            batch.Copies.Items.CopyTo(target[write..]);
        }
        if (_gatherStaging is not null) buffer.SetData<InstanceRenderData>(target[..count]);
        _gatherMemory = default; _gatherStaging = null;
    }

    /// <summary>Gives every batch its range and lets the blocks write what they planned.</summary>
    private void Gather(int view, bool highlighting)
    {
        int offset = 0;
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex];
            batch.InstanceOffset = batch.NextTarget = offset;
            offset += batch.Count;
        }
        PlanTargets(view, highlighting);
        _gatherView = view; _gatherForeground = highlighting;
        if (_parallel) _workers!.Run(_activeBlocks, _gatherWork);
        else for (int i = 0; i < _activeBlocks; i++) _gatherWork.Run(i, 0);
    }

    // Gives every group of every block its own place, so workers never write to the same one.
    private void PlanTargets(int view, bool highlighting)
    {
        Span<PartGroup> groups = CollectionsMarshal.AsSpan(_partGroups);
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            ReadOnlySpan<BlockGroup> members = CollectionsMarshal.AsSpan(block.Groups);
            if (block.Targets.Length < members.Length * 2) block.Targets = new int[Math.Max(32, members.Length * 4)];
            for (int member = 0; member < members.Length; member++)
            {
                ref PartGroup group = ref groups[members[member].Group];
                int world = block.Ranges[block.RangeIndex(member, view, false)].Count, foreground = block.Ranges[block.RangeIndex(member, view, true)].Count;
                if (!highlighting) { world += foreground; foreground = 0; }
                // Batches that were cut to a budget list their parts and plan nothing.
                if (world > 0 && group.Batch!.Planned > 0) { block.Targets[member * 2] = group.Batch.NextTarget; group.Batch.NextTarget += world; }
                else block.Targets[member * 2] = -1;
                if (foreground > 0) { block.Targets[member * 2 + 1] = group.ForegroundBatch!.NextTarget; group.ForegroundBatch.NextTarget += foreground; }
            }
        }
    }

    private Span<InstanceRenderData> GatherTarget() =>
        _gatherStaging is { } staging ? staging : MemoryMarshal.Cast<byte, InstanceRenderData>(_gatherMemory.Span);

    private sealed class GatherWork(SimpleInstanceRenderer owner) : IBlockWork
    {
        public void Run(int block, int worker)
        {
            SelectionBlock source = owner._blocks[block];
            uint[]? list = owner._gatherList;
            Span<InstanceRenderData> target = list is null ? owner.GatherTarget() : default;
            ReadOnlySpan<SelectedPart> parts = source.Parts.Items;
            ReadOnlySpan<InstanceRenderData> data = source.Data.Items;
            ReadOnlySpan<int> places = source.Places.Items;
            int[] targets = source.Targets;
            int bit = 1 << owner._gatherView;
            for (int index = 0; index < parts.Length; index++)
            {
                ref readonly SelectedPart part = ref parts[index];
                if ((part.Views & bit) == 0 || part.SkinDetail >= 0) continue;
                ref int next = ref targets[part.Group * 2 + (owner._gatherForeground && part.Foreground && !source.IsDecal(part.Group) ? 1 : 0)];
                if (next < 0) continue;
                if (list is null) target[next++] = data[index]; else list[next++] = (uint)places[index];
            }
        }
    }

    private InstanceRenderData[] RentStaging(int count)
    {
        if (_instanceStaging.Length >= count) return _instanceStaging;
        int capacity = Math.Max(MinimumInstanceCapacity, _instanceStaging.Length);
        while (capacity < count) capacity = checked(capacity * 2);
        if (_stagingPooled) ArrayPool<InstanceRenderData>.Shared.Return(_instanceStaging);
        _stagingPooled = capacity > MaximumRetainedScratchInstances;
        return _instanceStaging = _stagingPooled ? ArrayPool<InstanceRenderData>.Shared.Rent(capacity) : new InstanceRenderData[capacity];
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

    private InstanceBatch RentBatch(in InstanceBatchKey key, in RuntimeMeshBuffers mesh, in RuntimeMaterialResources material, long order)
    {
        if (_activeBatchCount == _batches.Count) _batches.Add(new InstanceBatch());
        InstanceBatch batch = _batches[_activeBatchCount++];
        batch.Key = key; batch.RuntimeMesh = mesh; batch.RuntimeMaterial = material; batch.Order = order;
        return batch;
    }

    private readonly record struct InstanceBatchKey(
        bool UsesRuntimeMesh,
        AssetId RuntimeMeshId,
        bool UsesRuntimeMaterial,
        AssetId RuntimeMaterialId,
        int PartIndex = -1,
        InstanceBatchKind Kind = InstanceBatchKind.World);

    private readonly record struct PartAddress(int Block, int Index, int Root);

    private sealed class InstanceBatch
    {
        internal InstanceBatchKey Key;
        internal RuntimeMeshBuffers RuntimeMesh;
        internal RuntimeMaterialResources RuntimeMaterial;
        internal int InstanceOffset, NextTarget, Sequence;
        /// <summary>Position of the first soldiers in the list that names their joints.</summary>
        internal int PoseOffset;
        internal float LargestDiameter;
        /// <summary>Block and position of the first part.</summary>
        internal long Order;
        /// <summary>Parts that the blocks write by themselves.</summary>
        internal int Planned;
        /// <summary>Parts that are named one by one: posed soldiers and what a budget has left.</summary>
        internal PooledSubmissionList<PartAddress> Parts { get; } = new();
        /// <summary>Motion-pass addresses, collected on the render thread after the world draw.</summary>
        internal PooledSubmissionList<PartAddress> MotionParts { get; } = new();
        /// <summary>Extra copies for silhouettes and outlines. Such a batch has no parts.</summary>
        internal PooledSubmissionList<InstanceRenderData> Copies { get; } = new();
        /// <summary>The object of every copy, if the batch shows soldiers.</summary>
        internal PooledSubmissionList<int> CopyRoots { get; } = new();
        internal InstanceBatchKind Kind => Key.Kind;
        internal bool IsPosed => Key.PartIndex == PosedPart;
        internal bool UsesRuntimeMesh => Key.UsesRuntimeMesh;
        internal bool UsesRuntimeMaterial => Key.UsesRuntimeMaterial;
        internal int Count => Planned + Parts.Count + Copies.Count;
        internal int Capacity => Parts.Capacity + Copies.Capacity + CopyRoots.Capacity + MotionParts.Capacity;

        internal void Reset()
        {
            Parts.Clear(); Copies.Clear(); CopyRoots.Clear(); MotionParts.Clear();
            Key = default; RuntimeMesh = default; RuntimeMaterial = default; InstanceOffset = PoseOffset = Planned = 0;
        }
        internal void Release() { Parts.Release(); Copies.Release(); CopyRoots.Release(); MotionParts.Release(); }
    }

    // One number names the team, the damage and how far the origin of a piece lies above the foot of its object, in shares of the
    // height of the object. Every step is a whole number and the same for all objects with one look.
    // LightOf in WorldPlacement.hlsli puts it together again and InstanceMaterial.vs.hlsl takes it apart.
    private const float TeamSteps = 4, WearSteps = 127, FootUnit = 512, FootStep = 1 / 2048f, FootSteps = 8191;

    private static float PackedFoot(float share) => FootUnit * Math.Clamp(MathF.Round(share / FootStep), 0, FootSteps);

    // Units, buildings, roads and bridges lie around the middle of their height. Everything else stands on its own origin.
    private static float HeightOf(in RenderInstance instance) =>
        instance.UnitFeature.IsSpecified || instance.BuildingFeature.IsSpecified || instance.InfrastructureFeature.IsSpecified
            ? MathF.Abs(instance.Transform.Scale.Y) : 0;

    // Ruins have burnt materials of their own. The share of 1 is kept for wrecks, see InstanceMaterial.ps.hlsl.
    private static float WearOf(in RenderInstance instance) => instance.UnitFeature.IsSpecified ? instance.UnitFeature.DamageState switch
        {
            UnitPresentationDamageState.Damaged => .35f, UnitPresentationDamageState.Critical => .7f,
            UnitPresentationDamageState.Wreck => 1, _ => 0
        }
        : instance.BuildingFeature.State switch
        {
            BuildingPresentationState.Damaged => .4f, BuildingPresentationState.Critical => .75f, _ => 0
        };

    private static InstanceRenderData CreateInstanceRenderData(in Matrix4x4 world, Vector4 color, int material, float unitLight, float team, float height = 0) =>
        new(world, color, new(BitConverter.Int32BitsToSingle(material), 0, 0, 0), new(team, 0, height, unitLight));

    // The size is part of the recorded picture data. Highlights keep their placement where objects have the material.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct InstanceRenderData(
        Matrix4x4 World,
        Vector4 Color,
        Vector4 Material0,
        Vector4 Material1);
}
