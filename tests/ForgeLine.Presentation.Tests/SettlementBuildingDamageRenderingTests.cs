using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;
using System.Security.Cryptography;
using System.Text.Json;
using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldTables;
using Xunit;
using LocalLightBlockers = ForgeLine.Presentation.EffectSubmission.LocalLightBlockers;

namespace ForgeLine.Presentation.Tests;

public sealed class SettlementBuildingDamageRenderingTests
{
    private static readonly string[] StateSuffixes = [".damaged", ".ruined", ".rubble"];
    [Fact]
    public void AuthoredDamageCoversEveryFamilyAndLodAndLeavesIntactExportsUnchanged()
    {
        string root = FindRoot(), folder = Path.Combine(root, "assets/source/world/meshes/settlement");
        using var originals = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "exports.json")));
        using var derived = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "damage/damage-exports.json")));
        JsonElement models = derived.RootElement.GetProperty("models");
        int meshes = 0;
        Assert.Equal(110, models.EnumerateObject().Count());
        foreach (SettlementModel model in SettlementCatalog.Models.Where(model => model.Role == SettlementRole.Building))
        {
            JsonElement intactHashes = derived.RootElement.GetProperty("originalMeshesSha256").GetProperty(model.Name);
            Assert.Equal(3, intactHashes.GetArrayLength());
            for (int lod = 0; lod < 3; lod++)
            {
                string originalPath = Path.Combine(folder, model.Name + (lod == 0 ? "" : "_lod" + lod) + ".glb");
                string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(originalPath))).ToLowerInvariant();
                Assert.Equal(intactHashes[lod].GetString(), actual);
                if (lod == 0) Assert.Equal(originals.RootElement.GetProperty(model.Name).GetProperty("sha256").GetString(), actual);
            }
            using var intactManifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, model.Name + ".asset.json")));
            JsonElement intactLods = intactManifest.RootElement.GetProperty("lods");
            JsonElement report = models.GetProperty(model.Name);
            foreach (SettlementBuildingStage stage in new[] { SettlementBuildingStage.Damaged, SettlementBuildingStage.Ruined, SettlementBuildingStage.Rubble })
            {
                string suffix = stage.ToString().ToLowerInvariant();
                JsonElement state = report.GetProperty(suffix);
                CheckEveryLod(SettlementBuildingDamageCatalog.AssetFor(model.AssetId, stage), model.Name + "." + suffix, state, intactLods);
            }
            int sections = SettlementBuildingDamageCatalog.CollapseSections(model.AssetId);
            Assert.Equal(sections == 4 ? 4 : 0, report.GetProperty("collapseSections").GetArrayLength());
            for (int section = 0; section < report.GetProperty("collapseSections").GetArrayLength(); section++)
                CheckEveryLod(SettlementBuildingDamageCatalog.SectionAssetFor(model.AssetId, section), model.Name + ".collapse" + section,
                    report.GetProperty("collapseSections")[section], intactLods);
        }
        Assert.Equal(1674, meshes);

        void CheckEveryLod(string baseId, string baseStem, JsonElement report, JsonElement intactLods)
        {
            Assert.Equal(3, report.GetProperty("triangles").GetArrayLength());
            Assert.Equal(3, report.GetProperty("sha256").GetArrayLength());
            Assert.All(report.GetProperty("triangles").EnumerateArray(), count => Assert.True(count.GetInt32() > 0));
            for (int lod = 0; lod < 3; lod++)
            {
                string suffix = lod == 0 ? "" : "_lod" + lod, stem = baseStem + suffix;
                string path = Path.Combine(folder, "damage", stem + ".glb");
                Assert.Equal(report.GetProperty("sha256")[lod].GetString(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());
                using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "damage", stem + ".asset.json")));
                JsonElement asset = manifest.RootElement;
                Assert.Equal(baseId + suffix, asset.GetProperty("id").GetString());
                Assert.Equal("mesh", asset.GetProperty("type").GetString()); Assert.Equal(stem + ".glb", asset.GetProperty("source").GetString());
                Assert.Equal("material.world.settlement", Assert.Single(asset.GetProperty("materialReferences").EnumerateArray()).GetString());
                if (lod == 0)
                {
                    JsonElement lods = asset.GetProperty("lods"); Assert.Equal(2, lods.GetArrayLength());
                    for (int next = 1; next <= 2; next++)
                    {
                        Assert.Equal(next, lods[next - 1].GetProperty("level").GetInt32());
                        Assert.Equal(baseId + "_lod" + next, lods[next - 1].GetProperty("assetId").GetString());
                        Assert.Equal(intactLods[next - 1].GetProperty("maxDistance").GetDouble(), lods[next - 1].GetProperty("maxDistance").GetDouble());
                    }
                }
                meshes++;
            }
        }
    }

    [Fact]
    public void EveryBuildingAppearanceHasDistinctDamageAssetsOutsideTheProceduralPalette()
    {
        string[] original = SettlementCatalog.Models.Select(model => model.AssetId).ToArray();
        var assets = new HashSet<string>(StringComparer.Ordinal);
        foreach (SettlementModel model in SettlementCatalog.Models.Where(model => model.Role == SettlementRole.Building))
        {
            Assert.Equal(model.AssetId, SettlementBuildingDamageCatalog.AssetFor(model.AssetId, SettlementBuildingStage.Intact));
            foreach (SettlementBuildingStage stage in new[] { SettlementBuildingStage.Damaged, SettlementBuildingStage.Ruined, SettlementBuildingStage.Rubble })
            {
                string derived = SettlementBuildingDamageCatalog.AssetFor(model.AssetId, stage);
                Assert.StartsWith(SettlementCatalog.AssetPrefix + "damage.", derived, StringComparison.Ordinal);
                Assert.DoesNotContain(derived, original);
                Assert.True(assets.Add(derived));
            }
        }
        Assert.Equal(110 * 3, assets.Count);
        Assert.Equal(original, SettlementCatalog.Models.Select(model => model.AssetId));
    }

    [Fact]
    public void ProjectionUsesTheOriginalPlanIdentityAndPreservesPoseAndPicking()
    {
        SettlementPlan plan = Plan();
        var source = ChunkDecorationFixture.Settlement(plan);
        var chunk = Assert.Single(source.Chunks);
        int index = Array.FindIndex(chunk.Instances, item => item.StableId == SettlementDecoration.BuildingIdentity(0));
        var original = ChunkDecorationResidency.Describe(chunk, chunk.Instances[index], (uint)index, ForestSeason.Summer);
        var projected = SettlementBuildingDamageRendering.Project(original, plan, Knowledge(1, SettlementBuildingStage.Rubble));
        Assert.Equal(original.Transform, projected.Transform);
        Assert.Equal(original.Decoration.StableId, projected.Decoration.StableId);
        Assert.Equal(original.Entity, projected.Entity);
        Assert.Equal(original.Selectable, projected.Selectable);
        Assert.Equal(original.WorldFeature, projected.WorldFeature);
        Assert.EndsWith(".rubble", projected.Decoration.MeshAssetId, StringComparison.Ordinal);
        Assert.Equal(original, SettlementBuildingDamageRendering.Project(original, plan, null));
        Assert.False(SettlementDecoration.TryBuildingObjectIndex(plan, SettlementDecoration.BuildingIdentity(1), out _));
        Assert.False(SettlementDecoration.TryBuildingObjectIndex(plan, 1, out _));
    }

    [Fact]
    public void CpuResidencyRetainsUnchangedGenerationButSeparatesFactionsWithEqualRevisions()
    {
        var source = ChunkDecorationFixture.Settlement(Plan());
        var cache = new ChunkDecorationResidency();
        var camera = ChunkDecorationFixture.Camera(new(128, 0, 128), 180);
        cache.Prepare(source, default, camera, new(1600, 900, 1), new(), buildings: Knowledge(1, SettlementBuildingStage.Damaged));
        var damaged = cache.World.CurrentSnapshot!;
        Assert.EndsWith(".damaged", Assert.Single(damaged.Instances.ToArray()).Decoration.MeshAssetId, StringComparison.Ordinal);
        cache.Prepare(source, default, camera, new(1600, 900, 1), new(), buildings: Knowledge(1, SettlementBuildingStage.Damaged));
        Assert.Same(damaged, cache.World.CurrentSnapshot);
        cache.Prepare(source, default, camera, new(1600, 900, 1), new(), buildings: Knowledge(2, SettlementBuildingStage.Rubble));
        Assert.EndsWith(".rubble", Assert.Single(cache.World.CurrentSnapshot!.Instances.ToArray()).Decoration.MeshAssetId, StringComparison.Ordinal);
        cache.Prepare(source, default, camera, new(1600, 900, 1), new());
        Assert.DoesNotContain(".damage.", Assert.Single(cache.World.CurrentSnapshot!.Instances.ToArray()).Decoration.MeshAssetId!, StringComparison.Ordinal);
    }

    [Fact]
    public void KnownRubbleChangesTheCopiedLocalShadowBoxAndGroundsTallCores()
    {
        var house = new SettlementObject(SettlementCatalog.IndexOf("house_cottage"), 128000, 7000, 128000, 0, 1000, 255);
        var low = LocalLightBlockers.House(house, SettlementBuildingStage.Rubble);
        Assert.Equal(0, low.HalfHeight);
        house = house with { Model = SettlementCatalog.IndexOf("office") };
        var intact = LocalLightBlockers.House(house, SettlementBuildingStage.Intact);
        var core = LocalLightBlockers.House(house, SettlementBuildingStage.Rubble);
        Assert.Equal(intact.HalfHeight * .4f, core.HalfHeight);
        Assert.Equal(intact.HalfSides * .4f, core.HalfSides);
        Assert.Equal(intact.Center.Y - intact.HalfHeight, core.Center.Y - core.HalfHeight, 4);
        Assert.Equal(intact, LocalLightBlockers.House(house, SettlementBuildingStage.Damaged));
        Assert.Equal(intact, LocalLightBlockers.House(house, SettlementBuildingStage.Ruined));
    }

    [Fact]
    public void LocalShadowKnowledgeResetsAcrossSessionsAndRewinds()
    {
        var source = ChunkDecorationFixture.Settlement(Plan());
        var blockers = new LocalLightBlockers();
        Assert.Equal(0, ShadowCount(session: 1, revision: 1, rubble: true));
        Assert.Equal(1, ShadowCount(session: 2, revision: 0, rubble: false));
        Assert.Equal(0, ShadowCount(session: 2, revision: 1, rubble: true));
        Assert.Equal(1, ShadowCount(session: 2, revision: 0, rubble: false));

        int ShadowCount(ulong session, ulong revision, bool rubble)
        {
            var frame = new GraphicsLocalLightFrame(); frame.Begin(Matrix4x4.Identity);
            int light = frame.Add(new(new(100, 1, 128), 60, Vector3.One));
            blockers.Add(light, 1);
            KnownSettlementBuilding[] known = rubble ? [new(0, SettlementBuildingStage.Rubble, 10, 10)] : [];
            var snapshot = new PresentationSnapshot(new(rubble ? 10UL : 1UL), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(session))
                { ChunkDecorations = source, SettlementDamage = new(new(1), Array.AsReadOnly(known), [], revision) };
            var world = new RenderWorld(); world.Replace(snapshot);
            blockers.Prepare(world, snapshot, 1, frame);
            return frame.ShadowCount;
        }
    }

    [Fact]
    public void RewoundCopiedHistoryClearsActualPackedGpuStageWords()
    {
        var field = new SceneryField(ChunkDecorationFixture.Settlement(Plan()), new());
        using var words = new MirroredTable<uint>();
        var rubble = Knowledge(1, SettlementBuildingStage.Rubble);
        SceneryBuildingStages.Update(field, words, null, rubble);
        int objectIndex = 0, shift = (objectIndex & 15) * 2;
        Assert.Equal(3u, words[objectIndex >> 4] >> shift & 3);
        var rewound = new SettlementBuildingKnowledgeSnapshot(new(1), [], [], 0);
        SceneryBuildingStages.Update(field, words, rubble, rewound);
        Assert.Equal(0u, words[objectIndex >> 4] >> shift & 3);
        SceneryBuildingStages.Update(field, words, rewound, rubble);
        Assert.Equal(3u, words[objectIndex >> 4] >> shift & 3);
        SceneryBuildingStages.Update(field, words, rubble, new(new(2), [], [], 1));
        Assert.Equal(0u, words[objectIndex >> 4] >> shift & 3);
    }

    [Fact]
    public void PackedStagesUseOriginalPlanSlotsRatherThanReorderedGpuItemPlaces()
    {
        var plan = new SettlementPlan([new(SettlementCatalog.IndexOf("car_sedan"), 200000, 0, 128000, 0, 1000, 255),
            new(SettlementCatalog.IndexOf("house_cottage"), 128000, 0, 128000, 0, 1000, 255)], [], [], [], [], null);
        var field = new SceneryField(ChunkDecorationFixture.Settlement(plan), new());
        int place = field.BuildingPlaces[1];
        Assert.NotEqual(1, place);
        Assert.Equal(2u, field.Items[place].RankTintMarks & 65535);
        Assert.NotEqual(0u, field.Items[place].RankTintMarks >> 24 & (uint)SceneryMarks.SettlementBuilding);
        Assert.Equal(1, field.BuildingStageWordCount);
        using var words = new MirroredTable<uint>();
        var known = new SettlementBuildingKnowledgeSnapshot(new(1), [new(1, SettlementBuildingStage.Rubble, 2, 2)], [], 1);
        SceneryBuildingStages.Update(field, words, null, known);
        Assert.Equal(12u, words[0] & 15);
    }

    [Fact]
    public void CardFieldKeepsOriginalItemPlacesAndAppendsAllThreeBuildingLooks()
    {
        var source = ChunkDecorationFixture.Settlement(Plan());
        var field = new SceneryField(source, new());
        int place = Assert.Single(field.BuildingPlaces).Value;
        int originalLook = (int)(field.Items[place].SizeAndLook >> 16) - 1;
        int first = field.BuildingDamageLooks[originalLook];
        Assert.True(first > originalLook);
        Assert.True(SettlementBuildingDamageCatalog.Contains(field.Looks[originalLook].Decoration.MeshAssetId));
        Assert.Equal(StateSuffixes, field.Looks.Skip(first).Take(3)
            .Select(item => item.Decoration.MeshAssetId![item.Decoration.MeshAssetId!.LastIndexOf('.')..]));
        Assert.Equal(4, field.ChunkLooks.Length);
        Assert.Equal(1, field.Count);
        Assert.Equal(24, System.Runtime.InteropServices.Marshal.SizeOf<SceneryItem>());
    }

    private static SettlementPlan Plan() => new([new(SettlementCatalog.IndexOf("house_cottage"), 128000, 0, 128000, 0, 1000, 255)],
        [], [], [], [], null);
    private static SettlementBuildingKnowledgeSnapshot Knowledge(int faction, SettlementBuildingStage stage) =>
        new(new FactionId((uint)faction), Array.AsReadOnly(new[] { new KnownSettlementBuilding(0, stage, 3, 3) }),
            Array.AsReadOnly(new[] { new SettlementBuildingChunkRevision(new ChunkCoordinate(0, 0), 1) }), 1);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("Repository root is missing.");
    }
}
