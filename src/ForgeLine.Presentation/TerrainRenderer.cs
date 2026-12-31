using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum TerrainDebugVisualizationMode : byte
{
    None = 0,
    ControlRed = 1,
    ControlGreen = 2,
    ControlBlue = 3,
    ControlAlpha = 4,
    MaterialPalette = 5
}

/// <summary>
/// Draws the ground of a map from any distance. The coarser levels of the whole map are always in the graphics memory.
/// Chunks with their materials join them around the camera, or everywhere if the map is small enough.
/// </summary>
public sealed partial class TerrainRenderer : IDisposable
{
    // Ground, material shares, four points of the worked ground, three textures for each of four materials, and the next level.
    private const int TextureSamplesPerPixel = 1 + 1 + 4 + 12 + 2;
    private const int LayerCount = TerrainChunkSplatData.LayerCount;

    private readonly IGraphicsDevice _graphics;
    private readonly IGraphicsPipeline _pipeline;
    private readonly IGraphicsPipeline? _shadowPipeline;
    private readonly TerrainPresentationProfile _profile;
    private readonly TerrainResidencySettings _residency;
    private readonly SceneLightingSettings _lighting;
    private readonly TerrainSurfaceDetailSettings _surfaceDetail;
    private readonly RuntimeWorldAssetResources? _runtimeAssets;
    private readonly IGraphicsTexture? _fallbackBaseColor;
    private readonly IGraphicsTexture? _fallbackNormal;
    private readonly IGraphicsTexture? _fallbackOrm;
    private readonly Dictionary<TerrainMaterialSlot, RuntimeMaterialResources> _fallbackMaterials = [];
    private readonly Dictionary<uint, TerrainLayerResource[]> _palettes = [];

    private readonly TerrainTiles _tiles;
    private readonly TerrainPatchSelector _selector;
    private readonly CoarseTile[][] _coarse;
    private readonly TerrainPatchMaterials[] _materials;
    private readonly IGraphicsBuffer _indices;
    private readonly List<TerrainPatchSelector.Node> _nodes = [];
    private TerrainPatch[] _patches = new TerrainPatch[256];
    private readonly Dictionary<(int Frame, int Use), FramePatches> _patchBuffers = [];

    private readonly int _owner = Environment.CurrentManagedThreadId;
    private GroundTraces? _traces;
    private SurfaceMarks.SurfaceMarkRenderer? _marks;
    private TerrainView? _view;
    private ViewFrustum _frustum;
    private long _surfaceBytes, _materialBytes, _surfaceUploadBytes, _materialUploadBytes, _surfaceEvictionBytes, _materialEvictionBytes;
    private long _uploads, _evictions, _preparationSteps, _shadowTriangles;
    private double _tileMilliseconds, _colorMilliseconds, _uploadMilliseconds, _materialMilliseconds, _prepareMilliseconds;
    private bool _disposed;

    private readonly record struct CoarseTile(IGraphicsTexture Surface, IGraphicsTexture Color);
    private sealed class FramePatches { internal IGraphicsBuffer? Buffer; internal int Capacity; }

    /// <summary>The materials that this renderer resolved for the map.</summary>
    public TerrainPresentationProfile PresentationProfile => _profile;

    public TerrainRenderer(
        BattlefieldTerrainVisualDefinition visual, IGraphicsDevice graphics, TerrainWorld world,
        IEnvironmentQuery? environmentQuery = null, TerrainInfrastructureMask? infrastructure = null,
        RuntimeAssetCatalog? runtimeAssets = null,
        SceneLightingSettings? lighting = null, TerrainSurfaceDetailSettings? surfaceDetail = null,
        TextureDetailQuality textureDetail = TextureDetailQuality.Full, TerrainResidencySettings? residency = null,
        WorldEnvironmentSettings? environment = null)
        : this(graphics, world,
            TerrainVisualProfileResolver.Resolve(visual, world, environmentQuery, infrastructure, runtimeAssets),
            runtimeAssets, lighting, surfaceDetail, textureDetail, residency, environment)
    {
    }

