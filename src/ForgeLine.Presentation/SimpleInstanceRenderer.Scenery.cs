using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderContracts;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Draws the scenery of a map from the lists that the graphics card fills. The processor only knows which meshes and
// materials the map uses, not which plants are visible. Belongs to the private renderer of the decoration.
public sealed partial class SimpleInstanceRenderer
{
    /// <summary>In smaller scenery the processor is done before the graphics card has started.</summary>
    internal const int SmallestCardScenery = 1024;
    private const int MeasuredChunkLooks = 512, PicturesPerReport = 4;

    /// <summary>For tests: always or never lets the graphics card choose the scenery.</summary>
    internal bool? ScenerySelectsOnCard { get; set; }

    /// <summary>For tests: without thinning the graphics card shows exactly the plants of the processor.</summary>
    internal bool ThinsScenery { get; set; } = true;
    internal ScenerySelector? Scenery => _scenery;
    internal SceneryField? SceneryField => _sceneryField;

    private ScenerySelector? _scenery;
    private SceneryField? _sceneryField;
    private object? _sceneryMatch;
    private int _sceneryGone, _sceneryBroken;
    private readonly List<SceneryMesh> _sceneryMeshes = [];
    private readonly List<SceneryRun> _sceneryRuns = [];
    private IGraphicsBuffer? _sceneryVertices, _sceneryIndices;
    private bool _sceneryMeshesCopied, _sceneryPrepared, _sceneryChosen;
    private RenderPreparationRequest _sceneryRequest;
    private CameraMatrices _sceneryMatrices;
    private Vector3 _sceneryCamera;
    private double? _scenerySeconds, _earlierScenerySeconds;
    private float[] _sceneryNext = [], _scenerySizes = [];
    private int _measuredLooks, _sceneryPictures;

    private readonly record struct SceneryMesh(string Name, AssetId Id, RuntimeMeshBuffers Buffers, SurfaceKind Kind, RuntimeMaterialResources Material);
    /// <summary>Draw calls that follow each other with the same pipeline.</summary>
    private readonly record struct SceneryRun(int First, int Count, SurfaceKind Kind, RuntimeMaterialResources Material);

    internal bool CardMayShowScenery(ChunkDecorationSnapshot scenery) => _runtimeAssets is not null && _graphics.SupportsCompute && _clusterCulling &&
        (ScenerySelectsOnCard ?? _graphics.MayUseEarlierFrames && scenery.InstanceCount >= SmallestCardScenery);

    internal bool CardShowsScenery(IGraphicsCommandContext context) => ScenerySelectsOnCard == true || context.MayUseEarlierFrames;
    internal long SceneryGraphicsBytes => (_scenery?.GraphicsBytes ?? 0) + (long)(_sceneryVertices?.Description.SizeInBytes ?? 0) + (long)(_sceneryIndices?.Description.SizeInBytes ?? 0);

    internal void AssertSceneryPrepared(RtsCamera camera, int width, int height, in GraphicsDirectionalShadowFrame? shadow)
    {
        if (!_sceneryPrepared || width != _sceneryRequest.Width || height != _sceneryRequest.Height || camera.GetMatrices(width, height).ViewProjection != _sceneryMatrices.ViewProjection ||
            shadow is { } frame && !(_sceneryRequest.Shadow is { } prepared && prepared.Shows(frame.ViewProjection)))
            throw new InvalidOperationException("Prepare decoration for this camera, viewport and shadow before recording.");
    }

