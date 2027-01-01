using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Core;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.Presentation.WorldTables;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// In a large world the graphics card chooses what is visible. The processor keeps what changes with every picture:
// effects, marks on the ground, and objects that are so close that their parts move. It draws them like before.
public sealed partial class SimpleInstanceRenderer : ILookSource
{
    /// <summary>In smaller visible workloads the processor is done before the graphics card has started.</summary>
    internal const int SmallestCardWorld = 1024;
    private const float NearConveyor = 140, FarConveyor = 420;

    /// <summary>
    /// For frames that nobody sees: the graphics card chooses even a small scene. That creates its pipelines and memory now.
    /// Otherwise it would happen when the camera first shows many objects, and hold that picture up.
    /// </summary>
    public bool WarmsUp { get; set; }

    private CardSelector? _selector;
    private readonly ObjectSelection? _cardObjects;
    private readonly SelectionBlock? _describer;
    private readonly List<CardGroup> _cardGroups = [];
    private readonly Dictionary<InstanceBatchKey, int> _cardGroupLookup = [];
    private readonly List<int> _cardOrder = [];
    private Comparison<int>? _byPipeline, _bySize;
    private readonly List<uint> _named = [];
    private readonly Dictionary<uint, uint> _markedSlots = [];
    // Whether the graphics card chooses for the current selection, and whether it may do so at all in this picture.
    private bool _cardSelects, _cardRefused, _cardPlacesKept;
    // What the main view of the last picture showed, if the graphics card has chosen it while levels change gradually.
    private (ViewFrustum Frustum, CameraMatrices Matrices)? _earlierCardView, _nextCardView;
    private long _cardSelection;

    /// <summary>For tests: always or never lets the graphics card choose the objects.</summary>
    internal bool? SelectsOnCard { get; set; }
    /// <summary>For tests: with less room every object soon shows its lowest detail.</summary>
    internal int UsualCardRows { get; set; } = CardSelector.UsualRows;
    /// <summary>From farther away nothing covers anything, and asking would only cost time.</summary>
    internal const float FarthestHiding = 600;
    private HiddenObjects? _hidden;
    private bool _leavesOutHidden, _lateListFilled;
    private readonly HidingBenefit _hidingBenefit = new();
    /// <summary>For tests: always or never leaves out covered objects.</summary>
    internal bool? LeavesOutHidden { get; set; }
    internal CardSelector? Selector => _selector;
    internal ObjectSelection? CardObjects => _cardObjects;
    internal int CardGroupCount => _cardGroups.Count;
    internal bool CardSelects => _cardSelects;

    private bool CardMaySelect(RenderWorld world) => _cardObjects is not null && !_cardRefused && !_decorationPass && world.CurrentSnapshot is not null && _contentEvidence is null &&
        (SelectsOnCard ?? WritesFromTables != false && _graphics.MayUseEarlierFrames && HasCardWorkload(world.InstanceCount));

    private bool HasCardWorkload(int roots)
    {
        if (WarmsUp) return true;
        if (roots < SmallestCardWorld) return false;
        // Indirect draws bind every mesh used anywhere in the world, including empty groups. A small main view
        // is cheaper to batch on the processor even when a large world or shadow view lies outside the camera.
        // Use this picture's conservative bounds, never delayed graphics-card counts after a camera/session change.
        for (int view = 0; view < _viewCount; view++)
            if (_views[view].IsMain && _spatialVisibility.HasAtLeastCandidates(_viewFrusta[view], SmallestCardWorld)) return true;
        return false;
    }

    private bool CardUsable(IGraphicsCommandContext context) => SelectsOnCard == true || context.MayUseEarlierFrames;

