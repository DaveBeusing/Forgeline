using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderContracts;

namespace ForgeLine.Presentation;

/// <summary>
/// Draws the scenery of a map. Normally the graphics card chooses the visible items from the whole map. Small maps, captured
/// frames and devices without compute shaders use the processor, which expands the chunks around the camera.
/// </summary>
internal sealed class ChunkDecorationRenderer(SimpleInstanceRenderer renderer) : IDisposable
{
    private readonly ChunkDecorationResidency _residency = new();
    private readonly SceneryRemovals _removals = new();
    private ChunkDecorationSnapshot? _source;
    private ForgeLine.Simulation.SimulationSessionId _session;
    private RenderPreparationRequest _request;
    private bool _onCard;
    private object? _content;
    private object? _contentRemovals, _contentBuildings, _contentCpuWorld;
    private readonly SettlementBuildingTransitions _transitions = new();
    private readonly BattleLitter _litter = new();
    private readonly RenderWorld _transitionWorld = new();
    private readonly PresentationSnapshotBuffer _transitionSnapshots = new();
    private ForgeLine.Core.FactionId _transitionFaction;
    private SimpleInstanceRenderer? _transitionRenderer;
    private bool _hasTransitions;
    private RenderInstance[] _transitionParts = [];
    internal ChunkDecorationDiagnostics Diagnostics { get; private set; }
    internal SimpleInstanceRenderer Renderer => renderer;
    internal bool OnCard => _onCard;
    /// <summary>Another object means other trees and houses.</summary>
    internal object? Content => _onCard || _hasTransitions ? _content : _residency.World.CurrentSnapshot;
    /// <summary>How many items the zoom leaves. The graphics card decides that for every item by its size, not for all of them at once.</summary>
    internal float SceneryShare { get; private set; }

