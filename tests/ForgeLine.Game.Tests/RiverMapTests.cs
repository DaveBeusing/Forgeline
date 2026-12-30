using System.Numerics;
using System.Text;
using ForgeLine.Core;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>A river divides a generated map. Its bridges and fords decide how armies and convoys get to the other side.</summary>
public sealed class RiverMapTests
{
    private static readonly string Assets = new('a', 64);
    private static readonly Dictionary<int, Lazy<GeneratedMapPackage>> Maps = new[] { 1, 2 }
        .ToDictionary(rivers => rivers, rivers => new Lazy<GeneratedMapPackage>(() => GeneratedMapCompiler.Compile(Recipe(1, rivers), Assets)));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TheSameRecipeLaysTheSameRivers(int rivers)
    {
        GeneratedMapPackage first = Maps[rivers].Value, second = GeneratedMapCompiler.Compile(Recipe(1, rivers), Assets, Token);
        Assert.Equal(first.GetManifestBytes(), second.GetManifestBytes());
        Assert.Equal(first.CompositionKey, second.CompositionKey);
        Assert.Equal(rivers, first.Definition.Rivers.Count);
        for (int i = 0; i < rivers; i++) Assert.Equal(first.Definition.Rivers[i].Points, second.Definition.Rivers[i].Points);
        Assert.Equal(0, first.Audit.ErrorCount);
    }