    public TerrainRenderer(
        IGraphicsDevice graphics,
        TerrainWorld world,
        TerrainPresentationProfile? presentationProfile = null,
        RuntimeAssetCatalog? runtimeAssets = null,
        SceneLightingSettings? lighting = null,
        TerrainSurfaceDetailSettings? surfaceDetail = null, TextureDetailQuality textureDetail = TextureDetailQuality.Full,
        TerrainResidencySettings? residency = null, WorldEnvironmentSettings? environment = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(world);
        _graphics = graphics;
        _residency = residency ?? TerrainResidencySettings.Eager;
        _residency.Validate();
        WorldEnvironmentSettings appearance = (environment ?? new()) with { ReceivesLocalLights = graphics.LocalLights.Enabled, ReceivesMarks = graphics.LocalLights.Marks > 0 };
        appearance.Validate();
        _lighting = lighting ?? SceneLightingSettings.Default;
        _lighting.Validate();
        _surfaceDetail = surfaceDetail ?? TerrainSurfaceDetailSettings.Default;
        _surfaceDetail.Validate();
        _profile = presentationProfile ?? TerrainPresentationProfile.CreateCentralDivide(runtimeAssets);
        _coarse = [];
        try
        {
            long started = Stopwatch.GetTimestamp();
            _tiles = new(world, _profile, _profile.Surroundings?.Heights, _surfaceDetail.Enabled);
            _selector = new(_tiles);
            _pipeline = TerrainMaterialPipeline.CreateTerrainPipeline(graphics, _surfaceDetail, appearance);
            if (graphics.SceneReflections && _surfaceDetail.Enabled) _reflectionPipeline = TerrainMaterialPipeline.CreateReflectionPipeline(graphics, _surfaceDetail);
            if (graphics.DirectionalShadows.Enabled) _shadowPipeline = TerrainMaterialPipeline.CreateShadowPipeline(graphics);
            _profile.Biome.Configure(graphics);
            _runtimeAssets = runtimeAssets is null ? null : new RuntimeWorldAssetResources(graphics, runtimeAssets, textureDetail);
            if (_runtimeAssets is null)
            {
                _fallbackBaseColor =
                    CreateSolidTexture(
                        graphics,
                        255,
                        255,
                        255,
                        255,
                        GraphicsTextureColorSpace.Srgb);
                _fallbackNormal =
                    CreateSolidTexture(
                        graphics,
                        128,
                        128,
                        255,
                        255,
                        GraphicsTextureColorSpace.Linear);
                _fallbackOrm =
                    CreateSolidTexture(
                        graphics,
                        255,
                        255,
                        0,
                        255,
                        GraphicsTextureColorSpace.Linear);
            }

            if (appearance.ReceivesMarks) _marks = new(graphics, world, _profile, _lighting);
            // Without detail on the ground there are no traces either.
            if (_profile.Biome.Traces && _surfaceDetail.Enabled) _traces = new(graphics, world, _profile);
            LoadLandscape(appearance);
            _fineData = BuildFineTiles();
            if (_reflectionPipeline is not null) _wet = Array.ConvertAll(_fineData, TerrainTiles.HoldsWater);
            _tileMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            started = Stopwatch.GetTimestamp();
            _materials = new TerrainPatchMaterials[_tiles.ChunkCount];
            var colors = new Vector3[TerrainPresentationProfile.MaterialSlotCount];
            for (int index = 0; index < _materials.Length; index++)
            {
                TerrainFineTile tile = _fineData[index];
                AssetPreparationScope.ThrowIfStopped();
                TerrainLayerResource[] layers = LayersOf(tile.Splat.Palette);
                _materials[index] = Describe(layers);
                foreach (TerrainLayerResource layer in layers) colors[(int)layer.Slot] = layer.MeanColor;
            }
            _materialMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            started = Stopwatch.GetTimestamp();
            TerrainCoarseTile[][] coarse = _tiles.BuildCoarse(_fineData, colors);
            _colorMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            AssetPreparationScope.ThrowIfStopped();

            started = Stopwatch.GetTimestamp();
            _indices = graphics.CreateInitializedStaticBuffer(new(TerrainPatch.Indices * sizeof(uint), StaticGraphicsBufferUsage.Index),
                MemoryMarshal.AsBytes(TerrainPatchSelector.CreateIndices().AsSpan()));
            CountSurface(TerrainPatch.Indices * sizeof(uint));
            _coarse = new CoarseTile[coarse.Length][];
            for (int level = 0; level < coarse.Length; level++) _coarse[level] = new CoarseTile[coarse[level].Length];
            for (int level = 0; level < coarse.Length; level++)
            for (int index = 0; index < coarse[level].Length; index++)
            {
                AssetPreparationScope.ThrowIfStopped();
                TerrainCoarseTile tile = coarse[level][index];
                IGraphicsTexture surface = graphics.CreateTexture(TerrainTexels.Texture(tile.Surface, TerrainTiles.Points));
                _coarse[level][index] = new(surface, null!);
                CountSurface(tile.Surface.Length);
                _coarse[level][index] = new(surface, graphics.CreateTexture(TerrainTexels.Texture(tile.Color, TerrainTiles.Points, color: true)));
                CountMaterial(tile.Color.Length);
            }
            _uploadMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            LoadFineTiles();
        }
        catch
        {
            ReleaseResources();
            throw;
        }

        LastDiagnostics = Diagnose(0, 0, 0, 0);
    }

