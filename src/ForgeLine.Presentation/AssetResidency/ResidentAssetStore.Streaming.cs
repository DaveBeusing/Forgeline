using System.Diagnostics;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

// Exchanges textures and meshes for finer or coarser ones while the game runs.
internal sealed partial class ResidentAssetStore
{
    private readonly List<AssetId> _usingMaterials = [];
    // Non-owning derived entries. Their owner unregisters them before disposing either its entries or its store lease.
    private readonly Dictionary<IGraphicsMaterial, HashSet<IGraphicsMaterial>> _textureDependents = new(ReferenceEqualityComparer.Instance);
    internal void RegisterTextureDependent(IGraphicsMaterial source, IGraphicsMaterial dependent)
    {
        ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(dependent);
        if (ReferenceEquals(source, dependent) || !_materials.Values.Any(material => ReferenceEquals(material.Entry, source)))
            throw new ArgumentException("A derived material must name a source entry belonging to this store.", nameof(source));
        if (!_textureDependents.TryGetValue(source, out var entries))
            _textureDependents.Add(source, entries = new(ReferenceEqualityComparer.Instance));
        entries.Add(dependent);
    }
    internal void UnregisterTextureDependent(IGraphicsMaterial source, IGraphicsMaterial dependent)
    {
        ThrowIfDisposed();
        if (_textureDependents.TryGetValue(source, out var entries) && entries.Remove(dependent) && entries.Count == 0)
            _textureDependents.Remove(source);
    }
    internal AssetStreamer? Streamer => _streamer;
    /// <summary>Another number means that buffers of meshes from before are gone.</summary>
    internal long MeshGeneration { get; private set; }

    /// <summary>Call before a frame looks up its first mesh.</summary>
    /// <param name="complete">Everything in view has been named since the last call with this answer.</param>
    internal void AdvanceStreaming(bool complete)
    {
        ThrowIfDisposed();
        if (_streamer is null || !RequiredReady) return;
        if (complete) _streamer.Plan(DropMesh);
        _streamer.Advance(ShowTexture, ShowMesh);
    }

    /// <summary>Loads what the last plan asks for before anything else goes on. Gives up after some time.</summary>
    internal void SettleStreaming(TimeSpan limit)
    {
        ThrowIfDisposed();
        if (_streamer is null) return;
        long started = Stopwatch.GetTimestamp();
        while (!_streamer.Settled && Stopwatch.GetElapsedTime(started) < limit)
        {
            AssetPreparationScope.ThrowIfStopped();
            if (!_streamer.Advance(ShowTexture, ShowMesh, behindScreen: true)) Thread.Sleep(1);
        }
    }

    // A coarser model can only take the place of a mesh that has no parts of its own and the same surface.
    private RuntimeMeshBuffers? StandIn(AssetId id, RuntimeMeshData data, RuntimeAssetRecord record)
    {
        if (record.MechanicalParts.Count > 0 || record.SkinReference is not null || record.AnimationReferences.Count > 0 ||
            !_coarsest.TryGetValue(id, out AssetId coarsest) || coarsest == id || !TryGetMesh(coarsest.Value, out RuntimeMeshBuffers mesh) ||
            mesh.Skin is not null || mesh.MechanicalParts is { Length: > 0 } || !mesh.HasMaterial || mesh.UsesDevelopmentFallback || mesh.Attributes != data.Attributes ||
            data.Sections.Count != mesh.SectionCount || data.Sections.Any(section => section.MaterialSlot != data.Sections[0].MaterialSlot) ||
            data.Sections[0].MaterialSlot is not (>= 0 and int slot) || slot >= data.MaterialIds.Count || data.MaterialIds[slot] != mesh.MaterialId.Value) return null;
        return mesh;
    }

    private static long PayloadBytes(in RuntimeMeshBuffers mesh) =>
        checked((long)(mesh.VertexBuffer.Description.SizeInBytes + mesh.IndexBuffer.Description.SizeInBytes + (mesh.Influences?.Description.SizeInBytes ?? 0)));

    private void ShowMesh(StreamedMesh item, RuntimeMeshData data)
    {
        RuntimeMeshBuffers mesh = CreateMeshBuffers(item.Id, data, _catalog.Get(item.Id));
        _meshes[item.Id] = mesh;
        _standIns.Remove(item.Id);
        MeshGeneration++;
    }

    private void DropMesh(StreamedMesh item)
    {
        RuntimeMeshBuffers mesh = _meshes[item.Id], other = _meshes[_coarsest[item.Id]];
        _meshes[item.Id] = other with { MechanicalParts = mesh.MechanicalParts, Lowest = mesh.Lowest, Highest = mesh.Highest };
        _standIns.Add(item.Id);
        bool pooled = _prepared.Vertices.TryGet(item.Id, out _);
        _residentMeshBytes -= (long)mesh.IndexBuffer.Description.SizeInBytes + (pooled ? 0 : (long)mesh.VertexBuffer.Description.SizeInBytes);
        MeshGeneration++;
        // Frames that still draw it keep it until they are finished.
        mesh.IndexBuffer.Dispose();
        if (!pooled) mesh.VertexBuffer.Dispose();
    }

    private void ShowTexture(StreamedTexture item, RuntimeTextureData data, int first)
    {
        RuntimeTextureResource before = _textures[item.Id];
        IGraphicsTexture texture = CreateLevels(data, first);
        _textures[item.Id] = before with { Texture = texture };
        _residentTextureMipBytes -= StreamedTexture.BytesFrom(data, item.Finest + item.Resident);
        _usingMaterials.Clear();
        foreach ((AssetId id, RuntimeMaterialResources material) in _materials) if (material.Entry is not null && Uses(material, before.Texture)) _usingMaterials.Add(id);
        bool silhouetteChanged = false;
        foreach (AssetId id in _usingMaterials)
        {
            RuntimeMaterialResources material = _materials[id];
            silhouetteChanged |= material.CutsShadows && ReferenceEquals(material.BaseColorTexture, before.Texture);
            RuntimeMaterialResources changed = material with
            {
                BaseColorTexture = Now(material.BaseColorTexture), NormalTexture = Now(material.NormalTexture),
                OrmTexture = Now(material.OrmTexture), EmissiveTexture = Now(material.EmissiveTexture)
            };
            material.Entry!.Update(changed.Describe());
            _materials[id] = changed;
            if (_textureDependents.TryGetValue(material.Entry!, out var dependents))
                foreach (IGraphicsMaterial dependent in dependents)
                {
                    GraphicsMaterialDescription current = dependent.Description;
                    GraphicsMaterialDescription next = current with
                    {
                        BaseColor = Now(current.BaseColor), Normal = Now(current.Normal),
                        Orm = Now(current.Orm), Emissive = Now(current.Emissive)
                    };
                    if (next != current) dependent.Update(next);
                }
        }
        if (silhouetteChanged) _streamer!.ShadowTextureChanged();
        before.Texture.Dispose();

        IGraphicsTexture Now(IGraphicsTexture old) => ReferenceEquals(old, before.Texture) ? texture : old;
    }

    private static bool Uses(in RuntimeMaterialResources material, IGraphicsTexture texture) =>
        ReferenceEquals(material.BaseColorTexture, texture) || ReferenceEquals(material.NormalTexture, texture) ||
        ReferenceEquals(material.OrmTexture, texture) || ReferenceEquals(material.EmissiveTexture, texture);
}
