using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

// Each facade pins one device/catalog/profile scope; the last lease disposes through native fences.
internal sealed class RuntimeWorldAssetResources : IDisposable
{
    private readonly AssetResidencyLease _lease;
    private bool _disposed;
    private ResidentAssetStore Store { get { ObjectDisposedException.ThrowIf(_disposed, this); return _lease.Store; } }
    public RuntimeWorldAssetResources(IGraphicsDevice graphics, RuntimeAssetCatalog catalog, TextureDetailQuality textureDetail = TextureDetailQuality.Full)
        => _lease = AssetResidencyLease.Acquire(graphics, catalog, textureDetail);
    internal void PrepareRequiredAssets(CancellationToken cancellationToken) => Store.PrepareRequiredAssets(cancellationToken);
    internal AssetResidencyProgress Residency => _lease.Progress;
    public RuntimeMaterialDiagnostics MaterialDiagnostics => Store.MaterialDiagnostics;
    public bool TryGetMesh(string id, out RuntimeMeshBuffers mesh) => Store.TryGetMesh(id, out mesh);
    public bool TryGetMesh(string id, out RuntimeMeshBuffers mesh, out AssetId resolved) => Store.TryGetMesh(id, out mesh, out resolved);
    public bool TryGetMesh(in WorldFeaturePresentationMetadata feature, WorldAssetLod lod, out RuntimeMeshBuffers mesh) => Store.TryGetMesh(feature, lod, out mesh);
    public bool TryGetMesh(in WorldFeaturePresentationMetadata feature, WorldAssetLod lod, out RuntimeMeshBuffers mesh, out AssetId resolved) => Store.TryGetMesh(feature, lod, out mesh, out resolved);
    public RuntimeMaterialResources ResolveMaterial(string id) => Store.ResolveMaterial(id);
    /// <summary>The material of the ground, which is near the camera everywhere and never waits for detail.</summary>
    internal RuntimeMaterialResources ResolveGroundMaterial(string id)
    {
        RuntimeMaterialResources material = Store.ResolveMaterial(id);
        Store.Streamer?.Pin(material.TableIndex);
        return material;
    }
    internal void RegisterTextureDependent(IGraphicsMaterial source, IGraphicsMaterial dependent) => Store.RegisterTextureDependent(source, dependent);
    internal void UnregisterTextureDependent(IGraphicsMaterial source, IGraphicsMaterial dependent) => Store.UnregisterTextureDependent(source, dependent);
    internal AssetStreamer? Streamer => Store.Streamer;
    internal long MeshGeneration => Store.MeshGeneration;
    internal void AdvanceStreaming(bool complete) => Store.AdvanceStreaming(complete);
    internal void SettleStreaming(TimeSpan limit) => Store.SettleStreaming(limit);
    public bool TryGetMaterialTint(string id, out Vector4 tint) => Store.TryGetMaterialTint(id, out tint);
    public bool TryGetMaterialTint(in WorldFeaturePresentationMetadata feature, out Vector4 tint) => Store.TryGetMaterialTint(feature, out tint);
    public void Dispose() { if (_disposed) return; _lease.Dispose(); _disposed = true; }
}

public readonly record struct RuntimeMaterialDiagnostics(
    int LoadedMaterialCount,
    int LoadedAssetTextureCount,
    long BindingFailureCount)
{
    public int LoadedMeshCount { get; init; }
    public long ResidentMeshBytes { get; init; }
    public int LoadedSkinCount { get; init; }
    public long ResidentSkinBytes { get; init; }
    public int LoadedAnimationCount { get; init; }
    public long ResidentAnimationBytes { get; init; }
}

internal readonly record struct RuntimeMaterialResources(
    AssetId MaterialId,
    IGraphicsTexture BaseColorTexture,
    IGraphicsTexture NormalTexture,
    IGraphicsTexture OrmTexture,
    IGraphicsTexture EmissiveTexture,
    Vector4 BaseColorFactor,
    float RoughnessFactor,
    float MetallicFactor,
    float EmissiveMultiplier,
    Vector2 UvScale,
    bool UsesDevelopmentFallback)
{
    public Vector2 UvOffset { get; init; }
    /// <summary>The base color as it looks from far away: the mean of the texture with the factor of the material, linear.</summary>
    public Vector3 MeanColor { get; init; }
    public bool Foliage { get; init; }
    public bool TeamColor { get; init; }
    public bool Views { get; init; }
    /// <summary>Names the fine texture of each cell. The store owns it.</summary>
    public IGraphicsTexture? FineSurfaces { get; init; }

    internal SurfaceKind Kind => Views ? Foliage ? SurfaceKind.FoliageCard : SurfaceKind.Card : Foliage ? SurfaceKind.Foliage : SurfaceKind.Textured;
    /// <summary>The shadow has the shape of the picture and not that of the mesh.</summary>
    internal bool CutsShadows => Foliage || Views;

    /// <summary>The entry in the shared table. Whoever created these resources disposes it.</summary>
    public IGraphicsMaterial? Entry { get; init; }

    public int TableIndex => Entry?.Index ?? 0;

    internal RuntimeMaterialResources Publish(IGraphicsDevice graphics) => this with
    {
        Entry = graphics.CreateMaterial(Describe())
    };

    internal GraphicsMaterialDescription Describe() => new(BaseColorTexture, NormalTexture, OrmTexture, EmissiveTexture)
    {
        UvScale = UvScale, UvOffset = UvOffset, Roughness = RoughnessFactor, Metallic = MetallicFactor, EmissiveStrength = EmissiveMultiplier,
        TeamColor = TeamColor, FineSurfaces = FineSurfaces
    };
}

internal readonly record struct RuntimeTextureResource(
    IGraphicsTexture Texture,
    RuntimeTextureUsage Usage);

internal readonly record struct RuntimeMeshBuffers(
    IGraphicsBuffer VertexBuffer,
    IGraphicsBuffer IndexBuffer,
    int VertexStride,
    int IndexCount,
    RuntimeMeshAttributes Attributes,
    AssetId MaterialId,
    bool HasMaterial,
    bool UsesDevelopmentFallback,
    int SectionCount) : IDisposable
{
    public int FirstIndex { get; init; }
    /// <summary>The box around all vertices.</summary>
    public Vector3 Lowest { get; init; }
    public Vector3 Highest { get; init; }
    public RuntimeAnimationData? Clip { get; init; }
    public RuntimeSkinBinding? Skin { get; init; }
    /// <summary>The joints of every vertex of a mesh with a skin.</summary>
    public IGraphicsBuffer? Influences { get; init; }
    public MechanicalPartBinding[]? MechanicalParts { get; init; }
    /// <summary>How many indices draw the body with its hatches and antennas in one go. Zero without such fittings.</summary>
    public int FittedBody { get; init; }

    public bool IsValid =>
        VertexBuffer is not null &&
        IndexBuffer is not null &&
        VertexStride == RuntimeMeshData.VertexStride &&
        IndexCount > 0 &&
        SectionCount > 0;

    public bool HasUv0 =>
        (Attributes & RuntimeMeshAttributes.Uv0) != 0;

    public bool HasTangents =>
        (Attributes & RuntimeMeshAttributes.Tangent) != 0;

    public bool SupportsTexturedMaterial =>
        HasUv0 &&
        !UsesDevelopmentFallback;

    public void Dispose()
    {
        IndexBuffer?.Dispose();
        VertexBuffer?.Dispose();
        Influences?.Dispose();
    }
}