    private void CountSurface(long bytes) { _surfaceBytes += bytes; _surfaceUploadBytes += bytes; }
    private void CountMaterial(long bytes) { _materialBytes += bytes; _materialUploadBytes += bytes; }

    private TerrainLayerResource[] LayersOf(IReadOnlyList<TerrainMaterialSlot> slots)
    {
        uint key = PaletteKey(slots);
        if (!_palettes.TryGetValue(key, out TerrainLayerResource[]? layers)) _palettes.Add(key, layers = CreateLayers(slots, _profile));
        return layers;
    }

    private static uint PaletteKey(IReadOnlyList<TerrainMaterialSlot> slots) =>
        (uint)slots[0] | (uint)slots[1] << 8 | (uint)slots[2] << 16 | (uint)slots[3] << 24;

    private static TerrainPatchMaterials Describe(TerrainLayerResource[] layers)
    {
        if (layers.Length != LayerCount) throw new InvalidOperationException($"Terrain rendering requires {LayerCount} active material layers.");
        return new((uint)layers[0].Material.TableIndex, (uint)layers[1].Material.TableIndex, (uint)layers[2].Material.TableIndex, (uint)layers[3].Material.TableIndex,
            layers[0].WorldUvScale, layers[1].WorldUvScale, layers[2].WorldUvScale, layers[3].WorldUvScale,
            PackRgb10(layers[0].Color), PackRgb10(layers[1].Color),
            PackRgb10(layers[2].Color), PackRgb10(layers[3].Color),
            (uint)layers[0].Slot | (uint)layers[1].Slot << 8 | (uint)layers[2].Slot << 16 | (uint)layers[3].Slot << 24);
    }

    public TerrainWorkMetrics WorkMetrics => new()
    {
        MeshBuilds = _tiles.ChunkCount, SplatBuilds = _tiles.ChunkCount,
        PreparedChunks = _fineData.Length, PreparedBytes = _fineDataBytes,
        GeometryUploadBytes = _surfaceUploadBytes, ControlUploadBytes = _materialUploadBytes,
        GeometryEvictionBytes = _surfaceEvictionBytes, ControlEvictionBytes = _materialEvictionBytes,
        ResidentGeometryBytes = _surfaceBytes, ResidentControlBytes = _materialBytes,
        RequiredChunks = _wantedCount, ResidentChunks = _fineCount, IndexPatterns = 1,
        TextureBindings = 1, MainTriangles = LastDiagnostics.SubmittedTriangles, ShadowTriangles = _shadowTriangles,
        IsPrepared = IsPrepared, PreparationSteps = _preparationSteps, MeshMilliseconds = _tileMilliseconds, SplatMilliseconds = _colorMilliseconds,
        UploadMilliseconds = _uploadMilliseconds, MaterialMilliseconds = _materialMilliseconds, PrepareMilliseconds = _prepareMilliseconds
    };