    /// <summary>Finds the objects that are left for the processor. Returns false if the graphics card has nothing to choose from.</summary>
    private bool PrepareCardSelection(in SelectionInput input)
    {
        FollowTables(input.World);
        ReadOnlySpan<int> slots = _tables.Slots;
        if (!_cardObjects!.Active) _cardObjects.Start(input.World, slots);
        if (_cardObjects.CardObjects == 0) return false;
        _selector ??= new(_graphics);
        _cardObjects.Order(slots);
        Matrix4x4 view = input.Matrices.View;
        float depth = _cardObjects.NearDepth(input.Matrices.Projection.M22 * RtsVisualReference.Height);
        _spatialVisibility.Query(_viewFrusta.AsSpan(0, _viewCount), new Plane(view.M13, view.M23, view.M33, view.M43 + depth),
            _cardObjects.ProcessorBits, _cardObjects.NearBits);
        return true;
    }

    bool ILookSource.Describe(in RenderInstance instance, LookDraft draft)
    {
        // The graphics card shows an object only while its parts are too small to move.
        RenderInstance still = instance with
        {
            MechanicalPose = default, UnitFeature = instance.UnitFeature with { AimYawRadians = 0 }, BuildingFeature = instance.BuildingFeature with { AimYawRadians = 0 }
        };
        bool conveyor = still.ConveyorFeature.IsSpecified;
        (float second, float third, int deepest) = still.UnitFeature.Look == UnitPresentationDamageState.Wreck ? (float.PositiveInfinity, float.PositiveInfinity, 2) :
            still.BuildingFeature.IsConstruction || still.BuildingFeature.IsDestroyed ? (0f, 0f, 0) :
            still.UnitFeature.IsSpecified ? (90f, 28f, 2) : still.BuildingFeature.IsSpecified ? (150f, 45f, 2) :
            conveyor ? (-NearConveyor, -FarConveyor, 2) : still.InfrastructureFeature.IsSpecified || !still.WorldFeature.IsSpecified ? (0f, 0f, 0) : (65f, 18f, 1);
        (draft.SecondLevel, draft.ThirdLevel, draft.Deepest) = (second, third, deepest);
        for (int level = 0; level <= deepest; level++)
        {
            // A size in the middle of the level, where the level before does not matter.
            float diameter = (level == 0 || still.UnitFeature.Look == UnitPresentationDamageState.Wreck ? 1e6f : level == 1 ? (second + third) / 2 : third / 2) / _lodDiameterScale;
            for (int round = 0; ; round++)
            {
                if (round == MaximumLookupRounds) throw new InvalidOperationException("The look asks for new resources without end.");
                bool described = _describer!.Describe(still, _scratches[0], level, conveyor ? 1e6f : diameter);
                if (!_describer.Incomplete)
                {
                    if (!described) return false;
                    break;
                }
                FindMissing(_describer);
            }
            ReadOnlySpan<SelectedPart> parts = _describer!.Parts.Items;
            float radius = PresentationBounds.ResolveLocalHalfExtents(still).Length();
            for (int i = 0; i < parts.Length; i++)
            {
                PartRecord record = _describer.Records[i];
                int number = CardGroupOf(CollectionsMarshal.AsSpan(_describer.Groups)[parts[i].Group], still.UnitFeature.IsSpecified, radius);
                record.Object = (uint)number;
                // Without a mesh a cube takes its place.
                CardGroup group = _cardGroups[number];
                bool mesh = group.Key.UsesRuntimeMesh;
                draft.Add(level, record, mesh ? group.Mesh.Lowest : new(-.5f), mesh ? group.Mesh.Highest : new(.5f));
            }
        }
        return true;
    }

    void ILookSource.Forget() { _cardGroups.Clear(); _cardGroupLookup.Clear(); }

    private int CardGroupOf(in BlockGroup source, bool unit, float radius)
    {
        PartGroup group = CreateGroup(source);
        // Every instance names its own material, so equal meshes share a draw call.
        InstanceBatchKey key = group.Key with { RuntimeMaterialId = default, Kind = unit ? InstanceBatchKind.Foreground : InstanceBatchKind.World };
        if (_cardGroupLookup.TryGetValue(key, out int number))
        {
            _cardGroups[number].Largest = MathF.Max(_cardGroups[number].Largest, radius);
            return number;
        }
        number = _cardGroups.Count;
        _cardGroups.Add(new() { Key = key, Mesh = group.Mesh, Largest = radius });
        _cardGroupLookup.Add(key, number);
        _cardObjects!.Looks.Groups.Set(number, new((uint)(key.UsesRuntimeMesh ? group.Mesh.IndexCount : 36), (uint)(key.UsesRuntimeMesh ? group.Mesh.FirstIndex : 0),
            (key.UsesRuntimeMesh ? GroupTraits.RuntimeMesh : 0) | (key.UsesRuntimeMaterial ? GroupTraits.RuntimeMaterial : 0)));
        return number;
    }

