using System.Numerics;
using System.Text;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SettlementTests
{
    private static readonly string Assets = new('a', 64);
    private static readonly Dictionary<string, Lazy<GeneratedMapPackage>> Maps =
        new[] { SettlementGenerator.CountrysideProfile, SettlementGenerator.TownProfile, SettlementGenerator.IndustrialProfile }
            .ToDictionary(id => id, id => new Lazy<GeneratedMapPackage>(() => GeneratedMapCompiler.Compile(new() { SettlementProfileId = id }, Assets)));

    public static TheoryData<string> Profiles => new(Maps.Keys);

    [Theory]
    [MemberData(nameof(Profiles))]
    public void TheSameRecipeBuildsTheSameSettlements(string profile)
    {
        var first = Maps[profile].Value;
        var second = GeneratedMapCompiler.Compile(new() { SettlementProfileId = profile }, Assets, TestContext.Current.CancellationToken);
        Assert.Equal(first.GetManifestBytes(), second.GetManifestBytes());
        Assert.Equal(first.Definition.Settlement.Objects, second.Definition.Settlement.Objects);
        Assert.Equal(0, first.Audit.ErrorCount);
        Assert.Equal(0, first.Audit.WarningCount);
    }

    [Fact]
    public void EveryProfileHasItsOwnKindsOfPlaces()
    {
        int Count(string profile, SettlementKind kind) => Maps[profile].Value.Definition.Settlement.Places.Count(p => p.Kind == kind);
        Assert.True(Count(SettlementGenerator.CountrysideProfile, SettlementKind.Village) >= 3);
        Assert.True(Count(SettlementGenerator.CountrysideProfile, SettlementKind.Farm) >= 6);
        Assert.Equal(0, Count(SettlementGenerator.CountrysideProfile, SettlementKind.Town));
        Assert.True(Count(SettlementGenerator.TownProfile, SettlementKind.Town) >= 1);
        Assert.True(Count(SettlementGenerator.IndustrialProfile, SettlementKind.Industry) >= 4);
        Assert.All(Maps.Values, map => Assert.InRange(map.Value.Definition.Settlement.Objects.Count, 3000, SettlementPlan.MaximumObjects));
        Assert.Equal(3, Maps.Values.Select(map => map.Value.Manifest.GameplaySha256).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void BuildingsLeaveBasesSitesDepositsAndRoadsFree(string profile)
    {
        var map = Maps[profile].Value.Definition;
        var walls = map.Settlement.Obstacles;
        Assert.NotEmpty(walls);
        Assert.All(walls, wall => Assert.Contains(wall, map.StaticNavigationObstacles));
        var free = map.Starts.Select(s => s.BuildArea).Concat(map.Sites.Select(s => s.BuildArea))
            .Concat(map.Resources.Select(r => Around(r.Center, 60)))
            // The navigation cell of every road node stays open.
            .Concat(map.RoadNodes.Select(n => Around(n.Position, 9))).ToArray();
        Assert.DoesNotContain(walls, wall => free.Any(area => Overlaps(wall, area)));
        Assert.All(walls, wall => Assert.True(wall.Minimum.X > 0 && wall.Minimum.Z > 0 &&
            wall.Maximum.X < map.Metadata.WidthMeters && wall.Maximum.Z < map.Metadata.HeightMeters));
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void BuildingsStandOnTheGround(string profile)
    {
        var package = Maps[profile].Value;
        var terrain = package.CreateTerrain();
        foreach (var item in package.Definition.Settlement.Objects)
        {
            if (SettlementCatalog.Models[item.Model].Role != SettlementRole.Building) continue;
            Assert.True(terrain.TrySampleHeight(item.X / 1000f, item.Z / 1000f, out float ground));
            float foundation = item.Y / 1000f;
            Assert.InRange(ground - foundation, 0, 3.8f);
        }
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void WildPlantsStayOutOfStreetsAndBuildings(string profile)
    {
        var package = Maps[profile].Value;
        var plan = package.Definition.Settlement;
        var chunk = plan.Places.Where(p => p.Kind != SettlementKind.Farm).Select(p => new ChunkCoordinate(p.X / 256_000, p.Z / 256_000)).First();
        var decoration = package.GenerateDecoration(chunk);
        for (int i = 0; i < decoration.Instances.Length; i++)
        {
            Vector3 position = decoration.GetTransform(i).PositionMeters;
            Assert.DoesNotContain(plan.Obstacles.Where(wall => wall.Maximum.X - wall.Minimum.X < 9), wall =>
                position.X > wall.Minimum.X + 2 && position.X < wall.Maximum.X - 2 && position.Z > wall.Minimum.Z + 2 && position.Z < wall.Maximum.Z - 2 &&
                plan.Raster!.At((long)(position.X * 1000), (long)(position.Z * 1000)).HasFlag(SettlementUse.Building));
            foreach (var street in plan.Streets) Assert.True(Distance(position, street) > 4, "A plant grows on a street.");
        }
    }

    [Fact]
    public void PackagesWithSettlementsLoadAgain()
    {
        string directory = Path.Combine(Path.GetTempPath(), "forgeline-settlement-" + Guid.NewGuid().ToString("N"));
        try
        {
            var package = Maps[SettlementGenerator.TownProfile].Value;
            package.Write(directory);
            var loaded = GeneratedMapPackage.Load(directory, Assets, package.ManifestSha256, TestContext.Current.CancellationToken);
            Assert.Equal(package.Definition.Settlement.Sha256, loaded.Definition.Settlement.Sha256);
            Assert.Equal(package.CompositionKey, loaded.CreateComposition().Key);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void MapsWithoutSettlementsKeepTheirOldForm()
    {
        var package = GeneratedMapCompiler.Compile(new(), Assets, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Settlement", Encoding.UTF8.GetString(package.GetManifestBytes()));
        Assert.Same(SettlementPlan.Empty, package.Definition.Settlement);
        // Identity of the default recipe before settlements existed. A saved match on such a map must still load.
        Assert.Equal("7b7b1fc925103afb8a3563bfb657effe64fa4c39cc60df7e4fd12a377de14c5b", package.Manifest.GameplaySha256);
    }

    [Fact]
    public void AnUnknownProfileIsRejected() =>
        Assert.Throws<InvalidDataException>(() => new GeneratedMapRecipe { SettlementProfileId = "settlement.other.v1" }.Validate());

    [Fact]
    public void NothingCanBeBuiltInsideAHouse()
    {
        var package = Maps[SettlementGenerator.CountrysideProfile].Value;
        var terrain = package.CreateTerrain();
        var wall = package.Definition.Settlement.Obstacles[0];
        var definitions = DirectorateContent.CreateBuildingCatalog();
        var free = new BuildingPlacementService(definitions, terrain, new SpatialGridIndex());
        var settled = new BuildingPlacementService(definitions, terrain, new SpatialGridIndex()) { Scenery = package.Definition.Settlement.Obstacles };
        var entities = new Ecs.EntityRegistry();
        Vector3 center = (wall.Minimum + wall.Maximum) / 2;
        Assert.True(free.Evaluate(entities, new PlayerId(1), BuildingIds.StorageDepot, center, BuildingOrientation.North).IsValid);
        Assert.Equal(BuildingPlacementFailureReason.Obstructed,
            settled.Evaluate(entities, new PlayerId(1), BuildingIds.StorageDepot, center, BuildingOrientation.North).Failure);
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

    private static AxisAlignedBounds Around(Vector3 center, float radius) => new(center - new Vector3(radius), center + new Vector3(radius));

    private static bool Overlaps(AxisAlignedBounds a, AxisAlignedBounds b) =>
        a.Minimum.X < b.Maximum.X && a.Maximum.X > b.Minimum.X && a.Minimum.Z < b.Maximum.Z && a.Maximum.Z > b.Minimum.Z;

    private static float Distance(Vector3 point, SettlementStreet street)
    {
        Vector2 p = new(point.X, point.Z), span = street.End - street.Start;
        float t = Math.Clamp(Vector2.Dot(p - street.Start, span) / span.LengthSquared(), 0, 1);
        return Vector2.Distance(p, street.Start + span * t);
    }
}