    /// <summary>Shows what the battle has left on the ground, and in a snowy climate the way of everything that moves.</summary>
    public void Observe(PresentationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _marks?.Observe(snapshot);
        _traces?.Observe(snapshot);
    }

    /// <summary>For a picture of one moment: the moments before it, with all of their traces at once.</summary>
    public void ObserveAll(IEnumerable<PresentationSnapshot> snapshots)
    {
        if (_traces is null && _marks is null) return;
        foreach (PresentationSnapshot snapshot in snapshots) Observe(snapshot);
        _traces?.Prepare(all: true);
    }

    internal GroundTraces? Traces => _traces;
    internal SurfaceMarks.SurfaceMarkRenderer? Marks => _marks;
    public SurfaceMarks.SurfaceMarkDiagnostics MarkDiagnostics => _marks?.Diagnostics ?? default;

    public bool IsPrepared => !_disposed && _view is not null;

    public bool DebugChunksEnabled { get; set; } = true;

    public TerrainDebugVisualizationMode DebugVisualizationMode { get; set; }

    public SceneLightingSettings Lighting => _lighting;

    public TerrainRenderDiagnostics LastDiagnostics { get; private set; }

    public RuntimeMaterialDiagnostics MaterialDiagnostics => _runtimeAssets?.MaterialDiagnostics ?? default;

    /// <summary>Loads everything that this view wants before it returns, for pictures that have to be complete.</summary>
    public void Prepare(RtsCamera camera, int width, int height) => Prepare(camera, width, height, int.MaxValue);

    /// <summary>
    /// Follows the camera. Loads at most this many chunks. Until the others are there, their place shows the next coarser level.
    /// </summary>
    public void PrepareStep(RtsCamera camera, int width, int height, int maximumNewChunks = 2)
    {
        if (maximumNewChunks is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(maximumNewChunks));
        Prepare(camera, width, height, maximumNewChunks);
    }

