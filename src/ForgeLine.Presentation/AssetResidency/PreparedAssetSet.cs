using System.Diagnostics;
using ForgeLine.Assets;

namespace ForgeLine.Presentation;

internal enum AssetResidencyState { Prepared, Uploading, Ready, Failed, Retiring }
internal readonly record struct AssetResidencyProgress(long Generation, AssetResidencyState State, int Assets,
    long ContainerReads, long PayloadBytes, double PreparationMilliseconds, double PublicationMilliseconds, long ResidentMeshBytes,
    long ResidentTextureMipBytes, int Owners);

/// <summary>Bounded startup work. No device calls, tasks, or source-format decoding.</summary>
internal sealed class PreparedAssetSet
{
    // The catalog up to the famous buildings of Cologne measured 535,785,807 serialized payload bytes. A squad with its skin adds about 4 to 7 MiB,
    // a vehicle about 1 to 2 MiB. A climate with its own ground and plants adds about 12,000,000.
    // This bounds startup decoding; it is separate from pinned GPU residency and reference frame/memory budgets.
    internal const long MaximumPayloadBytes = 608 * 1024 * 1024;
    // The largest asset is the atlas of the buildings with 4096 texels on each side.
    internal const long MaximumContainerBytes = 24 * 1024 * 1024;
    // The houses of cities with their damage stages need more than 4,000 of them.
    internal const int MaximumAssets = 8192;
    internal const long StepBytes = 4 * 1024 * 1024;
    internal static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(4);
    private readonly RuntimeAssetCatalog _catalog;
    private readonly long _maximumBytes;
    private readonly Queue<AssetId> _pending = new();
    private readonly HashSet<AssetId> _planned = [];
    private readonly Dictionary<AssetId, Exception> _failures = [];
    internal readonly Dictionary<AssetId, RuntimeMeshData> Meshes = [];
    internal readonly Dictionary<AssetId, RuntimeMaterialData> Materials = [];
    internal readonly Dictionary<AssetId, RuntimeTextureData> Textures = [];
    internal readonly Dictionary<AssetId, RuntimeSkinData> Skins = [];
    internal readonly Dictionary<AssetId, RuntimeAnimationData> Animations = [];
    /// <summary>The vertices of all meshes without a skin. A skin deforms its own copy of the vertices.</summary>
    internal readonly MeshVertexPools Vertices = new();
    private readonly Func<AssetId, bool>? _replaceable;
    private readonly BiomeLook? _climate;
    private AssetId[]? _unpooled;
    private int _pooled;
    internal long ContainerReads { get; private set; }
    internal long PayloadBytes { get; private set; }
    internal double PreparationMilliseconds { get; private set; }
    internal bool Complete => _pending.Count == 0 && (_failures.Count > 0 || _unpooled is not null && _pooled == _unpooled.Length);
    internal bool Successful => Complete && _failures.Count == 0;
    internal int AssetCount => _planned.Count;
    /// <param name="replaceable">With streaming: tells whether a coarser model can take the place of a mesh.</param>
    internal PreparedAssetSet(RuntimeAssetCatalog catalog, long maximumBytes = MaximumPayloadBytes, Func<AssetId, bool>? replaceable = null, BiomeLook? climate = null)
    {
        _catalog = catalog; _maximumBytes = maximumBytes; _replaceable = replaceable; _climate = climate;
        // A closed superset of every reachable visual state in this immutable catalog.
        // UI/audio-only assets and those of other climates are not roots. LOD, skin, damage/attachment material and clip
        // dependencies are followed, including payload references in legacy containers.
        foreach (var record in catalog.Manifest.Assets.OrderBy(static r => r.Id, StringComparer.Ordinal))
            if (record.Type is RuntimeAssetType.Mesh or RuntimeAssetType.Material && climate?.Uses(record.Id) != false) Enqueue(AssetId.Parse(record.Id));
    }
    private void Enqueue(AssetId id)
    {
        if (_planned.Contains(id)) return;
        if (_planned.Count >= MaximumAssets) throw new InvalidDataException($"Visual dependency plan exceeds {MaximumAssets} assets.");
        _planned.Add(id); _pending.Enqueue(id);
    }
    internal bool PrepareStep(CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        long stepBytes = 0;
        int count = 0;
        try
        {
            while (_pending.TryPeek(out var id))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AssetPreparationScope.ThrowIfStopped();
                if (!_catalog.TryGet(id, out var record) || record is null)
                {
                    _pending.Dequeue(); count++;
                    _failures.Add(id, new InvalidDataException($"Visual dependency '{id}' is missing."));
                    continue;
                }
                if (count > 0 && (stepBytes + record.RuntimeBytes > StepBytes || Stopwatch.GetElapsedTime(started) >= StepTime || count >= 16)) break;
                _pending.Dequeue(); count++;
                if (record.RuntimeBytes > MaximumContainerBytes)
                {
                    _failures.Add(id, new InvalidDataException($"Asset '{id}' exceeds the bounded container policy."));
                    continue;
                }
                try
                {
                    var content = _catalog.Read(id); ContainerReads++;
                    if (content.Payload.LongLength > MaximumContainerBytes || checked(PayloadBytes + content.Payload.LongLength) > _maximumBytes)
                        throw new InvalidDataException("Prepared visual payload exceeds the bounded startup policy.");
                    PayloadBytes += content.Payload.LongLength; stepBytes += content.Payload.LongLength;
                    // A sheet of view cards names every model it was drawn from, also those of other climates.
                    foreach (string dependency in record.Dependencies)
                        if (_climate?.Uses(dependency) != false) Enqueue(AssetId.Parse(dependency));
                    foreach (var lod in record.Lods) Enqueue(AssetId.Parse(lod.AssetId));
                    switch (record.Type)
                    {
                        case RuntimeAssetType.Mesh:
                            var mesh = RuntimeMeshData.FromPayload(content.Payload); Meshes.Add(id, mesh);
                            foreach (var material in mesh.MaterialIds) Enqueue(AssetId.Parse(material));
                            break;
                        case RuntimeAssetType.Material:
                            var materialData = RuntimeMaterialData.FromPayload(content.Payload); Materials.Add(id, materialData);
                            foreach (var texture in new[] { materialData.BaseColorTexture, materialData.NormalTexture, materialData.OrmTexture, materialData.EmissiveTexture })
                                if (texture is { } textureId) Enqueue(textureId);
                            foreach (AssetId fine in FineSurfaces.TexturesOf(materialData.Surfaces)) Enqueue(fine);
                            break;
                        case RuntimeAssetType.Texture: Textures.Add(id, RuntimeTextureData.FromPayload(content.Payload)); break;
                        case RuntimeAssetType.Skin: Skins.Add(id, RuntimeSkinData.FromPayload(content.Payload)); break;
                        case RuntimeAssetType.Animation: Animations.Add(id, RuntimeAnimationData.FromPayload(content.Payload)); break;
                        default: throw new InvalidDataException($"Unsupported visual dependency type '{record.Type}'.");
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or System.Text.Json.JsonException)
                { _failures.Add(id, exception); }
            }
            if (_pending.Count == 0 && _failures.Count == 0) PoolVertices(started, cancellationToken);
        }
        finally { PreparationMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds; }
        return Complete;
    }
    private void PoolVertices(long started, CancellationToken cancellationToken)
    {
        _unpooled ??= [.. Meshes.Keys.Where(id => _catalog.Get(id).SkinReference is null).OrderBy(static id => id.Value, StringComparer.Ordinal)];
        while (_pooled < _unpooled.Length && Stopwatch.GetElapsedTime(started) < StepTime)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssetPreparationScope.ThrowIfStopped();
            Vertices.Add(_unpooled[_pooled], Meshes[_unpooled[_pooled]]);
            _pooled++;
        }
        if (_pooled < _unpooled.Length || Vertices.Frozen) return;
        if (_replaceable is not null) Vertices.Separate(_replaceable, id => Meshes[id].Vertices.Count);
        Vertices.Freeze();
    }
    internal void RequireSuccess()
    {
        if (!Complete) throw new InvalidOperationException("Visual preparation is incomplete.");
        if (_failures.Count > 0)
        {
            var failure = _failures.OrderBy(static x => x.Key.Value, StringComparer.Ordinal).First();
            throw new InvalidDataException($"Required visual asset '{failure.Key}' failed preparation.", failure.Value);
        }
    }
    internal void ValidateBindings()
    {
        RequireSuccess();
        foreach (var mesh in Meshes.Values)
            foreach (string material in mesh.MaterialIds) _ = Get(AssetId.Parse(material), Materials);
        foreach (var material in Materials.Values)
        {
            Check(material.BaseColorTexture, RuntimeTextureUsage.Color, RuntimeTextureColorSpace.Srgb);
            Check(material.NormalTexture, RuntimeTextureUsage.Normal, RuntimeTextureColorSpace.Linear);
            Check(material.OrmTexture, RuntimeTextureUsage.Orm, RuntimeTextureColorSpace.Linear);
            Check(material.EmissiveTexture, RuntimeTextureUsage.Emissive, RuntimeTextureColorSpace.Srgb);
            foreach (AssetId fine in FineSurfaces.TexturesOf(material.Surfaces)) Check(fine, RuntimeTextureUsage.FineSurface, RuntimeTextureColorSpace.Linear);
        }
        foreach (var id in _planned)
            foreach (var lod in _catalog.Get(id).Lods)
                _ = Get(AssetId.Parse(lod.AssetId), Meshes);
        void Check(AssetId? id, RuntimeTextureUsage usage, RuntimeTextureColorSpace colorSpace)
        {
            if (id is not { } value) return;
            var texture = Get(value, Textures);
            if (texture.Usage != usage || texture.ColorSpace != colorSpace)
                throw new InvalidDataException($"Texture '{value}' has incompatible material usage/color space.");
        }
    }
    /// <summary>Releases decoded source meshes/textures; frozen pooled vertices and remapped indices remain for streamed mesh reloads until session disposal.</summary>
    internal void ReleaseGeometryAndTextures() { Meshes.Clear(); Textures.Clear(); }
    internal void Release()
    {
        Meshes.Clear(); Materials.Clear(); Textures.Clear(); Skins.Clear(); Animations.Clear();
        Vertices.Clear(); _unpooled = null; _pooled = 0;
        _pending.Clear(); _planned.Clear(); _failures.Clear(); PayloadBytes = 0;
    }
    internal T Get<T>(AssetId id, Dictionary<AssetId, T> values)
    {
        if (_failures.TryGetValue(id, out var failure)) throw new InvalidDataException($"Visual asset '{id}' failed preparation.", failure);
        return values.TryGetValue(id, out var value) ? value : throw new InvalidDataException($"Visual asset '{id}' has no prepared {typeof(T).Name}.");
    }
}
