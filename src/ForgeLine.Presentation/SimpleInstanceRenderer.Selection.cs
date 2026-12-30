using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Visits every object once per frame and decides for all views together what is drawn. Detail level,
// material, color and moving parts depend on the main camera only, so the views share them.
public sealed partial class SimpleInstanceRenderer
{
    private readonly SelectionView[] _views = new SelectionView[SpatialSubmissionIndex.MaximumViews];
    private readonly ViewFrustum[] _viewFrusta = new ViewFrustum[SpatialSubmissionIndex.MaximumViews];
    private int _viewCount;
    private const float SmallestCasterTexels = 1.5f;
    private SelectionInput _selectionInput;
    private SelectionFrame _selectionFrame;
    private bool _selectionPrepared;
    /// <summary>How often objects were visited since this renderer exists. One per prepared frame is the goal.</summary>
    internal long Selections { get; private set; }

    // Below this number of candidates, waking workers costs more than they save.
    internal const int MinimumParallelRoots = 1024;
    private const int MaximumLookupRounds = 16, MaximumRetainedBlocks = 1024;
    private readonly WorkerTeam? _workers;
    private readonly SelectionWork _selectionWork;
    private readonly GatherWork _gatherWork;
    private readonly SelectionScratch[] _scratches;
    // The blocks of this selection come first, in the order of the snapshot. Later ones are kept for reuse.
    private readonly List<SelectionBlock> _blocks = [];
    private readonly List<SelectionBlock> _pendingBlocks = [];
    private int _activeBlocks, _candidateRoots;
    private bool _parallel;
    private readonly List<PartGroup> _partGroups = [];
    private readonly Dictionary<PartGroupKey, int> _partGroupLookup = [];

    private readonly SelectionTable<string, int> _passMeshes = new(StringComparer.Ordinal);
    private readonly SelectionTable<string, int> _passMaterials = new(StringComparer.Ordinal);
    private readonly SelectionTable<(WorldVisualId Visual, ResourceDepositVariantSelection Variant), ResourceBinding> _resourceBindings = new();
    private readonly List<SelectedMesh> _passMeshEntries = [];
    private readonly Dictionary<AssetId, int> _passMeshIds = [];
    private readonly List<RuntimeMaterialResources> _passMaterialEntries = [];
    private readonly Dictionary<AssetId, int> _passMaterialIds = [];

    private void SelectPrepared(in SelectionInput input, in GraphicsShadowCascades? shadow)
    {
        _selectionPrepared = false;
        BeginViews(input, main: true);
        if (shadow is { } cascades)
            for (int i = 0; i < cascades.Count; i++) AddView(cascades[i].ViewProjection, main: false);
        Select(input);
        _selectionPrepared = true;
    }

    /// <summary>Returns the prepared view. Callers that record without preparing get their own selection.</summary>
    private int ResolveView(in SelectionInput input, Matrix4x4? shadow)
    {
        if (_selectionPrepared && _selectionInput.Matches(input, compareParticles: !shadow.HasValue))
            for (int view = 0; view < _viewCount; view++)
                if (_views[view].IsMain != shadow.HasValue && (!shadow.HasValue || _views[view].ViewProjection == shadow.Value)) return view;
        _selectionPrepared = false;
        BeginViews(input, main: !shadow.HasValue);
        if (shadow is { } projection) AddView(projection, main: false);
        Select(input);
        return 0;
    }

    private void SelectAgain()
    {
        for (int view = 0; view < _viewCount; view++) _views[view].Counts = default;
        Select(_selectionInput);
    }

    private void InvalidateSelection()
    {
        _selectionPrepared = false; _selectionInput = default;
    }

    private void BeginViews(in SelectionInput input, bool main)
    {
        _viewCount = 0;
        if (main) AddView(input.Matrices.ViewProjection, main: true);
    }

    private void AddView(in Matrix4x4 viewProjection, bool main)
    {
        _viewFrusta[_viewCount] = ViewFrustum.FromViewProjection(viewProjection);
        // Only parallel light has texels of one size.
        bool parallel = viewProjection.M14 == 0 && viewProjection.M24 == 0 && viewProjection.M34 == 0;
        int resolution = main || !parallel ? 0 : _graphics.DirectionalShadows.Resolution;
        float scale = new Vector3(viewProjection.M11, viewProjection.M21, viewProjection.M31).Length() * resolution / 2;
        _views[_viewCount++] = new()
        {
            ViewProjection = viewProjection, IsMain = main,
            SmallestCaster = resolution > 0 && float.IsFinite(scale) && scale > 0 ? SmallestCasterTexels / scale : 0
        };
    }

