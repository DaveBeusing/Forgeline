using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderContracts;

namespace ForgeLine.Presentation;

internal sealed class ChunkDecorationRenderer(SimpleInstanceRenderer renderer) : IDisposable
{
    private readonly ChunkDecorationResidency _residency = new();
    private ChunkDecorationSnapshot? _source;
    private ForgeLine.Simulation.SimulationSessionId _session;
    internal ChunkDecorationDiagnostics Diagnostics { get; private set; }
    /// <summary>The snapshot that holds the present trees and houses, and how many of them the zoom leaves.</summary>
    internal object? Content => _residency.World.CurrentSnapshot;
    internal float SceneryShare { get; private set; }
    internal void Prepare(RtsCamera camera, RenderWorld source, in RenderPreparationRequest request,
        ChunkDecorationRenderSettings settings)
    {
        var snapshot = source.CurrentSnapshot ?? throw new InvalidOperationException("No presentation snapshot.");
        var decorations = snapshot.ChunkDecorations ?? throw new InvalidOperationException("No decoration snapshot.");
        _residency.Prepare(decorations, snapshot.SessionId, camera, request, settings);
        if (!ReferenceEquals(decorations, _source)) renderer.ResetDecorationBindings();
        renderer.DecorationSource = decorations;
        renderer.DecorationSettings = settings;
        renderer.Prepare(camera, _residency.World, request with { Alpha = 1, Shadow = _residency.HasShadowCasters ? request.Shadow : null });
        SceneryShare = decorations.DetailShare(camera);
        _source = decorations; _session = snapshot.SessionId;
        Diagnostics = _residency.Diagnostics;
    }
    internal void Validate(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source,
        GraphicsDirectionalShadowFrame? shadow = null)
    {
        if (!ReferenceEquals(source.CurrentSnapshot?.ChunkDecorations, _source) || source.CurrentSnapshot?.SessionId != _session)
            throw new InvalidOperationException("Prepare the current decoration snapshot before recording.");
        _residency.AssertPrepared(camera, context.Width, context.Height, shadow);
    }
    internal void Render(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source, double? seconds)
    {
        Validate(context, camera, source);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        context.MarkTiming(GraphicsTimingPass.Vegetation);
        renderer.Render(context, camera, _residency.World, 1, seconds);
        context.MarkTiming(GraphicsTimingPass.Objects);
        Diagnostics = _residency.Diagnostics with { Shadow = Diagnostics.Shadow,
            CullingAndAdmissionMilliseconds = renderer.DecorationCullingMilliseconds,
            UploadPackingMilliseconds = renderer.DecorationUploadMilliseconds,
            SubmissionMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, Work = renderer.WorkMetrics, Render = renderer.LastDiagnostics,
            UploadBytes = renderer.SubmissionMetrics.UploadBytes, FrameUploadBytes = renderer.SubmissionMetrics.FrameUploadBytes,
            InstanceBufferBytes = renderer.ResidentInstanceBufferBytes, SharedAssets = renderer.MaterialDiagnostics };
    }
    internal void RenderMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera) => renderer.RenderMotion(context, camera);
    internal void SkipMotion() => renderer.SkipMotion();
    internal void RenderShadow(IGraphicsCommandContext context, RtsCamera camera, RenderWorld source,
        GraphicsDirectionalShadowFrame frame, int casters, int draws, double? seconds)
    {
        Validate(context, camera, source, frame);
        if (!_residency.HasShadowCasters) { Diagnostics = Diagnostics with { Shadow = default }; return; }
        context.MarkTiming(GraphicsTimingPass.VegetationShadows);
        renderer.RenderShadow(context, camera, _residency.World, 1, frame, casters, draws, seconds);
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