    internal void Prepare(RtsCamera camera, RenderWorld source, in RenderPreparationRequest request,
        ChunkDecorationRenderSettings settings)
    {
        long prepareStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var snapshot = source.CurrentSnapshot ?? throw new InvalidOperationException("No presentation snapshot.");
        var decorations = snapshot.ChunkDecorations ?? throw new InvalidOperationException("No decoration snapshot.");
        _removals.Observe(snapshot, decorations);
        _removals.Advance(snapshot.Tick.Value - 1 + (double)request.Alpha, snapshot.TickDuration.TotalSeconds);
        if (!ReferenceEquals(_contentRemovals, _removals.ShadowState) || !ReferenceEquals(_contentBuildings, snapshot.SettlementDamage))
        {
            _contentRemovals = _removals.ShadowState; _contentBuildings = snapshot.SettlementDamage; _content = new object();
        }
        _onCard = renderer.CardMayShowScenery(decorations);
        bool hadTransitions = _hasTransitions;
        _transitions.Prepare(snapshot, camera.Position, renderer.AnimateCollapses);
        _litter.Prepare(snapshot.GroundMarks, camera.Target);
        RenderInstance[] parts = _transitions.CaptureCollapseParts();
        if (_litter.Parts.Length > 0) parts = parts.Length == 0 ? _litter.Parts : [.. parts, .. _litter.Parts];
        bool partsChanged = !parts.AsSpan().SequenceEqual(_transitionParts);
        _hasTransitions = parts.Length > 0;
        if (_hasTransitions)
        {
            _transitionRenderer ??= renderer.CreateDecorationCompanion();
            var previous = _transitionWorld.CurrentSnapshot;
            var faction = snapshot.SettlementDamage?.Faction ?? default;
            bool resetHistory = !hadTransitions || !ReferenceEquals(decorations, _source) || previous is null ||
                previous.SessionId != snapshot.SessionId || previous.Tick > snapshot.Tick || faction != _transitionFaction;
            if (partsChanged || resetHistory)
            {
                var next = new PresentationSnapshot(snapshot.Tick, snapshot.TickDuration, 0, parts, sessionId: snapshot.SessionId);
                _transitionSnapshots.Publish(next);
                if (resetHistory) _transitionWorld.Replace(next);
                else _transitionWorld.Update(_transitionSnapshots);
                _transitionFaction = faction;
                _transitionParts = parts;
            }
            _transitionRenderer.Prepare(camera, _transitionWorld, request with { Alpha = 1 });
            // Animated sections can change the shadow even when the final rubble mesh is unchanged.
            if (partsChanged) _content = new object();
        }
        else
        {
            if (hadTransitions)
            {
                _content = new object();
                var empty = new PresentationSnapshot(snapshot.Tick, snapshot.TickDuration, 0, [], sessionId: snapshot.SessionId);
                _transitionSnapshots.Publish(empty); _transitionWorld.Replace(empty);
            }
            _transitionParts = [];
            _transitionRenderer?.SkipMotion();
        }
        if (!_onCard) _residency.Prepare(decorations, snapshot.SessionId, camera, request, settings, _removals, snapshot.SettlementDamage);
        if (!_onCard && !ReferenceEquals(_contentCpuWorld, _residency.World.CurrentSnapshot))
        {
            _contentCpuWorld = _residency.World.CurrentSnapshot; _content = new object();
        }
        if (!ReferenceEquals(decorations, _source)) renderer.ResetDecorationBindings();
        renderer.DecorationSource = decorations;
        renderer.DecorationSettings = settings;
        _source = decorations; _session = snapshot.SessionId; _request = request;
        if (_onCard)
        {
            settings.Validate();
            renderer.PrepareScenery(camera, snapshot, _removals, request);
            SceneryShare = 1;
            int items = renderer.SceneryField!.Count;
            Diagnostics = new(decorations.ChunkCount, decorations.InstanceCount, decorations.ChunkCount, items, decorations.ChunkCount, items, 0, 0,
                renderer.SceneryGraphicsBytes, System.Diagnostics.Stopwatch.GetElapsedTime(prepareStarted).TotalMilliseconds) { Shadow = Diagnostics.Shadow };
            return;
        }
        renderer.LeaveScenery();
        renderer.Prepare(camera, _residency.World, request with { Alpha = 1, Shadow = _residency.HasShadowCasters ? request.Shadow : null });
        SceneryShare = decorations.DetailShare(camera);
        Diagnostics = _residency.Diagnostics with { PreparationMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(prepareStarted).TotalMilliseconds };
    }

    internal void Validate(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source,
        GraphicsDirectionalShadowFrame? shadow = null)
    {
        if (!ReferenceEquals(source.CurrentSnapshot?.ChunkDecorations, _source) || source.CurrentSnapshot?.SessionId != _session ||
            !ReferenceEquals(source.CurrentSnapshot?.SettlementDamage, _contentBuildings))
            throw new InvalidOperationException("Prepare the current decoration snapshot before recording.");
        if (_onCard && !renderer.CardShowsScenery(context))
        {
            // A capture has begun after the preparation. It needs everything from the processor.
            _onCard = false;
            renderer.LeaveScenery();
            _residency.Prepare(_source!, _session, camera, _request, renderer.DecorationSettings, _removals,
                source.CurrentSnapshot!.SettlementDamage);
            renderer.SelectInstead(camera, _residency.World, _request with { Shadow = _residency.HasShadowCasters ? _request.Shadow : null });
        }
        if (_onCard) renderer.AssertSceneryPrepared(camera, context.Width, context.Height, shadow);
        else _residency.AssertPrepared(camera, context.Width, context.Height, shadow);
    }