    internal void PrepareScenery(RtsCamera camera, PresentationSnapshot snapshot, SceneryRemovals removals, in RenderPreparationRequest request)
    {
        ThrowIfDisposed();
        if (_graphics.IsRecording || _runtimeAssets!.FrameActive) throw new InvalidOperationException("Prepare requires an idle render owner before recording.");
        request.Shadow?.Validate();
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        InvalidateSelection();
        _frameUploadBytes = 0;
        _keepsShadows = request.KeepsShadows; _shadowPlan = default;
        _sceneryRequest = request; _sceneryMatrices = camera.GetMatrices(request.Width, request.Height); _sceneryCamera = camera.Position;
        _scenerySeconds = _vegetationMotion ? request.PresentationSeconds : null;
        _sceneryChosen = false;
        _runtimeAssets.MetricsEnabled = request.MetricsEnabled;
        _runtimeAssets.BeginPrepare(snapshot.SessionId, snapshot.Tick.Value);
        try
        {
            FollowScenery(snapshot.ChunkDecorations!, removals);
            _scenery!.ObserveBuildings(snapshot.SettlementDamage);
            ReportScenery();
            _runtimeAssets.EndPrepare();
        }
        catch { _runtimeAssets.AbortPrepare(); throw; }
        _sceneryPrepared = true;
        double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _selectionMilliseconds += milliseconds; DecorationCullingMilliseconds = milliseconds;
    }

    private void FollowScenery(ChunkDecorationSnapshot source, SceneryRemovals removals)
    {
        _scenery ??= new(_graphics);
        bool fresh = !ReferenceEquals(_sceneryField?.Source, source);
        if (fresh)
        {
            _sceneryField = new(source, _vegetation);
            _measuredLooks = _sceneryPictures = 0;
            _sceneryNext = new float[_sceneryField.Looks.Length]; _scenerySizes = new float[_sceneryField.Looks.Length];
        }
        if (fresh || !ReferenceEquals(_sceneryMatch, removals.Match))
        {
            _sceneryMatch = removals.Match; _sceneryGone = _sceneryBroken = 0;
            _scenery.Reset(); _scenery.Use(_sceneryField!);
            fresh = true;
        }
        for (; _sceneryGone < removals.Gone.Count; _sceneryGone++)
        {
            (int chunk, int item) = removals.Gone[_sceneryGone];
            _scenery.Remove(_sceneryField!.PlaceOf(chunk, item));
        }
        for (; _sceneryBroken < removals.Broken.Count; _sceneryBroken++) Lay(removals.Broken[_sceneryBroken]);
        for (int i = 0; i < removals.FallCount; i++) Lay(removals.Falling(i));
        if (!fresh && _meshGeneration == _runtimeAssets!.MeshGeneration) return;
        _meshGeneration = _runtimeAssets!.MeshGeneration;
        // Most of the meshes that come and go belong to units and buildings.
        if (!fresh && _sceneryMeshes.TrueForAll(known => _runtimeAssets.TryGetMesh(known.Name, out RuntimeMeshBuffers mesh, out _) &&
            ReferenceEquals(mesh.VertexBuffer, known.Buffers.VertexBuffer) && ReferenceEquals(mesh.IndexBuffer, known.Buffers.IndexBuffer))) return;
        DescribeScenery();

        void Lay((int Chunk, int Item) broken) => _scenery!.Lay(_sceneryField!.PlaceOf(broken.Chunk, broken.Item), removals.RestOf(broken.Chunk, broken.Item));
    }

