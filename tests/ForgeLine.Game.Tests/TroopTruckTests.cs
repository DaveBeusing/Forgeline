using System.Diagnostics;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class TroopTruckTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();

    [Fact]
    public void ItCostsAsMuchAsACargoTruckAndIsOnlyFastOnRoads()
    {
        UnitDefinition truck = Units[UnitIds.TroopTruck], cargo = Units[UnitIds.CargoTruck];
        Assert.False(truck.HasDirectWeapon);
        Assert.Equal(4, truck.PassengerCapacity);
        Assert.InRange(truck.Costs.Sum(static cost => cost.Quantity) / cargo.Costs.Sum(static cost => cost.Quantity), .85, 1.05);
        Assert.True(truck.Movement.MaximumSpeed < Units[UnitIds.PatrolVehicle].Movement.MaximumSpeed);

        using MatchRuntime match = Match();
        var roads = new RoadMap(match.Battlefield);
        BattlefieldRoadNodeDefinition start = match.Battlefield.RoadNodes.Single(static node => node.Key == "west.junction"), end = match.Battlefield.RoadNodes.Single(static node => node.Key == "north.west");
        Vector3 along = Vector3.Normalize(end.Position - start.Position), aside = new(-along.Z, 0, along.X);
        Assert.True(roads.IsOnRoad(start.Position + along * 100));
        Assert.False(roads.IsOnRoad(start.Position + along * 100 + aside * 30));
        float On(Vector3 from)
        {
            EntityId unit = Unit(match, UnitIds.TroopTruck, from);
            Vector3 to = from + along * 200;
            match.Terrain.TrySampleHeight(to.X, to.Z, out to.Y);
            match.Simulation.Entities.AddComponent(unit, new MovementOrder(Blue, to, default, default, MovementOrderKind.LocalApproach));
            var speeds = new List<float>();
            for (int tick = 0; tick < 240; tick++)
            {
                match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
                speeds.Add(match.Simulation.Entities.GetComponent<GroundMovementState>(unit).Velocity.Length());
            }
            speeds.Sort();
            return speeds[speeds.Count * 2 / 3];
        }
        Assert.InRange(On(start.Position + along * 60), 18, 20.1f);
        Assert.InRange(On(start.Position + along * 60 + aside * -120), 12, 13.1f);
    }

    [Fact]
    public void TheWayUsesTheRoadOnlyWhereItSavesTime()
    {
        using MatchRuntime match = Match();
        var roads = new RoadMap(match.Battlefield);
        bool Open(Vector3 from, Vector3 to) => match.Services.Navigation.World.Grid.IsOpenLine(from, to, vehicle: true);
        Vector3 Node(string key) => match.Battlefield.RoadNodes.Single(node => node.Key == key).Position;
        Vector3 west = Node("west.junction"), east = Node("east.junction");
        IReadOnlyList<Vector3> way = roads.Route(west + new Vector3(-20, 0, 40), east + new Vector3(20, 0, 40), .65f, Open);
        Assert.Contains(way, place => Flat(place - Node("north.west")) < 1);
        Assert.Contains(way, place => Flat(place - Node("north.east")) < 1);
        // The other bridge is used while the first one is broken.
        way = roads.Route(west, east, .65f, Open, new HashSet<string> { "north.bridge" });
        Assert.Contains(way, place => Flat(place - Node("south.west")) < 1);
        // A place close by is reached directly.
        Assert.Empty(roads.Route(west + new Vector3(0, 0, 60), west + new Vector3(80, 0, 90), .65f, Open));
        Assert.DoesNotContain(roads.Route(west, east, 1, Open), place => Flat(place - Node("south.west")) < 1);
    }

    [Fact]
    public void OneOrderLoadsDrivesAndComesBack()
    {
        using MatchRuntime match = Match();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match);
        EntityId[] trucks = [.. Enumerable.Range(0, 2).Select(i => Unit(match, UnitIds.TroopTruck, home + new Vector3(i * 14, 0, 40)))];
        EntityId[] squads = [.. Enumerable.Range(0, 5).Select(i => Unit(match, UnitIds.RifleSquad, home + new Vector3(i * 8 - 10, 0, 20)))];
        Vector3 waited = Position(entities, trucks[0]), goal = home + new Vector3(500, 0, 250);
        Submit(match, squads, goal, new() { Transport = TransportOrder.BringTo });
        Until(match, 600, () => squads.All(entities.HasComponent<Passenger>), "board", squads);
        Until(match, 3000, () => squads.All(squad => !entities.HasComponent<Passenger>(squad) && !entities.HasComponent<RideOrder>(squad) && !entities.HasComponent<MovementOrder>(squad)), "arrive", [.. squads, .. trucks]);
        Assert.All(squads, squad => Assert.InRange(Flat(Position(entities, squad) - goal), 0, 60));
        // While they go back, others can have them.
        Until(match, 200, () => trucks.All(truck => entities.TryGetComponent(truck, out ShuttleOrder order) && order.Stage == ShuttleStage.Returning), "turn back", trucks);
        Assert.All(trucks, truck => Assert.True(ShuttleRules.IsFree(entities, truck)));
        Until(match, 3000, () => !trucks.Any(entities.HasComponent<ShuttleOrder>), "return", trucks);
        Assert.InRange(Flat(Position(entities, trucks[0]) - waited), 0, 12);
    }

    [Fact]
    public void WhoeverLosesTheTruckWalksOn()
    {
        using MatchRuntime match = Match();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match), goal = home + new Vector3(500, 0, 250);
        EntityId truck = Unit(match, UnitIds.TroopTruck, home + new Vector3(0, 0, 40));
        EntityId[] squads = [.. Enumerable.Range(0, 2).Select(i => Unit(match, UnitIds.RifleSquad, home + new Vector3(i * 8, 0, 20)))];
        Submit(match, squads, goal, new() { Transport = TransportOrder.BringTo });
        Until(match, 100, () => squads.All(entities.HasComponent<BoardOrder>), "order", squads);
        Assert.True(entities.DestroyEntity(truck));
        Until(match, 100, () => squads.All(squad => !entities.HasComponent<RideOrder>(squad) && entities.TryGetComponent(squad, out NavigationRouteState route) && Flat(route.OriginalOrder.WorldTarget - goal) < 40), "walk", squads);
    }

    [Fact]
    public void ItStopsBeforeEnemiesItKnowsOf()
    {
        using MatchRuntime match = Match();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match), goal = home + new Vector3(500, 0, 250), enemy = home + new Vector3(420, 0, 210);
        EntityId truck = Unit(match, UnitIds.TroopTruck, home + new Vector3(0, 0, 40)), squad = Unit(match, UnitIds.RifleSquad, home + new Vector3(0, 0, 20));
        Unit(match, UnitIds.MachineGunTeam, enemy, new(2));
        Unit(match, UnitIds.RifleSquad, enemy - new Vector3(60, 0, 30));
        Submit(match, [squad], goal, new() { Transport = TransportOrder.BringTo });
        Until(match, 600, () => entities.HasComponent<Passenger>(squad), "board", [squad, truck]);
        Until(match, 1500, () => !entities.HasComponent<Passenger>(squad), "get out", [squad, truck]);
        Assert.True(entities.IsAlive(truck));
        Assert.True(Flat(Position(entities, truck) - enemy) > 200);
        Until(match, 100, () => entities.HasComponent<MovementOrder>(squad), "walk", [squad, truck]);
        Assert.Equal(ShuttleStage.Returning, entities.GetComponent<ShuttleOrder>(truck).Stage);
    }

    [Fact]
    public void NewSquadsWithALongWayShareTheTruckAtTheirBarracks()
    {
        using MatchRuntime match = Match();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match);
        EntityId truck = Unit(match, UnitIds.TroopTruck, home + new Vector3(0, 0, 40));
        EntityId[] squads = [.. Enumerable.Range(0, 3).Select(i => Unit(match, UnitIds.RifleSquad, home + new Vector3(i * 8, 0, 20)))];
        var rally = new Rally(squads, home + new Vector3(700, 0, 0));
        match.Simulation.SubmitCommand(rally, match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.Equal([true, true, true], rally.Rides);
        // It waits a while for a fourth squad.
        Until(match, 300, () => squads.All(entities.HasComponent<Passenger>), "board", [.. squads, truck]);
        Assert.Equal(ShuttleStage.Loading, entities.GetComponent<ShuttleOrder>(truck).Stage);
        Until(match, ShuttleRules.RallyPatienceTicks, () => entities.GetComponent<ShuttleOrder>(truck).Stage == ShuttleStage.Driving, "set out", [truck]);
        var near = new Rally([Unit(match, UnitIds.RifleSquad, home + new Vector3(30, 0, 20))], home + new Vector3(300, 0, 0));
        Unit(match, UnitIds.TroopTruck, home + new Vector3(30, 0, 40));
        match.Simulation.SubmitCommand(near, match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.Equal([false], near.Rides);
    }

    [Fact]
    public void SavesAndReplaysKeepTheRide()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7567);
        MatchComposition basis = settings.Composition;
        EntityId truck = default;
        EntityId[] squads = [];
        MatchComposition composition = basis with { Key = "shuttle-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 40);
            truck = factory.Create(content.Units[UnitIds.TroopTruck], place, Blue);
            squads = [.. Enumerable.Range(0, 2).Select(i => factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(i * 8, 0, -20), Blue))];
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        original.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        EntityRegistry now = original.Simulation.Entities;
        Vector3 goal = original.Battlefield.RoadNodes.Single(static node => node.Key == "west.junction").Position + new Vector3(0, 0, 60);
        Assert.True(original.Terrain.TrySampleHeight(goal.X, goal.Z, out goal.Y));
        Assert.True(gateway.SubmitMovement(Blue, squads, goal, original.Simulation.CurrentTick, FormationTemplate.Compact, new() { Transport = TransportOrder.BringTo }).Accepted);
        foreach (ShuttleStage stage in Enum.GetValues<ShuttleStage>())
        {
            Until(original, 1500, () => now.TryGetComponent(truck, out ShuttleOrder order) && order.Stage == stage, stage.ToString(), [truck, .. squads]);
            original.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
            Assert.All((MatchRuntime[])[original, restored, replayed], runtime => Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256()));
        }
    }

    // The way over the bridge is 2.7 km long.
    [Fact]
    public void TwentyTrucksBringFortySquadsAcrossTheMapMuchFasterThanTheyWalk()
    {
        int walking = Time(0), driving = Time(20);
        TestContext.Current.TestOutputHelper!.WriteLine($"walking {walking / 20} s, driving {driving / 20} s");
        Assert.InRange(driving, 0, walking * .4);

        static int Time(int trucks)
        {
            using MatchRuntime match = Match();
            EntityRegistry entities = match.Simulation.Entities;
            Vector3 start = new(560, 0, 1580), goal = new(2480, 0, 1580);
            EntityId[] vehicles = [.. Enumerable.Range(0, trucks).Select(i => Unit(match, UnitIds.TroopTruck, start + new Vector3(i % 5 * 14, 0, 30 + i / 5 * 14)))];
            EntityId[] squads = [.. Enumerable.Range(0, 40).Select(i => Unit(match, UnitIds.RifleSquad, start + new Vector3(i % 10 * 7, 0, i / 10 * -7)))];
            var clock = Stopwatch.StartNew();
            Submit(match, squads, goal, new() { Transport = trucks > 0 ? TransportOrder.BringTo : TransportOrder.None });
            // On foot the way is longer than their supplies last. One or two may still look for their places in the end.
            int ticks = Until(match, 20 * 900, () => (match.Simulation.CurrentTick.Value % 500 != 0 || Refill()) && squads.Count(squad => Flat(Position(entities, squad) - goal) < 90) >= 38, "arrive", [.. squads, .. vehicles]);
            TestContext.Current.TestOutputHelper!.WriteLine($"{trucks} trucks: {clock.Elapsed.TotalMilliseconds / ticks} ms per tick");
            return ticks;

            bool Refill()
            {
                foreach (EntityId squad in squads)
                    if (entities.TryGetComponent(squad, out UnitFuelState fuel))
                        match.Inventories.Add(fuel.InventoryId, ResourceIds.Fuel, match.Inventories.GetAddableQuantity(fuel.InventoryId, ResourceIds.Fuel, 1000));
                return true;
            }
        }
    }

    private sealed class Rally(EntityId[] squads, Vector3 goal) : ISimulationCommand
    {
        public bool[] Rides { get; private set; } = [];
        public void Execute(SimulationContext context) => Rides = Array.ConvertAll(squads, squad => ShuttleRules.TryRide(context, Blue, squad, goal));
    }

    private static MatchRuntime Match() => MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 11) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);

    private static Vector3 Home(MatchRuntime match) => Position(match.Simulation.Entities, match.GetBase(Blue).StartingUnits[0]);
    private static Vector3 Position(EntityRegistry entities, EntityId unit) => entities.GetComponent<WorldTransform>(unit).Position;
    private static float Flat(Vector3 way) => new Vector2(way.X, way.Z).Length();

    private static EntityId Unit(MatchRuntime match, UnitId kind, Vector3 place, PlayerId? owner = null)
    {
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, owner ?? Blue);
    }

    private static void Submit(MatchRuntime match, EntityId[] units, Vector3 goal, MoveShape? shape)
    {
        match.Terrain.TrySampleHeight(goal.X, goal.Z, out goal.Y);
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, goal, match.Simulation.CurrentTick, shape: shape), match.Simulation.CurrentTick.Next());
    }

    private static int Until(MatchRuntime match, int ticks, Func<bool> done, string what, EntityId[] shown)
    {
        int tick = 0;
        for (; tick < ticks && !done(); tick++) match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        EntityRegistry e = match.Simulation.Entities;
        Assert.True(done(), what + "\n" + string.Join('\n', shown.Where(e.IsAlive).Select(unit => $"{unit} at {Position(e, unit)} ride {e.HasComponent<RideOrder>(unit)} board {e.HasComponent<BoardOrder>(unit)} in {e.HasComponent<Passenger>(unit)} " +
            $"fail {e.HasComponent<NavigationFailureState>(unit)} {e.GetComponent<GroundMovementState>(unit)} fuel {(e.TryGetComponent(unit, out UnitCombatReadiness r) ? r.Fuel : -1)} unload {e.HasComponent<UnloadOrder>(unit)} move {(e.TryGetComponent(unit, out MovementOrder move) ? move.WorldTarget : null)} {(e.TryGetComponent(unit, out ShuttleOrder shuttle) ? shuttle : null)}")));
        return tick;
    }
}
