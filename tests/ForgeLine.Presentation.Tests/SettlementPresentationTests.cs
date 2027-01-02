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
        var shown = SettlementYards.Create(plan, null);
        var chunks = SettlementDecoration.CreateChunks(plan);
        for (int index = 0; index < plan.Objects.Count; index += 97)
        {
            var item = shown[index];
            var model = SettlementCatalog.Models[item.Model];
            var coordinate = new ChunkCoordinate(item.X / 256_000, item.Z / 256_000);
            var (species, instances) = chunks[coordinate];
            var instance = instances.Single(i => (int)(i.StableId & 0xffffff) == index);
            var transform = new ChunkDecorationChunk(coordinate, species, instances).Transform(instance);
            Assert.Equal(new Vector3(item.X, item.Y, item.Z) / 1000, transform.PositionMeters);
            // A piece of a field may lie the other way round, which keeps the direction of its rows.
            Assert.Equal((model.Role == SettlementRole.Crop ? SettlementDecoration.Yaw(item) : item.YawCentidegrees) / 100f, transform.YawDegrees);
            Assert.Equal(item.YawCentidegrees % 18000, (int)MathF.Round(transform.YawDegrees * 100) % 18000);
            Assert.Equal(model.AssetId, species[instance.SpeciesIndex].AssetId);
            Assert.Equal(model.Height * item.ScalePermille / 1_000_000f, transform.SizeMeters.Y, 3);
        }
    }

    [Fact]
    public void NeighboringHousesNeverLookTheSame()
    {
        var plan = Town.Value.Definition.Settlement;
        var objects = SettlementYards.Create(plan, null);
        Assert.Equal(plan.Objects.Count, objects.Length);
        var buildings = new List<SettlementObject>();
        for (int index = 0; index < objects.Length; index++)
        {
            var (planned, shown) = (plan.Objects[index], objects[index]);
            var (before, after) = (SettlementCatalog.Models[planned.Model], SettlementCatalog.Models[shown.Model]);
            Assert.Equal((planned.X, planned.Y, planned.Z, planned.YawCentidegrees, planned.ScalePermille), (shown.X, shown.Y, shown.Z, shown.YawCentidegrees, shown.ScalePermille));
            Assert.Equal((before.Role, before.Width, before.Height, before.Depth), (after.Role, after.Width, after.Height, after.Depth));
            if (after.Role != SettlementRole.Building) Assert.Equal(planned, shown);
            else if (after.Name.StartsWith("house_", StringComparison.Ordinal)) buildings.Add(shown);
        }
        Assert.True(buildings.Select(b => b.Model).Distinct().Count() > 12);
        for (int a = 0; a < buildings.Count; a++)
            for (int b = a + 1; b < buildings.Count; b++)
                if (Vector2.Distance(new(buildings[a].X, buildings[a].Z), new(buildings[b].X, buildings[b].Z)) < 40_000)
                    Assert.NotEqual((buildings[a].Model, buildings[a].Tint), (buildings[b].Model, buildings[b].Tint));
    }

    [Fact]
    public void YardsAreFurnishedWithoutTouchingBuildingsOrStreets()
    {
        var plan = Town.Value.Definition.Settlement;
        var terrain = Town.Value.CreateTerrain();
        var objects = SettlementYards.Create(plan, terrain);
        Assert.Equal(objects, SettlementYards.Create(plan, terrain));
        SettlementObject[] added = objects[plan.Objects.Count..];
        int buildings = plan.Objects.Count(o => SettlementCatalog.Models[o.Model].Role == SettlementRole.Building);
        Assert.InRange(added.Length, buildings, buildings * 8);
        Assert.True(added.Select(o => o.Model).Distinct().Count() >= 20);
        var solid = objects.Where(o => SettlementCatalog.Models[o.Model].Role == SettlementRole.Building).Select(Footprint).ToArray();
        var streets = plan.Streets.Select(s => new GroundFootprint((s.Start + s.End) / 2, s.WidthMeters / 2, Vector2.Distance(s.Start, s.End) / 2,
            MathF.Atan2(s.End.X - s.Start.X, s.End.Y - s.Start.Y))).ToArray();
        foreach (var item in added)
        {
            var place = Footprint(item);
            Assert.StartsWith("yard_", SettlementCatalog.Models[item.Model].Name, StringComparison.Ordinal);
            Assert.DoesNotContain(solid, other => SettlementYards.Overlaps(place, other));
            Assert.DoesNotContain(streets, other => SettlementYards.Overlaps(place, other));
            Assert.True(terrain.TrySampleHeight(place.Center.X, place.Center.Y, out float height));
            Assert.InRange(item.Y / 1000f, height - .75f, height + .75f);
        }

        static GroundFootprint Footprint(SettlementObject item)
        {
            var model = SettlementCatalog.Models[item.Model];
            return new(new Vector2(item.X, item.Z) / 1000, model.Width * item.ScalePermille / 2_000_000f, model.Depth * item.ScalePermille / 2_000_000f,
                item.YawCentidegrees * MathF.PI / 18000);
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
            // A piece of a field has a third, closed form for the far distance.
            // A building stands as three forms, with its walls, floors and roof apart in the first one. Large ones end with a card,
            // and the famous ones keep their last form, because a map has only a few of them and a card would blur them.
            var export = exports.RootElement.GetProperty(model.Name);
            int[] triangles = [.. export.GetProperty("triangles").EnumerateArray().Select(t => t.GetInt32())];
            int longest = Math.Max(model.Width, Math.Max(model.Height, model.Depth));
            bool famous = model.Role == SettlementRole.Building && longest >= 80_000;
            bool card = model.Role == SettlementRole.Building && longest >= 9000 && !famous;
            Assert.Equal(model.Role is not (SettlementRole.Building or SettlementRole.Crop) ? 2 : card ? 4 : 3, triangles.Length);
            if (card) Assert.Equal(2, triangles[3]);
            Assert.True(triangles[0] > 0 && triangles[0] <= (famous ? 10_000 : 6000) && triangles[^1] <= triangles[0]);
            if (model.Role == SettlementRole.Building)
            {
                int end = 0;
                foreach (var part in export.GetProperty("parts").EnumerateObject())
                {
                    Assert.Equal(end, part.Value[0].GetInt32());
                    end += part.Value[1].GetInt32();
                }
                Assert.Equal(triangles[0], end);
            }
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