    private void Prepare(RtsCamera camera, int width, int height, int maximumNewChunks)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(camera);
        if (_graphics.IsRecording) throw new InvalidOperationException("Prepare the terrain before recording a frame.");
        AssetPreparationScope.ThrowIfStopped();
        long started = Stopwatch.GetTimestamp();
        _preparationSteps++;
        PrepareLandscapeHaze();
        _traces?.Prepare(all: maximumNewChunks == int.MaxValue);
        _marks?.Prepare(camera, width, height, all: maximumNewChunks == int.MaxValue);
        See(camera, width, height);
        FollowCamera(maximumNewChunks);
        _prepareMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void See(RtsCamera camera, int width, int height)
    {
        TerrainView view = TerrainView.Create(camera, width, height);
        _view = view;
        _frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(width, height).ViewProjection);
        // A material pixel should still cover a few texels of the smallest useful mips, and patches of one chunk end here.
        _wantedMaterialEnd = MathF.Min(view.CellReach * PixelsPerMaterial, view.CellReach * _selector.CellMeters(TerrainPatchSelector.LastChunkLevel) * .98f);
        if (AllFineLoaded) _materialEnd = _wantedMaterialEnd;
    }

    public void Render(IGraphicsCommandContext context, RtsCamera camera)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        long started = Stopwatch.GetTimestamp();
        See(camera, context.Width, context.Height);
        TerrainView view = _view!.Value;
        _nodes.Clear();
        _selector.Select(view, _frustum, _nodes);

        Span<float> constants = stackalloc float[TerrainMaterialPipeline.RootConstantCount];
        WriteMatrix(camera.GetMatrices(context.Width, context.Height).ViewProjection, constants);
        int muting = (int)MathF.Round(RtsOverviewDetail.SymbolStrength(camera) * 255);
        constants[16] = BitConverter.Int32BitsToSingle((muting << 8) | ((int)DebugVisualizationMode << 1) | (DebugChunksEnabled ? 1 : 0));
        constants[17] = camera.Position.X; constants[18] = camera.Position.Y; constants[19] = camera.Position.Z;
        _lighting.WriteShaderConstants(constants[20..]);
        constants[34] = _tiles.LowestHeight; constants[35] = _tiles.HeightRange;
        view.Constants.CopyTo(constants[36..]);
        (_tiles.Origin + _tiles.Size).CopyTo(constants[40..]);
        constants[42] = _materialEnd * .55f; constants[43] = _materialEnd * .97f;

        constants.CopyTo(_constants);
        int draws = 0;
        context.SetIndexBuffer(_indices, GraphicsIndexFormat.ThirtyTwoBit);
        if (_nodes.Count > 0)
        {
            context.SetPipeline(_pipeline);
            context.SetVertexConstants(constants);
            DrawPatches(context, MainUse, _nodes.Count, DescribeNodes());
            draws++;
        }
        int patches = _nodes.Count, landscape = RenderLandscape(context, constants);
        if (landscape > 0) { draws++; patches += landscape; }

        int visible = 0;
        for (int index = 0; index < _tiles.ChunkCount; index++)
            if (_frustum.Intersects(_tiles.Chunk(index).Bounds)) visible++;
        LastDiagnostics = Diagnose(visible + landscape / LandscapePatches, (long)patches * TerrainPatch.Indices / 3, draws, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private TerrainRenderDiagnostics Diagnose(int visible, long triangles, int draws, double milliseconds)
    {
        int total = _tiles.ChunkCount + _landscape.Count;
        return new(total, visible, total - visible, triangles, draws, 1, _fineCount + _landscape.Count, 0, TextureSamplesPerPixel, milliseconds)
        {
            SurfaceDetailEnabled = _surfaceDetail.Enabled,
            RootSignatureDwords = _shadowPipeline is null ? TerrainMaterialPipeline.RootConstantCount + 3 : 8,
            ResidentChunks = _fineCount, RequiredChunks = _wantedCount,
            ResidentGeometryBytes = _surfaceBytes, ResidentControlBytes = _materialBytes,
            ChunkUploads = _uploads, ChunkEvictions = _evictions, ResidencyCpuMilliseconds = _prepareMilliseconds
        };
    }

    private ReadOnlySpan<TerrainPatch> DescribeNodes()
    {
        if (_patches.Length < _nodes.Count) _patches = new TerrainPatch[_nodes.Count * 2];
        for (int index = 0; index < _nodes.Count; index++) Describe(_nodes[index], out _patches[index]);
        return _patches.AsSpan(0, _nodes.Count);
    }

    private void Describe(TerrainPatchSelector.Node node, out TerrainPatch patch)
    {
        patch = default;
        patch.CellMeters = _selector.CellMeters(node.Level);
        patch.Place = _tiles.Origin + new Vector2(node.X, node.Z) * (patch.CellMeters * TerrainPatch.Cells);
        patch.Level = node.Level;
        patch.TileCells = TerrainTiles.Cells;
        (patch.Rise, patch.NextRise) = _selector.Rise(node);
        if (node.Level <= TerrainPatchSelector.LastChunkLevel)
        {
            int shift = TerrainPatchSelector.LastChunkLevel - node.Level, x = node.X >> shift, z = node.Z >> shift, chunk = z * _tiles.ChunksX + x;
            CoarseTile next = _coarse[0][(z >> 1) * _tiles.TilesX(1) + (x >> 1)];
            if (_fine[chunk] is { } fine)
            {
                patch.TilePlace = _tiles.Origin + new Vector2(x, z) * _tiles.ChunkMeters;
                patch.TileMeters = _tiles.ChunkMeters;
                patch.Textures = new((uint)fine.Surface.TableIndex, (uint)next.Surface.TableIndex, 0, (uint)next.Color.TableIndex);
                patch.Flags = Half(x, z) | (fine.Work is null ? TerrainPatchFlags.Unworked : 0);
                patch.Missing = MissingAt(x, z);
                patch.Control = (uint)fine.Control.TableIndex;
                patch.Work = (uint)(fine.Work?.TableIndex ?? 0);
                patch.Materials = _materials[chunk];
                patch.Traces = _traces?.Find(x + (int)MathF.Round(_tiles.Origin.X / _tiles.ChunkMeters), z + (int)MathF.Round(_tiles.Origin.Y / _tiles.ChunkMeters)) is { } traces ? (uint)traces.TableIndex + 1 : 0;
            }
            else
            {
                patch.TilePlace = _tiles.Origin + new Vector2(x >> 1, z >> 1) * (_tiles.ChunkMeters * 2);
                patch.TileMeters = _tiles.ChunkMeters * 2;
                patch.Textures = new((uint)next.Surface.TableIndex, (uint)next.Surface.TableIndex, 0, (uint)next.Color.TableIndex);
                patch.Flags = TerrainPatchFlags.NextIsSame;
                patch.Missing = uint.MaxValue;
            }
            // Wherever ground is missing, the next tile shows, which is as coarse as level 1.
            if (patch.Missing != 0) patch.Rise = MathF.Max(patch.Rise, _selector.Rise(1, node));
            return;
        }
        int level = node.Level - TerrainPatchSelector.LastChunkLevel;
        CoarseTile tile = _coarse[level - 1][node.Z * _tiles.TilesX(level) + node.X];
        bool last = level == _tiles.CoarseLevels;
        CoarseTile coarser = last ? tile : _coarse[level][(node.Z >> 1) * _tiles.TilesX(level + 1) + (node.X >> 1)];
        patch.TilePlace = patch.Place;
        patch.TileMeters = patch.CellMeters * TerrainPatch.Cells;
        patch.Textures = new((uint)tile.Surface.TableIndex, (uint)coarser.Surface.TableIndex, (uint)tile.Color.TableIndex, (uint)coarser.Color.TableIndex);
        patch.Flags = TerrainPatchFlags.Coarse | (last ? TerrainPatchFlags.NextIsSame : Half(node.X, node.Z));
    }

    private static TerrainPatchFlags Half(int x, int z) =>
        ((x & 1) != 0 ? TerrainPatchFlags.NextRight : 0) | ((z & 1) != 0 ? TerrainPatchFlags.NextFront : 0);

    // Every use of a frame has its own memory, because an earlier draw of the frame still reads the other.
    private const int MainUse = GraphicsShadowCascades.MaximumCount, LandscapeUse = MainUse + 1, ReflectionUse = MainUse + 2;

    private void DrawPatches(IGraphicsCommandContext context, int use, int count, ReadOnlySpan<TerrainPatch> patches)
    {
        if (!_patchBuffers.TryGetValue((context.FrameIndex, use), out FramePatches? frame)) _patchBuffers.Add((context.FrameIndex, use), frame = new());
        if (frame.Capacity < count)
        {
            frame.Buffer?.Dispose(); frame.Buffer = null; frame.Capacity = 0;
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(count, 64));
            frame.Buffer = _graphics.CreateBuffer(new((ulong)capacity * TerrainPatch.SizeInBytes, GraphicsBufferMemory.Upload));
            frame.Capacity = capacity;
        }
        frame.Buffer!.SetData(patches);
        context.SetVertexBuffer(frame.Buffer, TerrainPatch.SizeInBytes);
        context.DrawIndexedInstanced(TerrainPatch.Indices, count);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Dispose terrain on its creating render owner.");
        ReleaseResources();
        _disposed = true;
    }

    private void ReleaseResources()
    {
        ReleaseFineTiles();
        _traces?.Dispose();
        _marks?.Dispose();
        foreach (CoarseTile[] level in _coarse)
        foreach (CoarseTile tile in level) { tile.Surface?.Dispose(); tile.Color?.Dispose(); }
        _indices?.Dispose();
        foreach (FramePatches frame in _patchBuffers.Values) frame.Buffer?.Dispose();
        _patchBuffers.Clear();
        DisposeLandscape();
        _palettes.Clear();
        ReleaseFallbackMaterials();
        _fallbackOrm?.Dispose();
        _fallbackNormal?.Dispose();
        _fallbackBaseColor?.Dispose();
        _runtimeAssets?.Dispose();
        _reflectionPipeline?.Dispose();
        _pipeline?.Dispose();
        _shadowPipeline?.Dispose();
    }

    private TerrainLayerResource[] CreateLayers(
        IReadOnlyList<TerrainMaterialSlot> palette,
        TerrainPresentationProfile profile)
    {
        var layers =
            new TerrainLayerResource[
                LayerCount];

        for (int index = 0;
             index < layers.Length;
             index++)
        {
            TerrainMaterialSlot slot =
                palette[index];
            TerrainMaterialDefinition definition =
                profile.GetMaterial(
                    slot);
            RuntimeMaterialResources material =
                _runtimeAssets is null
                    ? CreateFallbackMaterial(
                        slot, definition)
                    : _runtimeAssets.ResolveGroundMaterial(
                        definition.AssetId);
            float tileMeters =
                float.IsFinite(
                    definition.TextureTileMeters) &&
                definition.TextureTileMeters >
                    0.0f
                    ? definition.TextureTileMeters
                    : 128.0f;
            Vector2 worldUvScale =
                material.UvScale /
                tileMeters;

            layers[index] =
                new TerrainLayerResource(
                    slot,
                    material,
                    worldUvScale,
                    material.BaseColorFactor * new Vector4(definition.Tint, 1),
                    material.MeanColor * definition.Tint);
        }

        return layers;
    }

    private RuntimeMaterialResources CreateFallbackMaterial(TerrainMaterialSlot slot, in TerrainMaterialDefinition definition)
    {
        if (_fallbackMaterials.TryGetValue(slot, out RuntimeMaterialResources known)) return known;
        RuntimeMaterialResources material = new RuntimeMaterialResources(AssetId.Parse(definition.AssetId),
            _fallbackBaseColor!, _fallbackNormal!, _fallbackOrm!, _fallbackBaseColor!, new Vector4(definition.BaseColor, 1),
            definition.Roughness, definition.Metallic, 0, Vector2.One, false) { MeanColor = definition.BaseColor }.Publish(_graphics);
        _fallbackMaterials.Add(slot, material);
        return material;
    }

    private void ReleaseFallbackMaterials()
    {
        foreach (RuntimeMaterialResources material in _fallbackMaterials.Values) material.Entry!.Dispose();
        _fallbackMaterials.Clear();
    }

    private static uint PackRgb10(
        in Vector4 color)
    {
        uint red =
            PackUnorm(
                color.X,
                1_023);
        uint green =
            PackUnorm(
                color.Y,
                1_023);
        uint blue =
            PackUnorm(
                color.Z,
                1_023);

        return red |
            (green << 10) |
            (blue << 20);
    }

    private static uint PackUnorm(
        float value,
        uint maximum)
    {
        float clamped =
            Math.Clamp(
                value,
                0.0f,
                1.0f);

        return checked(
            (uint)MathF.Round(
                clamped *
                maximum));
    }

    private static IGraphicsTexture CreateSolidTexture(
        IGraphicsDevice graphics,
        byte red,
        byte green,
        byte blue,
        byte alpha,
        GraphicsTextureColorSpace colorSpace) =>
        graphics.CreateTexture(
            new GraphicsTextureData(
                new GraphicsTextureDescription(
                    1,
                    1,
                    GraphicsTextureFormat.Rgba8Unorm,
                    colorSpace,
                    1),
                [
                    new GraphicsTextureMipData(
                        1,
                        1,
                        4,
                        [
                            red,
                            green,
                            blue,
                            alpha
                        ])
                ]));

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

    private void ThrowIfDisposed()
    {
        if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Terrain GPU resources belong to their creating render owner.");
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private readonly record struct TerrainLayerResource(
        TerrainMaterialSlot Slot,
        RuntimeMaterialResources Material,
        Vector2 WorldUvScale,
        Vector4 Color,
        Vector3 MeanColor);
}