    /// <summary>Finds the meshes and materials of all looks and sorts them into draw calls.</summary>
    private void DescribeScenery()
    {
        SceneryField field = _sceneryField!;
        _sceneryMeshes.Clear(); _sceneryRuns.Clear(); _sceneryMeshesCopied = false;
        var looks = new SceneryLook[field.Looks.Length];
        var levels = new (int Mesh, Vector3 Offset, Vector3 Scale)[looks.Length, SceneryLook.Levels];
        var known = new Dictionary<(string, string?), int>();
        for (int number = 0; number < looks.Length; number++)
        {
            ref readonly RenderInstance sample = ref field.Looks[number];
            ref SceneryLook look = ref looks[number];
            DecorationRenderMetadata decoration = sample.Decoration;
            look.Size = sample.Transform.Scale;
            look.Radius = PresentationBounds.ResolveLocalHalfExtents(sample).Length();
            look.Pivot = decoration.PivotHeight;
            Vector3 sway = VegetationVisualMotion.Share(sample);
            look.Sway = new Vector2(sway.X, sway.Y).Length();
            bool forest = ForestCatalog.Find(decoration.MeshAssetId) is not null;
            look.Traits = (sample.WorldFeature.Kind == Game.WorldPresentationKind.Vegetation ? SceneryTraits.Plant : 0) | (forest ? SceneryTraits.Forest : 0) |
                (decoration.IsSettlement && !forest ? SceneryTraits.LimitsBySize : 0) | (decoration.IsCrop ? SceneryTraits.Crop : 0) | (decoration.IsField ? SceneryTraits.Field : 0) | (forest ? SceneryTraits.CardsAtTheEnd : 0);
            // Upper sixteen bits name the first derived look plus one. Lower traits remain vegetation-owned.
            if (field.BuildingDamageLooks[number] >= 0)
                look.Traits |= (SceneryTraits)((uint)(field.BuildingDamageLooks[number] + 1) << 16);
            // The remains of everything else take the same place.
            else if (field.RuinLooks[number] >= 0) look.Traits |= (SceneryTraits)((uint)(field.RuinLooks[number] + 1) << 16);
            float meters = look.Size.Length();
            look.Limits = forest ? new(ForestLevelPixels[0], ForestLevelPixels[1], ForestLevelPixels[2]) :
                decoration.IsSettlement ? new(meters * HouseLevelPixels[0], meters * HouseLevelPixels[1], meters * HouseLevelPixels[2]) : new(ObjectLevelPixels[0], 0, 0);
            look.Deepest = forest || decoration.IsSettlement ? 3u : 1;
            look.ShadowLevel = forest ? 2u : 0;
            for (int level = 0; level < SceneryLook.Levels; level++)
            {
                string name = forest ? ForestMeshNames(decoration.MeshAssetId!)[level] : DecorationMesh(decoration, Math.Min(level, (int)look.Deepest));
                int mesh = AddMesh(name, sample, forest, decoration.Season, card: forest && level == ForestCatalog.CardLevel);
                if (mesh < 0 && !forest) mesh = AddMesh(decoration.MeshAssetId!, sample, forest, decoration.Season);
                // Stumps have no fourth view and keep their last real mesh.
                if (mesh < 0 && level > 0) { levels[number, level] = levels[number, level - 1]; continue; }
                if (mesh < 0) { levels[number, level] = (-1, default, default); continue; }
                Matrix4x4 place = DecorationNormalization(decoration, _sceneryMeshes[mesh].Id);
                levels[number, level] = (mesh, place.Translation, new(place.M11, place.M22, place.M33));
            }
            int first = levels[number, 0].Mesh;
            Vector4 color = ResolveColor(sample, first >= 0 && _sceneryMeshes[first].Kind != SurfaceKind.Plain ? _sceneryMeshes[first].Material.BaseColorFactor : null);
            // Per-item tint is applied by WRITE; a derived look also carries its copied stage tint.
            look.Color = new Vector3(color.X, color.Y, color.Z) * decoration.Tint;
        }

        // The first draw call is empty. It stands for everything that has no mesh.
        int[] order = [.. Enumerable.Range(0, _sceneryMeshes.Count).OrderBy(i => _sceneryMeshes[i].Kind).ThenBy(i => _sceneryMeshes[i].Material.TableIndex)];
        var groups = new int[_sceneryMeshes.Count];
        _scenery!.Groups.Set(0, default);
        uint vertex = 0, index = 0;
        for (int i = 0; i < order.Length; i++)
        {
            SceneryMesh mesh = _sceneryMeshes[order[i]];
            groups[order[i]] = i + 1;
            _scenery.Groups.Set(i + 1, new((uint)mesh.Buffers.IndexCount, index, vertex));
            index += (uint)mesh.Buffers.IndexCount; vertex += (uint)VerticesOf(mesh.Buffers);
            // The shadow of leaves and cards needs the picture of its material. Everything else finds its material in a table.
            if (_sceneryRuns.Count > 0 && _sceneryRuns[^1] is var last && last.Kind == mesh.Kind && (mesh.Kind <= SurfaceKind.Textured || last.Material.MaterialId == mesh.Material.MaterialId))
                _sceneryRuns[^1] = last with { Count = last.Count + 1 };
            else _sceneryRuns.Add(new(i + 1, 1, mesh.Kind, mesh.Material));
        }
        List<SceneryMesh> sorted = [.. order.Select(i => _sceneryMeshes[i])];
        for (int number = 0; number < looks.Length; number++)
        {
            for (int level = 0; level < SceneryLook.Levels; level++)
            {
                (int mesh, Vector3 offset, Vector3 scale) = levels[number, level];
                looks[number].Set(level, mesh < 0 ? default : new((uint)groups[mesh], _sceneryMeshes[mesh].Kind == SurfaceKind.Plain ? 0 : (uint)_sceneryMeshes[mesh].Material.TableIndex, offset, scale));
            }
            _scenery.Looks.Set(number, looks[number]);
        }
        _sceneryMeshes.Clear(); _sceneryMeshes.AddRange(sorted);

        int AddMesh(string name, in RenderInstance sample, bool forest, ForestSeason season, bool card = false)
        {
            string? wanted = forest ? ForestCatalog.MaterialFor(season, card) : null;
            if (known.TryGetValue((name, wanted), out int found)) return found;
            if (!_runtimeAssets!.TryGetMesh(name, out RuntimeMeshBuffers mesh, out AssetId id) || !mesh.IsValid) { known.Add((name, wanted), -1); return -1; }
            string materialName = mesh.HasMaterial && !forest ? mesh.MaterialId.Value : wanted ?? WorldPresentationCatalog.Get(sample.WorldFeature.Visual).MaterialAssetId;
            RuntimeMaterialResources material = _runtimeAssets.ResolveMaterial(materialName);
            SurfaceKind kind = !mesh.SupportsTexturedMaterial ? SurfaceKind.Plain : material.Kind;
            known.Add((name, wanted), found = _sceneryMeshes.Count);
            _sceneryMeshes.Add(new(name, id, mesh, kind, material));
            return found;
        }
    }

