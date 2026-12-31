using System.Diagnostics;
using System.Runtime.CompilerServices;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Presentation.RenderContracts;
using ForgeLine.Graphics.RenderContracts;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.World;
using ForgeLine.Core;
using ForgeLine.Jobs;

namespace ForgeLine.Presentation;

public sealed partial class SimpleInstanceRenderer : IDisposable
{
    private const int MatrixRootConstantCount = 16;
    private const int RootConstantCount =
        MatrixRootConstantCount +
        SceneLightingSettings.ShaderConstantCount + 6;
    private const int FallbackVertexStride = 48;
    private const int InstanceStride = 112;
    private const int MinimumInstanceCapacity = 64;
    private const int MaximumRetainedScratchInstances = 65_536;
    private const int MaximumRetainedScratchBatches = 256;
    private const int MaximumRetainedBatchSlots = MaximumRetainedScratchBatches * 4;

    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsPipeline _pipeline;
    private readonly IGraphicsPipeline? _shadowPipeline;
    private readonly IGraphicsPipeline? _texturedPipeline;
    private readonly IGraphicsPipeline? _decalPipeline;
    private readonly IGraphicsPipeline? _foliagePipeline;
    private readonly IGraphicsPipeline? _foliageShadowPipeline;
    private readonly IGraphicsPipeline? _cardPipeline, _foliageCardPipeline, _cardShadowPipeline;
    private readonly IGraphicsBuffer _vertexBuffer;
    private readonly IGraphicsBuffer _indexBuffer;
    private readonly RenderAssetSession? _runtimeAssets;
    private readonly SceneLightingSettings _lighting;
    // The low sides of a flat road take the light of the ground. Lit by themselves they turn into a broken dark line.
    private const float GroundLit = -1;
    // Craters and stains are a part of the materials, see SurfaceMarks.hlsli.
    private readonly bool _marks;
    /// <summary>Marks things of the map that moss may grow on. The shader never sees it as light.</summary>
    private const float OldThing = .0005f;
    private readonly float _lodDiameterScale;
    private readonly bool _vegetationMotion;
    private readonly bool _clusterCulling;
    private readonly VegetationRenderSettings _vegetation;
    private readonly ConditionalWeakTable<RenderWorld, WorldLodHistory> _worldLods = new();
    private CameraLodHistory? _activeLodHistory;
    private readonly SpatialSubmissionIndex _spatialVisibility = new();
    private readonly SubmissionFrameCache _preparedRoots = new();
    private int _meshResolutions, _materialResolutions, _selectionInterpolations, _selectionPoseHits;
    /// <summary>Without animation a destroyed building changes to its wreck at once.</summary>
    public bool AnimateCollapses { get; set; } = true;

    public SubmissionWorkMetrics WorkMetrics { get; private set; }

    private long _snapshotIndexBytes;
    private bool _disposed;

    /// <summary>
    /// Helpers for the preparation of frames. Three processors stay free for the render thread itself, the running
    /// tick and the snapshot that is prepared beside it.
    /// </summary>
    public static int HelpersFor(int processors) => Math.Clamp(processors - 3, 0, 7);

    /// <param name="workers">Shares the preparation of large scenes. It is not disposed with the renderer.</param>
    public SimpleInstanceRenderer(
        IGraphicsDevice graphics,
        RuntimeAssetCatalog? runtimeAssets = null,
        SceneLightingSettings? lighting = null, float lodDiameterScale = 1, TextureDetailQuality textureDetail = TextureDetailQuality.Full,
        bool vegetationMotion = true, WorldEnvironmentSettings? environment = null, VegetationRenderSettings? vegetation = null, bool clusterCulling = true, bool unitHighlights = false,
        WorkerTeam? workers = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);

        _lighting =
            lighting ??
            SceneLightingSettings.Default;
        _lighting.Validate();
        if (!float.IsFinite(lodDiameterScale) || lodDiameterScale is < .8f or > 1.25f)
            throw new ArgumentOutOfRangeException(nameof(lodDiameterScale));
        _lodDiameterScale = lodDiameterScale;
        _vegetationMotion = vegetationMotion;
        _clusterCulling = clusterCulling;
        WorldEnvironmentSettings appearance = (environment ?? new()) with { ReceivesLocalLights = graphics.LocalLights.Enabled, ReceivesMarks = graphics.LocalLights.Marks > 0 };
        _marks = appearance.ReceivesMarks;
        appearance.Validate();
        _vegetation = vegetation ?? new();
        _vegetation.Validate();

