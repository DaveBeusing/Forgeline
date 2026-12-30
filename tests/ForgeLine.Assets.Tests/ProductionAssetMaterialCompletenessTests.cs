using ForgeLine.AssetCompiler;
using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Assets.Tests;

public sealed class ProductionAssetMaterialCompletenessTests
{
    private const int ExpectedSharedTextureCount = 19;
    private const long ExpectedSharedResidentBytes = 26_448;

    [Fact]
    public void ProductionSurfaceMastersRetainNativeDetailAndExplicitRuntimeCaps()
    {
        string sourceRoot = Path.Combine(FindRepositoryRoot(), "assets", "source");
        int masters = 0;
        Span<byte> header = stackalloc byte[24];
        foreach (string path in Directory.EnumerateFiles(sourceRoot, "*.asset.json", SearchOption.AllDirectories))
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            if (root.GetProperty("type").GetString() != "texture") continue;
            string source = root.GetProperty("source").GetString()!;
            if (!IsSurfaceMaster(source)) continue;
            // UI action names such as production_pause are display images,
            // not the physical material masters qualified by this contract.
            if (string.Equals(root.GetProperty("textureUsage").GetString(), "displayImage", StringComparison.OrdinalIgnoreCase)) continue;
            using var file = File.OpenRead(Path.Combine(Path.GetDirectoryName(path)!, source));
            file.ReadExactly(header);
            // The ground is painted in the size in which it is shown.
            int side = IsGround(source) ? root.GetProperty("textureMaxDimension").GetInt32() : 4096;
            Assert.Equal(side, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]));
            Assert.Equal(side, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]));
            // Units and buildings share this one. From near, its cells need the full size of the master.
            int most = Path.GetFileName(path) == "surface_atlas.asset.json" ? 4096 : 2048;
            Assert.InRange(root.GetProperty("textureMaxDimension").GetInt32(), 512, most);
            Assert.True(root.GetProperty("textureGenerateMipmaps").GetBoolean());
            string usage = root.GetProperty("textureUsage").GetString()!;
            Assert.Equal(usage == "baseColor" ? "srgb" : "linear", root.GetProperty("textureColorSpace").GetString());
            masters++;
        }
        Assert.Equal(42, masters);
    }

    private static bool IsSurfaceMaster(string source) => IsGround(source) || source.Contains("production", StringComparison.Ordinal);

    /// <summary>The surfaces of build/Author-GroundSurfaces.py.</summary>
    private static bool IsGround(string source) => source.StartsWith("ground/", StringComparison.Ordinal);

    [Fact]
    public void PhysicalProductionMeshesResolveCompleteTexturedMaterials()
    {
        string repositoryRoot =
            FindRepositoryRoot();
        string runtimeRoot =
            Path.Combine(
                Path.GetTempPath(),
                "forgeline-production-materials-" +
                Guid.NewGuid().ToString("N"));

        try
        {
            AssetCompilationResult result =
                ProductionAssetFixture.CompileTo(runtimeRoot);

            Assert.True(
                result.Success,
                string.Join(
                    Environment.NewLine,
                    result.Diagnostics.Select(
                        static diagnostic =>
                            $"{diagnostic.Code}: {diagnostic.Message}")));

            RuntimeAssetCatalog catalog =
                RuntimeAssetCatalog.Load(
                    runtimeRoot);
            ProductionAssetFixture.AssertCatalog(catalog, result);
            using var conveyorProduction = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(
                repositoryRoot, "assets", "source", "infrastructure", "directorate", "conveyors", "conveyor-production.v1.json")));
            ProductionMeshUsage meshUsage = ProductionMeshUsage.Create(catalog.Manifest, conveyorProduction.RootElement);

            long productionResidentBytes = 0;
            int productionTextureCount = 0;
            foreach (string definitionPath in Directory.EnumerateFiles(
                Path.Combine(repositoryRoot, "assets", "source"), "*.asset.json", SearchOption.AllDirectories))
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(definitionPath));
                var definition = json.RootElement;
                if (definition.GetProperty("type").GetString() != "texture" ||
                    !IsSurfaceMaster(definition.GetProperty("source").GetString()!)) continue;
                if (string.Equals(definition.GetProperty("textureUsage").GetString(), "displayImage", StringComparison.OrdinalIgnoreCase)) continue;
                var texture = RuntimeTextureData.FromPayload(catalog.Read(
                    AssetId.Parse(definition.GetProperty("id").GetString()!)).Payload);
                productionResidentBytes += texture.ResidentByteCount;
                productionTextureCount++;
            }
            Assert.Equal(42, productionTextureCount);
            Assert.Equal(56_607_760L, productionResidentBytes);

            RuntimeAssetRecord[] productionMeshes =
                catalog.Manifest.Assets
                    .Where(
                        record =>
                            record.Type ==
                            RuntimeAssetType.Mesh &&
                            IsPhysicalProductionMesh(
                                record, meshUsage))
                    .OrderBy(
                        static record =>
                            record.Id,
                        StringComparer.Ordinal)
                    .ToArray();

            Assert.NotEmpty(
                productionMeshes);

            var issues =
                new List<string>();

            foreach (RuntimeAssetRecord record in
                     productionMeshes)
            {
                QualifyMesh(
                    catalog,
                    record,
                    meshUsage,
                    issues);
            }

            foreach (string proxyId in meshUsage.NonRenderedMeshIds)
                QualifyMesh(catalog, catalog.Get(AssetId.Parse(proxyId)), meshUsage, issues);

            foreach (RuntimeAssetRecord record in catalog.Manifest.Assets.Where(
                static record => record.Type == RuntimeAssetType.Material &&
                    (record.Id.StartsWith("material.world.decal.", StringComparison.Ordinal) ||
                     record.Id.StartsWith("material.vfx.", StringComparison.Ordinal))))
            {
                RuntimeMaterialData material = RuntimeMaterialData.FromPayload(
                    catalog.Read(AssetId.Parse(record.Id)).Payload);
                // The mound that stands in for smoke particles is one even colour. A texture made it look like a rock.
                if (record.Id == "material.vfx.smoke_screen")
                {
                    Assert.Null(material.BaseColorTexture);
                    continue;
                }
                Assert.NotNull(material.BaseColorTexture);
                Assert.InRange(material.UvOffset.X, 0f, 1f - material.UvScale.X);
                Assert.InRange(material.UvOffset.Y, 0f, 1f - material.UvScale.Y);
                Assert.InRange(material.UvScale.X, 0.01f, 0.25f);
                Assert.InRange(material.UvScale.Y, 0.01f, 0.5f);
                RuntimeTextureData texture = RuntimeTextureData.FromPayload(
                    catalog.Read(material.BaseColorTexture!.Value).Payload);
                Assert.InRange(texture.Width, 1, 512);
                Assert.InRange(texture.Height, 1, 512);
                Assert.True(texture.Mips[^1].Width >= 32, "Atlas mips must retain isolated cells.");
                byte[] pixels = texture.Mips[0].Pixels;
                Assert.Contains(Enumerable.Range(0, pixels.Length / 4),
                    index => pixels[index * 4 + 3] == 0);
                Assert.Contains(Enumerable.Range(0, pixels.Length / 4),
                    index => pixels[index * 4 + 3] >= 128);
            }

            foreach (RuntimeAssetRecord record in catalog.Manifest.Assets.Where(
                static record => record.Type == RuntimeAssetType.Mesh &&
                    record.Id.StartsWith("vfx.", StringComparison.Ordinal)))
            {
                RuntimeMeshData effectMesh = RuntimeMeshData.FromPayload(
                    catalog.Read(AssetId.Parse(record.Id)).Payload);
                Assert.True(effectMesh.HasUv0, $"{record.Id}: effect texture coordinates are missing.");
                Assert.DoesNotContain(effectMesh.Sections, section => section.MaterialSlot < 0);
            }

            Assert.True(
                issues.Count == 0,
                "Production material inventory contains unresolved entries:" +
                Environment.NewLine +
                string.Join(
                    Environment.NewLine,
                    issues));
        }
        finally
        {
            if (Directory.Exists(
                    runtimeRoot))
            {
                Directory.Delete(
                    runtimeRoot,
                    recursive: true);
            }
        }
    }

    [Fact]
    public void SharedDirectorateTextureLibraryStaysWithinBaselineBudget()
    {
        string repositoryRoot =
            FindRepositoryRoot();
        string runtimeRoot =
            Path.Combine(
                Path.GetTempPath(),
                "forgeline-material-budget-" +
                Guid.NewGuid().ToString("N"));

        try
        {
            AssetCompilationResult result =
                ProductionAssetFixture.CompileTo(runtimeRoot);

            Assert.True(
                result.Success);

            RuntimeAssetCatalog catalog =
                RuntimeAssetCatalog.Load(
                    runtimeRoot);
            RuntimeAssetRecord[] textures =
                catalog.Manifest.Assets
                    .Where(
                        static record =>
                            record.Type ==
                            RuntimeAssetType.Texture &&
                            record.Id.StartsWith(
                                "texture.directorate.material.",
                                StringComparison.Ordinal))
                    .OrderBy(
                        static record =>
                            record.Id,
                        StringComparer.Ordinal)
                    .ToArray();

            Assert.Equal(
                ExpectedSharedTextureCount,
                textures.Length);

            long residentBytes =
                0;
            long compiledBytes =
                0;

            foreach (RuntimeAssetRecord record in
                     textures)
            {
                RuntimeTextureData texture =
                    RuntimeTextureData.FromPayload(
                        catalog.Read(
                            AssetId.Parse(
                                record.Id))
                        .Payload);
                Assert.Equal(RuntimeTextureFormat.Bc7Unorm, texture.Format);
                residentBytes +=
                    texture.ResidentByteCount;
                compiledBytes +=
                    new FileInfo(
                        Path.Combine(
                            runtimeRoot,
                            record.RuntimePath.Replace(
                                '/',
                                Path.DirectorySeparatorChar)))
                    .Length;
            }

            Assert.Equal(
                ExpectedSharedResidentBytes,
                residentBytes);
            Assert.InRange(
                compiledBytes,
                ExpectedSharedResidentBytes,
                160_000);
        }
        finally
        {
            if (Directory.Exists(
                    runtimeRoot))
            {
                Directory.Delete(
                    runtimeRoot,
                    recursive: true);
            }
        }
    }

    internal static void QualifyMesh(RuntimeAssetCatalog catalog, RuntimeAssetRecord record,
        ProductionMeshUsage usage, List<string> issues)
    {
        if (usage.IsProxyOnly(record.Id))
        {
            RuntimeMeshData proxy = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(record.Id)).Payload);
            if (proxy.Vertices.Count == 0 || proxy.Indices.Count == 0)
                issues.Add($"{record.Id}: proxy geometry is empty.");
            if (record.Bounds is not AssetBounds bounds || !bounds.IsValid)
            {
                issues.Add($"{record.Id}: proxy bounds are unavailable or invalid.");
                return;
            }
            const float tolerance = 0.00001f;
            if (proxy.Vertices.Any(vertex => vertex.X < bounds.MinX - tolerance || vertex.X > bounds.MaxX + tolerance ||
                    vertex.Y < bounds.MinY - tolerance || vertex.Y > bounds.MaxY + tolerance ||
                    vertex.Z < bounds.MinZ - tolerance || vertex.Z > bounds.MaxZ + tolerance))
                issues.Add($"{record.Id}: proxy bounds do not enclose its geometry.");
        }
        else if (IsPhysicalProductionMesh(record, usage))
        {
            ValidateMesh(catalog, record, issues);
        }
    }

    private static void ValidateMesh(
        RuntimeAssetCatalog catalog,
        RuntimeAssetRecord record,
        List<string> issues)
    {
        if (record.MaterialReferences.Count == 0)
        {
            issues.Add(
                $"{record.Id}: no production material reference.");
            return;
        }

        RuntimeMeshData mesh =
            RuntimeMeshData.FromPayload(
                catalog.Read(
                    AssetId.Parse(
                        record.Id))
                .Payload);

        if (!mesh.HasUv0)
        {
            issues.Add(
                $"{record.Id}: UV0 is unavailable.");
        }

        if (mesh.Sections.Any(
                static section =>
                    section.MaterialSlot < 0))
        {
            issues.Add(
                $"{record.Id}: one or more sections use the development fallback.");
        }

        if (mesh.MaterialIds.Count > 1)
        {
            issues.Add(
                $"{record.Id}: current production baseline expects one reusable material per render mesh.");
        }

        foreach (string materialId in
                 record.MaterialReferences)
        {
            RuntimeMaterialData material;
            try
            {
                material =
                    RuntimeMaterialData.FromPayload(
                        catalog.Read(
                            AssetId.Parse(
                                materialId))
                        .Payload);
            }
            catch (Exception exception)
            {
                issues.Add(
                    $"{record.Id}: material '{materialId}' could not be resolved ({exception.Message}).");
                continue;
            }

            ValidateTexture(
                catalog,
                record.Id,
                materialId,
                "Base Color",
                material.BaseColorTexture,
                RuntimeTextureUsage.BaseColor,
                issues);
            ValidateTexture(
                catalog,
                record.Id,
                materialId,
                "Normal",
                material.NormalTexture,
                RuntimeTextureUsage.Normal,
                issues);
            ValidateTexture(
                catalog,
                record.Id,
                materialId,
                "ORM",
                material.OrmTexture,
                RuntimeTextureUsage.Orm,
                issues);

            if (material.NormalTexture is not null &&
                !mesh.HasTangents)
            {
                issues.Add(
                    $"{record.Id}: normal-mapped material '{materialId}' has no tangent basis.");
            }
        }

        foreach (AssetLodReference lod in
                 record.Lods)
        {
            RuntimeAssetRecord lodRecord =
                catalog.Get(
                    AssetId.Parse(
                        lod.AssetId));

            // A card shows pictures of the object and has the material of its sheet.
            if (lodRecord.SourcePath.EndsWith(".views.json", StringComparison.Ordinal) && lodRecord.MaterialReferences.Count == 1) continue;

            if (!record.MaterialReferences.SequenceEqual(
                    lodRecord.MaterialReferences,
                    StringComparer.Ordinal))
            {
                issues.Add(
                    $"{record.Id}: LOD '{lod.AssetId}' changes the stable material identity.");
            }
        }
    }

    private static void ValidateTexture(
        RuntimeAssetCatalog catalog,
        string meshId,
        string materialId,
        string channel,
        AssetId? textureId,
        RuntimeTextureUsage expectedUsage,
        List<string> issues)
    {
        if (textureId is null)
        {
            issues.Add(
                $"{meshId}: material '{materialId}' is missing {channel}.");
            return;
        }

        try
        {
            RuntimeTextureData texture =
                RuntimeTextureData.FromPayload(
                    catalog.Read(
                        textureId.Value)
                    .Payload);

            if (texture.Usage !=
                expectedUsage)
            {
                issues.Add(
                    $"{meshId}: material '{materialId}' {channel} resolves to usage {texture.Usage}.");
            }

            if (texture.Mips.Count <= 1)
            {
                issues.Add(
                    $"{meshId}: material '{materialId}' {channel} has no complete mip chain.");
            }
        }
        catch (Exception exception)
        {
            issues.Add(
                $"{meshId}: material '{materialId}' {channel} could not be resolved ({exception.Message}).");
        }
    }

    internal static bool IsPhysicalProductionMesh(RuntimeAssetRecord record, ProductionMeshUsage usage)
    {
        if (record.Type != RuntimeAssetType.Mesh || usage.IsProxyOnly(record.Id)) return false;
        return usage.IsRendered(record.Id) || ProductionMeshUsage.IsPhysicalFamily(record.Id);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory =
            new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(
                    Path.Combine(
                        directory.FullName,
                        "ForgeLine.sln")))
            {
                return directory.FullName;
            }

            directory =
                directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate the repository root from the test host.");
    }
}