    private void Select(in SelectionInput input)
    {
        long started = Stopwatch.GetTimestamp();
        RenderWorld world = input.World;
        RtsCamera camera = input.Camera;
        _selectionInput = input;
        Selections++;
        ResetSelection();
        foreach (string mesh in _passMeshes.Restart()) FindMesh(mesh);
        foreach (string material in _passMaterials.Restart()) FindMaterial(material);
        foreach (var resource in _resourceBindings.Restart()) FindResource(resource);

        var session = world.CurrentSnapshot?.SessionId ?? default;
        WorldLodHistory worldHistory = _worldLods.GetValue(world, static _ => new WorldLodHistory());
        if (worldHistory.Session != session) { worldHistory.Cameras.Clear(); worldHistory.Session = session; }
        _activeLodHistory = worldHistory.Cameras.GetValue(camera, static _ => new CameraLodHistory());

        int mainViews = 0;
        for (int view = 0; view < _viewCount; view++) if (_views[view].IsMain) mainViews |= 1 << view;
        _selectionFrame = new()
        {
            CameraPosition = camera.Position,
            SceneryShare = DecorationSource?.DetailShare(camera) ?? RtsOverviewDetail.SceneryShare(camera),
            UnitShare = RtsOverviewDetail.UnitShare(camera),
            MainViews = mainViews
        };
        _cardSelects = false;
        if (_clusterCulling)
        {
            _spatialVisibility.Update(world);
            _cardSelects = CardMaySelect(world) && PrepareCardSelection(input);
            if (!_cardSelects) _spatialVisibility.Query(_viewFrusta.AsSpan(0, _viewCount), world.InstanceCount);
            for (int view = 0; view < _viewCount; view++)
            {
                _views[view].Counts.ClusterTests = _spatialVisibility.GroupCount;
                _views[view].Counts.RejectedClusters = _spatialVisibility.RejectedGroupsOf(view);
                _views[view].Counts.ClusterCulled = _spatialVisibility.RejectedRootsOf(view);
            }
        }
        _snapshotIndexBytes = world.IndexRetainedBytes + _spatialVisibility.RetainedBytes;
        _preparedRoots.Begin(world, input.Alpha, input.PresentationSeconds);

        SplitIntoBlocks(world.InstanceCount);
        _parallel = _workers is { Size: > 1 } && _candidateRoots >= MinimumParallelRoots;
        RunBlocks();
        JoinBlocks();
        ReportDetail(input);
        double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _selectionMilliseconds += milliseconds;
        if (_decorationPass) DecorationCullingMilliseconds = milliseconds;
    }

    /// <summary>False if the shadow would be smaller than the texels of this view, or if an earlier view already shows all of it.</summary>
    private bool CastsInto(int view, in AxisAlignedBounds bounds)
    {
        if ((bounds.Maximum - bounds.Minimum).LengthSquared() < _views[view].SmallestCaster * _views[view].SmallestCaster) return false;
        // What is kept does not depend on the other views. They move at different times.
        if (_decorationPass && _keepsShadows && view > 0 && !_views[view - 1].IsMain) return true;
        for (int earlier = 0; earlier < view; earlier++)
            if (!_views[earlier].IsMain && DirectionalShadowProjection.Covers(_views[earlier].ViewProjection, bounds)) return false;
        return true;
    }

    // A block is a fixed range of the snapshot, so its content never depends on the number of workers.
    private void SplitIntoBlocks(int count)
    {
        _activeBlocks = _candidateRoots = 0;
        const int words = SelectionBlock.Roots / 64;
        for (int page = 0; page * SelectionBlock.Roots < count; page++)
        {
            int candidates = _clusterCulling ? 0 : Math.Min(SelectionBlock.Roots, count - page * SelectionBlock.Roots);
            for (int word = page * words; _clusterCulling && word < (page + 1) * words; word++)
                candidates += BitOperations.PopCount(_spatialVisibility.CandidateWord(word));
            if (candidates == 0) continue;
            if (_activeBlocks == _blocks.Count) _blocks.Add(new(this));
            SelectionBlock block = _blocks[_activeBlocks++];
            block.Page = page; block.EffectStart = block.FallbackStart = 0;
            _candidateRoots += candidates;
            _preparedRoots.Reserve(page);
            _pendingBlocks.Add(block);
        }
    }