        _decorationCatalog = runtimeAssets;
        _decorationFactory = () => new SimpleInstanceRenderer(graphics, runtimeAssets, lighting, lodDiameterScale, textureDetail,
            vegetationMotion, environment, vegetation, clusterCulling, workers: workers) { _decorationPass = true, Dust = Dust };
        _graphics = graphics;
        _workers = workers;
        _poses = new(graphics);
        _selectionWork = new(this); _gatherWork = new(this); _tableWork = new(this);
        if (graphics.SupportsCompute && clusterCulling)
        {
            _describer = new(this);
            _cardObjects = new(this, _vegetation, vegetationMotion, lodDiameterScale);
        }
        _tables = new(graphics, _cardObjects); _arena = new(graphics);
        _scratches = new SelectionScratch[workers?.Size ?? 1];
        for (int i = 0; i < _scratches.Length; i++) _scratches[i] = new();
        try
        {
            _pipeline = InstanceMaterialPipeline.CreatePipeline(graphics, appearance);
            if (graphics.DirectionalShadows.Enabled) _shadowPipeline = DirectionalShadowCasterPipeline.Create(graphics);
            if (graphics.TemporalAntialiasing) _motionPipeline = InstanceMotionPipeline.Create(graphics);
            if (graphics.SupportsCompute) _tableViews = new(graphics, motion: _motionPipeline is not null);
            if (unitHighlights)
            {
                _silhouettePipeline = UnitHighlightPipeline.Create(graphics, hiddenOnly: true);
                _outlinePipeline = UnitHighlightPipeline.Create(graphics, hiddenOnly: false);
            }
            _runtimeAssets =
                runtimeAssets is null
                    ? null
                    : new RenderAssetSession(
                        graphics,
                        runtimeAssets, textureDetail);
            _streams = _runtimeAssets?.Streamer is not null;
            _texturedPipeline =
                _runtimeAssets is null
                    ? null
                    : InstanceMaterialPipeline.CreateTexturedPipeline(
                        graphics, appearance);
            if (_runtimeAssets is not null)
            {
                CreatePosedPipelines(graphics, appearance, unitHighlights);
                _decalPipeline = DecalMaterialPipeline.Create(graphics, appearance);
                _foliagePipeline = FoliageMaterialPipeline.Create(graphics, appearance);
                _cardPipeline = ViewCardPipeline.Create(graphics, appearance, foliage: false);
                _foliageCardPipeline = ViewCardPipeline.Create(graphics, appearance, foliage: true);
                if (graphics.DirectionalShadows.Enabled)
                {
                    _foliageShadowPipeline = DirectionalShadowCasterPipeline.Create(graphics, foliage: true);
                    _cardShadowPipeline = DirectionalShadowCasterPipeline.Create(graphics, views: true);
                }
            }

            SimpleVertex[] vertices =
            [
                new(-0.5f, -0.5f, -0.5f,  0.0f,  0.0f, -1.0f, 0.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f, -0.5f, -0.5f,  0.0f,  0.0f, -1.0f, 1.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f,  0.5f, -0.5f,  0.0f,  0.0f, -1.0f, 1.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new(-0.5f,  0.5f, -0.5f,  0.0f,  0.0f, -1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),

            new(-0.5f, -0.5f,  0.5f,  0.0f,  0.0f,  1.0f, 0.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f, -0.5f,  0.5f,  0.0f,  0.0f,  1.0f, 1.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f,  0.5f,  0.5f,  0.0f,  0.0f,  1.0f, 1.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new(-0.5f,  0.5f,  0.5f,  0.0f,  0.0f,  1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),

            new(-0.5f, -0.5f, -0.5f,  0.0f, -1.0f,  0.0f, 0.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f, -0.5f, -0.5f,  0.0f, -1.0f,  0.0f, 1.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f, -0.5f,  0.5f,  0.0f, -1.0f,  0.0f, 1.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new(-0.5f, -0.5f,  0.5f,  0.0f, -1.0f,  0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),

            new(-0.5f,  0.5f, -0.5f,  0.0f,  1.0f,  0.0f, 0.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new(-0.5f,  0.5f,  0.5f,  0.0f,  1.0f,  0.0f, 1.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f,  0.5f,  0.5f,  0.0f,  1.0f,  0.0f, 1.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),
            new( 0.5f,  0.5f, -0.5f,  0.0f,  1.0f,  0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f),

            new( 0.5f, -0.5f, -0.5f,  1.0f,  0.0f,  0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f, 1.0f),
            new( 0.5f,  0.5f, -0.5f,  1.0f,  0.0f,  0.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f, 1.0f),
            new( 0.5f,  0.5f,  0.5f,  1.0f,  0.0f,  0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 1.0f),
            new( 0.5f, -0.5f,  0.5f,  1.0f,  0.0f,  0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 1.0f),

            new(-0.5f, -0.5f, -0.5f, -1.0f,  0.0f,  0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f, 1.0f),
            new(-0.5f, -0.5f,  0.5f, -1.0f,  0.0f,  0.0f, 1.0f, 1.0f, 0.0f, 0.0f, 1.0f, 1.0f),
            new(-0.5f,  0.5f,  0.5f, -1.0f,  0.0f,  0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 1.0f),
            new(-0.5f,  0.5f, -0.5f, -1.0f,  0.0f,  0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 1.0f)
            ];

            ushort[] indices =
            [
                 0,  2,  1,  0,  3,  2,
             4,  5,  6,  4,  6,  7,
             8,  9, 10,  8, 10, 11,
            12, 13, 14, 12, 14, 15,
            16, 17, 18, 16, 18, 19,
            20, 21, 22, 20, 22, 23
            ];

            _vertexBuffer = graphics.CreateInitializedStaticBuffer(
                new(checked((ulong)vertices.Length * FallbackVertexStride), StaticGraphicsBufferUsage.Vertex),
                MemoryMarshal.AsBytes(vertices.AsSpan()));
            _indexBuffer = graphics.CreateInitializedStaticBuffer(
                new(checked((ulong)indices.Length * sizeof(ushort)), StaticGraphicsBufferUsage.Index),
                MemoryMarshal.AsBytes(indices.AsSpan()));
        }
        catch
        {
            _indexBuffer?.Dispose();
            _vertexBuffer?.Dispose();
            _texturedPipeline?.Dispose();
            _decalPipeline?.Dispose(); _foliagePipeline?.Dispose(); _foliageShadowPipeline?.Dispose();
            _cardPipeline?.Dispose(); _foliageCardPipeline?.Dispose(); _cardShadowPipeline?.Dispose();
            _runtimeAssets?.Dispose();
            _pipeline?.Dispose();
            _shadowPipeline?.Dispose();
            _silhouettePipeline?.Dispose();
            _outlinePipeline?.Dispose();
            _motionPipeline?.Dispose();
            ReleasePosedPipelines();
            _tableViews?.Dispose();
            throw;
        }
    }

    public bool AssetsPrepared => _runtimeAssets?.IsPrepared == true;
    public RenderAssetFrameMetrics? AssetFrameMetrics => _runtimeAssets?.Metrics;

    public void ObserveFrameDiagnostics(GraphicsDiagnostics diagnostics)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(diagnostics);
        _runtimeAssets?.ObserveFrameDiagnostics(diagnostics);
        _decorations?.Observe(diagnostics);
    }

    public void Prepare(RtsCamera camera, RenderWorld world, in RenderPreparationRequest request, ParticleVfxRenderer? particles = null)
    {
        ThrowIfDisposed();
        if (_runtimeAssets?.FrameActive == true) throw new InvalidOperationException("Prepare requires an idle render owner before recording.");
        _contentEvidence?.Invalidate();
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);
        if (_graphics.IsRecording) throw new InvalidOperationException("Prepare assets before command recording.");
        if (request.Width < 1 || request.Height < 1) throw new ArgumentOutOfRangeException(nameof(request));
        _keepsShadows = request.KeepsShadows;
        _fadeClock = BlendsLevels ?? _graphics.MayUseEarlierFrames ? LevelFade.Clock(FadeClock?.Invoke() ?? Environment.TickCount64) : 0;
        (_earlierCardView, _nextCardView) = (_fadeClock != 0 ? _nextCardView : null, null);
        _shadowPlan = default;
        AdvanceStreaming();
        PrepareDecorations(camera, world, request);
        request.Shadow?.Validate();
        _frameUploadBytes = 0;
        if (_runtimeAssets is { } assets)
        {
            assets.MetricsEnabled = request.MetricsEnabled;
            assets.BeginPrepare(world.CurrentSnapshot?.SessionId ?? default, world.CurrentSnapshot?.Tick.Value ?? 0);
        }
        try
        {
            FollowMeshes();
            SelectPrepared(DescribeSelection(camera, world, request.Width, request.Height, request.Alpha, request.PresentationSeconds, particles),
                request.Shadow);
            _runtimeAssets?.EndPrepare();
        }
        catch { InvalidateSelection(); _runtimeAssets?.AbortPrepare(); throw; }
    }
    public void Submit()
    {
        _decorations?.Submit();
        InvalidateSelection();
        // A suspended/occluded device can skip the recording callback entirely.
        if (_runtimeAssets?.IsPrepared == true) { _runtimeAssets.AbortPrepare(); return; }
        if (_runtimeAssets?.FrameActive == true) _runtimeAssets.Submit();
    }
    public void Retire() { _decorations?.Retire(); if (_runtimeAssets?.FrameActive == true) _runtimeAssets.Retire(); }

    /// <summary>For tests: whether detail levels change gradually, and the time for it. Captured pictures only show finished changes.</summary>
    internal bool? BlendsLevels { get; set; }
    internal Func<double>? FadeClock { get; set; }
    private uint _fadeClock;

    private double _selectionMilliseconds;
    /// <summary>Running total of the time spent on choosing visible objects for all views and on sorting them into draw calls.</summary>
    public double SelectionMilliseconds => _selectionMilliseconds + (_decorations?.SelectionMilliseconds ?? 0);
    public InstanceRenderDiagnostics LastShadowDiagnostics { get; private set; }
    public InstanceRenderDiagnostics LastDiagnostics { get; private set; }

    public InstanceSubmissionMetrics SubmissionMetrics
    {
        get
        {
            long retained = 0;
            foreach (InstanceBatch batch in _batches) retained += batch.Capacity;
            foreach (SelectionBlock block in _blocks) retained += block.Parts.Capacity;
            int mechanical = 0;
            for (int i = 0; i < _activeBatchCount; i++)
                if (_batches[i].RuntimeMesh.MechanicalParts is { Length: > 0 }) mechanical += _batches[i].Count;
            int submitted = LastDiagnostics.RuntimeMeshInstances + LastDiagnostics.FallbackMeshInstances;
            return new InstanceSubmissionMetrics(_instanceStaging.Length, retained, _batches.Count,
                submitted, _viewUploadBytes, WorkMetrics.PipelineBindings, WorkMetrics.TextureBindings)
            { FrameUploadBytes = _frameUploadBytes, SelectedPartCapacity = SelectedPartCapacity, SnapshotIndexBytes = _snapshotIndexBytes, MechanicalPartInstances = mechanical, MechanicalTransformScratchBytes = MechanicalMeshValidation.MaximumParts * 64, SkinEvaluatedPoses = _poses.Count, SkinStaticFallbacks = _poses.Unposed, SkinUploadBytes = _poses.UploadBytes };
        }
    }

    public SceneLightingSettings Lighting =>
        _lighting;

    public RuntimeMaterialDiagnostics MaterialDiagnostics =>
        _runtimeAssets?.MaterialDiagnostics ??
        default;

    public void Render(
        IGraphicsCommandContext context,
        RtsCamera camera,
        RenderWorld world,
        float alpha,
        double? presentationSeconds = null,
        ParticleVfxRenderer? particles = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (world.CurrentSnapshot?.ChunkDecorations is not null)
            (_decorations ?? throw new InvalidOperationException("Prepare decoration before recording.")).Validate(context, camera, world);
        _runtimeAssets?.BeginRecord();
        _decorationsRecorded = false;
        try { RecordView(context, camera, world, alpha, null, int.MaxValue, int.MaxValue, presentationSeconds, particles); }
        finally { _runtimeAssets?.EndRecord(); }
        if (world.CurrentSnapshot?.ChunkDecorations is not null && !_decorationsRecorded)
            (_decorations ?? throw new InvalidOperationException("Prepare decoration before recording.")).Render(context, camera, world, presentationSeconds);
        if (_contentEvidence is not null) RecordMainContentEvidence(context);
    }

    public void RenderShadow(IGraphicsCommandContext context, RtsCamera camera, RenderWorld world, float alpha,
        GraphicsDirectionalShadowFrame frame, int maximumCasters, int maximumDraws, double? presentationSeconds = null, ShadowPart part = ShadowPart.All)
    {
        frame.Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(maximumCasters);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumDraws);
        InstanceRenderDiagnostics prior = LastDiagnostics;
        ResourceDepositRenderDiagnostics priorResources = ResourceDiagnostics;
        ArgumentNullException.ThrowIfNull(context);
        if (world.CurrentSnapshot?.ChunkDecorations is not null)
            (_decorations ?? throw new InvalidOperationException("Prepare decoration before recording.")).Validate(context, camera, world, frame);
        _runtimeAssets?.BeginRecord();
        try { RecordView(context, camera, world, alpha, frame, maximumCasters, maximumDraws, presentationSeconds, null, part); }
        finally { _runtimeAssets?.EndRecord(); }
        // The draws of all views of a frame add up, without what is kept for later frames. The other numbers describe the first view.
        if (part != ShadowPart.Still) LastShadowDiagnostics = frame.Cascade == 0 ? LastDiagnostics : LastShadowDiagnostics with
        {
            DrawCalls = LastShadowDiagnostics.DrawCalls + LastDiagnostics.DrawCalls,
            RuntimeMeshInstances = LastShadowDiagnostics.RuntimeMeshInstances + LastDiagnostics.RuntimeMeshInstances,
            TexturedRuntimeMeshInstances = LastShadowDiagnostics.TexturedRuntimeMeshInstances + LastDiagnostics.TexturedRuntimeMeshInstances,
            FallbackMeshInstances = LastShadowDiagnostics.FallbackMeshInstances + LastDiagnostics.FallbackMeshInstances
        };
        if (world.CurrentSnapshot?.ChunkDecorations is not null && part != ShadowPart.Moving && !(NearPlantShadows && frame.Cascade > 0))
            (_decorations ?? throw new InvalidOperationException("Prepare decoration before recording.")).RenderShadow(context, camera, world, frame,
                Math.Max(0, maximumCasters - WorkMetrics.DrawnParts), Math.Max(0, maximumDraws - LastDiagnostics.DrawCalls), presentationSeconds);
        LastDiagnostics = prior;
        ResourceDiagnostics = priorResources;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        string? batchReport = Environment.GetEnvironmentVariable("FORGELINE_INSTANCE_BATCH_REPORT");
        if (!string.IsNullOrWhiteSpace(batchReport))
        {
            try
            {
                var batches = _batches.Take(_activeBatchCount).Select(batch => new { Mesh = batch.Key.RuntimeMeshId.ToString(),
                    Material = batch.Key.RuntimeMaterialId.ToString(), Part = batch.Key.PartIndex,
                    Instances = batch.Count, Indices = batch.UsesRuntimeMesh ? batch.RuntimeMesh.IndexCount : 36 }).ToArray();
                File.WriteAllText(batchReport, System.Text.Json.JsonSerializer.Serialize(batches));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Console.Error.WriteLine($"[graphics:batch-report-unavailable] {error.GetType().Name}"); }
        }

        foreach (FrameInstanceBuffer frameBuffer in
                 _frameInstanceBuffers.Values)
        {
            frameBuffer.Buffer?.Dispose();
        }

        _frameInstanceBuffers.Clear();
        foreach (FrameInstanceBuffer frameBuffer in _shadowFrameInstanceBuffers.Values) frameBuffer.Buffer?.Dispose();
        _shadowFrameInstanceBuffers.Clear();
        ReleaseBatches(); ReleaseSelection();
        _spatialVisibility.Clear();
        _preparedRoots.Clear();
        _worldLods.Clear(); _activeLodHistory = null;
        _decorations?.Dispose(); _decorations = null;
        _poses.Dispose();
        ReleasePosedPipelines();
        _runtimeAssets?.Dispose();
        _indexBuffer.Dispose();
        _vertexBuffer.Dispose();
        _texturedPipeline?.Dispose();
        _decalPipeline?.Dispose(); _foliagePipeline?.Dispose(); _foliageShadowPipeline?.Dispose();
        _cardPipeline?.Dispose(); _foliageCardPipeline?.Dispose(); _cardShadowPipeline?.Dispose();
        _pipeline.Dispose();
        _shadowPipeline?.Dispose();
        _silhouettePipeline?.Dispose();
        _outlinePipeline?.Dispose();
        ReleaseMotion(); ReleaseTables();
        _disposed = true;
    }