    private static int VerticesOf(in RuntimeMeshBuffers mesh) => checked((int)(mesh.VertexBuffer.Description.SizeInBytes / (ulong)mesh.VertexStride));

    // All meshes of the scenery lie in one buffer, so that one command draws all that share a pipeline.
    private void CopySceneryMeshes(IGraphicsCommandContext context)
    {
        if (_sceneryMeshesCopied) return;
        _sceneryMeshesCopied = true;
        const int stride = RuntimeMeshData.VertexStride;
        int vertices = 0, indices = 0;
        foreach (SceneryMesh mesh in _sceneryMeshes) { vertices += VerticesOf(mesh.Buffers); indices += mesh.Buffers.IndexCount; }
        _sceneryVertices?.Dispose(); _sceneryIndices?.Dispose();
        _sceneryVertices = _graphics.CreateBuffer(new((ulong)Math.Max(vertices, 1) * stride) { Writable = true });
        _sceneryIndices = _graphics.CreateBuffer(new((ulong)Math.Max(indices, 1) * sizeof(uint)) { Writable = true });
        vertices = indices = 0;
        foreach (SceneryMesh mesh in _sceneryMeshes)
        {
            int count = VerticesOf(mesh.Buffers);
            context.CopyBuffer(mesh.Buffers.VertexBuffer, _sceneryVertices, count * stride, 0, vertices * stride);
            context.CopyBuffer(mesh.Buffers.IndexBuffer, _sceneryIndices, mesh.Buffers.IndexCount * sizeof(uint), mesh.Buffers.FirstIndex * sizeof(uint), indices * sizeof(uint));
            vertices += count; indices += mesh.Buffers.IndexCount;
        }
    }

