using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Both sides get the same chance on a place that is not symmetrical.</summary>
public sealed class PlaceLayoutTests(ITestOutputHelper output)
{
    private static readonly PlaceSource s_source = PlaceSource.Load(Path.Combine(PlaceInfrastructureTests.Root(), "assets/source/maps/cologne"));
    private static readonly Lazy<PlaceQualification> s_cologne = new(static () => PlaceLayoutFinder.Create(s_source));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, MemberData(nameof(RealPlaceTests.Places), MemberType = typeof(RealPlaceTests))]
    public void BothSidesOfAPlaceHaveEquallyLongWays(string id)
    {
        PlaceSource source = id == s_source.Id ? s_source : PlaceSource.Load(Path.Combine(PlaceInfrastructureTests.Root(), "assets/source/maps", id));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        PlaceQualification place = id == s_source.Id ? s_cologne.Value : PlaceLayoutFinder.Create(source, cancellationToken: Token);
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0} s, {place.Rejected.Count} rejected");
        PlaceLayout layout = place.Layout;
        StrategicMapAuditReport audit = place.Audit;
        output.WriteLine(string.Join(Environment.NewLine, layout.Starts.Select(static start => $"start {start.Player.Value} at {start.Position}")
            .Concat(layout.Deposits.Select(static deposit => $"{deposit.Key} at {deposit.Center}")).Concat(layout.Sites.Select(static site => $"{site.Key} {site.DisplayName} at {site.Position}"))));
        // The description of the place names both starts.
        if (source.Starts.Count > 0) Assert.Equal(source.Starts, layout.Starts.Select(static start => new PlacePoint(start.Position.X, start.Position.Z)));
        Assert.Equal(0, audit.ErrorCount);
        Assert.Equal(PlaceBuildings.NavigationCellMeters, audit.NavigationCellMeters);
        foreach (var opening in audit.Openings.GroupBy(static item => (item.Movement, item.Resource))) Fair($"{opening.Key}", opening.Select(static item => item.AccessibleDistanceMeters));
        foreach (var choice in audit.ExpansionChoices.GroupBy(static item => (item.Movement, item.Resource))) Fair($"{choice.Key} contested", choice.Select(static item => item.AccessibleDistanceMeters));
        foreach (BattlefieldSiteKind kind in Enum.GetValues<BattlefieldSiteKind>())
        {
            string[] sites = [.. layout.Sites.Where(site => site.Kind == kind).Select(static site => site.Key)];
            foreach (var movement in audit.Routes.Where(route => route.State == "Baseline" && sites.Contains(route.Target)).GroupBy(static route => route.Movement))
                Fair($"{movement.Key} {kind}", movement.GroupBy(static route => route.Player).Select(static ways => ways.Min(static route => route.AccessibleDistanceMeters)));
        }
        // A wall at the edge may reach into the next cell.
        Assert.All(layout.Open, area => Assert.DoesNotContain(place.Houses.Obstacles, house =>
            house.Minimum.X < area.Maximum.X - 8 && house.Maximum.X > area.Minimum.X + 8 && house.Minimum.Z < area.Maximum.Z - 8 && house.Maximum.Z > area.Minimum.Z + 8));

        void Fair(string name, IEnumerable<float?> ways)
        {
            float[] both = [.. ways.Select(static way => Assert.NotNull(way))];
            Assert.Equal(2, both.Length);
            output.WriteLine($"{name}: {both[0]:0} m and {both[1]:0} m");
            Assert.True(both.Max() <= both.Min() * PlaceLayoutFinder.LargestDifference, name);
        }
    }

    [Fact]
    public void ADepositThatIsFartherAwayForOneSideIsUnfair()
    {
        PlaceQualification cologne = s_cologne.Value;
        BattlefieldDefinition fair = Map(cologne, cologne.Layout.Deposits);
        Assert.Null(ProceduralStrategicLayoutGenerator.FindUnaccepted(fair, cologne.Audit));
        // One side loses the ore at its base and has to use that of the enemy.
        string key = cologne.Layout.Deposits.First(static deposit => !deposit.Contested && deposit.ResourceId == ResourceIds.FerrousOre).Key;
        BattlefieldDefinition unfair = Map(cologne, [.. cologne.Layout.Deposits.Where(deposit => deposit.Key != key)]);
        StrategicMapAuditReport audit = StrategicMapAudit.Analyze(unfair, cologne.Place.Ground.Terrain, PlaceLayoutFinder.Rules, cancellationToken: Token);
        output.WriteLine($"{ProceduralStrategicLayoutGenerator.FindUnaccepted(unfair, audit)}");
        Assert.NotNull(ProceduralStrategicLayoutGenerator.FindUnaccepted(unfair, audit));
        Assert.Contains(audit.Diagnostics, static item => item.Code == "OpeningDistance");
    }

    [Fact]
    public void StartsInTheDescriptionPassTheSameCheck()
    {
        // The second one lies in the old town, where no deposit has room.
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(static () => PlaceLayoutFinder.Create(s_source, new PlacePins([s_source.Starts[0], new(1700, 2100)], []), cancellationToken: Token));
        Assert.Contains("choose the starts", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryStartHasRoomForAllBuildings()
    {
        using MatchRuntime match = Start(3);
        EntityRegistry entities = match.Simulation.Entities;
        BuildingDefinition[] all = [.. match.Services.BuildingDefinitions.Definitions.Where(static building => building.Id != BuildingIds.CommandCore).OrderByDescending(static building => building.Footprint.Width * building.Footprint.Depth)];
        Assert.True(all.Length >= 20);
        foreach (BattlefieldStartPosition start in s_cologne.Value.Layout.Starts)
        {
            foreach (var technology in all.Select(static building => building.RequiredTechnologyCapability).Where(static capability => capability.IsSpecified).Distinct())
                entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(start.Player, technology, new(1), match.Simulation.CurrentTick));
            foreach (BuildingDefinition building in all)
            {
                BuildingPlacementResult place = Spots(start, building).Select(spot => match.Services.BuildingPlacement.Evaluate(entities, start.Player, building.Id, spot, BuildingOrientation.North, playerGrid: true))
                    .FirstOrDefault(static result => result.IsValid);
                Assert.True(place.IsValid, $"player {start.Player.Value}: {building.Key}");
                // The place stays taken for the buildings after it.
                foreach (BuildingResourceCost cost in building.Costs)
                    match.Inventories.Add(entities.GetComponent<InventoryStorage>(match.GetBase(start.Player).CommandCore).InventoryId, cost.ResourceId, cost.Quantity);
                var command = new BuildCommand(start.Player, building.Id, place.GroundPosition, BuildingOrientation.North, match.GetBase(start.Player).CommandCore, match.Simulation.CurrentTick, playerGrid: true);
                match.Simulation.SubmitCommand(command, match.Simulation.CurrentTick.Next());
                match.Simulation.RunTicks(1, Token);
                Assert.True(match.Services.BuildingCommands.TryGetLastResult(start.Player, out BuildCommandResult result));
                Assert.True(result.Accepted, $"player {start.Player.Value}: {building.Key} {result.RejectionReason} {result.PlacementFailure}");
            }
        }

        static IEnumerable<Vector3> Spots(BattlefieldStartPosition start, BuildingDefinition building)
        {
            if (building.Id == BuildingIds.Extractor)
            {
                yield return ConstructionGrid.Snap(s_cologne.Value.Layout.Deposits.MinBy(deposit => Vector3.Distance(deposit.Center, start.Position)).Center, building, BuildingOrientation.North);
                yield break;
            }
            for (float z = start.BuildArea.Minimum.Z + 16; z < start.BuildArea.Maximum.Z; z += 8)
                for (float x = start.BuildArea.Minimum.X + 16; x < start.BuildArea.Maximum.X; x += 8) yield return ConstructionGrid.Snap(new(x, 0, z), building, BuildingOrientation.North);
        }
    }

    [Fact]
    public void BothOpponentsBuildUpAndSupplyThemselves()
    {
        using MatchRuntime match = Start(100);
        match.Simulation.RunTicks(4000, Token);
        EntityRegistry entities = match.Simulation.Entities;
        foreach (BattlefieldStartPosition start in s_cologne.Value.Layout.Starts)
        {
            int buildings = 0, mines = 0;
            foreach (EntityId entity in entities.Query<CompletedBuilding>())
            {
                CompletedBuilding building = entities.GetComponent<CompletedBuilding>(entity);
                if (building.Owner != start.Player) continue;
                buildings++;
                if (entities.HasComponent<ResourceExtractor>(entity)) mines++;
            }
            output.WriteLine($"player {start.Player.Value}: {buildings} buildings, {mines} mines");
            Assert.True(buildings >= 12);
            Assert.True(mines >= 3);
        }
        // Trucks that see only a few metres of uneven ground ahead crawl and bring 270 in this time.
        output.WriteLine($"{match.CargoTransport.Metrics.DeliveredQuantity} delivered");
        Assert.True(match.CargoTransport.Metrics.DeliveredQuantity >= 500);
    }

    [Fact]
    public void AScoutGetsPastItsSupplyTruckInANarrowStreet()
    {
        using MatchRuntime match = Start(100);
        EntityRegistry entities = match.Simulation.Entities;
        var player = new PlayerId(1);
        UnitDefinitionCatalog units = DirectorateContent.CreateUnitCatalog();
        // Captured from a match: the truck came towards the scout, and both waited there for good.
        EntityId scout = Place(UnitIds.ScoutVehicle, 1360.8f, 244, 0), truck = Place(UnitIds.SupplyTruck, 1372, 276, MathF.PI);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(match.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
        Assert.True(match.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
        Vector3 goal = s_cologne.Value.Layout.Starts.Single(start => start.Player != player).Position;
        match.Simulation.SubmitCommand(new AttackMoveCommand(player, [scout], goal, SimulationTick.Zero, FormationTemplate.Column), new(1));

        while (match.Simulation.CurrentTick.Value < 2400 && Position(scout).Z < 340) match.Simulation.RunTicks(20, Token);
        output.WriteLine($"tick {match.Simulation.CurrentTick.Value}: scout {Position(scout)}, truck {Position(truck)}");
        Assert.True(Position(scout).Z >= 340);

        Vector3 Position(EntityId unit) => entities.GetComponent<WorldTransform>(unit).Position;
        EntityId Place(UnitId unit, float x, float z, float heading)
        {
            Assert.True(match.Terrain.TrySampleHeight(x, z, out float ground));
            EntityId vehicle = match.UnitFactory.Create(units[unit], new(x, ground + 1.2f, z), player);
            WorldTransform transform = entities.GetComponent<WorldTransform>(vehicle);
            entities.SetComponent(vehicle, new WorldTransform(transform.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading), transform.Scale));
            entities.SetComponent(vehicle, GroundMovementState.Stationary(heading));
            return vehicle;
        }
    }

    private static BattlefieldDefinition Map(PlaceQualification place, BattlefieldResourceDepositDefinition[] deposits) =>
        place.Place.CreateMap(new("test.cologne.fair", "Cologne", 4096, 4096, 2), place.Layout.Starts, deposits, place.Layout.Sites, place.Houses);

    private static MatchRuntime Start(ulong seed)
    {
        PlaceQualification cologne = s_cologne.Value;
        string terrain = cologne.Place.Ground.Diagnostics.TerrainSha256;
        var composition = new MatchComposition("test.cologne.fair.v1", Map(cologne, cologne.Layout.Deposits), CentralDivideScenario.CreateContent(), _ => cologne.Place.Ground.Terrain,
            static (entities, inventories, factory, world, start, catalogs, stock) =>
                CentralDivideStartingBaseFactory.Create(entities, inventories, factory, world, start, stock, catalogs.Units, catalogs.Buildings),
            static systems => systems)
        { Identity = new("test.cologne.fair", 1, terrain, 1, ScenarioContentIdentity.DirectorateKey, terrain, ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule) };
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed, composition: composition);
        return MatchRuntime.Create(settings with { Scenario = settings.Scenario with { NavigationCellSizeMeters = PlaceBuildings.NavigationCellMeters } }, Token);
    }
}
