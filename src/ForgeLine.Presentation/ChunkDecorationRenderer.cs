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
    internal ChunkDecorationDiagnostics Diagnostics { get; private set; }
    internal SimpleInstanceRenderer Renderer => renderer;
    internal bool OnCard => _onCard;
    /// <summary>Another object means other trees and houses.</summary>
    internal object? Content => _onCard ? _removals.State : _residency.World.CurrentSnapshot;
    /// <summary>How many items the zoom leaves. The graphics card decides that for every item by its size, not for all of them at once.</summary>
    internal float SceneryShare { get; private set; }

    internal void Prepare(RtsCamera camera, RenderWorld source, in RenderPreparationRequest request,
        ChunkDecorationRenderSettings settings)
    {
        var snapshot = source.CurrentSnapshot ?? throw new InvalidOperationException("No presentation snapshot.");
        var decorations = snapshot.ChunkDecorations ?? throw new InvalidOperationException("No decoration snapshot.");
        _removals.Observe(snapshot, decorations);
        _onCard = renderer.CardMayShowScenery(decorations);
        if (!_onCard) _residency.Prepare(decorations, snapshot.SessionId, camera, request, settings, _removals);
        if (!ReferenceEquals(decorations, _source)) renderer.ResetDecorationBindings();
        renderer.DecorationSource = decorations;
        renderer.DecorationSettings = settings;
        _source = decorations; _session = snapshot.SessionId; _request = request;
        if (_onCard)
        {
            settings.Validate();
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            renderer.PrepareScenery(camera, snapshot, _removals, request);
            SceneryShare = 1;
            int items = renderer.SceneryField!.Count;
            Diagnostics = new(decorations.ChunkCount, decorations.InstanceCount, decorations.ChunkCount, items, decorations.ChunkCount, items, 0, 0,
                renderer.SceneryGraphicsBytes, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds) { Shadow = Diagnostics.Shadow };
            return;
        }
        renderer.LeaveScenery();
        renderer.Prepare(camera, _residency.World, request with { Alpha = 1, Shadow = _residency.HasShadowCasters ? request.Shadow : null });
        SceneryShare = decorations.DetailShare(camera);
        Diagnostics = _residency.Diagnostics;
    }

    internal void Validate(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source,
        GraphicsDirectionalShadowFrame? shadow = null)
    {
        if (!ReferenceEquals(source.CurrentSnapshot?.ChunkDecorations, _source) || source.CurrentSnapshot?.SessionId != _session)
            throw new InvalidOperationException("Prepare the current decoration snapshot before recording.");
        if (_onCard && !renderer.CardShowsScenery(context))
        {
            // A capture has begun after the preparation. It needs everything from the processor.
            _onCard = false;
            renderer.LeaveScenery();
            _residency.Prepare(_source!, _session, camera, _request, renderer.DecorationSettings, _removals);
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
        context.MarkTiming(GraphicsTimingPass.Objects);
        Diagnostics = (_onCard ? Diagnostics with { ResidentInstanceBytes = renderer.SceneryGraphicsBytes } : _residency.Diagnostics) with { Shadow = Diagnostics.Shadow,
            CullingAndAdmissionMilliseconds = renderer.DecorationCullingMilliseconds,
            UploadPackingMilliseconds = renderer.DecorationUploadMilliseconds,
            SubmissionMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, Work = renderer.WorkMetrics, Render = renderer.LastDiagnostics,
            UploadBytes = renderer.SubmissionMetrics.UploadBytes, FrameUploadBytes = renderer.SubmissionMetrics.FrameUploadBytes,
            InstanceBufferBytes = renderer.ResidentInstanceBufferBytes, SharedAssets = renderer.MaterialDiagnostics };
    }

    internal void RenderMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera)
    {
        if (_onCard) renderer.RenderSceneryMotion(context, camera); else renderer.RenderMotion(context, camera);
    }
    internal void SkipMotion() { if (_onCard) renderer.KeepSceneryMotion(); else renderer.SkipMotion(); }
    internal void PlanShadows(in KeptShadowPlan plan) => renderer.PlanShadows(plan);

    internal void RenderShadow(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source,
        GraphicsDirectionalShadowFrame frame, int casters, int draws, double? seconds)
    {
        Validate(context, camera, source, frame);
        if (!_onCard && !_residency.HasShadowCasters) { Diagnostics = Diagnostics with { Shadow = default }; return; }
        context.MarkTiming(GraphicsTimingPass.VegetationShadows);
        if (_onCard) renderer.RenderSceneryShadow(context, frame, casters, draws);
        else renderer.RenderShadow(context, camera, _residency.World, 1, frame, casters, draws, seconds);
        context.MarkTiming(GraphicsTimingPass.ObjectShadows);
        Diagnostics = Diagnostics with { Shadow = renderer.LastShadowDiagnostics };
    }
    internal GraphicsPostFrameBatch[] CapturePostFrameIntent(GraphicsPostFrameRoster roster, int capturedSlot)
        => renderer.CapturePostFrameMainIntent(roster, capturedSlot);
    internal double SelectionMilliseconds => renderer.SelectionMilliseconds;
    internal void Observe(GraphicsDiagnostics diagnostics) => renderer.ObserveFrameDiagnostics(diagnostics);
    internal void Submit() => renderer.Submit();
    internal void Retire() => renderer.Retire();
    public void Dispose() => renderer.Dispose();
}