    internal void Render(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source, double? seconds)
    {
        Validate(context, camera, source);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        context.MarkTiming(GraphicsTimingPass.Vegetation);
        if (_onCard) renderer.RenderScenery(context);
        else renderer.Render(context, camera, _residency.World, 1, seconds);
        if (_hasTransitions) _transitionRenderer!.Render(context, camera, _transitionWorld, 1, seconds);
        context.MarkTiming(GraphicsTimingPass.Objects);
        Diagnostics = (_onCard ? Diagnostics with { ResidentInstanceBytes = renderer.SceneryGraphicsBytes } : _residency.Diagnostics) with { Shadow = Diagnostics.Shadow,
            PreparationMilliseconds = Diagnostics.PreparationMilliseconds,
            CullingAndAdmissionMilliseconds = renderer.DecorationCullingMilliseconds,
            UploadPackingMilliseconds = renderer.DecorationUploadMilliseconds,
            SubmissionMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            Work = Combine(renderer.WorkMetrics, _hasTransitions ? _transitionRenderer!.WorkMetrics : default),
            Render = Combine(renderer.LastDiagnostics, _hasTransitions ? _transitionRenderer!.LastDiagnostics : default),
            UploadBytes = renderer.SubmissionMetrics.UploadBytes + (_hasTransitions ? _transitionRenderer!.SubmissionMetrics.UploadBytes : 0),
            FrameUploadBytes = renderer.SubmissionMetrics.FrameUploadBytes + (_hasTransitions ? _transitionRenderer!.SubmissionMetrics.FrameUploadBytes : 0),
            InstanceBufferBytes = renderer.ResidentInstanceBufferBytes + (_transitionRenderer?.ResidentInstanceBufferBytes ?? 0),
            SharedAssets = renderer.MaterialDiagnostics,
            SettlementInstances = _transitionParts.Length, SettlementRender = _hasTransitions ? _transitionRenderer!.LastDiagnostics : default,
            SettlementShadow = Diagnostics.SettlementShadow,
            SettlementInstanceBufferBytes = _transitionRenderer?.ResidentInstanceBufferBytes ?? 0,
            SettlementAssets = _transitionRenderer?.MaterialDiagnostics ?? default };
    }

