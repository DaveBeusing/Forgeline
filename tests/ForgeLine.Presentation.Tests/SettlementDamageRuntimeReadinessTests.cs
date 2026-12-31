using System.Numerics;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.World;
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
    public void EveryDamageMeshReachesNativeReadinessWithOriginalBoundsMaterialsAndUploadedCorners()
    {
        string root = RepositoryRoot();
        string? evidence = Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_READINESS_OUTPUT");
        if (!string.IsNullOrWhiteSpace(evidence))
        {
            evidence = Path.GetFullPath(evidence, root);
            Assert.StartsWith(Path.Combine(root, "artifacts") + Path.DirectorySeparatorChar, evidence, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(evidence), "Use a fresh readiness evidence file.");
            Directory.CreateDirectory(Path.GetDirectoryName(evidence)!);
        }
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(root, "assets/runtime"));
        Derivation[] expected = ExpectedAssets();
        Assert.Equal(1485, expected.Length);
        Assert.Equal(1485, expected.Select(value => value.Derived).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected.Select(value => value.Derived).Order(StringComparer.Ordinal).ToArray(),
            catalog.Manifest.Assets.Where(record => record.Type == RuntimeAssetType.Mesh && record.Id.StartsWith(DamagePrefix, StringComparison.Ordinal))
                .Select(record => record.Id).Order(StringComparer.Ordinal).ToArray());

        using var stage = new SelectionStage(DirectionalShadowQuality.Disabled);
        // The desert loads the houses that all climates share and its own.
        BiomeLook desert = BiomeLook.For(BiomeProfiles.ToChoice(BiomeProfiles.Desert));
        Assert.All(expected, value => Assert.True(desert.Uses(value.Derived), value.Derived));
        stage.Use(desert);
        var copies = new Dictionary<IGraphicsBuffer, byte[]>(ReferenceEqualityComparer.Instance);
        int checkedMeshes = 0;
        long checkedCorners = 0;
        PreparedAssetSet? prepared = null;
        Report("device-before-asset-lease", null);
        using var resources = new RuntimeWorldAssetResources(stage.Graphics, catalog);
        var store = (ResidentAssetStore)typeof(RuntimeWorldAssetResources).GetProperty("Store", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(resources)!;
        prepared = store.Prepared;
        Report("prepared-cpu-before-gpu-mesh-publication", resources);
        try
        {
            // Existing complete-catalog roots and strict bindings; the documented startup allowance is separate from residency.
            resources.PrepareRequiredAssets(CancellationToken.None);
            Assert.Equal(AssetResidencyState.Ready, resources.Residency.State);
            Assert.Equal(catalog.Manifest.Assets.Count(record => record.Type == RuntimeAssetType.Mesh && desert.Uses(record.Id)), resources.MaterialDiagnostics.LoadedMeshCount);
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
                    // Large intact houses end with a card that shows pictures of them. Damaged ones keep their last mesh instead.
                    AssetLodReference[] meshes = [.. original.Lods.Where(static lod => lod.Level <= 2)];
                    Assert.Equal(LodLevels, meshes.Select(lod => lod.Level).ToArray());
                    Assert.All(original.Lods.Skip(meshes.Length), static lod => Assert.Equal(3, lod.Level));
                    Assert.Equal(meshes.Select(lod => new AssetLodReference(lod.Level,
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
            Assert.Equal(1485, checkedMeshes);
            Assert.Equal(0, resources.MaterialDiagnostics.BindingFailureCount);
            Assert.Equal(0, stage.Graphics.Diagnostics.Resources.TextureBindingFailureCount);
            Assert.Equal(0, stage.Graphics.Diagnostics.Health.SubmissionFaultCount);
        }
        finally
        {
            Report("after-validation-readbacks-including-test-owned-copies", resources);
            copies.Clear();
            resources.Dispose();
            stage.Graphics.WaitForIdle();
            Assert.Equal(0, prepared.PayloadBytes);
            Assert.Empty(prepared.Meshes); Assert.Empty(prepared.Textures); Assert.Empty(prepared.Materials);
            Assert.Equal(0, prepared.Vertices.Count);
            Assert.InRange(new SettlementAssetMemoryCensus(catalog).PoolBackingArrayBytes(prepared.Vertices), 0L, 1024L);
            Report("after-last-owner-release-and-idle-test-readback-resources-remain-until-stage-disposal", null);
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
            using var process = Process.GetCurrentProcess();
            long pooledVertices = 0, indexBytes = 0, unpooledVertices = 0, textureBytes = 0;
            if (prepared is not null)
            {
                for (int pool = 0; pool < prepared.Vertices.Count; pool++) pooledVertices += (long)prepared.Vertices.Vertices(pool).Length * RuntimeMeshData.VertexStride;
                foreach (var pair in prepared.Meshes)
                {
                    indexBytes += (long)pair.Value.Indices.Count * sizeof(uint);
                    if (!prepared.Vertices.TryGet(pair.Key, out _)) unpooledVertices += (long)pair.Value.Vertices.Count * RuntimeMeshData.VertexStride;
                }
                textureBytes = prepared.Textures.Values.Sum(texture => texture.Mips.Sum(mip => mip.Pixels.LongLength));
            }
            string json = JsonSerializer.Serialize(new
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
                startupSerializedPayloadLimitBytes = PreparedAssetSet.MaximumPayloadBytes,
                preparation = prepared is null ? null : new { serializedPayloadCounterBytes = prepared.PayloadBytes,
                    managedBackingStorage = new SettlementAssetMemoryCensus(catalog).Measure(prepared) },
                logicalPinnedUpperBound = new { pooledVertexBytes = pooledVertices, allMeshIndexBytes = indexBytes,
                    unpooledVertexBytes = unpooledVertices, requiredTextureMipBytes = textureBytes,
                    sumBytes = pooledVertices + indexBytes + unpooledVertices + textureBytes,
                    caveat = "Directly counted prepared arrays, not an allocator/VRAM total. Counts every mesh's indices and vertices outside shared pools; runtime aliases may reduce actual pinned usage. Skin/clip caches, alignment, staging and targets remain separate." },
                managed = new { observedBytesWithoutForcedCollection = GC.GetTotalMemory(false),
                    allocatedBytesAllThreads = GC.GetTotalAllocatedBytes(), processWorkingSetBytes = process.WorkingSet64,
                    processPrivateBytes = process.PrivateMemorySize64, processPeakWorkingSetBytes = process.PeakWorkingSet64,
                    caveat = "Whole-process observations, including WARP/testhost/temporary work; not an ownership sum or forced-GC retained-heap proof." },
                diagnostics.Resources,
                diagnostics.MemoryUse,
                diagnostics.Health,
                caveat = "Ready checkpoint precedes validation readbacks. Later checkpoints include test readbacks/copies and device/common assets; do not sum overlapping resource and allocator views. Last-owner checkpoint explicitly keeps stage readback resources alive until stage disposal. No resident/frame/reference budget acceptance is inferred from the bounded startup allowance."
            });
            TestContext.Current.TestOutputHelper?.WriteLine(json);
            if (!string.IsNullOrWhiteSpace(evidence)) File.AppendAllText(evidence, json + Environment.NewLine);
        }
    }

    private static Derivation[] ExpectedAssets()
    {
        var result = new List<Derivation>(1485);
        SettlementModel[] buildings = SettlementCatalog.Models.Where(model => model.Role == SettlementRole.Building).ToArray();
        Assert.Equal(101, buildings.Length);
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
        Assert.Equal(48, large);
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