    [Fact]
    public void AMapWithoutRiversKeepsItsIdentity()
    {
        GeneratedMapPackage old = GeneratedMapCompiler.Compile(new() { SettlementProfileId = SettlementGenerator.CountrysideProfile }, Assets, Token);
        GeneratedMapPackage dry = GeneratedMapCompiler.Compile(Recipe(new GeneratedMapRecipe().Terrain.Generation.Seed, 0), Assets, Token);
        Assert.Equal(old.GetManifestBytes(), dry.GetManifestBytes());
        Assert.Empty(dry.Definition.Rivers);
        Assert.DoesNotContain("river", Encoding.UTF8.GetString(dry.GetManifestBytes()), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(dry.CompositionKey, Maps[1].Value.CompositionKey);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryRiverHasTwoBridgesAndAFordAndRunsFromBorderToBorder(int rivers)
    {
        BattlefieldDefinition map = Maps[rivers].Value.Definition;
        float height = Maps[rivers].Value.CreateTerrain().WorldBounds.Maximum.Z;
        for (int river = 0; river < rivers; river++)
        {
            string key = $"crossing.river{river}.";
            Assert.Equal(2, map.Crossings.Count(c => c.Key.StartsWith(key, StringComparison.Ordinal) && c.Key.EndsWith("_bridge", StringComparison.Ordinal)));
            Assert.Equal(1, map.Crossings.Count(c => c.Key.StartsWith(key, StringComparison.Ordinal) && c.Key.EndsWith("_ford", StringComparison.Ordinal)));
            Assert.True(map.Rivers[river].Points[0].Z <= 0);
            Assert.True(map.Rivers[river].Points[^1].Z >= height);
        }
        Assert.Equal(3 * rivers, map.Crossings.Count);
        Assert.Equal(map.Crossings.Count, map.Crossings.Select(c => c.DisplayName).Distinct().Count());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void WaterBlocksEveryoneOutsideOfTheCrossings(int rivers)
    {
        GeneratedMapPackage package = Maps[rivers].Value;
        NavigationWorld world = Navigation(package, package.Definition.StandingObstacles);
        NavigationCapabilities[] all = [NavigationCapabilities.For(NavigationMovementClass.Infantry), NavigationCapabilities.For(NavigationMovementClass.Tracked), NavigationCapabilities.For(NavigationMovementClass.Wheeled)];
        float height = package.CreateTerrain().WorldBounds.Maximum.Z;
        foreach (MapRiver river in package.Definition.Rivers)
            for (float z = 8; z < height; z += 16)
            {
                if (package.Definition.Crossings.Any(c => Math.Abs(c.Position.Z - z) < 200)) continue;
                Assert.True(world.Grid.TryWorldToCell(new(river.At(z).X, 0, z), out NavigationCellCoordinate cell));
                Assert.All(all, unit => Assert.False(world.Grid.IsTraversable(cell, unit), $"{river.Key} at {z}"));
            }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryPlaceStaysReachableWithoutOneCrossing(int rivers)
    {
        GeneratedMapPackage package = Maps[rivers].Value;
        Assert.All(package.Audit.Routes.Where(route => !route.State.StartsWith("AllCrossings", StringComparison.Ordinal)),
            route => Assert.NotNull(route.AccessibleDistanceMeters));
        Assert.Equal(package.Definition.Crossings.Count, package.Audit.Routes.Select(route => route.State)
            .Where(state => state.StartsWith("Closed:", StringComparison.Ordinal)).Distinct().Count());
    }

    [Fact]
    public void ADestroyedBridgeSendsConvoysAndTroopsToAnotherCrossing()
    {
        GeneratedMapPackage package = Maps[1].Value;
        using MatchRuntime runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026, composition: package.CreateComposition()), Token);
        BattlefieldRuntime battlefield = runtime.BattlefieldRuntime;
        BattlefieldStartPosition[] starts = [.. package.Definition.Starts];
        LogisticsRouteSearchResult before = Route();
        Assert.True(before.Succeeded);
        BattlefieldCrossingDefinition used = package.Definition.Crossings.Single(c => before.Route!.Segments.Any(s => s.EdgeId == battlefield.RoadEdges[c.LogisticsEdgeKey]));
        float shortest = Way();

        var disable = new DisableStrategicInfrastructureCommand(battlefield.CrossingEntities[used.Key], runtime.Simulation.CurrentTick);
        runtime.Simulation.SubmitCommand(disable, runtime.Simulation.CurrentTick.Next());
        runtime.Simulation.AdvanceOneTick();
        Assert.True(disable.Accepted);

        LogisticsRouteSearchResult after = Route();
        Assert.True(after.Succeeded);
        Assert.DoesNotContain(after.Route!.Segments, s => s.EdgeId == battlefield.RoadEdges[used.LogisticsEdgeKey]);
        Assert.Contains(package.Definition.Crossings, c => c.Key != used.Key && after.Route.Segments.Any(s => s.EdgeId == battlefield.RoadEdges[c.LogisticsEdgeKey]));
        Assert.True(Way() >= shortest);

        LogisticsRouteSearchResult Route() => runtime.Logistics.FindRoute(battlefield.RoadNodes[Nearest(0)], battlefield.RoadNodes[Nearest(1)]);
        string Nearest(int side) => package.Definition.RoadNodes.MinBy(node => Vector3.Distance(node.Position, starts[side].Position)).Key;
        float Way()
        {
            NavigationSearchResult path = new HierarchicalPathfinder(runtime.Services.Navigation.World, maximumFallbackExpandedNodes: runtime.Services.Navigation.World.Grid.CellCount).FindPath(starts[0].Position, starts[1].Position, NavigationCapabilities.For(NavigationMovementClass.Tracked));
            Assert.True(path.Succeeded);
            return path.Path!.Diagnostics.RouteLengthMeters;
        }
    }

    [Fact]
    public void ASavedMatchOnARiverMapGoesOnTheSame()
    {
        string directory = Path.Combine(Path.GetTempPath(), "forgeline-river-" + Guid.NewGuid().ToString("N"));
        try
        {
            Maps[1].Value.Write(directory);
            GeneratedMapPackage loaded = GeneratedMapPackage.Load(directory, Assets, Maps[1].Value.ManifestSha256, Token);
            Assert.Equal(Maps[1].Value.Definition.Rivers[0].Points, loaded.Definition.Rivers[0].Points);
            MatchComposition composition = loaded.CreateComposition();
            Assert.Equal(Maps[1].Value.CreateComposition().Identity, composition.Identity);
            using MatchRuntime runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 7, composition: composition), Token);
            runtime.Simulation.RunTicks(400, Token);
            using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceService.CaptureSave(runtime), _ => composition);
            runtime.Simulation.RunTicks(100, Token);
            restored.Simulation.RunTicks(100, Token);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void OtherNumbersOfRiversAreRefused(int rivers) => Assert.ThrowsAny<ArgumentException>(() => new GeneratedMapRecipe().WithRivers(rivers));

    private static NavigationWorld Navigation(GeneratedMapPackage package, IEnumerable<AxisAlignedBounds> obstacles) =>
        NavigationWorld.Build(package.CreateTerrain(), obstacles, new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f });

    private static GeneratedMapRecipe Recipe(ulong seed, int rivers)
    {
        var recipe = new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.CountrysideProfile }.WithRivers(rivers);
        return recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } };
    }
}