    internal void RenderMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera)
    {
        if (_onCard) renderer.RenderSceneryMotion(context, camera); else renderer.RenderMotion(context, camera);
        if (_hasTransitions) _transitionRenderer!.RenderMotion(context, camera);
    }
    internal void SkipMotion() { if (_onCard) renderer.KeepSceneryMotion(); else renderer.SkipMotion(); _transitionRenderer?.SkipMotion(); }
    internal void PlanShadows(in KeptShadowPlan plan) { renderer.PlanShadows(plan); _transitionRenderer?.PlanShadows(plan); }

    internal void RenderShadow(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source,
        GraphicsDirectionalShadowFrame frame, int casters, int draws, double? seconds)
    {
        Validate(context, camera, source, frame);
        if (!_onCard && !_residency.HasShadowCasters && !_hasTransitions) { Diagnostics = Diagnostics with { Shadow = default }; return; }
        context.MarkTiming(GraphicsTimingPass.VegetationShadows);
        // Sections share the caller's limits with ordinary scenery; they cannot create a second caster/draw budget.
        int sectionCasters = _hasTransitions ? Math.Min(casters, _transitionParts.Count(ChunkDecorationChunk.CastsShadow)) : 0;
        int sectionDraws = sectionCasters > 0 ? Math.Min(draws, sectionCasters * 2) : 0;
        if (_onCard) renderer.RenderSceneryShadow(context, frame, casters - sectionCasters, draws - sectionDraws);
        else if (_residency.HasShadowCasters) renderer.RenderShadow(context, camera, _residency.World, 1, frame, casters - sectionCasters, draws - sectionDraws, seconds);
        if (sectionCasters > 0 && sectionDraws > 0)
            _transitionRenderer!.RenderShadow(context, camera, _transitionWorld, 1, frame, sectionCasters, sectionDraws, seconds);
        context.MarkTiming(GraphicsTimingPass.ObjectShadows);
        InstanceRenderDiagnostics sections = sectionCasters > 0 && sectionDraws > 0 ? _transitionRenderer!.LastShadowDiagnostics : default;
        Diagnostics = Diagnostics with { Shadow = Combine(_onCard || _residency.HasShadowCasters ? renderer.LastShadowDiagnostics : default, sections),
            SettlementShadow = sections };
    }
    internal GraphicsPostFrameBatch[] CapturePostFrameIntent(GraphicsPostFrameRoster roster, int capturedSlot)
        => _hasTransitions ? [.. renderer.CapturePostFrameMainIntent(roster, capturedSlot), .. _transitionRenderer!.CapturePostFrameMainIntent(roster, capturedSlot)]
            : renderer.CapturePostFrameMainIntent(roster, capturedSlot);
    internal double SelectionMilliseconds => renderer.SelectionMilliseconds + (_hasTransitions ? _transitionRenderer!.SelectionMilliseconds : 0);
    internal void Observe(GraphicsDiagnostics diagnostics) { renderer.ObserveFrameDiagnostics(diagnostics); _transitionRenderer?.ObserveFrameDiagnostics(diagnostics); }
    internal void Submit() { renderer.Submit(); _transitionRenderer?.Submit(); }
    internal void Retire() { renderer.Retire(); _transitionRenderer?.Retire(); }
    public void Dispose() { renderer.Dispose(); _transitionRenderer?.Dispose(); _transitions.Clear(); _litter.Clear(); _transitionParts = []; }

    private static InstanceRenderDiagnostics Combine(in InstanceRenderDiagnostics a, in InstanceRenderDiagnostics b) =>
        a with { TotalInstances = a.TotalInstances + b.TotalInstances, VisibleInstances = a.VisibleInstances + b.VisibleInstances,
            CulledInstances = a.CulledInstances + b.CulledInstances, DrawCalls = a.DrawCalls + b.DrawCalls,
            HighLodInstances = a.HighLodInstances + b.HighLodInstances, ReducedLodInstances = a.ReducedLodInstances + b.ReducedLodInstances,
            RuntimeMeshInstances = a.RuntimeMeshInstances + b.RuntimeMeshInstances, TexturedRuntimeMeshInstances = a.TexturedRuntimeMeshInstances + b.TexturedRuntimeMeshInstances,
            FallbackMeshInstances = a.FallbackMeshInstances + b.FallbackMeshInstances, Lod1Instances = a.Lod1Instances + b.Lod1Instances,
            Lod2Instances = a.Lod2Instances + b.Lod2Instances, InstanceBoundsTests = a.InstanceBoundsTests + b.InstanceBoundsTests,
            DetailReduced = a.DetailReduced || b.DetailReduced };

    private static ForgeLine.Presentation.RenderSubmission.SubmissionWorkMetrics Combine(
        in ForgeLine.Presentation.RenderSubmission.SubmissionWorkMetrics a,
        in ForgeLine.Presentation.RenderSubmission.SubmissionWorkMetrics b) =>
        new(a.SnapshotRoots + b.SnapshotRoots, a.Candidates + b.Candidates, a.Interpolations + b.Interpolations,
            a.PoseCacheHits + b.PoseCacheHits, a.BoundsTests + b.BoundsTests, a.MeshResolutions + b.MeshResolutions,
            a.MaterialResolutions + b.MaterialResolutions, a.AcceptedRoots + b.AcceptedRoots,
            a.UploadedParts + b.UploadedParts, a.DrawnParts + b.DrawnParts, a.PipelineBindings + b.PipelineBindings, a.TextureBindings + b.TextureBindings)
        { DrawnRoots = a.DrawnRoots + b.DrawnRoots, PreparedRootBytes = a.PreparedRootBytes + b.PreparedRootBytes,
            SpatialIndexBytes = a.SpatialIndexBytes + b.SpatialIndexBytes };
}
