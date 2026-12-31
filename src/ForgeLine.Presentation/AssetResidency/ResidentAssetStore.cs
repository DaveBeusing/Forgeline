using System.Runtime.InteropServices;
using ForgeLine.Graphics.RenderContracts;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal sealed partial class ResidentAssetStore : IDisposable
{
    private readonly IGraphicsDevice _graphics;
    private readonly RuntimeAssetCatalog _catalog;
    private readonly TextureDetailQuality _textureDetail;
    private readonly Dictionary<AssetId, RuntimeSkinBinding> _skins = [];
    private readonly Dictionary<AssetId, RuntimeAnimationData> _clips = [];
    private readonly Dictionary<AssetId, RuntimeMeshBuffers> _meshes = [];
    private readonly Dictionary<int, IGraphicsBuffer> _vertexPools = [];
    private readonly Dictionary<AssetId, RuntimeMaterialResources> _materials = [];
    private readonly Dictionary<AssetId, RuntimeTextureResource> _textures = [];
    private readonly AssetStreamer? _streamer;
    // The simplest model of the same thing, and the meshes that show it at the moment.
    private readonly Dictionary<AssetId, AssetId> _coarsest = [];
    private readonly HashSet<AssetId> _standIns = [];
    /// <summary>With streaming the content only passes through the memory of the game.</summary>
    internal const long MaximumStreamedPayloadBytes = 1024 * 1024 * 1024;
    private readonly IGraphicsTexture _whiteBaseColor;
    private readonly IGraphicsTexture _flatNormal;
    private readonly IGraphicsTexture _neutralOrm;
    private readonly IGraphicsTexture _blackEmissive;
    private readonly IGraphicsTexture _missingBaseColor;
    private long _materialBindingFailures;
    private long _residentMeshBytes;
    private long _residentClipBytes;
    private long _residentSkinBytes;
    internal const int MaximumLoadedSkins = 36;
    internal const long MaximumSkinCacheBytes = 48 * 1024 * 1024;
    internal const int MaximumLoadedClips = 448;
    internal const long MaximumClipCacheBytes = 32 * 1024 * 1024;
    private bool _disposed;
    private readonly PreparedAssetSet _prepared;
    private long _residentTextureMipBytes;
    private readonly long _residentBudget;
    // The desert is the climate with the most models of its own and pins 301,310,612 B of meshes and textures.
    // A new vehicle or building adds about 2 to 4 MiB.
    // This pinned-payload policy is separate from allocator/VRAM totals and streaming/frame budgets.
    internal const long MaximumResidentBytes = 384 * 1024 * 1024;
    internal bool RequiredReady { get; private set; }
    internal PreparedAssetSet Prepared => _prepared;
    internal long ResidentTextureMipBytes => _residentTextureMipBytes;

    internal AssetResidencyState State { get; private set; } = AssetResidencyState.Prepared;
    internal double PublicationMilliseconds { get; private set; }
    private readonly int _owner = Environment.CurrentManagedThreadId;
    internal void PrepareRequiredAssets(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        if (RequiredReady) return;
        long publicationStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            _prepared.ValidateBindings();
            State = AssetResidencyState.Uploading;
            var work = _prepared.Meshes.Keys.Select(static id => (Id: id, Mesh: true))
                .Concat(_prepared.Materials.Keys.Select(static id => (Id: id, Mesh: false)))
                .OrderBy(static x => x.Id.Value, StringComparer.Ordinal).ToArray();
            int index = 0;
            while (index < work.Length)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                long bytesBefore = _residentMeshBytes + _residentTextureMipBytes;
                int count = 0;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AssetPreparationScope.ThrowIfStopped();
                    var asset = work[index++]; count++;
                    if (asset.Mesh) TryGetMesh(asset.Id.Value, out _);
                    else if (ResolveMaterial(asset.Id.Value).UsesDevelopmentFallback)
                        throw new InvalidDataException($"Required material '{asset.Id}' has invalid texture bindings.");
                }
                while (index < work.Length && count < 16 &&
                    _residentMeshBytes + _residentTextureMipBytes - bytesBefore < PreparedAssetSet.StepBytes &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(start) < PreparedAssetSet.StepTime);
                // Required startup work drains bounded steps before the first render frame.
                // There is no optional prefetch and no partially ready frame publication.
            }
            cancellationToken.ThrowIfCancellationRequested();
            AssetPreparationScope.ThrowIfStopped();
            if (_streamer is not null) _prepared.ReleaseGeometryAndTextures();
            RequiredReady = true; State = AssetResidencyState.Ready;
        }
        catch { State = AssetResidencyState.Failed; throw; }
        finally { PublicationMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(publicationStarted).TotalMilliseconds; }
    }
    private void Reserve(long bytes)
    {
        if (_streamer is not null) return;
        if (checked(_residentMeshBytes + _residentTextureMipBytes + bytes) > _residentBudget)
            throw new InvalidDataException("Required pinned visual assets exceed the configured resident policy.");
    }

    public ResidentAssetStore(
        IGraphicsDevice graphics,
        RuntimeAssetCatalog catalog, TextureDetailQuality textureDetail = TextureDetailQuality.Full,
        long residentBudget = MaximumResidentBytes, AssetStreamingSettings? streaming = null, BiomeLook? climate = null)
    {
        _graphics =
            graphics ??
            throw new ArgumentNullException(nameof(graphics));
        _catalog =
            catalog ??
            throw new ArgumentNullException(nameof(catalog));

        if (!Enum.IsDefined(textureDetail)) throw new ArgumentOutOfRangeException(nameof(textureDetail));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(residentBudget);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(residentBudget, MaximumResidentBytes);
        _residentBudget = residentBudget;
        _textureDetail = textureDetail;
        if (streaming is not null)
            foreach (RuntimeAssetRecord record in catalog.Manifest.Assets)
                if (record is { Type: RuntimeAssetType.Mesh, Lods.Count: > 0 })
                {
                    // The last level can be a card with a material of its own. It cannot stand in for a mesh, the level before it can.
                    AssetId[] levels = [AssetId.Parse(record.Id), .. record.Lods.Select(static lod => AssetId.Parse(lod.AssetId))];
                    levels = [.. levels.Where(id => catalog.TryGet(id, out var level) && level!.MaterialReferences.SequenceEqual(record.MaterialReferences))];
                    foreach (AssetId id in levels.SkipLast(1)) _coarsest.TryAdd(id, levels[^1]);
                }
        _prepared = streaming is null ? new(catalog, climate: climate) : new(catalog, MaximumStreamedPayloadBytes, _coarsest.ContainsKey, climate);
        while (!_prepared.PrepareStep(CancellationToken.None)) { }
        AssetPreparationScope.ThrowIfStopped();
        if (streaming is { } detail)
        {
            _streamer = new(graphics, catalog, detail.BudgetBytes);
            // Pool vertices cannot be evicted separately: reserve each frozen pool once, even before its first fine mesh arrives.
            for (int pool = 0; pool < _prepared.Vertices.Count; pool++)
                _streamer.AddFixed(StreamedTexture.MemoryPlace((long)_prepared.Vertices.Vertices(pool).Length * RuntimeMeshData.VertexStride));
        }


        IGraphicsTexture? whiteBaseColor = null;
        IGraphicsTexture? flatNormal = null;
        IGraphicsTexture? neutralOrm = null;
        IGraphicsTexture? blackEmissive = null;
        IGraphicsTexture? missingBaseColor = null;

        try
        {
            whiteBaseColor =
                CreateSolidTexture(
                    255,
                    255,
                    255,
                    255,
                    GraphicsTextureColorSpace.Srgb);
            flatNormal =
                CreateSolidTexture(
                    128,
                    128,
                    255,
                    255,
                    GraphicsTextureColorSpace.Linear);
            neutralOrm =
                CreateSolidTexture(
                    255,
                    255,
                    0,
                    255,
                    GraphicsTextureColorSpace.Linear);
            blackEmissive =
                CreateSolidTexture(
                    0,
                    0,
                    0,
                    255,
                    GraphicsTextureColorSpace.Srgb);
            missingBaseColor =
                CreateSolidTexture(
                    255,
                    0,
                    255,
                    255,
                    GraphicsTextureColorSpace.Srgb);

            _whiteBaseColor =
                whiteBaseColor!;
            _flatNormal =
                flatNormal!;
            _neutralOrm =
                neutralOrm!;
            _blackEmissive =
                blackEmissive!;
            _missingBaseColor =
                missingBaseColor!;
        }
        catch
        {
            missingBaseColor?.Dispose();
            blackEmissive?.Dispose();
            neutralOrm?.Dispose();
            flatNormal?.Dispose();
            whiteBaseColor?.Dispose();
            _streamer?.Dispose();
            throw;
        }
    }

    public RuntimeMaterialDiagnostics MaterialDiagnostics
    {
        get
        {
            ThrowIfDisposed();

            return new RuntimeMaterialDiagnostics(
                _materials.Count,
                _textures.Count,
                _materialBindingFailures) { LoadedMeshCount = _meshes.Count, ResidentMeshBytes = _residentMeshBytes, LoadedAnimationCount = _clips.Count, ResidentAnimationBytes = _residentClipBytes, LoadedSkinCount = _skins.Count, ResidentSkinBytes = _residentSkinBytes };
        }
    }

    public bool TryGetMesh(
        in WorldFeaturePresentationMetadata feature,
        WorldAssetLod lod,
        out RuntimeMeshBuffers mesh) =>
        TryGetMesh(
            feature,
            lod,
            out mesh,
            out _);

    public bool TryGetMesh(
        in WorldFeaturePresentationMetadata feature,
        WorldAssetLod lod,
        out RuntimeMeshBuffers mesh,
        out AssetId assetId)
    {
        if (!feature.IsSpecified)
        {
            mesh = default;
            assetId = default;
            return false;
        }

        WorldPresentationDefinition definition =
            WorldPresentationCatalog.Get(
                feature.Visual);

        return TryGetMesh(
            lod == WorldAssetLod.Reduced
                ? definition.ReducedLodAssetId
                : definition.MeshAssetId,
            out mesh,
            out assetId);
    }

    public bool TryGetMesh(
        string assetId,
        out RuntimeMeshBuffers mesh) =>
        TryGetMesh(
            assetId,
            out mesh,
            out _);

    public bool TryGetMesh(
        string assetId,
        out RuntimeMeshBuffers mesh,
        out AssetId resolvedAssetId)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(
            assetId);

        AssetId id =
            AssetId.Parse(
                assetId);

        if (_meshes.TryGetValue(
                id,
                out mesh))
        {
            resolvedAssetId =
                id;
            return true;
        }

        if (!_catalog.TryGet(
                id,
                out RuntimeAssetRecord? record) ||
            record is null ||
            record.Type != RuntimeAssetType.Mesh)
        {
            mesh = default;
            resolvedAssetId = default;
            return false;
        }

        RuntimeMeshData data = _prepared.Get(id, _prepared.Meshes);
        RuntimeMeshBuffers? stand = _streamer is not null ? StandIn(id, data, record) : null;
        mesh = CreateMeshBuffers(id, data, record, stand);
        _meshes.Add(id, mesh);
        if (_streamer is { } streamer)
        {
            streamer.Describe(id, data, mesh.Lowest, mesh.Highest);
            bool pooled = _prepared.Vertices.TryGet(id, out _);
            long bytes = StreamedTexture.MemoryPlace((long)data.Indices.Count * sizeof(uint));
            if (!pooled) bytes += StreamedTexture.MemoryPlace((long)data.Vertices.Count * RuntimeMeshData.VertexStride);
            if (stand is null) streamer.AddFixed(bytes);
            else { streamer.Add(id, bytes); _standIns.Add(id); }
        }
        resolvedAssetId =
            id;
        return true;
    }

    public RuntimeMaterialResources ResolveMaterial(
        string assetId)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(
            assetId);

        AssetId id =
            AssetId.Parse(
                assetId);

        if (_materials.TryGetValue(
                id,
                out RuntimeMaterialResources cached))
        {
            return cached;
        }

        RuntimeMaterialResources material;

        try
        {
            if (!_catalog.TryGet(
                    id,
                    out RuntimeAssetRecord? record) ||
                record is null ||
                record.Type != RuntimeAssetType.Material)
            {
                RecordMaterialBindingFailure(
                    id,
                    "material asset is missing or has the wrong runtime type");
                material =
                    CreateMissingMaterial(
                        id);
            }
            else
            {
                RuntimeMaterialData data = _prepared.Get(id, _prepared.Materials);
                material =
                    CreateMaterialResources(
                        id,
                        data);
            }
        }
        catch (Exception exception) when (
            exception is IOException or
            InvalidDataException or
            ArgumentException or
            KeyNotFoundException)
        {
            RecordMaterialBindingFailure(
                id,
                exception.Message);
            material =
                CreateMissingMaterial(
                    id);
        }

        material = material.Publish(_graphics);
        _materials.Add(
            id,
            material);
        if (_streamer is not null && !material.UsesDevelopmentFallback && _prepared.Materials.TryGetValue(id, out RuntimeMaterialData? named))
            _streamer.AddMaterial(material.TableIndex, [named.BaseColorTexture, named.NormalTexture, named.OrmTexture, named.EmissiveTexture], material.UvScale);
        return material;
    }

    public bool TryGetMaterialTint(
        in WorldFeaturePresentationMetadata feature,
        out Vector4 tint)
    {
        if (!feature.IsSpecified)
        {
            tint = default;
            return false;
        }

        WorldPresentationDefinition definition =
            WorldPresentationCatalog.Get(
                feature.Visual);
        Vector4 baseTint =
            ResolveMaterial(
                definition.MaterialAssetId)
            .BaseColorFactor;

        tint =
            WorldPresentationCatalog.ApplyStateTint(
                feature,
                baseTint);
        return true;
    }

    public bool TryGetMaterialTint(
        string assetId,
        out Vector4 tint)
    {
        tint =
            ResolveMaterial(
                assetId)
            .BaseColorFactor;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        ThrowIfDisposed();
        State = AssetResidencyState.Retiring;
        Exception? failure = null;
        void Release(IDisposable resource)
        {
            try { resource.Dispose(); }
            catch (Exception exception) { failure ??= exception; }
        }
        if (_streamer is not null) Release(_streamer);
        foreach (var (id, mesh) in _meshes) if (!_standIns.Contains(id)) { Release(mesh.IndexBuffer); if (mesh.Influences is { } influences) Release(influences); }
        // Several meshes can share one vertex buffer.
        foreach (var vertices in _meshes.Values.Select(static mesh => mesh.VertexBuffer).Concat(_vertexPools.Values).Distinct()) Release(vertices);
        foreach (var material in _materials.Values) if (material.Entry is { } entry) Release(entry);
        foreach (var texture in _textures.Values) Release(texture.Texture);
        foreach (var plan in _finePlans.Values) Release(plan);
        Release(_missingBaseColor); Release(_blackEmissive); Release(_neutralOrm);
        Release(_flatNormal); Release(_whiteBaseColor);
        _meshes.Clear(); _standIns.Clear(); _vertexPools.Clear(); _materials.Clear(); _textures.Clear(); _clips.Clear(); _skins.Clear();
        _textureDependents.Clear(); _meanColors.Clear(); _finePlans.Clear();
        _prepared.Release();
        _residentMeshBytes = _residentTextureMipBytes = _residentClipBytes = _residentSkinBytes = 0;
        _disposed = true;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private RuntimeMaterialResources CreateMaterialResources(
        AssetId materialId,
        RuntimeMaterialData data)
    {
        bool hasBindingFailure =
            false;

        IGraphicsTexture baseColor =
            ResolveTexture(
                data.BaseColorTexture,
                RuntimeTextureUsage.Color,
                _whiteBaseColor,
                ref hasBindingFailure);
        IGraphicsTexture normal =
            ResolveTexture(
                data.NormalTexture,
                RuntimeTextureUsage.Normal,
                _flatNormal,
                ref hasBindingFailure);
        IGraphicsTexture orm =
            ResolveTexture(
                data.OrmTexture,
                RuntimeTextureUsage.Orm,
                _neutralOrm,
                ref hasBindingFailure);
        IGraphicsTexture emissive =
            ResolveTexture(
                data.EmissiveTexture,
                RuntimeTextureUsage.Emissive,
                _blackEmissive,
                ref hasBindingFailure);

        Vector4 baseColorFactor =
            hasBindingFailure
                ? new Vector4(
                    1.0f,
                    0.0f,
                    1.0f,
                    1.0f)
                : data.BaseColorFactor;

        if (hasBindingFailure)
        {
            baseColor =
                _missingBaseColor;
        }

        IGraphicsTexture? fine = ResolveFineSurfaces(data.Surfaces, ref hasBindingFailure);
        return new RuntimeMaterialResources(
            materialId,
            baseColor,
            normal,
            orm,
            emissive,
            baseColorFactor,
            data.RoughnessFactor,
            data.MetallicFactor,
            data.EmissiveMultiplier,
            data.UvScale,
            hasBindingFailure)
        {
            UvOffset = data.UvOffset,
            MeanColor = _meanColors.GetValueOrDefault(baseColor, Vector3.One) * new Vector3(baseColorFactor.X, baseColorFactor.Y, baseColorFactor.Z),
            Foliage = data.Foliage,
            Views = data.Views,
            TeamColor = data.TeamColor && !hasBindingFailure,
            FineSurfaces = hasBindingFailure ? null : fine
        };
    }

    // Fine textures are near the camera somewhere in every picture. They stay complete, so their numbers never change.
    private readonly Dictionary<string, IGraphicsTexture> _finePlans = [];

    /// <summary>A small texture with the number of the fine texture for each cell and one more row for bare metal, see FineSurface.hlsli.</summary>
    private IGraphicsTexture? ResolveFineSurfaces(IReadOnlyList<FineSurface> surfaces, ref bool hasBindingFailure)
    {
        if (surfaces.All(static surface => surface == FineSurface.None)) return null;
        string key = string.Concat(surfaces.Select(static surface => (char)('0' + (int)surface)));
        if (_finePlans.TryGetValue(key, out IGraphicsTexture? known)) return known;
        const int size = FineSurfaces.Largest;
        int cells = (int)Math.Sqrt(surfaces.Count);
        var numbers = new Dictionary<FineSurface, int>();
        foreach (FineSurface surface in surfaces.Append(FineSurface.Metal).Where(static surface => surface != FineSurface.None).Distinct())
        {
            IGraphicsTexture texture = ResolveTexture(FineSurfaces.TextureOf(surface), RuntimeTextureUsage.FineSurface, _neutralOrm, ref hasBindingFailure);
            numbers.Add(surface, texture.TableIndex);
        }
        if (hasBindingFailure) return null;
        var pixels = new byte[size * (size + 1) * 4];
        for (int i = 0; i < size * (size + 1); i++)
        {
            int x = i % size, y = i / size;
            FineSurface surface = y == size ? FineSurface.Metal : surfaces[y * cells / size * cells + x * cells / size];
            if (surface == FineSurface.None) continue;
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]) = ((byte)numbers[surface], (byte)(numbers[surface] >> 8), (byte)surface);
        }
        IGraphicsTexture plan = _graphics.CreateTexture(new GraphicsTextureData(
            new GraphicsTextureDescription(size, size + 1, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1),
            [new GraphicsTextureMipData(size, size + 1, size * 4, pixels)]));
        _finePlans.Add(key, plan);
        return plan;
    }

    private RuntimeMaterialResources CreateMissingMaterial(
        AssetId materialId) =>
        new(
            materialId,
            _missingBaseColor,
            _flatNormal,
            _neutralOrm,
            _blackEmissive,
            new Vector4(
                1.0f,
                0.0f,
                1.0f,
                1.0f),
            1.0f,
            0.0f,
            0.0f,
            Vector2.One,
            true);

    private IGraphicsTexture ResolveTexture(
        AssetId? textureId,
        RuntimeTextureUsage expectedUsage,
        IGraphicsTexture fallback,
        ref bool hasBindingFailure)
    {
        if (textureId is null)
        {
            return fallback;
        }

        AssetId id =
            textureId.Value;

        if (_textures.TryGetValue(
                id,
                out RuntimeTextureResource cached))
        {
            if (cached.Usage == expectedUsage)
            {
                return cached.Texture;
            }

            hasBindingFailure =
                true;
            RecordMaterialBindingFailure(
                id,
                $"texture usage {cached.Usage} does not match required usage {expectedUsage}");
            return fallback;
        }

        try
        {
            if (!_catalog.TryGet(
                    id,
                    out RuntimeAssetRecord? record) ||
                record is null ||
                record.Type != RuntimeAssetType.Texture)
            {
                hasBindingFailure =
                    true;
                RecordMaterialBindingFailure(
                    id,
                    "texture asset is missing or has the wrong runtime type");
                return fallback;
            }

            RuntimeTextureData data = _prepared.Get(id, _prepared.Textures);

            RuntimeTextureColorSpace expectedColor = expectedUsage is RuntimeTextureUsage.Color or RuntimeTextureUsage.Emissive
                ? RuntimeTextureColorSpace.Srgb : RuntimeTextureColorSpace.Linear;
            if (data.Usage != expectedUsage || data.ColorSpace != expectedColor)
            {
                hasBindingFailure =
                    true;
                RecordMaterialBindingFailure(
                    id,
                    $"texture usage {data.Usage} does not match required usage {expectedUsage}");
                return fallback;
            }

            IGraphicsTexture texture =
                CreateGraphicsTexture(
                    id,
                    data);
            _textures.Add(
                id,
                new RuntimeTextureResource(
                    texture,
                    data.Usage));
            return texture;
        }
        catch (Exception exception) when (
            exception is IOException or
            InvalidDataException or
            ArgumentException or
            KeyNotFoundException)
        {
            hasBindingFailure =
                true;
            RecordMaterialBindingFailure(
                id,
                exception.Message);
            return fallback;
        }
    }

    private readonly Dictionary<IGraphicsTexture, Vector3> _meanColors = [];

    private IGraphicsTexture CreateGraphicsTexture(AssetId id, RuntimeTextureData data)
    {
        IGraphicsTexture texture = CreateDetail(id, data);
        if (data.Usage == RuntimeTextureUsage.Color) _meanColors.Add(texture, TextureMeanColor.Of(data));
        return texture;
    }

    private IGraphicsTexture CreateDetail(AssetId id, RuntimeTextureData data)
    {
        int skip = Math.Min(IsViewSheet(id) ? Math.Min((int)_textureDetail, 1) : (int)_textureDetail, data.Mips.Count - 1);
        // BC7 top levels retain block-aligned dimensions; tiny/odd chains keep the nearest usable level.
        while (skip > 0 && data.Format == RuntimeTextureFormat.Bc7Unorm &&
            (data.Mips[skip].Width % 4 != 0 || data.Mips[skip].Height % 4 != 0)) skip--;
        if (_streamer is null || data.Usage == RuntimeTextureUsage.FineSurface) return CreateLevels(data, skip);
        int level = AssetStreamer.BaseLevel(data, skip);
        IGraphicsTexture texture = CreateLevels(data, level);
        _streamer.Add(id, data, skip, level);
        return texture;
    }

    // The pictures of distant trees and houses are small. A quarter of 48 pixels would leave only a blot of a house.
    private bool IsViewSheet(AssetId id) => (_viewSheets ??= [.. _prepared.Materials.Values.Where(static material => material.Views)
        .SelectMany(static material => (AssetId?[])[material.BaseColorTexture, material.NormalTexture, material.OrmTexture]).OfType<AssetId>()]).Contains(id);
    private HashSet<AssetId>? _viewSheets;

    private IGraphicsTexture CreateLevels(RuntimeTextureData data, int skip)
    {
        var first = data.Mips[skip];
        long bytes = data.Mips.Skip(skip).Sum(mip => (long)mip.RowPitch * (data.Format == RuntimeTextureFormat.Bc7Unorm ? (mip.Height + 3) / 4 : mip.Height));
        Reserve(bytes);
        var texture = _graphics.CreateTexture(new GraphicsTextureData(
            new GraphicsTextureDescription(first.Width, first.Height,
                data.Format == RuntimeTextureFormat.Bc7Unorm ? GraphicsTextureFormat.Bc7Unorm : GraphicsTextureFormat.Rgba8Unorm,
                data.ColorSpace == RuntimeTextureColorSpace.Srgb ? GraphicsTextureColorSpace.Srgb : GraphicsTextureColorSpace.Linear,
                data.Mips.Count - skip) { DeferUploadWait = true },
            data.Mips.Skip(skip).Select(static mip => new GraphicsTextureMipData(mip.Width, mip.Height, mip.RowPitch, mip.Pixels))));
        _residentTextureMipBytes += bytes;
        return texture;
    }
    private IGraphicsTexture CreateSolidTexture(
        byte red,
        byte green,
        byte blue,
        byte alpha,
        GraphicsTextureColorSpace colorSpace) =>
        _graphics.CreateTexture(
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

    private void RecordMaterialBindingFailure(
        AssetId assetId,
        string reason)
    {
        _materialBindingFailures++;

        Console.WriteLine(
            $"[graphics:material] fallback asset=\"{assetId}\" reason=\"{reason}\"");
    }

    private RuntimeAnimationData ReadAnimation(AssetId id)
    {
        if (_clips.TryGetValue(id, out var cached)) return cached;
        if (_catalog.Get(id).Type != RuntimeAssetType.Animation) throw new InvalidDataException("Skin clip type mismatch.");
        var preparedClip = _prepared.Get(id, _prepared.Animations);
        int payloadLength = preparedClip.ToPayload().Length;
        if (_clips.Count >= MaximumLoadedClips || _residentClipBytes + payloadLength > MaximumClipCacheBytes)
            throw new InvalidDataException("Animation session cache exceeds production bounds.");
        var clip = preparedClip; _clips.Add(id, clip); _residentClipBytes += payloadLength;
        return clip;
    }

    private static (Vector3 Lowest, Vector3 Highest) BoxOf(IReadOnlyList<RuntimeMeshVertex> vertices)
    {
        Vector3 lowest = new(float.PositiveInfinity), highest = new(float.NegativeInfinity);
        foreach (RuntimeMeshVertex vertex in vertices)
        {
            var place = new Vector3(vertex.X, vertex.Y, vertex.Z);
            lowest = Vector3.Min(lowest, place); highest = Vector3.Max(highest, place);
        }
        return (lowest, highest);
    }

    private RuntimeMeshBuffers CreateMeshBuffers(
        AssetId id, RuntimeMeshData data, RuntimeAssetRecord record, RuntimeMeshBuffers? stand = null)
    {
        _prepared.RequireSuccess();
        MechanicalMeshValidation.Validate(record.MechanicalParts, record.Sockets, data.Indices.Count);
        MechanicalPartBinding[] parts = record.MechanicalParts.Select(part =>
        {
            AssetSocket socket = record.Sockets.FirstOrDefault(item => item.Name == part.Socket);
            return new MechanicalPartBinding(part, new Vector3(socket.X, socket.Y, socket.Z));
        }).ToArray();
        RuntimeSkinBinding? skin = null;
        if (record.SkinReference is { } skinReference)
        {
            if (record.MechanicalParts.Count > 0 || record.AnimationReferences.Count > 0) throw new InvalidDataException("Skin conflicts with rigid articulation.");
            var skinId = AssetId.Parse(skinReference);
            if (!_skins.TryGetValue(skinId, out skin))
            {
                var skinRecord = _catalog.Get(skinId);
                if (skinRecord.Type != RuntimeAssetType.Skin) throw new InvalidDataException("Mesh skin type mismatch.");
                var preparedSkin = _prepared.Get(skinId, _prepared.Skins);
                int skinPayloadLength = preparedSkin.ToPayload().Length;
                if (_skins.Count >= MaximumLoadedSkins || _residentSkinBytes + skinPayloadLength > MaximumSkinCacheBytes)
                    throw new InvalidDataException("Skin session cache exceeds production bounds.");
                var skinData = preparedSkin;
                skin = new(skinData, skinRecord.AnimationReferences.Select(reference => ReadAnimation(AssetId.Parse(reference))));
                _skins.Add(skinId, skin); _residentSkinBytes += skinPayloadLength;
            }
            if (!skin.Data.Mesh.ToPayload().AsSpan().SequenceEqual(data.ToPayload())) throw new InvalidDataException("Mesh and skin vertex payload differ.");
        }
        RuntimeAnimationData? clip = null;
        if (record.AnimationReferences.Count > 1) throw new InvalidDataException("Mesh supports one rigid clip.");
        foreach (string clipId in record.AnimationReferences)
        {
            var clipAsset = AssetId.Parse(clipId);
            if (!record.Dependencies.Contains(clipId, StringComparer.Ordinal) || _catalog.Get(clipAsset).Type != RuntimeAssetType.Animation)
                throw new InvalidDataException("Mesh clip must resolve to an explicit animation dependency.");
            if (!_clips.TryGetValue(clipAsset, out clip))
            {
                var preparedClip = _prepared.Get(clipAsset, _prepared.Animations);
                int clipPayloadLength = preparedClip.ToPayload().Length;
                if (_clips.Count >= MaximumLoadedClips || _residentClipBytes + clipPayloadLength > MaximumClipCacheBytes)
                    throw new InvalidDataException("Rigid clip session cache exceeds 128 assets or 16MiB.");
                clip = preparedClip;
                _clips.Add(clipAsset, clip);
                _residentClipBytes += clipPayloadLength;
            }
            int[] map = RigidAnimationBinding.Validate(clip, record.MechanicalParts, record.Sockets, data);
            for (int i = 0; i < parts.Length; i++)
                parts[i] = parts[i] with
                {
                    ClipTranslation = clip.Channels.FirstOrDefault(c => c.Node == map[i] && c.Path == AnimationPath.Translation),
                    ClipRotation = clip.Channels.FirstOrDefault(c => c.Node == map[i] && c.Path == AnimationPath.Rotation)
                };
        }
        MechanicalGeometryBatching.Assign(data, parts);
        if (stand is { } other)
        {
            (Vector3 low, Vector3 high) = BoxOf(data.Vertices);
            return other with { MechanicalParts = parts, Lowest = low, Highest = high };
        }
        bool pooled = _prepared.Vertices.TryGet(id, out MeshVertexPools.Mesh place);
        uint[] indices = pooled ? place.Indices : data.Indices.ToArray();
        int fittedBody = MechanicalGeometryBatching.JoinFittings(ref indices, parts);
        IGraphicsBuffer? shared = null;
        if (pooled) _vertexPools.TryGetValue(place.Pool, out shared);
        ReadOnlySpan<RuntimeMeshVertex> vertices = pooled ? _prepared.Vertices.Vertices(place.Pool) : data.Vertices.ToArray();
        long vertexByteCount = shared is null ? checked((long)vertices.Length * RuntimeMeshData.VertexStride) : 0;
        int indexByteCount =
            checked(
                indices.Length *
                sizeof(uint));

        uint[]? influences = skin?.PackInfluences();
        int influenceByteCount = (influences?.Length ?? 0) * sizeof(uint);
        Reserve(checked(vertexByteCount + indexByteCount + influenceByteCount));
        IGraphicsBuffer vertexBuffer = shared ?? _graphics.CreateInitializedStaticBuffer(
            new(checked((ulong)vertexByteCount), StaticGraphicsBufferUsage.Vertex), MemoryMarshal.AsBytes(vertices));
        IGraphicsBuffer? indexBuffer = null, influenceBuffer = null;
        try
        {
            indexBuffer = _graphics.CreateInitializedStaticBuffer(
                new(checked((ulong)indexByteCount), StaticGraphicsBufferUsage.Index), MemoryMarshal.AsBytes(indices.AsSpan()));
            if (influences is not null)
                influenceBuffer = _graphics.CreateInitializedStaticBuffer(new(checked((ulong)influenceByteCount), StaticGraphicsBufferUsage.Vertex),
                    MemoryMarshal.AsBytes(influences.AsSpan()));

            int[] materialSlots =
                data.Sections
                    .Select(
                        static section =>
                            section.MaterialSlot)
                    .Distinct()
                    .ToArray();
            bool usesDevelopmentFallback =
                materialSlots.Any(
                    static slot =>
                        slot < 0) && data.MaterialIds.Count > 0 ||
                materialSlots.Length != 1;
            bool hasMaterial =
                !usesDevelopmentFallback &&
                materialSlots.Length == 1 &&
                materialSlots[0] >= 0 &&
                materialSlots[0] < data.MaterialIds.Count;
            AssetId materialId =
                hasMaterial
                    ? AssetId.Parse(
                        data.MaterialIds[
                            materialSlots[0]])
                    : default;

            if (materialSlots.Length > 1)
            {
                Console.WriteLine(
                    "[graphics:mesh] development fallback reason=\"multiple material slots require split draw support\"");
            }

            _residentMeshBytes += vertexByteCount + indexByteCount + influenceByteCount;
            if (pooled)
            {
                _vertexPools[place.Pool] = vertexBuffer;
            }
            Vector3 lowest = new(float.PositiveInfinity), highest = new(float.NegativeInfinity);
            foreach (RuntimeMeshVertex vertex in data.Vertices)
            {
                var point = new Vector3(vertex.X, vertex.Y, vertex.Z);
                lowest = Vector3.Min(lowest, point); highest = Vector3.Max(highest, point);
            }

            return new RuntimeMeshBuffers(
                vertexBuffer,
                indexBuffer,
                RuntimeMeshData.VertexStride,
                indices.Length,
                data.Attributes,
                materialId,
                hasMaterial,
                usesDevelopmentFallback,
                data.Sections.Count) { MechanicalParts = parts, FittedBody = fittedBody, Clip = clip, Skin = skin, Influences = influenceBuffer, Lowest = lowest, Highest = highest };
        }
        catch
        {
            indexBuffer?.Dispose(); influenceBuffer?.Dispose();
            if (shared is null) vertexBuffer.Dispose();
            throw;
        }
    }

    private void ThrowIfDisposed()
    {
        if (Environment.CurrentManagedThreadId != _owner) throw new InvalidOperationException("Residency belongs to the render owner.");
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }
}

