using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.Tests.WorldSelection;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Requires the generated and compiled complete damage catalog and an explicitly coordinated native slot.</summary>
[Collection("Native scene output")]
public sealed class SettlementDamageRuntimeReadinessTests
{
    private const string Material = "material.world.settlement";
    private const string DamagePrefix = SettlementCatalog.AssetPrefix + "damage.";
    private static readonly int[] LodLevels = [1, 2];

    [Fact]
    public void All798DamageMeshesReachNativeReadinessWithOriginalBoundsMaterialsAndUploadedCorners()
    {
        string root = RepositoryRoot();
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(root, "assets/runtime"));
        Derivation[] expected = ExpectedAssets();
        Assert.Equal(798, expected.Length);
        Assert.Equal(798, expected.Select(value => value.Derived).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected.Select(value => value.Derived).Order(StringComparer.Ordinal).ToArray(),
            catalog.Manifest.Assets.Where(record => record.Type == RuntimeAssetType.Mesh && record.Id.StartsWith(DamagePrefix, StringComparison.Ordinal))
                .Select(record => record.Id).Order(StringComparer.Ordinal).ToArray());

        using var stage = new SelectionStage(DirectionalShadowQuality.Disabled);
        var copies = new Dictionary<IGraphicsBuffer, byte[]>(ReferenceEqualityComparer.Instance);
        int checkedMeshes = 0;
        long checkedCorners = 0;
        Report("device-before-asset-lease", null);
        using var resources = new RuntimeWorldAssetResources(stage.Graphics, catalog);
        try
        {
            // This is the existing complete-catalog root path, not a hand-picked gallery or a raised residency allowance.
            resources.PrepareRequiredAssets(CancellationToken.None);
            Assert.Equal(AssetResidencyState.Ready, resources.Residency.State);
            Assert.Equal(catalog.Manifest.Assets.Count(record => record.Type == RuntimeAssetType.Mesh), resources.MaterialDiagnostics.LoadedMeshCount);
            Report("all-catalog-required-assets-ready-before-validation-readbacks", resources);

            RuntimeMaterialResources material = resources.ResolveMaterial(Material);
            Assert.False(material.UsesDevelopmentFallback);
            Assert.Equal(AssetId.Parse(Material), material.MaterialId);
            Assert.NotNull(material.Entry);
            foreach (Derivation value in expected)
            {
                RuntimeAssetRecord original = catalog.Get(AssetId.Parse(value.Original));
                RuntimeAssetRecord derived = catalog.Get(AssetId.Parse(value.Derived));
                Assert.Equal(RuntimeAssetType.Mesh, original.Type);
                Assert.Equal(RuntimeAssetType.Mesh, derived.Type);
                Assert.Equal(Material, Assert.Single(derived.MaterialReferences));
                Assert.Equal(Material, Assert.Single(original.MaterialReferences));
                Assert.True(original.Bounds is { IsValid: true }, value.Original);
                Assert.Equal(original.Bounds, derived.Bounds);
                if (value.Level == 0)
                {
                    Assert.Equal(LodLevels, original.Lods.Select(lod => lod.Level).ToArray());
                    Assert.Equal(original.Lods.Select(lod => new AssetLodReference(lod.Level,
                        value.Derived + "_lod" + lod.Level, lod.MaxDistance)).ToArray(), derived.Lods.ToArray());
                }
                else Assert.Empty(derived.Lods);

                RuntimeMeshData source = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(value.Derived)).Payload);
                Assert.Equal(Material, Assert.Single(source.MaterialIds));
                Assert.True(resources.TryGetMesh(value.Derived, out RuntimeMeshBuffers mesh, out AssetId resolved), value.Derived);
                Assert.Equal(AssetId.Parse(value.Derived), resolved);
                Assert.True(mesh.IsValid, value.Derived);
                Assert.True(mesh.HasMaterial, value.Derived);
                Assert.False(mesh.UsesDevelopmentFallback);
                Assert.Equal(AssetId.Parse(Material), mesh.MaterialId);
                Assert.Equal(RuntimeMeshData.VertexStride, mesh.VertexStride);
                Assert.Equal(source.Indices.Count, mesh.IndexCount);
                AssetBounds bounds = original.Bounds!.Value;
                Assert.Equal(new Vector3(bounds.MinX, bounds.MinY, bounds.MinZ), mesh.Lowest);
                Assert.Equal(new Vector3(bounds.MaxX, bounds.MaxY, bounds.MaxZ), mesh.Highest);