    /// <summary>Lets the graphics card fill the lists of all views. Every view of a picture shares them.</summary>
    private void RunCardSelection(IGraphicsCommandContext context, int maximumCasters)
    {
        if (_cardSelection == Selections) return;
        _cardSelection = Selections;
        for (int view = 0; view < _viewCount; view++) if (_views[view].IsMain) _nextCardView = (_viewFrusta[view], _selectionInput.Matrices);
        _arena.Begin(context.FrameIndex);
        long before = _arena.WrittenBytes;
        _tables.Upload(context, _arena);
        _cardObjects!.Upload(context, _arena, _tables.Changes);

        SelectionInput input = _selectionInput;
        SelectionFrameData frame = _selector!.Frame;
        frame.Clear();
        var moment = WorldMoment.Create(input.Alpha, input.PresentationSeconds, input.Matrices);
        frame.Set(SelectionFrameData.Moment, moment.Alpha); frame.Set(SelectionFrameData.ViewScale, moment.ViewScale);
        frame.Set(SelectionFrameData.LevelScale, _lodDiameterScale); frame.Set(SelectionFrameData.ViewDepth, moment.ViewDepth);
        frame.Set(SelectionFrameData.Wind, moment.Wind.X); frame.Set(SelectionFrameData.Wind + 1, moment.Wind.Y);
        frame.Set(SelectionFrameData.SceneryShare, _selectionFrame.SceneryShare); frame.Set(SelectionFrameData.UnitShare, _selectionFrame.UnitShare);
        frame.Set(SelectionFrameData.Camera, _selectionFrame.CameraPosition);
        frame.Set(SelectionFrameData.PlantDistance, _vegetation.MaximumDistanceMeters * _vegetation.MaximumDistanceMeters);
        int casters = (int)Math.Min(maximumCasters, Math.Max(_cardObjects.MostParts, 1)), shadows = 0, last = 0;
        for (int view = 0; view < _viewCount; view++)
        {
            int target = CardViewOf(view);
            frame.SetView(target, _viewFrusta[view], _views[view].ViewProjection, _views[view].SmallestCaster);
            last = Math.Max(last, target);
            if (target != CardView.Main) shadows++;
            int cascade = target - CardView.FirstShadow;
            if (target != CardView.Main && _shadowPlan.Keeps(cascade)) frame.SetKept(target, _shadowPlan.Renews(cascade) ? 2u : 1);
        }
        frame.SetKeptBefore(_keptBefore);
        _keptBefore = _shadowPlan.Renewed;
        frame[SelectionFrameData.FadeClock] = _fadeClock;
        frame[3] = (uint)last + 1; frame[SelectionFrameData.Casters] = (uint)casters;

        int main = checked((int)Math.Min(_cardObjects.MostParts * (_fadeClock != 0 ? 2L : 1), Math.Max(UsualCardRows, _cardObjects.FewestParts)));
        for (int view = 0; view < _viewCount; view++) if (_views[view].IsMain) frame.SetDepth(_views[view].ViewProjection);
        long rows = main + (long)shadows * casters;
        MarkObjects(input.World);
        _leavesOutHidden = _selectionFrame.MainViews != 0 && context.CanReadSceneDepth && input.Camera.Distance <= FarthestHiding &&
            (LeavesOutHidden ?? _hidingBenefit.Next(_selector.Counts));
        _lateListFilled = false;
        frame[SelectionFrameData.Player] = _highlights.Player;
        if (_silhouettePipeline is not null && _highlights.Active)
        {
            _highlights.Describe(frame, new Vector2(2f / input.Width, 2f / input.Height));
            rows += Math.Min(_cardObjects.MostUnitParts, main) + (long)_markedSlots.Count * _cardObjects.Looks.MostParts * _highlights.OutlineDirections.Length;
        }
        bool motion = _motionPipeline is not null && _selectionFrame.MainViews != 0;
        _selector.Run(context, _arena, _tables, _cardObjects, _cardGroups.Count, CollectionsMarshal.AsSpan(_named), checked((int)rows), main,
            motion ? checked((uint)_motionPicture) : 0, _leavesOutHidden);
        _cardPlacesKept |= motion;
        CountUpload(_arena.WrittenBytes - before);
    }