    // The loader has to know how large every look is on the screen. Every picture visits a part of the map.
    private void ReportScenery()
    {
        if (_runtimeAssets!.Streamer is not { } streamer) return;
        SceneryField field = _sceneryField!;
        ViewFrustum picture = ViewFrustum.FromViewProjection(_sceneryMatrices.ViewProjection);
        float scale = _sceneryMatrices.Projection.M22 * RtsVisualReference.Height;
        bool first = _sceneryPictures == 0;
        int end = first ? field.ChunkLooks.Length : Math.Min(_measuredLooks + MeasuredChunkLooks, field.ChunkLooks.Length);
        for (; _measuredLooks < end; _measuredLooks++)
        {
            ref readonly SceneryField.ChunkLook entry = ref field.ChunkLooks[_measuredLooks];
            float radius = _scenery!.Looks[entry.Look].Radius * entry.Scale;
            float distance = Vector3.Distance(Vector3.Clamp(_sceneryCamera, entry.Bounds.Minimum, entry.Bounds.Maximum), _sceneryCamera);
            float size = radius * scale / MathF.Max(distance, radius);
            if (!picture.Intersects(entry.Bounds)) size *= BesideShare;
            _sceneryNext[entry.Look] = MathF.Max(_sceneryNext[entry.Look], size);
        }
        if (_measuredLooks == field.ChunkLooks.Length)
        {
            (_scenerySizes, _sceneryNext) = (_sceneryNext, _scenerySizes);
            Array.Clear(_sceneryNext); _measuredLooks = 0;
        }
        if (_sceneryPictures++ % PicturesPerReport != 0) return;
        float pixels = _sceneryRequest.Height / (float)RtsVisualReference.Height;
        for (int number = 0; number < _scenerySizes.Length; number++)
        {
            SceneryLook look = _scenery!.Looks[number];
            float size = _scenerySizes[number];
            for (int level = 0; level <= look.Deepest && size > 0; level++)
            {
                // The level is in use up to this size.
                float limit = level == 0 ? size : MathF.Min(size, look.Limits[level - 1] * SceneryDetail.Highest / _lodDiameterScale), next = level == look.Deepest ? 0 : look.Limits[level] * SceneryDetail.Lowest;
                if (size * _lodDiameterScale < next || look[level].Group == 0) continue;
                streamer.Want(_sceneryMeshes[(int)look[level].Group - 1].Id, (int)look[level].Material, limit * pixels);
            }
        }
    }

    /// <summary>Lets the graphics card fill the lists of all views. Every view of a picture shares them.</summary>
    private void ChooseScenery(IGraphicsCommandContext context, int maximumCasters)
    {
        if (_sceneryChosen) return;
        _sceneryChosen = true;
        _arena.Begin(context.FrameIndex);
        long before = _arena.WrittenBytes;
        CopySceneryMeshes(context);
        SceneryFrame frame = _scenery!.Frame;
        frame.Clear();
        CameraMatrices matrices = _sceneryMatrices;
        frame.Set(SceneryFrame.ViewScale, matrices.Projection.M22 * RtsVisualReference.Height); frame.Set(SceneryFrame.LevelScale, _lodDiameterScale);
        // The largest distance stands for the whole map. Far plants thin out by their size.
        frame.Set(SceneryFrame.PlantDistance, _vegetation.MaximumDistanceMeters < VegetationRenderSettings.WholeMapMeters
            ? _vegetation.MaximumDistanceMeters * _vegetation.MaximumDistanceMeters : float.PositiveInfinity);
        frame.Set(SceneryFrame.ViewDepth, new Vector4(matrices.View.M13, matrices.View.M23, matrices.View.M33, matrices.View.M43));
        frame.Set(SceneryFrame.Wind, VegetationVisualMotion.Wind(_scenerySeconds)); frame.Set(SceneryFrame.EarlierWind, VegetationVisualMotion.Wind(_earlierScenerySeconds));
        frame.Set(SceneryFrame.Camera, _sceneryCamera); frame[SceneryFrame.Windy] = _scenerySeconds.HasValue ? 1u : 0;
        frame.Set(SceneryFrame.ThinStart, ThinsScenery ? SceneryField.ThinStartPixels : 1e-9f); frame.Set(SceneryFrame.ThinEnd, SceneryField.ThinEndPixels / SceneryField.ThinStartPixels);
        frame.Set(SceneryFrame.CasterHeight, ChunkDecorationChunk.MinimumCasterHeightMeters);
        frame.Set(SceneryFrame.CropRange, DecorationSettings.GroundCover.RangeMeters);

        frame.SetView(SceneryList.Main, ViewFrustum.FromViewProjection(matrices.ViewProjection), matrices.ViewProjection, 0, alone: false);
        int shadows = 0;
        if (_sceneryRequest.Shadow is { } cascades)
            for (int i = 0; i < cascades.Count; i++)
            {
                // What the kept map shows already is not drawn again.
                if (_shadowPlan.Keeps(i) && !_shadowPlan.Renews(i)) continue;
                Matrix4x4 projection = cascades[i].ViewProjection;
                float scale = DirectionalShadowProjection.IsParallel(projection) ? new Vector3(projection.M11, projection.M21, projection.M31).Length() * _graphics.DirectionalShadows.Resolution / 2 : 0;
                frame.SetView(SceneryList.FirstShadow + i, ViewFrustum.FromViewProjection(projection), projection,
                    float.IsFinite(scale) && scale > 0 ? SmallestCasterTexels / scale : 0, alone: _keepsShadows && i > 0);
                shadows++;
            }
        bool motion = _motionPipeline is not null && _scenerySeconds is { } now && _earlierScenerySeconds is { } earlier && now != earlier;
        _scenery.Run(context, _arena, _tables.Changes, _sceneryMeshes.Count + 1, shadows, maximumCasters, motion);
        CountUpload(_arena.WrittenBytes - before);
    }

