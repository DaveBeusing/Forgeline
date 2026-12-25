using System.Numerics;
using System.Text.Json;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SettlementPresentationTests
{
    private static readonly Lazy<GeneratedMapPackage> Town = new(() =>
        GeneratedMapCompiler.Compile(new() { SettlementProfileId = SettlementGenerator.TownProfile }, new string('a', 64)));

    [Fact]
    public void BuildingsStayInTheOverviewWhilePlantsThinOut()
    {
        var plan = Town.Value.Definition.Settlement;
        int buildings = plan.Objects.Count(o => SettlementCatalog.Models[o.Model].Role is SettlementRole.Building or SettlementRole.Crop);
        var chunks = SettlementDecoration.CreateChunks(plan);
        var instances = chunks.Values.SelectMany(c => c.Instances).ToArray();
        Assert.Equal(plan.Objects.Count, instances.Length);
        Assert.Equal(plan.Objects.Count, instances.Select(i => i.StableId).Distinct().Count());
        int remaining = instances.Count(i => ChunkDecorationChunk.IncludedAt(1, i));
        Assert.InRange(remaining, buildings, buildings + (plan.Objects.Count - buildings) / 2);
    }

    [Fact]
    public void ObjectsKeepTheirPlaceSizeAndDirection()
    {
        var plan = Town.Value.Definition.Settlement;
        var chunks = SettlementDecoration.CreateChunks(plan);
        for (int index = 0; index < plan.Objects.Count; index += 97)
        {
            var item = plan.Objects[index];
            var model = SettlementCatalog.Models[item.Model];
            var coordinate = new ChunkCoordinate(item.X / 256_000, item.Z / 256_000);
            var (species, instances) = chunks[coordinate];
            var instance = instances.Single(i => (int)(i.StableId & 0xffffff) == index);
            var transform = new ChunkDecorationChunk(coordinate, species, instances).Transform(instance);
            Assert.Equal(new Vector3(item.X, item.Y, item.Z) / 1000, transform.PositionMeters);
            Assert.Equal(item.YawCentidegrees / 100f, transform.YawDegrees);
            Assert.Equal(model.AssetId, species[instance.SpeciesIndex].AssetId);
            Assert.Equal(model.Height * item.ScalePermille / 1_000_000f, transform.SizeMeters.Y, 3);
        }
    }

    [Fact]
    public void AuthoredMapsShowStreetsAndKeepPlantedTreesWithoutGroundDetail()
    {
        var composition = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey);
        var map = composition.Battlefield;
        var roads = CrossingVisualLayout.Create(map, composition.CreateTerrain(map)).Roads;
        Assert.All(map.Settlement.Streets, street => Assert.Contains(roads, r => r.Transform.Scale.X == street.WidthMeters));
        var trees = map.Settlement.Objects.Count(o => SettlementCatalog.Models[o.Model].Role is SettlementRole.Tree or SettlementRole.Hedge);
        int Kept(bool keepTrees) => SettlementDecoration.CreateChunks(map.Settlement, keepTrees).Values
            .SelectMany(c => c.Instances).Count(i => ChunkDecorationChunk.IncludedAt(0, i));
        Assert.NotEqual(0, trees);
        Assert.Equal(Kept(false) + trees, Kept(true));
    }

    [Fact]
    public void StreetsAreDrawnLikeRoadsInTheirOwnWidth()
    {
        var map = Town.Value.Definition;
        var terrain = Town.Value.CreateTerrain();
        var widths = CrossingVisualLayout.Create(map, terrain).Roads
            .Where(r => r.InfrastructureFeature.Kind == InfrastructurePresentationKind.RoadSegment)
            .Select(r => r.Transform.Scale.X).Distinct().ToHashSet();
        Assert.Contains(12, widths);
        Assert.All(map.Settlement.Streets, street => Assert.Contains(street.WidthMeters, widths));
    }

    [Fact]
    public void TheCatalogMatchesTheAuthoredModels()
    {
        string folder = Path.Combine(FindRepository(), "assets", "source", "world", "meshes", "settlement");
        using var exports = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "exports.json")));
        Assert.Equal(exports.RootElement.EnumerateObject().Select(m => m.Name), SettlementCatalog.Models.Select(m => m.Name));
        foreach (var model in SettlementCatalog.Models)
        {
            var size = exports.RootElement.GetProperty(model.Name).GetProperty("sizeMeters");
            Assert.Equal((model.Width, model.Height, model.Depth), (Millimeters(size[0]), Millimeters(size[1]), Millimeters(size[2])));
            Assert.True(File.Exists(Path.Combine(folder, model.Name + ".asset.json")) && File.Exists(Path.Combine(folder, model.Name + "_lod1.glb")));
        }
        static int Millimeters(JsonElement value) => (int)Math.Round(value.GetDouble() * 1000);
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("The repository was not found.");
    }
}
