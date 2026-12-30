using System.Diagnostics;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.Presentation.RenderSubmission;

namespace ForgeLine.Presentation;

// Uploads and draws the finished lists of one view.
public sealed partial class SimpleInstanceRenderer
{
    private readonly Dictionary<int, FrameInstanceBuffer> _frameInstanceBuffers = [];
    // Every shadow view of a frame keeps its own instances until the frame has been drawn.
    private readonly Dictionary<int, FrameInstanceBuffer> _shadowFrameInstanceBuffers = [];

    private SelectionInput DescribeSelection(RtsCamera camera, RenderWorld world, int width, int height, float alpha,
        double? presentationSeconds, ParticleVfxRenderer? particles)
    {
        if (presentationSeconds is { } seconds && (!double.IsFinite(seconds) || seconds < 0))
            throw new ArgumentOutOfRangeException(nameof(presentationSeconds));
        return new(world, world.CurrentSnapshot, world.PreviousSnapshot, camera, camera.GetMatrices(width, height), width, height, alpha,
            _vegetationMotion ? presentationSeconds : null, particles, particles?.Revision ?? 0, DecorationSource, AnimateCollapses);
    }

    private void RecordView(IGraphicsCommandContext context, RtsCamera camera, RenderWorld world, float alpha,
        GraphicsDirectionalShadowFrame? shadowView, int maximumCasters, int maximumDraws, double? presentationSeconds, ParticleVfxRenderer? particles, ShadowPart part = ShadowPart.All)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);
        bool shadow = shadowView.HasValue;
        int cascade = shadowView?.Cascade ?? 0;
        if (_decorationPass) DecorationUploadMilliseconds = 0;
        bool highlighting = HighlightsRecorded(shadow);
        int view = ResolveView(DescribeSelection(camera, world, context.Width, context.Height, alpha, presentationSeconds, particles), shadowView?.ViewProjection);
        if (_cardSelects && !CardUsable(context) || _fadeClock != 0 && BlendsLevels != true && !context.MayUseEarlierFrames)
        {
            // A capture has begun after the preparation. It needs everything from the processor, without the past.
            _cardRefused |= _cardSelects && !CardUsable(context);
            _fadeClock = 0;
            try { SelectAgain(); }
            finally { _cardRefused = false; }
        }
        _viewUploadBytes = 0;
        FollowSelection();
        PoseSoldiers();
        BuildBatches(view, highlighting, context.Width, context.Height);

        SelectionCounts selected = _views[view].Counts;
        ResourceDiagnostics = selected.Resources;
        WorkMetrics = new(world.InstanceCount, selected.Candidates, _selectionInterpolations, _selectionPoseHits,
            selected.BoundsTests, _meshResolutions, _materialResolutions, selected.Visible, 0, 0, 0, 0)
        { PreparedRootBytes = _preparedRoots.RetainedBytes, SpatialIndexBytes = _spatialVisibility.RetainedBytes, DrawnRoots = selected.BatchedRoots };
        if (shadow && world.CurrentSnapshot is { } snapshot && (_activeBatchCount > maximumDraws || CountInstances() > maximumCasters))
            SelectShadowBudget(snapshot, view, maximumCasters, maximumDraws);
        var diagnostics = new InstanceRenderDiagnostics(world.InstanceCount, selected.Visible, world.InstanceCount - selected.Visible, 0,
            selected.HighLod, selected.ReducedLod)
        {
            Lod1Instances = selected.Lod1, Lod2Instances = selected.Lod2, AnimatedVegetationInstances = selected.AnimatedVegetation,
            VisibleVegetationInstances = selected.VisibleVegetation, ResourceDeposits = selected.Resources, SkippedDecalResources = selected.SkippedDecals,
            ClusterTests = selected.ClusterTests, RejectedClusters = selected.RejectedClusters, ClusterCulledInstances = selected.ClusterCulled,
            InstanceBoundsTests = selected.BoundsTests
        };
        // Everything that the processor draws may move.
        if (part == ShadowPart.Still && !_decorationPass) ResetBatches();
        int submittedInstances = CountInstances();
        if (_cardSelects) RunCardSelection(context, maximumCasters);
        else if (submittedInstances == 0)
        {
            // Removing the final visible object still has to erase its retained GPU records.
            if (UsesTables(context) && _tables.GraphicsBytes > 0)
            {
                _arena.Begin(context.FrameIndex);
                long before = _arena.WrittenBytes;
                _tables.Upload(context, _arena);
                CountUpload(_arena.WrittenBytes - before);
            }
            LastDiagnostics = diagnostics;
            return;
        }

        long uploadStarted = _decorationPass ? Stopwatch.GetTimestamp() : 0;
        IGraphicsBuffer? instanceBuffer = null;
        if (submittedInstances == 0) { }
        else if (UsesTables(context)) instanceBuffer = WriteTableInstances(context, submittedInstances, view, shadow ? 1 + cascade : 0, highlighting);
        else
        {
            instanceBuffer = GetFrameInstanceBuffer(
                shadow ? context.FrameIndex * GraphicsShadowCascades.MaximumCount + cascade : context.FrameIndex, submittedInstances, shadow);
            WriteInstances(instanceBuffer, submittedInstances, view, highlighting);
        }
        IGraphicsBuffer? poseNumbers = WritePoses(context, out int poseNumberOffset);
        if (_decorationPass) DecorationUploadMilliseconds = Stopwatch.GetElapsedTime(uploadStarted).TotalMilliseconds;

        Span<float> constants =
            stackalloc float[RootConstantCount];
        WriteMatrix(
            _views[view].ViewProjection,
            constants);
        _lighting.WriteShaderConstants(
            constants[
                MatrixRootConstantCount..]);

        (constants[30], constants[31]) = _highlights.TeamColors();
        constants[32] = camera.Position.X; constants[33] = camera.Position.Y; constants[34] = camera.Position.Z; constants[35] = PackedDust();

        Span<float> highlightConstants = stackalloc float[UnitHighlightPipeline.RootConstantCount];
        constants[..16].CopyTo(highlightConstants);
        constants.Slice(32, 3).CopyTo(highlightConstants[16..]);
        highlightConstants[19] = 0;

        int draws = 0, highlightDraws = 0, cardDraws = 0, cardHighlights = 0, cardLateDraws = 0;
        int shadowSubmitted = 0, pipelineBindings = 0, textureBindings = 0;
        IGraphicsPipeline? boundPipeline = null;
        AssetId boundFoliageMaterial = default;
        bool foliageMaterialBound = false;

        // Highlights compare against the finished world without units, so that a unit never hides itself or
        // another unit. Units then cover the inner part of their outlines.
        InstanceBatchKind[] stages = highlighting ? HighlightStages : Stages;
        // The processor and the graphics card draw a stage one after the other.
        int perStage = _activeBatchCount + 1;
        for (int step = 0; step < stages.Length * perStage; step++)
        {
            int batchIndex = step % perStage;
            InstanceBatchKind stage = stages[step / perStage];
            if (highlighting && batchIndex == 0 && stage == InstanceBatchKind.Silhouette)
            {
                RecordDecorationsBeforeHighlights(context, camera, world, presentationSeconds);
                boundPipeline = null;
            }
            if (batchIndex == _activeBatchCount)
            {
                if (!_cardSelects) continue;
                bool copied = stage is InstanceBatchKind.Silhouette or InstanceBatchKind.Outline;
                CollectCardGroups(stage, highlighting, maximumDraws - draws);
                for (int list = 0; list < (_leavesOutHidden && !shadow && !copied && _cardOrder.Count > 0 ? 2 : 1); list++)
                {
                    if (list == 1) { FillLateList(context); boundPipeline = null; }
                    BindCardRows(context);
                    foreach (int number in _cardOrder)
                    {
                        BindPipeline(PipelineOf(stage, shadow, _cardGroups[number].Key.UsesRuntimeMaterial ? SurfaceKind.Textured : SurfaceKind.Plain),
                            shadow ? constants[..16] : copied ? highlightConstants : constants);
                        DrawCardGroup(context, view, stage, number, late: list == 1, still: part == ShadowPart.Still);
                    }
                    draws += _cardOrder.Count;
                    if (copied) cardHighlights += _cardOrder.Count;
                    else if (list == 1) cardLateDraws += _cardOrder.Count;
                    else cardDraws += _cardOrder.Count;
                }
                continue;
            }
            InstanceBatch batch =
                _batches[batchIndex];
            if (batch.Count == 0 || batch.Kind != stage) continue;

            BindPipeline(PipelineOf(stage, shadow, batch.UsesRuntimeMaterial ? batch.RuntimeMaterial.Kind : SurfaceKind.Plain, batch.IsPosed), shadow ? constants[..16] :
                stage is InstanceBatchKind.Silhouette or InstanceBatchKind.Outline ? highlightConstants : constants);
            if (shadow && batch.UsesRuntimeMaterial && batch.RuntimeMaterial.CutsShadows &&
                (!foliageMaterialBound || boundFoliageMaterial != batch.RuntimeMaterial.MaterialId))
            {
                context.SetPixelTexture(0, batch.RuntimeMaterial.BaseColorTexture);
                boundFoliageMaterial = batch.RuntimeMaterial.MaterialId;
                foliageMaterialBound = true;
                textureBindings++;
            }

            if (batch.UsesRuntimeMesh)
            {
                context.SetVertexBuffer(
                    batch.RuntimeMesh.VertexBuffer,
                    batch.RuntimeMesh.VertexStride);
                context.SetIndexBuffer(
                    batch.RuntimeMesh.IndexBuffer,
                    GraphicsIndexFormat.ThirtyTwoBit);
            }
            else
            {
                context.SetVertexBuffer(
                    _vertexBuffer,
                    FallbackVertexStride);
                context.SetIndexBuffer(
                    _indexBuffer,
                    GraphicsIndexFormat.SixteenBit);
            }

            context.SetVertexBuffer(
                instanceBuffer!,
                InstanceStride,
                checked(
                    batch.InstanceOffset *
                    InstanceStride),
                inputSlot: 1);
            if (batch.IsPosed) BindSoldiers(context, batch, poseNumbers!, poseNumberOffset + batch.PoseOffset * PoseNumberBytes);
            int drawInstances = shadow ? Math.Min(batch.Count, maximumCasters - shadowSubmitted) : batch.Count;
            if (drawInstances == 0 || draws >= maximumDraws) break;
            context.DrawIndexedInstanced(
                batch.UsesRuntimeMesh
                    ? batch.RuntimeMesh.IndexCount
                    : 36,
                drawInstances,
                startIndex: batch.UsesRuntimeMesh ? batch.RuntimeMesh.FirstIndex : 0);
            shadowSubmitted += drawInstances;
            if (batch.Kind is InstanceBatchKind.Silhouette or InstanceBatchKind.Outline) highlightDraws++;
            draws++;
        }

        WorkMetrics = WorkMetrics with { UploadedParts = submittedInstances, DrawnParts = shadowSubmitted,
            PipelineBindings = pipelineBindings, TextureBindings = textureBindings };
        int meshes = 0, textured = 0, fallback = 0, copies = 0;
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++)
        {
            InstanceBatch batch = _batches[batchIndex];
            if (batch.Kind is InstanceBatchKind.Silhouette or InstanceBatchKind.Outline) copies += batch.Count;
            else if (!batch.UsesRuntimeMesh) fallback += batch.Count;
            else { meshes += batch.Count; if (batch.UsesRuntimeMaterial) textured += batch.Count; }
        }
        LastDiagnostics = diagnostics with { DrawCalls = draws - highlightDraws - cardHighlights - cardLateDraws, RuntimeMeshInstances = meshes, TexturedRuntimeMeshInstances = textured,
            FallbackMeshInstances = fallback, HighlightInstances = copies, HighlightDrawCalls = highlightDraws + cardHighlights, LateDrawCalls = cardLateDraws };
        if (_cardSelects)
        {
            int number = CardViewOf(view);
            if (number == CardView.Main) _selector!.NoteMainDraws(context.FrameIndex, cardDraws + cardLateDraws, cardHighlights);
            LastDiagnostics = AddCardCounts(LastDiagnostics, number);
            WorkMetrics = WorkMetrics with { DrawnParts = Math.Min(maximumCasters, shadowSubmitted + _selector!.PartsIn(number)) };
        }

        void BindPipeline(IGraphicsPipeline pipeline, ReadOnlySpan<float> values)
        {
            if (ReferenceEquals(boundPipeline, pipeline)) return;
            context.SetPipeline(pipeline);
            context.SetVertexConstants(values);
            BindJoints(context, pipeline);
            boundPipeline = pipeline; pipelineBindings++;
            foliageMaterialBound = false;
            if (pipeline.Description.MaterialTable) textureBindings++;
        }
    }

    private IGraphicsPipeline PipelineOf(InstanceBatchKind stage, bool shadow, SurfaceKind kind, bool posed = false) => stage switch
    {
        _ when posed => PosedPipelineOf(stage, shadow),
        InstanceBatchKind.Silhouette => _silhouettePipeline!,
        InstanceBatchKind.Outline => _outlinePipeline!,
        InstanceBatchKind.Decal => _decalPipeline!,
        _ when kind is SurfaceKind.Card or SurfaceKind.FoliageCard => (shadow ? _cardShadowPipeline : kind == SurfaceKind.Card ? _cardPipeline : _foliageCardPipeline) ??
            throw new InvalidOperationException("The pipeline of the view cards is unavailable."),
        _ when kind == SurfaceKind.Foliage => (shadow ? _foliageShadowPipeline : _foliagePipeline) ?? throw new InvalidOperationException("The foliage pipeline is unavailable."),
        _ when shadow => _shadowPipeline ?? throw new NotSupportedException("Object shadows were not configured at construction."),
        _ when kind == SurfaceKind.Textured => _texturedPipeline ?? throw new InvalidOperationException("The textured instance pipeline is unavailable."),
        _ => _pipeline
    };

    private int CountInstances()
    {
        int count = 0;
        for (int batchIndex = 0; batchIndex < _activeBatchCount; batchIndex++) count = checked(count + _batches[batchIndex].Count);
        return count;
    }

    private IGraphicsBuffer GetFrameInstanceBuffer(
        int slot,
        int requiredInstances, bool shadow = false)
    {
        Dictionary<int, FrameInstanceBuffer> frameBuffers = shadow ? _shadowFrameInstanceBuffers : _frameInstanceBuffers;
        ArgumentOutOfRangeException.ThrowIfNegative(
            slot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            requiredInstances);

        if (!frameBuffers.TryGetValue(
                slot,
                out FrameInstanceBuffer? frameBuffer))
        {
            frameBuffer =
                new FrameInstanceBuffer();
            frameBuffers.Add(
                slot,
                frameBuffer);
        }

        if (frameBuffer.Buffer is not null &&
            frameBuffer.Capacity >= requiredInstances)
        {
            return frameBuffer.Buffer;
        }

        int capacity =
            Math.Max(
                frameBuffer.Capacity,
                MinimumInstanceCapacity);

        while (capacity < requiredInstances)
        {
            capacity =
                checked(
                    capacity * 2);
        }

        IGraphicsBuffer replacement =
            _graphics.CreateBuffer(
                new GraphicsBufferDescription(
                    checked(
                        (ulong)capacity *
                        InstanceStride),
                    GraphicsBufferMemory.Upload));

        frameBuffer.Buffer?.Dispose();
        frameBuffer.Buffer =
            replacement;
        frameBuffer.Capacity =
            capacity;

        return replacement;
    }

    private static void WriteMatrix(
        Matrix4x4 matrix,
        Span<float> destination)
    {
        destination[0] = matrix.M11;
        destination[1] = matrix.M12;
        destination[2] = matrix.M13;
        destination[3] = matrix.M14;
        destination[4] = matrix.M21;
        destination[5] = matrix.M22;
        destination[6] = matrix.M23;
        destination[7] = matrix.M24;
        destination[8] = matrix.M31;
        destination[9] = matrix.M32;
        destination[10] = matrix.M33;
        destination[11] = matrix.M34;
        destination[12] = matrix.M41;
        destination[13] = matrix.M42;
        destination[14] = matrix.M43;
        destination[15] = matrix.M44;
    }

    private sealed class FrameInstanceBuffer
    {
        public IGraphicsBuffer? Buffer { get; set; }

        public int Capacity { get; set; }
    }
}
