using ForgeLine.Assets;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public readonly record struct ResourceDepositRenderDiagnostics(
    int VisibleRequests, int VariantInstances, int CanonicalFallbacks,
    int InvalidSelections, int MissingResources, int RetainedHighLodInstances, int InvalidTransforms = 0,
    int HighLodParts = 0, int ReducedLodParts = 0)
{
    internal ResourceDepositRenderDiagnostics Plus(in ResourceDepositRenderDiagnostics other) => new(
        VisibleRequests + other.VisibleRequests, VariantInstances + other.VariantInstances, CanonicalFallbacks + other.CanonicalFallbacks,
        InvalidSelections + other.InvalidSelections, MissingResources + other.MissingResources,
        RetainedHighLodInstances + other.RetainedHighLodInstances, InvalidTransforms + other.InvalidTransforms,
        HighLodParts + other.HighLodParts, ReducedLodParts + other.ReducedLodParts);
}

public readonly record struct ResourceDepositBatchDiagnostics(
    string Mesh, string Material, int Instances, int IndicesPerInstance, long InstanceUploadBytes);

public sealed partial class SimpleInstanceRenderer
{
    private static WorldFeaturePresentationMetadata FieldResourceFeature(in WorldFeaturePresentationMetadata root,
        in ResourceDepositFieldCluster cluster)
    {
        var result = root with { ResourceTint = new(cluster.Tint.X, cluster.Tint.Y, cluster.Tint.Z) };
        var canonical = WorldPresentationCatalog.Get(root.Visual);
        bool canonicalPair = string.Equals(cluster.MeshAssetId, canonical.MeshAssetId, StringComparison.Ordinal) &&
            string.Equals(cluster.ReducedMeshAssetId, canonical.ReducedLodAssetId, StringComparison.Ordinal);
        if (cluster.Variant.IsSpecified)
        {
            result = result with { ResourceVariant = cluster.Variant };
            if (ResourceDepositVariantCatalog.TryResolve(result, out var binding) && (canonicalPair ||
                string.Equals(cluster.MeshAssetId, binding.HighMeshAssetId, StringComparison.Ordinal) &&
                string.Equals(cluster.ReducedMeshAssetId, binding.ReducedMeshAssetId, StringComparison.Ordinal))) return result;
        }
        else if (ResourceDepositVariantCatalog.TrySelectAssetPair(root.Visual, cluster.MeshAssetId, cluster.ReducedMeshAssetId,
            0, out var selection)) return result with { ResourceVariant = selection };
        else if (canonicalPair) return result with { ResourceVariant = default };
        return result with { ResourceVariant = new("invalid-field-pair", ResourceDepositVariantCatalog.VariantCount) };
    }

    private readonly Dictionary<(WorldVisualId, ResourceDepositVariantSelection), ResourceBinding> _resourceBindings = [];
    public ResourceDepositRenderDiagnostics ResourceDiagnostics { get; private set; }

    private static bool ValidResourceTransform(in RenderTransform transform) =>
        Finite(transform.Position) && Finite(transform.Scale) &&
        float.IsFinite(transform.Position.LengthSquared()) && float.IsFinite(transform.Scale.LengthSquared()) &&
        transform.Scale.X > 0 && transform.Scale.Y > 0 && transform.Scale.Z > 0 &&
        float.IsFinite(transform.Rotation.LengthSquared()) && MathF.Abs(transform.Rotation.LengthSquared() - 1) <= .001f;

    // Explicit diagnostic snapshot, outside the frame hot path. Resources remain
    // owned by the existing residency store and fence-retired frame buffers.
    public IReadOnlyList<ResourceDepositBatchDiagnostics> GetResourceBatchDiagnostics()
    {
        ThrowIfDisposed();
        var result = new List<ResourceDepositBatchDiagnostics>();
        for (int i = 0; i < _activeBatchCount; i++)
        {
            InstanceBatch batch = _batches[i];
            if (batch.Count == 0 || !batch.UsesRuntimeMesh ||
                !batch.Key.RuntimeMeshId.Value.StartsWith("mesh.world.resource.", StringComparison.Ordinal)) continue;
            result.Add(new(batch.Key.RuntimeMeshId.Value, batch.Key.RuntimeMaterialId.Value,
                batch.Count, batch.RuntimeMesh.IndexCount, (long)batch.Count * InstanceStride));
        }
        return result;
    }