                // Pooled indices address the actual shared vertex buffer. Never compare a whole pool with one local mesh.
                byte[] vertices = Read(mesh.VertexBuffer);
                ReadOnlySpan<uint> indices = MemoryMarshal.Cast<byte, uint>(Read(mesh.IndexBuffer))
                    .Slice(mesh.FirstIndex, mesh.IndexCount);
                ReadOnlySpan<byte> originalVertices = MemoryMarshal.AsBytes(source.Vertices.ToArray().AsSpan());
                for (int corner = 0; corner < mesh.IndexCount; corner++)
                {
                    int sourceOffset = checked((int)source.Indices[corner] * RuntimeMeshData.VertexStride);
                    int uploadedOffset = checked((int)indices[corner] * RuntimeMeshData.VertexStride);
                    if (!originalVertices.Slice(sourceOffset, RuntimeMeshData.VertexStride)
                        .SequenceEqual(vertices.AsSpan(uploadedOffset, RuntimeMeshData.VertexStride)))
                        Assert.Fail($"Damage GPU/source vertex bytes differ: {value.Derived}, corner {corner}.");
                }
                checkedCorners += mesh.IndexCount;
                checkedMeshes++;
            }
            Assert.Equal(798, checkedMeshes);
            Assert.Equal(0, resources.MaterialDiagnostics.BindingFailureCount);
            Assert.Equal(0, stage.Graphics.Diagnostics.Resources.TextureBindingFailureCount);
            Assert.Equal(0, stage.Graphics.Diagnostics.Health.SubmissionFaultCount);
        }
        finally
        {
            Report("after-validation-readbacks-including-test-owned-copies", resources);
        }

        byte[] Read(IGraphicsBuffer buffer)
        {
            if (!copies.TryGetValue(buffer, out byte[]? bytes))
                copies.Add(buffer, bytes = stage.Read<byte>(buffer, checked((int)buffer.Description.SizeInBytes)));
            return bytes;
        }

        void Report(string checkpoint, RuntimeWorldAssetResources? assets)
        {
            var diagnostics = stage.Graphics.Diagnostics;
            TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
            {
                checkpoint,
                scope = "Complete-catalog native asset readiness and byte validation; not a frame-time or complete memory-budget qualification.",
                catalogSignature = catalog.Manifest.ContentSignature,
                presentationAssemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(RuntimeWorldAssetResources).Assembly.Location))),
                expectedDamageMeshes = expected.Length,
                checkedMeshes,
                checkedCorners,
                validationCopiedBufferBytes = copies.Values.Sum(bytes => bytes.LongLength),
                validationCopiedBuffers = copies.Count,
                assets = assets?.Residency,
                material = assets?.MaterialDiagnostics,
                diagnostics.Resources,
                diagnostics.MemoryUse,
                diagnostics.Health,
                caveat = "Ready checkpoint precedes validation readbacks. Later checkpoints include test readbacks/copies and device/common assets; do not sum overlapping resource and allocator views. No resource allowance is increased."
            }));
        }
    }

    private static Derivation[] ExpectedAssets()
    {
        var result = new List<Derivation>(798);
        SettlementModel[] buildings = SettlementCatalog.Models.Where(model => model.Role == SettlementRole.Building).ToArray();
        Assert.Equal(58, buildings.Length);
        int large = 0;
        foreach (SettlementModel model in buildings)
        {
            foreach (SettlementBuildingStage state in new[] { SettlementBuildingStage.Damaged, SettlementBuildingStage.Ruined, SettlementBuildingStage.Rubble })
                Add(SettlementBuildingDamageCatalog.AssetFor(model.AssetId, state));
            int sections = SettlementBuildingDamageCatalog.CollapseSections(model.AssetId);
            if (sections == 4)
            {
                large++;
                for (int section = 0; section < sections; section++) Add(SettlementBuildingDamageCatalog.SectionAssetFor(model.AssetId, section));
            }
            else Assert.Equal(1, sections);

            void Add(string derivedBase)
            {
                for (int level = 0; level < 3; level++)
                {
                    string suffix = level == 0 ? "" : "_lod" + level;
                    result.Add(new(model.AssetId + suffix, derivedBase + suffix, level));
                }
            }
        }
        Assert.Equal(23, large);
        return [.. result];
    }

    private readonly record struct Derivation(string Original, string Derived, int Level);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("Repository root is missing.");
    }
}