    // The first list is drawn. What it does not cover follows in the second.
    private void FillLateList(IGraphicsCommandContext context)
    {
        if (_lateListFilled) return;
        _lateListFilled = true;
        (_hidden ??= new(_graphics)).Read(context);
        long before = _arena.WrittenBytes;
        _selector!.RunLate(context, _arena, _tables, _cardObjects!, _hidden.Depth);
        CountUpload(_arena.WrittenBytes - before);
    }

    private int CardViewOf(int view)
    {
        if (_views[view].IsMain) return CardView.Main;
        int shadow = CardView.FirstShadow;
        for (int earlier = 0; earlier < view; earlier++) if (!_views[earlier].IsMain) shadow++;
        return shadow;
    }

    // Lists what the processor draws itself, and what the player has selected or points at.
    private void MarkObjects(RenderWorld world)
    {
        const uint claimed = 1, marked = 2, pointed = 4;
        const int levelShift = 3, fromShift = 5, ageShift = 7;
        _named.Clear(); _markedSlots.Clear();
        for (int i = 0; i < _activeBlocks; i++)
            foreach ((int index, LevelFade fade) in CollectionsMarshal.AsSpan(_blocks[i].Claimed))
            {
                _named.Add((uint)_tables.SlotOf(index));
                _named.Add(claimed | (uint)fade.Level << levelShift | (uint)fade.From << fromShift | (uint)Math.Min(255, fade.ShareAt(_fadeClock) * LevelFade.Milliseconds) << ageShift);
            }
        if (_silhouettePipeline is null || !_highlights.Active) return;
        foreach (EntityId entity in _highlights.Selected) Mark(entity, marked);
        foreach (EntityId entity in _highlights.Pointed) Mark(entity, pointed);
        foreach ((uint slot, uint marks) in _markedSlots) { _named.Add(slot); _named.Add(marks); }

        void Mark(EntityId entity, uint mark)
        {
            if (world.FindCurrent(entity) is not (>= 0 and int index)) return;
            CollectionsMarshal.GetValueRefOrAddDefault(_markedSlots, (uint)_tables.SlotOf(index), out _) |= mark;
        }
    }

    private void BindCardRows(IGraphicsCommandContext context) => context.SetVertexBuffer(_selector!.Rows, InstanceStride, 0, inputSlot: 1);

    /// <summary>Draws one group of a view. The number of its instances is only known to the graphics card.</summary>
    private void DrawCardGroup(IGraphicsCommandContext context, int view, InstanceBatchKind stage, int number, bool late = false, bool still = false)
    {
        int list = still ? CardView.Still + CardViewOf(view) - CardView.FirstShadow : late ? CardView.Late : stage switch { InstanceBatchKind.Silhouette => CardView.Silhouette, InstanceBatchKind.Outline => CardView.Outline, _ => CardViewOf(view) };
        BindMesh(context, _cardGroups[number]);
        context.DrawIndexedIndirect(_selector!.Arguments, 1, _selector.ArgumentOffset(list, number));
    }