    internal void RenderScenery(IGraphicsCommandContext context)
    {
        InstanceRenderDiagnostics diagnostics = RecordScenery(context, null, int.MaxValue, int.MaxValue);
        SceneryCounts counts = _scenery!.Counts;
        LastDiagnostics = diagnostics with
        {
            VisibleInstances = counts.Visible, CulledInstances = Math.Max(0, _sceneryField!.Count - counts.Visible), HighLodInstances = counts.Level0,
            ReducedLodInstances = counts.Level1 + counts.Level2 + counts.Level3, Lod1Instances = counts.Level1, Lod2Instances = counts.Level2,
            RuntimeMeshInstances = counts.Parts, TexturedRuntimeMeshInstances = counts.Parts, AnimatedVegetationInstances = counts.Moving,
            ChosenByGraphicsCard = counts.Visible, CompletedGraphicsCardDrawCalls = counts.Draws, DetailReduced = counts.KeptShare is > 0 and < 1
        };
        WorkMetrics = new(_sceneryField.Count, 0, 0, 0, 0, _sceneryMeshes.Count, 0, counts.Visible, 0, counts.Parts, diagnostics.DrawCalls, 0) { DrawnRoots = counts.Visible };
    }

    internal void RenderSceneryShadow(IGraphicsCommandContext context, in GraphicsDirectionalShadowFrame shadow, int maximumCasters, int maximumDraws)
    {
        InstanceRenderDiagnostics view = RecordScenery(context, shadow, maximumCasters, maximumDraws);
        int parts = _scenery!.PartsIn(SceneryList.FirstShadow + shadow.Cascade);
        view = view with { VisibleInstances = parts, RuntimeMeshInstances = parts, TexturedRuntimeMeshInstances = parts, ChosenByGraphicsCard = parts };
        LastShadowDiagnostics = shadow.Cascade == 0 ? view : LastShadowDiagnostics with
        {
            DrawCalls = LastShadowDiagnostics.DrawCalls + view.DrawCalls, RuntimeMeshInstances = LastShadowDiagnostics.RuntimeMeshInstances + parts,
            TexturedRuntimeMeshInstances = LastShadowDiagnostics.TexturedRuntimeMeshInstances + parts
        };
    }