    private void RunBlocks()
    {
        // Only the render thread may load meshes and materials. A block that needs an unknown one runs again after that.
        for (int round = 0; _pendingBlocks.Count > 0; round++)
        {
            if (round == MaximumLookupRounds) throw new InvalidOperationException("The selection asks for new resources without end.");
            RunPending();
            int incomplete = 0;
            foreach (SelectionBlock block in CollectionsMarshal.AsSpan(_pendingBlocks))
            {
                if (!block.Incomplete) continue;
                FindMissing(block);
                _pendingBlocks[incomplete++] = block;
            }
            _pendingBlocks.RemoveRange(incomplete, _pendingBlocks.Count - incomplete);
        }

        // The limits count over all blocks. A block starts at zero, which only matters when a limit is reached.
        int requests = 0, fallbacks = 0, maximumFallbacks = _selectionInput.Particles?.MaximumMeshFallbackEffects ?? 128;
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            if (block.EffectRequests > 0 && (requests + block.EffectRequests > PresentationExtractor.MaximumSnapshotEffects ||
                fallbacks + block.FallbackEffects > maximumFallbacks))
            {
                block.EffectStart = requests; block.FallbackStart = fallbacks;
                block.Run(_scratches[0]);
            }
            requests += block.EffectRequests; fallbacks += block.FallbackEffects;
        }
    }

    private void FindMissing(SelectionBlock block)
    {
        foreach (MissingEntry missing in CollectionsMarshal.AsSpan(block.Missing))
            if (missing.Mesh is { } mesh) FindMesh(mesh);
            else if (missing.Material is { } material) FindMaterial(material);
            else FindResource(missing.Resource);
    }

    private void RunPending()
    {
        if (_parallel) _workers!.Run(_pendingBlocks.Count, _selectionWork);
        else for (int i = 0; i < _pendingBlocks.Count; i++) _selectionWork.Run(i, 0);
    }

    // Adds up the counters and gives equal groups of different blocks one number, in the order of their first part.
    private void JoinBlocks()
    {
        _selectionInterpolations = _selectionPoseHits = 0;
        for (int i = 0; i < _activeBlocks; i++)
        {
            SelectionBlock block = _blocks[i];
            _selectionInterpolations += block.Interpolations; _selectionPoseHits += block.Hits;
            for (int view = 0; view < _viewCount; view++) _views[view].Counts.Add(block.Counts[view]);
            foreach (ref BlockGroup group in CollectionsMarshal.AsSpan(block.Groups))
            {
                ref int number = ref CollectionsMarshal.GetValueRefOrAddDefault(_partGroupLookup, group.Key, out bool known);
                if (!known) { number = _partGroups.Count; _partGroups.Add(CreateGroup(group)); }
                group.Group = number;
            }
        }
    }

    // Houses change their level at a number of pixels per meter, small objects at a size.
    private static readonly float[] HouseLevelPixels = [5, 1.6f, .9f], ObjectLevelPixels = [65];

    private (int Level, float NextShare) SelectDecorationLod(in RenderInstance instance, float diameter) => instance.Decoration.IsSettlement
        ? SceneryDetail.Choose(HouseLevelPixels, diameter / instance.Transform.Scale.Length(), _lodDiameterScale, LimitShift(instance.Decoration.StableId))
        : SceneryDetail.Choose(ObjectLevelPixels, diameter, _lodDiameterScale, instance.Decoration.StableId);

    // Buildings that can be damaged keep their number in the plan where other items keep their rank, see SceneryItem.
    private float LimitShift(ulong stableId) => DecorationSource is { } source && SettlementDecoration.TryBuildingObjectIndex(source.Settlement, stableId, out int building)
        ? SceneryDetail.Shift((uint)building + 1) : SceneryDetail.Shift(stableId);
    private sealed class SelectionWork(SimpleInstanceRenderer owner) : IBlockWork
    {
        public void Run(int block, int worker)
        {
            owner._pendingBlocks[block].Run(owner._scratches[worker]);
        }
    }

    private PartGroup CreateGroup(in BlockGroup source)
    {
        int mesh = source.Mesh, geometryPart = source.Key.Part;
        RuntimeMeshBuffers buffers = mesh >= 0 ? MeshOf(mesh) : default;
        if (geometryPart >= 0 && geometryPart == buffers.MechanicalParts!.Length)
            buffers = buffers with { FirstIndex = buffers.MechanicalParts[0].Part.FirstIndex, IndexCount = buffers.FittedBody };
        else if (geometryPart >= 0)
            buffers = buffers with { FirstIndex = buffers.MechanicalParts![geometryPart].Part.FirstIndex, IndexCount = buffers.MechanicalParts[geometryPart].Part.IndexCount };
        RuntimeMaterialResources material = source.Key.Material >= 0 ? MaterialOf(source.Key.Material) : default;
        return new()
        {
            Key = new(mesh >= 0, mesh >= 0 ? _passMeshEntries[mesh].Id : default, source.Key.Material >= 0, material.MaterialId, geometryPart,
                source.Key.Decal ? InstanceBatchKind.Decal : InstanceBatchKind.World),
            Mesh = buffers, Material = material
        };
    }

    private ref readonly RuntimeMeshBuffers MeshOf(int entry) => ref CollectionsMarshal.AsSpan(_passMeshEntries)[entry].Mesh;
    private ref readonly RuntimeMaterialResources MaterialOf(int entry) => ref CollectionsMarshal.AsSpan(_passMaterialEntries)[entry];

    /// <summary>Returns the entry of a usable mesh or -1. Every mesh is looked up once per selection, by the render thread.</summary>
    private int FindMesh(string id)
    {
        if (_runtimeAssets is null) return -1;
        if (_passMeshes.TryGet(id, out int entry)) return entry;
        _meshResolutions++;
        entry = -1;
        if (_runtimeAssets.TryGetMesh(id, out RuntimeMeshBuffers mesh, out AssetId resolved) && mesh.IsValid)
        {
            entry = _passMeshEntries.Count;
            if (!_passMeshIds.TryGetValue(resolved, out int index)) _passMeshIds.Add(resolved, index = _passMeshIds.Count);
            _passMeshEntries.Add(new() { Mesh = mesh, Id = resolved, Index = index });
        }
        return _passMeshes.Add(id, entry);
    }

    /// <summary>Returns one entry per material, so that the entry can stand for the material when parts are grouped.</summary>
    private int FindMaterial(string id)
    {
        if (_passMaterials.TryGet(id, out int entry)) return entry;
        _materialResolutions++;
        RuntimeMaterialResources material = _runtimeAssets!.ResolveMaterial(id);
        if (!_passMaterialIds.TryGetValue(material.MaterialId, out entry))
        {
            entry = _passMaterialEntries.Count;
            _passMaterialEntries.Add(material);
            _passMaterialIds.Add(material.MaterialId, entry);
        }
        return _passMaterials.Add(id, entry);
    }

    private void FindResource((WorldVisualId Visual, ResourceDepositVariantSelection Variant) key)
    {
        if (!_resourceBindings.Contains(key)) _resourceBindings.Add(key, ResolveResourceBinding(key.Visual, key.Variant));
    }

    // Conveyor names are put together from module, state and detail level. Building them for every object and frame would allocate.
    private readonly ConcurrentDictionary<(ConveyorModule Module, string State, int Lod), string> _conveyorMeshes = [];
    private string ConveyorMesh(in ConveyorFeaturePresentationMetadata feature, int lod)
    {
        var key = (feature.Placement.Module, feature.State, lod);
        if (_conveyorMeshes.TryGetValue(key, out string? name)) return name;
        if (_conveyorMeshes.Count >= 1024) _conveyorMeshes.Clear();
        return _conveyorMeshes.GetOrAdd(key, feature.Mesh(lod));
    }

    private void ResetSelection()
    {
        // The payload is returned before a new frame uses it, so one huge frame does not keep its memory.
        if (SelectedPartCapacity > MaximumRetainedScratchInstances) ReleaseBlocks();
        _activeBlocks = 0; _pendingBlocks.Clear();
        _partGroups.Clear(); _partGroupLookup.Clear();
        _passMeshEntries.Clear(); _passMeshIds.Clear(); _passMaterialEntries.Clear(); _passMaterialIds.Clear();
        _meshResolutions = _materialResolutions = 0;
    }

    private void ReleaseSelection()
    {
        InvalidateSelection(); ResetSelection(); ReleaseBlocks();
        _passMeshes.Clear(); _passMaterials.Clear(); _resourceBindings.Clear();
    }

    private int SelectedPartCapacity
    {
        get
        {
            int capacity = 0;
            foreach (SelectionBlock block in CollectionsMarshal.AsSpan(_blocks)) capacity += block.Data.Capacity;
            return capacity;
        }
    }

    private void ReleaseBlocks()
    {
        foreach (SelectionBlock block in CollectionsMarshal.AsSpan(_blocks)) block.Release();
        // Empty blocks are small. Making them anew for every huge frame would cost more.
        if (_blocks.Count > MaximumRetainedBlocks) { _blocks.Clear(); _blocks.TrimExcess(); }
    }

    private readonly record struct SelectionInput(RenderWorld World, PresentationSnapshot? Current, PresentationSnapshot? Previous,
        RtsCamera Camera, CameraMatrices Matrices, int Width, int Height, float Alpha, double? PresentationSeconds,
        ParticleVfxRenderer? Particles, ulong ParticleRevision, ChunkDecorationSnapshot? Decorations, bool AnimateCollapses)
    {
        internal bool Matches(in SelectionInput other, bool compareParticles) =>
            ReferenceEquals(World, other.World) && ReferenceEquals(Current, other.Current) && ReferenceEquals(Previous, other.Previous) &&
            ReferenceEquals(Camera, other.Camera) && Matrices.ViewProjection == other.Matrices.ViewProjection && Matrices.View == other.Matrices.View &&
            Width == other.Width && Height == other.Height && Alpha.Equals(other.Alpha) && Nullable.Equals(PresentationSeconds, other.PresentationSeconds) &&
            ReferenceEquals(Decorations, other.Decorations) && AnimateCollapses == other.AnimateCollapses &&
            (!compareParticles || ReferenceEquals(Particles, other.Particles) && ParticleRevision == other.ParticleRevision);
    }

    private struct SelectionFrame
    {
        internal Vector3 CameraPosition;
        internal float SceneryShare, UnitShare;
        internal int MainViews;
    }

    private struct SelectionView
    {
        internal Matrix4x4 ViewProjection;
        internal bool IsMain;
        internal float SmallestCaster;
        internal SelectionCounts Counts;
    }

    private struct SelectionCounts
    {
        internal int Candidates, ClusterTests, RejectedClusters, ClusterCulled, BoundsTests, Visible, BatchedRoots,
            HighLod, ReducedLod, Lod1, Lod2, AnimatedVegetation, VisibleVegetation, SkippedDecals;
        internal ResourceDepositRenderDiagnostics Resources;

        internal void Add(in SelectionCounts other)
        {
            Candidates += other.Candidates; ClusterTests += other.ClusterTests; RejectedClusters += other.RejectedClusters;
            ClusterCulled += other.ClusterCulled; BoundsTests += other.BoundsTests; Visible += other.Visible; BatchedRoots += other.BatchedRoots;
            HighLod += other.HighLod; ReducedLod += other.ReducedLod; Lod1 += other.Lod1; Lod2 += other.Lod2;
            AnimatedVegetation += other.AnimatedVegetation; VisibleVegetation += other.VisibleVegetation; SkippedDecals += other.SkippedDecals;
            Resources = Resources.Plus(other.Resources);
        }
    }

    private struct PartRange
    {
        internal int Count, First;
    }

    private struct SelectedLook
    {
        // Entries of the meshes and the material of this selection, or -1.
        internal int Mesh, Material, Turret, Attachment, Nets, TrenchStart, TrenchEnd;
        internal Vector3 TurretPivot;
        internal int RetainedLod;
        internal bool Building;
        internal bool Forest;
        internal int ForestLevel, FadeMesh, ShadowMesh, CardMaterial;
        // The level into which scenery changes at this size, or zero.
        internal int NextLevel;
        internal float FadeShare;
    }

    private struct PartSource
    {
        internal int Root, Material;
        internal byte Views;
        internal bool Foreground, Decal, Moves, FreePlace;
        internal float Light, Team, Height, Motion, SkinDetail, Diameter;
        internal Vector4 Color;
    }

    // One drawn piece. Its transform and color are stored at the same position in the data of its block.
    private struct SelectedPart
    {
        internal int Root, Group;
        /// <summary>Position in the moving-part metadata of this block, or -1.</summary>
        internal int Moving;
        internal byte Views;
        internal bool Foreground;
        internal float SkinDetail;
        /// <summary>Size of the whole object on the screen, in pixels.</summary>
        internal float Diameter;
    }

    private struct SelectedMesh
    {
        internal RuntimeMeshBuffers Mesh;
        internal AssetId Id;
        internal int Index;
    }

    private struct PartGroup
    {
        internal InstanceBatchKey Key;
        internal RuntimeMeshBuffers Mesh;
        internal RuntimeMaterialResources Material;
        internal InstanceBatch? Batch, ForegroundBatch;
    }

    private readonly record struct PartGroupKey(int Mesh, int Material, int Part, bool Decal);
    private readonly record struct SelectedLod((EntityId Entity, uint Identity) Object, LevelFade Fade);
}