    private void CollectCardGroups(InstanceBatchKind stage, bool highlighting, int maximum)
    {
        _cardOrder.Clear();
        for (int number = 0; number < _cardGroups.Count; number++)
        {
            if (_cardObjects!.Looks.UsesOf(number) == 0) continue;
            bool unit = _cardGroups[number].Key.Kind == InstanceBatchKind.Foreground;
            if (stage == InstanceBatchKind.World ? !unit || !highlighting : unit && stage != InstanceBatchKind.Decal) _cardOrder.Add(number);
        }
        if (_cardOrder.Count <= maximum)
        {
            // All groups of one pipeline follow each other.
            _cardOrder.Sort(_byPipeline ??= (left, right) => _cardGroups[right].Key.UsesRuntimeMaterial.CompareTo(_cardGroups[left].Key.UsesRuntimeMaterial) is not 0 and int kind
                ? kind : left.CompareTo(right));
            return;
        }
        // If there are too many draw calls, the ones with the largest objects stay.
        _cardOrder.Sort(_bySize ??= (left, right) => _cardGroups[right].Largest.CompareTo(_cardGroups[left].Largest) is not 0 and int order ? order : left.CompareTo(right));
        maximum = Math.Max(0, maximum);
        _cardOrder.RemoveRange(maximum, _cardOrder.Count - maximum);
    }

    private void BindMesh(IGraphicsCommandContext context, CardGroup group)
    {
        bool runtime = group.Key.UsesRuntimeMesh;
        context.SetVertexBuffer(runtime ? group.Mesh.VertexBuffer : _vertexBuffer, runtime ? group.Mesh.VertexStride : FallbackVertexStride);
        context.SetIndexBuffer(runtime ? group.Mesh.IndexBuffer : _indexBuffer, runtime ? GraphicsIndexFormat.ThirtyTwoBit : GraphicsIndexFormat.SixteenBit);
    }

    private void DrawCardMotion(IGraphicsCommandContext context)
    {
        CollectCardGroups(InstanceBatchKind.World, highlighting: false, int.MaxValue);
        context.SetVertexBuffer(_selector!.MotionRows, MotionStride, 0, inputSlot: 1);
        foreach (int number in _cardOrder)
        {
            BindMesh(context, _cardGroups[number]);
            context.DrawIndexedIndirect(_selector.Arguments, 1, _selector.ArgumentOffset(CardView.Motion, number));
        }
    }

    // The counts are those of the last picture that the graphics card has finished.
    private InstanceRenderDiagnostics AddCardCounts(in InstanceRenderDiagnostics own, int view)
    {
        if (view != CardView.Main) return own with { RuntimeMeshInstances = own.RuntimeMeshInstances + _selector!.PartsIn(view) };
        CardCounts counts = _selector!.Counts;
        return own with
        {
            CompletedGraphicsCardDrawCalls = counts.Draws,
            CompletedGraphicsCardHighlightDrawCalls = counts.HighlightDraws,
            CompletedGraphicsCardLateDrawCalls = counts.LateDraws,
            CompletedGraphicsCardEmptyDrawCalls = counts.SubmittedDraws + counts.SubmittedHighlights - counts.Draws - counts.LateDraws - counts.HighlightDraws,
            VisibleInstances = own.VisibleInstances + counts.Visible, CulledInstances = Math.Max(0, own.CulledInstances - counts.Visible),
            HighLodInstances = own.HighLodInstances + counts.Level0, ReducedLodInstances = own.ReducedLodInstances + counts.Level1 + counts.Level2,
            Lod1Instances = own.Lod1Instances + counts.Level1, Lod2Instances = own.Lod2Instances + counts.Level2,
            RuntimeMeshInstances = own.RuntimeMeshInstances + counts.Meshes, TexturedRuntimeMeshInstances = own.TexturedRuntimeMeshInstances + counts.Textured,
            FallbackMeshInstances = own.FallbackMeshInstances + Math.Max(0, counts.Parts - counts.HiddenParts - counts.Meshes), HiddenInstances = counts.Hidden, ChosenByGraphicsCard = counts.Visible, DetailReduced = counts.Reduced
        };
    }

    private sealed class CardGroup
    {
        internal InstanceBatchKey Key;
        internal RuntimeMeshBuffers Mesh;
        internal float Largest;
    }
}