    internal static float MechanicalDetailWeight(float diameter, float threshold, float scale)
    {
        float t = (float)Math.Clamp(((double)diameter * scale - threshold * (1 + ScreenSpaceLod.Hysteresis)) / (threshold * .5), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    /// <summary>Turns a mesh around its pivot, on an object with this place in the world.</summary>
    private static Matrix4x4 CreateHinge(in Matrix4x4 world, Vector3 pivot, float yawRadians)
    {
        float yaw = float.IsFinite(yawRadians) ? yawRadians : 0;
        if (!Matrix4x4.Decompose(world, out Vector3 scale, out _, out _)) scale = Vector3.One;
        return Matrix4x4.CreateTranslation(-pivot) *
            MechanicalMotionSpace.Rotation(scale, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)) *
            Matrix4x4.CreateTranslation(pivot);
    }

    private static Vector4 ResolveColor(
        in RenderInstance instance,
        Vector4? runtimeTint)
    {
        if (instance.UnitFeature.IsSpecified)
        {
            UnitPresentationDefinition definition =
                UnitPresentationCatalog.Get(
                    instance.UnitFeature.Unit);
            Vector4 baseTint =
                runtimeTint ??
                definition.FallbackTint;

            return UnitPresentationCatalog.ApplyDamageTint(
                instance.UnitFeature,
                baseTint);
        }

        if (instance.VfxFeature.IsSpecified)
        {
            VfxPresentationDefinition definition =
                VfxPresentationCatalog.Get(
                    instance.VfxFeature.Kind);

            return runtimeTint ??
                definition.FallbackTint;
        }

        if (instance.BuildingFeature.IsSpecified)
        {
            return runtimeTint ??
                BuildingPresentationCatalog.ResolveFallbackTint(
                    instance.BuildingFeature);
        }

        if (instance.ConveyorFeature.IsSpecified) return runtimeTint ?? Vector4.One;

        if (instance.InfrastructureFeature.IsSpecified)
        {
            return runtimeTint ??
                InfrastructurePresentationCatalog.ResolveFallbackTint(
                    instance.InfrastructureFeature);
        }

        if (instance.WorldFeature.IsSpecified)
        {
            Vector4 family = runtimeTint ?? WorldPresentationCatalog.Get(instance.WorldFeature.Visual).Tint;
            return WorldPresentationCatalog.ApplyStateTint(instance.WorldFeature,
                family * ResourceDepositVariantCatalog.InstanceTint(instance.WorldFeature));
        }

        uint hash =
            instance.DebugIdentity *
            2_654_435_761U;

        return new Vector4(
            0.35f +
            ((hash & 0xFFU) / 255.0f) *
            0.45f,
            0.45f +
            (((hash >> 8) & 0xFFU) / 255.0f) *
            0.35f,
            0.15f +
            (((hash >> 16) & 0xFFU) / 255.0f) *
            0.35f,
            1.0f);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }

    private sealed class WorldLodHistory
    {
        internal ForgeLine.Simulation.SimulationSessionId Session;
        internal readonly ConditionalWeakTable<RtsCamera, CameraLodHistory> Cameras = new();
    }

    private sealed class CameraLodHistory
    {
        internal Dictionary<(EntityId Entity, uint Identity), LevelFade> Previous = [];
        internal Dictionary<(EntityId Entity, uint Identity), LevelFade> Current = [];
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SimpleVertex(
        float X,
        float Y,
        float Z,
        float NormalX,
        float NormalY,
        float NormalZ,
        float U,
        float V,
        float TangentX,
        float TangentY,
        float TangentZ,
        float TangentW);
}