    private InstanceRenderDiagnostics RecordScenery(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame? shadow, int maximumCasters, int maximumDraws)
    {
        ThrowIfDisposed();
        if (!_sceneryPrepared) throw new InvalidOperationException("Prepare decoration before recording.");
        _runtimeAssets!.BeginRecord();
        try
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            _viewUploadBytes = 0;
            ChooseScenery(context, maximumCasters);
            DecorationUploadMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Span<float> constants = stackalloc float[RootConstantCount];
            WriteMatrix(shadow?.ViewProjection ?? _sceneryMatrices.ViewProjection, constants);
            _lighting.WriteShaderConstants(constants[MatrixRootConstantCount..]);
            constants[30] = 0; constants[31] = 0;
            constants[32] = _sceneryCamera.X; constants[33] = _sceneryCamera.Y; constants[34] = _sceneryCamera.Z; constants[35] = PackedDust();
            int list = shadow is { } frame ? SceneryList.FirstShadow + frame.Cascade : SceneryList.Main, draws = 0;
            foreach (SceneryRun run in _sceneryRuns)
            {
                if (draws == maximumDraws) break;
                context.SetPipeline(PipelineOf(InstanceBatchKind.World, shadow.HasValue, run.Kind));
                context.SetVertexConstants(shadow.HasValue ? constants[..MatrixRootConstantCount] : constants);
                // The picture may have been exchanged for a finer one since the draw calls were sorted.
                if (shadow.HasValue && run.Material.CutsShadows && run.Kind != SurfaceKind.Plain) context.SetPixelTexture(0, _runtimeAssets.ResolveMaterial(run.Material.MaterialId.Value).BaseColorTexture);
                BindScenery(context, _scenery!.Rows, InstanceStride);
                context.DrawIndexedIndirect(_scenery.Arguments, run.Count, _scenery.ArgumentOffset(list, run.First));
                draws++;
            }
            return new(_sceneryField!.Count, 0, 0, draws);
        }
        finally { _runtimeAssets.EndRecord(); }
    }

    private void BindScenery(IGraphicsCommandContext context, IGraphicsBuffer rows, int stride)
    {
        context.SetVertexBuffer(_sceneryVertices!, RuntimeMeshData.VertexStride);
        context.SetIndexBuffer(_sceneryIndices!, GraphicsIndexFormat.ThirtyTwoBit);
        context.SetVertexBuffer(rows, stride, 0, inputSlot: 1);
    }

    /// <summary>Tells the picture how far the wind has moved the plants. Everything else only moves with the camera.</summary>
    internal void RenderSceneryMotion(IGraphicsCommandContext context, in GraphicsMotionCamera camera)
    {
        if (_motionPipeline is not null && _sceneryChosen && _scenerySeconds is { } now && _earlierScenerySeconds is { } earlier && now != earlier && _sceneryMeshes.Count > 0)
        {
            Span<float> constants = stackalloc float[InstanceMotionPipeline.RootConstantCount];
            WriteMatrix(camera.ViewProjection, constants);
            WriteMatrix(camera.EarlierViewProjection, constants[16..]);
            context.SetPipeline(_motionPipeline);
            context.SetVertexConstants(constants);
            BindScenery(context, _scenery!.Motion, MotionStride);
            context.DrawIndexedIndirect(_scenery.Arguments, _sceneryMeshes.Count, _scenery.ArgumentOffset(SceneryList.Motion, 1));
        }
        KeepSceneryMotion();
    }

    internal void KeepSceneryMotion() => _earlierScenerySeconds = _sceneryChosen ? _scenerySeconds : null;

    /// <summary>Lets the processor choose for all views of a picture that was prepared for the graphics card.</summary>
    internal void SelectInstead(RtsCamera camera, RenderWorld world, in RenderPreparationRequest request) =>
        SelectPrepared(DescribeSelection(camera, world, request.Width, request.Height, 1, request.PresentationSeconds, null), request.Shadow);

    /// <summary>The processor takes over. What the graphics card knew about the last picture is then too old.</summary>
    internal void LeaveScenery() { _sceneryPrepared = _sceneryChosen = false; _earlierScenerySeconds = null; }

    private void ReleaseScenery()
    {
        _scenery?.Dispose(); _scenery = null;
        _sceneryVertices?.Dispose(); _sceneryIndices?.Dispose();
        _sceneryVertices = _sceneryIndices = null;
        _sceneryField = null; _sceneryMeshes.Clear(); _sceneryRuns.Clear();
    }
}
