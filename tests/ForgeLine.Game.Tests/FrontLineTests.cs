using System.Numerics;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FrontLineTests
{
    private static readonly PlayerId West = new(1), East = new(2);

    [Fact]
    public void ASideHoldsASectorAfterItWasAloneThereWithSupply()
    {
        var match = new Fixture();
        match.Unit(West, "west.junction");
        match.Seconds(FrontLineRules.ClaimSeconds - 1);
        Assert.False(match.Owner("west.junction").IsSpecified);
        match.Seconds(1);
        Assert.Equal(West, match.Owner("west.junction"));
        Assert.Equal(West, match.Owner("west.base"));
        Assert.Equal(East, match.Owner("east.base"));

        // Nobody can supply troops this far from the own base.
        match.Unit(West, "south.quarry");
        match.Seconds(FrontLineRules.ClaimSeconds + 5);
        Assert.False(match.Owner("south.quarry").IsSpecified);
        Assert.False(match.System.Supplies(West, match.Index("south.quarry")));
        match.Provider(West, "south.quarry");
        match.Seconds(FrontLineRules.ClaimSeconds);
        Assert.Equal(West, match.Owner("south.quarry"));
    }

    [Fact]
    public void AnEnemyInTheSectorStartsTheClaimAgain()
    {
        var match = new Fixture();
        match.Unit(West, "west.junction");
        match.Seconds(FrontLineRules.ClaimSeconds - 1);
        EntityId enemy = match.Unit(East, "west.junction");
        match.Seconds(2);
        match.Entities.DestroyEntity(enemy);
        match.Seconds(FrontLineRules.ClaimSeconds - 1);
        Assert.False(match.Owner("west.junction").IsSpecified);
        match.Seconds(1);
        Assert.Equal(West, match.Owner("west.junction"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASectorWithoutSupplyIsLostInTheDocumentedTime(bool surrounded)
    {
        var match = new Fixture();
        match.Unit(West, "south.quarry");
        EntityId provider = match.Provider(West, "south.quarry");
        match.Seconds(FrontLineRules.ClaimSeconds);
        Assert.Equal(West, match.Owner("south.quarry"));

        if (surrounded)
        {
            // The enemy holds everything around it. The full truck inside does not help for good.
            foreach (string key in new[] { "south.ford", "southwest", "southeast", "east.mine" }) { match.Unit(East, key); match.Provider(East, key); }
            match.Seconds(FrontLineRules.ClaimSeconds);
            Assert.Equal(West, match.Owner("south.quarry"));
        }
        else match.Empty(provider);

        match.Seconds(FrontLineRules.CutOffSeconds - 1);
        Assert.Equal(West, match.Owner("south.quarry"));
        match.Seconds(1);
        Assert.False(match.Owner("south.quarry").IsSpecified);
    }

    [Fact]
    public void SitesCountDoubleAndTheGoalEndsTheMatch()
    {
        var match = new Fixture(FrontLineRules.MinimumPointGoal);
        match.Unit(West, "west.mine");
        match.Provider(West, "west.mine");
        int mine = match.Index("west.mine");
        Assert.Equal(FrontLineRules.SitePoints, match.System.ValueOf(mine));
        match.Seconds(FrontLineRules.ClaimSeconds);
        var before = match.System.Capture();
        match.Seconds(FrontLineRules.PointsEverySeconds);
        var after = match.System.Capture();
        Assert.Equal(FrontLineRules.SectorPoints + FrontLineRules.SitePoints, after.Points[0] - before.Points[0]);
        Assert.Equal(FrontLineRules.SectorPoints, after.Points[1] - before.Points[1]);

        for (int second = 0; second < 600 && !match.State.HasResult; second++) match.Seconds(1);
        Assert.Equal((MatchOutcome.Victory, MatchTerminationReason.PointGoalReached, West, East),
            (match.State.Outcome, match.State.TerminationReason, match.State.Winner, match.State.DefeatedPlayer));
        int final = match.System.Capture().Points[0];
        Assert.InRange(final, FrontLineRules.MinimumPointGoal, FrontLineRules.MinimumPointGoal + 2);
        match.Seconds(60);
        Assert.Equal(final, match.System.Capture().Points[0]);
        Assert.NotEmpty(match.System.History);
        Assert.Equal(final, match.System.History[^1].Points[0]);
    }

    [Theory]
    [InlineData("central-divide.settled.v3")] [InlineData("split-basin.settled.v3")] [InlineData("place.rur-reservoir.v2")]
    public void RareElementsCountDoubleAndOtherFieldsDoNot(string map)
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(map);
        BattlefieldDefinition battlefield = composition.Battlefield;
        var sectors = BattlefieldSectors.Create(battlefield, composition.CreateTerrain(battlefield).WorldBounds);
        FrontLineSystem now = new(EntityId.Invalid, sectors, battlefield, new(), 1500, rareFields: true), before = new(EntityId.Invalid, sectors, battlefield, new(), 1500);
        int[] rare = [.. battlefield.Resources.Where(static item => item.ResourceId == ResourceIds.RareElements).Select(item => sectors.Find(item.Center.X, item.Center.Z)).Distinct()];
        int[] sites = [.. battlefield.Sites.Where(static site => !site.Key.StartsWith("field.", StringComparison.Ordinal)).Select(site => sectors.Find(site.Position.X, site.Position.Z)).Distinct()];
        Assert.NotEmpty(rare);
        for (int sector = 0; sector < sectors.Sectors.Length; sector++)
            Assert.Equal(rare.Contains(sector) || sites.Contains(sector) ? FrontLineRules.SitePoints : FrontLineRules.SectorPoints, now.ValueOf(sector));
        Assert.All(battlefield.Sites, site => Assert.Equal(FrontLineRules.SitePoints, before.ValueOf(sectors.Find(site.Position.X, site.Position.Z))));
        TestContext.Current.SendDiagnosticMessage($"{map}: {Enumerable.Range(0, sectors.Sectors.Length).Count(s => now.ValueOf(s) == 2)} double now, {Enumerable.Range(0, sectors.Sectors.Length).Count(s => before.ValueOf(s) == 2)} before, of {sectors.Sectors.Length}");
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void AMatchKeepsTheRuleItStartedWith(bool rareFields)
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, seed: 831);
        Assert.Throws<InvalidOperationException>(() => (settings.Scenario with { RareFieldPoints = true }).Validate());
        settings = settings with { Scenario = settings.Scenario with { MatchType = SkirmishMatchType.FrontLine, PointGoal = 500, RareFieldPoints = rareFields } };
        Assert.Equal(rareFields, JsonSerializer.Serialize(settings.Scenario).Contains(nameof(MatchScenarioSettings.RareFieldPoints), StringComparison.Ordinal));
        using var original = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        using var restored = MatchPersistenceService.RestoreCancellable(MatchPersistenceService.CaptureSave(original), TestContext.Current.CancellationToken);
        Assert.Equal(original.FrontLine!.Capture().SectorPoints, restored.FrontLine!.Capture().SectorPoints);
        Assert.Equal(rareFields, restored.RuntimeSettings.Scenario.RareFieldPoints);
    }

    [Fact]
    public void ADrawnRaceGoesOnUntilOneSideIsAhead()
    {
        var match = new Fixture(FrontLineRules.MinimumPointGoal);
        match.Seconds(FrontLineRules.ClaimSeconds + 101 * FrontLineRules.PointsEverySeconds);
        Assert.False(match.State.HasResult);
        match.Unit(East, "east.junction");
        match.Seconds(FrontLineRules.ClaimSeconds + FrontLineRules.PointsEverySeconds);
        Assert.Equal(East, match.State.Winner);
    }

    [Fact]
    public void AnnihilationKnowsNothingOfTheFront()
    {
        MatchRuntimeSettings usual = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, seed: 831);
        using var runtime = MatchRuntime.Create(usual, TestContext.Current.CancellationToken);
        Assert.Null(runtime.FrontLine);
        Assert.DoesNotContain(MatchAuthoritativeSnapshot.Capture(runtime).Domains, domain => domain.Name.StartsWith("match.front_line", StringComparison.Ordinal));
        string json = JsonSerializer.Serialize(usual.Scenario);
        Assert.DoesNotContain(nameof(MatchScenarioSettings.MatchType), json, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(MatchScenarioSettings.PointGoal), json, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => (usual.Scenario with { PointGoal = 500 }).Validate());
        Assert.Throws<InvalidOperationException>(() => (usual.Scenario with { MatchType = SkirmishMatchType.FrontLine }).Validate());
    }

    [Fact]
    public void ASavedFrontLineMatchGoesOnWithTheSameSectorsAndPoints()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, seed: 831);
        settings = settings with { Scenario = settings.Scenario with { MatchType = SkirmishMatchType.FrontLine, PointGoal = 500 } };
        using var original = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(80 * FixedTickClock.DefaultTicksPerSecond, TestContext.Current.CancellationToken);
        Assert.True(original.FrontLine!.Capture().Points[0] > 0);
        var save = MatchPersistenceService.CaptureSave(original);
        using var restored = MatchPersistenceService.RestoreCancellable(save, TestContext.Current.CancellationToken);
        FrontLineReadModel expected = original.FrontLine.Capture(), actual = restored.FrontLine!.Capture();
        Assert.Equal(expected.Points, actual.Points);
        Assert.Equal(expected.Owners, actual.Owners);
        Assert.Equal(500, actual.PointGoal);
        original.Simulation.RunTicks(200, TestContext.Current.CancellationToken);
        restored.Simulation.RunTicks(200, TestContext.Current.CancellationToken);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        MatchDebriefSummary report = MatchDebriefCapture.Capture(restored, West);
        MatchDebriefFront moment = Assert.Single(report.Front!);
        Assert.Equal((1, 1), (moment.OwnSectors, moment.EnemySectors));
    }

    private sealed class Fixture
    {
        private readonly SimulationCoordinator _simulation = new();
        private readonly InventoryStore _inventories = new();
        private readonly EntityId _match;

        public Fixture(int goal = FrontLineRules.DefaultPointGoal)
        {
            BattlefieldDefinition battlefield = CentralDivideBattlefield.Create();
            Map = BattlefieldSectors.Create(battlefield, new(Vector3.Zero, new(battlefield.Metadata.WidthMeters, 100, battlefield.Metadata.HeightMeters)));
            _match = MatchObjectiveSystem.CreateMatchStateEntity(Entities);
            MatchLifecycle.MarkReady(Entities, _match, _simulation.CurrentTick);
            MatchLifecycle.Start(Entities, _match, _simulation.CurrentTick);
            foreach ((PlayerId side, string home) in new[] { (West, "west.base"), (East, "east.base") })
                Entities.AddComponent(Provider(side, home), new CommandFacility());
            System = new(_match, Map, battlefield, _inventories, goal);
            _simulation.RegisterSystem(System);
        }

        public BattlefieldSectors Map { get; }
        public FrontLineSystem System { get; }
        public EntityRegistry Entities => _simulation.Entities;
        public MatchState State => Entities.GetComponent<MatchState>(_match);

        public int Index(string key)
        {
            for (int i = 0; i < Map.Sectors.Length; i++) if (Map.Sectors[i].Key == key) return i;
            throw new ArgumentException(key);
        }

        public PlayerId Owner(string key) => System.OwnerOf(Index(key));

        public EntityId Unit(PlayerId owner, string sector)
        {
            Vector2 center = Map.Sectors[Index(sector)].Center;
            EntityId unit = Entities.CreateEntity();
            Entities.AddComponent(unit, WorldTransform.Identity with { Position = new(center.X, 0, center.Y) });
            Entities.AddComponent(unit, new ControllableEntity(owner, ControllableEntityCategory.Unit));
            return unit;
        }

        public EntityId Provider(PlayerId owner, string sector)
        {
            EntityId unit = Unit(owner, sector);
            InventoryId stock = _inventories.CreateInventory(new InventorySpecification(100));
            _inventories.Add(stock, ResourceIds.Fuel, 10);
            Entities.AddComponent(unit, new SupplyProvider(stock, owner, 20));
            return unit;
        }

        public void Empty(EntityId provider) => _inventories.Remove(Entities.GetComponent<SupplyProvider>(provider).InventoryId, ResourceIds.Fuel, 10);

        public void Seconds(int count) => _simulation.RunTicks((ulong)count * FixedTickClock.DefaultTicksPerSecond, TestContext.Current.CancellationToken);
    }
}