    private bool TryResolveResource(in WorldFeaturePresentationMetadata feature, WorldAssetLod requested,
        ref ResourceDepositRenderDiagnostics observed, out int mesh, out string? materialId, out WorldAssetLod actual)
    {
        bool validSelection = ResourceDepositVariantCatalog.TryResolve(feature, out var variant);
        // Invalid externally supplied keys are never retained as dictionary keys.
        var key = (feature.Visual, validSelection ? feature.ResourceVariant : default);
        if (!_resourceBindings.TryGetValue(key, out ResourceBinding binding))
        {
            binding = ResolveResourceBinding(feature.Visual, validSelection ? variant : null);
            _resourceBindings.Add(key, binding);
        }
        bool reduced = requested == WorldAssetLod.Reduced && binding.Reduced >= 0;
        actual = binding.Available && !reduced ? WorldAssetLod.High : requested;
        mesh = binding.Available ? reduced ? binding.Reduced : binding.High : -1;
        materialId = binding.Available ? binding.Material : null;
        observed = new(1, 0, 0, feature.ResourceVariant.IsSpecified && !validSelection ? 1 : 0, 0, 0);
        // Controlled missing visual; never submit the generic debug cube.
        if (!binding.Available) { observed = observed with { MissingResources = 1 }; return false; }
        observed = observed with
        {
            VariantInstances = binding.Variant ? 1 : 0,
            CanonicalFallbacks = !binding.Variant && feature.ResourceVariant.IsSpecified ? 1 : 0,
            RetainedHighLodInstances = requested == WorldAssetLod.Reduced && !reduced ? 1 : 0,
            HighLodParts = reduced ? 0 : 1, ReducedLodParts = reduced ? 1 : 0
        };
        return true;
    }

    private ResourceBinding ResolveResourceBinding(WorldVisualId visual, ResourceDepositVariantBinding? variant)
    {
        if (_runtimeAssets is null || _texturedPipeline is null) return default;
        if (variant is { } selected &&
            ResourceMesh(selected.HighMeshAssetId, selected.CanonicalMaterialAssetId, out int high) &&
            ResourceMesh(selected.ReducedMeshAssetId, selected.CanonicalMaterialAssetId, out int reduced) &&
            !MaterialOf(FindMaterial(selected.MaterialAssetId)).UsesDevelopmentFallback)
            return new(true, true, high, reduced, selected.MaterialAssetId);

        var canonical = WorldPresentationCatalog.Get(visual);
        if (!ResourceMesh(canonical.MeshAssetId, canonical.MaterialAssetId, out high) ||
            MaterialOf(FindMaterial(canonical.MaterialAssetId)).UsesDevelopmentFallback) return default;
        return new(true, false, high, ResourceMesh(canonical.ReducedLodAssetId, canonical.MaterialAssetId, out reduced) ? reduced : -1,
            canonical.MaterialAssetId);
    }

    private bool ResourceMesh(string id, string familyMaterial, out int entry)
    {
        entry = FindMesh(id);
        if (entry < 0) return false;
        ref readonly RuntimeMeshBuffers mesh = ref MeshOf(entry);
        return mesh.SectionCount == 1 && !mesh.UsesDevelopmentFallback && (mesh.Attributes & RuntimeMeshAttributes.Normal) != 0 &&
            mesh.SupportsTexturedMaterial && mesh.HasTangents && mesh.HasMaterial &&
            string.Equals(mesh.MaterialId.Value, familyMaterial, StringComparison.Ordinal);
    }

    // Entries of this selection; Reduced is -1 if there is no simpler mesh.
    private readonly record struct ResourceBinding(bool Available, bool Variant, int High, int Reduced, string Material);
}
