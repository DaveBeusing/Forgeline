using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class LargeGeneratedMapTests
{
    private static readonly string Assets = new('a', 64);

    [Theory]
    [InlineData(24, 3UL, null)]
    [InlineData(32, 4UL, null)]
    [InlineData(32, 1UL, SettlementGenerator.TownProfile)]
    public void LargeMapsPassTheAuditWithThreeFrontsAndReserves(int side, ulong seed, string? settlement)
    {
        var map = Compile(side, seed, settlement);
        var definition = map.Definition;

        Assert.Equal((0, 0), (map.Audit.ErrorCount, map.Audit.WarningCount));
        Assert.Equal(side * 256, definition.Metadata.WidthMeters);
        Assert.Equal(10, definition.Sites.Count);
        Assert.Equal(ProceduralStrategicLayoutGenerator.LargeGeographyProfile, map.Manifest.Recipe.Terrain.Generation.GeographyProfileId);
        // More deposits lie on both sides and in the middle than on a small map, and both sides get the same.
        Assert.True(definition.Resources.Count(deposit => deposit.Contested) > 6);
        double middle = definition.Metadata.WidthMeters * .5;
        Assert.Equal(definition.Resources.Where(d => !d.Contested && d.Center.X < middle).Sum(d => d.TotalQuantity),
            definition.Resources.Where(d => !d.Contested && d.Center.X > middle).Sum(d => d.TotalQuantity));
        // A road crosses the middle in the north, in the centre and in the south.
        var nodes = definition.RoadNodes.ToDictionary(node => node.Key, node => node.Position, StringComparer.Ordinal);
        float[] crossings = [.. definition.RoadEdges.Select(edge => (From: nodes[edge.SourceNodeKey], To: nodes[edge.DestinationNodeKey]))
            .Where(edge => edge.From.X <= middle != edge.To.X <= middle).Select(edge => edge.From.Z / definition.Metadata.HeightMeters)];
        Assert.Contains(crossings, z => z < 1 / 3f);
        Assert.Contains(crossings, z => z is > 1 / 3f and < 2 / 3f);
        Assert.Contains(crossings, z => z > 2 / 3f);
    }

    [Fact]
    public void ALargeMapSurvivesItsPackageAndASavedMatch()
    {
        using var directory = new TemporaryFolder();
        var map = Compile(24, 3, null);
        map.Write(directory.Path);
        var loaded = GeneratedMapPackage.Load(directory.Path, Assets, map.ManifestSha256, TestContext.Current.CancellationToken);
        Assert.Equal(map.GetManifestBytes(), loaded.GetManifestBytes());
        using var match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            composition: loaded.CreateComposition()), TestContext.Current.CancellationToken);
        match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);

        var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(match)));
        using var restored = MatchPersistenceService.Restore(save, _ => loaded.CreateComposition());

        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    [Fact]
    public void EachSizeNeedsItsOwnProfile()
    {
        var small = new GeneratedMapRecipe();
        small.WithSize(16, 16).Validate();
        small.WithSize(32, 32).Validate();
        Assert.Equal(small, small.WithSize(12, 12));
        Assert.Throws<InvalidDataException>(() => small.WithSize(20, 33).Validate());
        Assert.Throws<InvalidDataException>(() => small.WithSize(32, 12).Validate());
        Assert.Throws<InvalidDataException>(() => WithProfile(small.WithSize(32, 32), ProceduralStrategicLayoutGenerator.GeographyProfile).Validate());
        Assert.Throws<InvalidDataException>(() => WithProfile(small, ProceduralStrategicLayoutGenerator.LargeGeographyProfile).Validate());
    }

    [Fact]
    public void TrucksReachTheExtractorsOfAGeneratedMap()
    {
        var map = GeneratedMapCompiler.Compile(new() { ScatterDensityPermille = 0 }, Assets, TestContext.Current.CancellationToken);
        Assert.Equal(map.Definition.Resources.Count, map.Definition.StaticNavigationObstacles.Count);
        Assert.Empty(map.Definition.StandingObstacles);
        using var match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            composition: map.CreateComposition()), TestContext.Current.CancellationToken);

        for (int step = 0; step < 24 && Delivered(match) == 0; step++) match.Simulation.RunTicks(250, TestContext.Current.CancellationToken);

        Assert.True(Delivered(match) > 0, "No cargo arrived within 6,000 ticks.");
    }

    [Fact]
    public void ComputerOpponentsKeepRoomForTrucksAtTheirDocks()
    {
        var map = Compile(32, 1, SettlementGenerator.TownProfile);
        using var match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            composition: map.CreateComposition()), TestContext.Current.CancellationToken);
        for (int step = 0; step < 40; step++) match.Simulation.RunTicks(250, TestContext.Current.CancellationToken);

        var entities = match.Simulation.Entities;
        EntityId[] buildings = [.. entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex)];
        Assert.True(buildings.Count(building => entities.GetComponent<CompletedBuilding>(building).BuildingId == BuildingIds.Barracks) >= 2);
        foreach (EntityId dock in buildings)
        {
            if (!entities.TryGetComponent(dock, out BuildingLoadingDock definition)) continue;
            var own = entities.GetComponent<WorldTransform>(dock);
            Vector3 service = own.Position + Vector3.Transform(definition.ServicePosition, own.Rotation);
            Vector3 along = Vector3.Transform(definition.Forward, own.Rotation);
            Vector3 across = new(along.Z, 0, -along.X);
            foreach (EntityId other in buildings)
            {
                if (other == dock) continue;
                var transform = entities.GetComponent<WorldTransform>(other);
                Vector3 relative = transform.Position - service;
                float half = MathF.Min(transform.Scale.X, transform.Scale.Z) * .5f;
                Assert.False(MathF.Abs(Vector3.Dot(relative, along)) < definition.ApproachLength + 18 + half &&
                    MathF.Abs(Vector3.Dot(relative, across)) < 4 + half,
                    $"{entities.GetComponent<CompletedBuilding>(other).BuildingId} stands in front of the dock of {entities.GetComponent<CompletedBuilding>(dock).BuildingId}.");
            }
        }
    }

    [Fact]
    public void AuthoredMapsKeepAllTheirObstacles() =>
        Assert.Equal(CentralDivideBattlefield.Create().StaticNavigationObstacles, CentralDivideBattlefield.Create().StandingObstacles);

    private static double Delivered(MatchRuntime match) => match.CargoTransport.Metrics.DeliveredQuantity;

    internal static GeneratedMapPackage Compile(int side, ulong seed, string? settlement)
    {
        var recipe = new GeneratedMapRecipe { ScatterDensityPermille = 0, SettlementProfileId = settlement }.WithSize(side, side);
        return GeneratedMapCompiler.Compile(recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } },
            Assets, TestContext.Current.CancellationToken);
    }

    private static GeneratedMapRecipe WithProfile(GeneratedMapRecipe recipe, string profile) => recipe with
    { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { GeographyProfileId = profile } } };

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "forgeline-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
