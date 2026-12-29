using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class TroopTransportTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void EverySquadTakesTheNearestVehicleWithAFreePlaceInAFixedOrder()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId near = Vehicle(town, new(-60, 0, 60)), far = Vehicle(town, new(-60, 0, 90)), foreign = Vehicle(town, new(-58, 0, 50), Red);
        EntityId[] squads = [.. Enumerable.Range(0, 5).Select(i => Squad(town, new(-75 + i * 6, 0, 45)))];
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-30, 0, 60));
        (EntityId, EntityId)[] expected = [(squads[0], near), (squads[1], near), (squads[2], far), (squads[3], far)];
        Assert.Equal(expected, TransportRules.Assign(town.Entities, Blue, [far, tank, .. squads, near, foreign], null));
        Assert.Equal(expected, TransportRules.Assign(town.Entities, Blue, [.. squads.Reverse(), near, far], null));
        // Without a vehicle in the selection the own ones nearby count, and a chosen one takes nobody else's place.
        Assert.Equal(expected, TransportRules.Assign(town.Entities, Blue, squads, null));
        Assert.Equal([(squads[0], far), (squads[1], far)], TransportRules.Assign(town.Entities, Blue, squads, far));
        Assert.Empty(TransportRules.Assign(town.Entities, Blue, squads, foreign));
        Assert.Empty(TransportRules.Assign(town.Entities, Blue, [tank, near], null));

        Assert.False(new MoveShape { Vehicle = near }.IsValid);
        Assert.False(new MoveShape { Transport = TransportOrder.Board, Enter = GarrisonPlace.OfHouse(0) }.IsValid);
        Assert.True(new MoveShape { Transport = TransportOrder.Board, Vehicle = near }.IsValid);
    }

    [Fact]
    public void ASquadInsideTakesPartInNothingAndComesOutUnchanged()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId vehicle = Vehicle(town, new(-60, 0, 60)), squad = Squad(town, new(-60, 0, 35)), enemy = town.Unit(UnitIds.RifleSquad, Red, new(-60, 0, 150));
        town.Entities.SetComponent(vehicle, new FirePolicyState(FirePolicy.HoldFire));
        town.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        town.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        Type[] before = [.. Kinds()];
        double fuel = town.Health(squad);
        Order(town, [squad, vehicle], default, new() { Transport = TransportOrder.Board });
        town.Run(1);
        Assert.True(town.Entities.HasComponent<AwaitsPassengers>(vehicle));
        town.Run(200);
        Assert.Equal((vehicle, 0), (town.Entities.GetComponent<Passenger>(squad).Vehicle, town.Entities.GetComponent<Passenger>(squad).Place));
        Assert.False(town.Entities.HasComponent<AwaitsPassengers>(vehicle));
        town.Run(60);
        Assert.False(town.Entities.GetComponent<TroopCarrier>(vehicle).RampOpen);
        // Nobody can hit it, see it or give it an order.
        Assert.False(town.Match.Services.SpatialIndex.Contains(squad));
        Assert.False(town.Entities.HasComponent<Targetable>(squad) || town.Entities.HasComponent<WeaponState>(squad) || town.Entities.HasComponent<VisualSensorState>(squad));
        Order(town, [squad], new(60, 0, 60), null);
        town.Run(20);
        Assert.True(town.Entities.HasComponent<Passenger>(squad));
        Assert.False(town.Entities.HasComponent<MovementOrder>(squad));

        Order(town, [vehicle], new(20, 0, 70), new() { Transport = TransportOrder.Unload });
        Until(town, 600, () => !town.Entities.HasComponent<Passenger>(squad));
        Assert.InRange(Flat(town.Position(squad) - town.Position(vehicle)), 3, 9);
        Vector3 rear = -Vector3.Transform(Vector3.UnitZ, town.Entities.GetComponent<WorldTransform>(vehicle).Rotation);
        Assert.True(Vector3.Dot(rear, town.Position(squad) - town.Position(vehicle)) > 3);
        Assert.Equal(before, Kinds());
        Assert.Equal((fuel, FirePolicy.HoldFire), (town.Health(squad), town.Entities.GetComponent<FirePolicyState>(squad).Policy));
        Order(town, [squad], new(60, 0, 100), null);
        town.Run(260);
        Assert.InRange(Flat(town.Position(squad) - town.Ground(new(60, 0, 100))), 0, 4);

        IEnumerable<Type> Kinds()
        {
            foreach ((Type type, bool present) in new (Type, bool)[] { (typeof(GroundMovement), Has<GroundMovement>()), (typeof(NavigationAgent), Has<NavigationAgent>()), (typeof(SpatialPresence), Has<SpatialPresence>()),
                (typeof(Targetable), Has<Targetable>()), (typeof(CombatHitbox), Has<CombatHitbox>()), (typeof(VisualSensorState), Has<VisualSensorState>()), (typeof(IntelligenceSignature), Has<IntelligenceSignature>()),
                (typeof(WeaponState), Has<WeaponState>()), (typeof(FirePolicyState), Has<FirePolicyState>()), (typeof(AutoTargetState), Has<AutoTargetState>()), (typeof(Combatant), Has<Combatant>()) }) if (present) yield return type;
        }
        bool Has<T>() where T : unmanaged => town.Entities.HasComponent<T>(squad);
    }

    [Fact]
    public void OneQueueLoadsDrivesAndUnloadsUnderSmoke()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId vehicle = Vehicle(town, new(-60, 0, 60));
        EntityId[] squads = [Squad(town, new(-50, 0, 20)), Squad(town, new(-70, 0, 20))], all = [.. squads, vehicle];
        Order(town, all, default, new() { Transport = TransportOrder.Board });
        town.Run(1);
        Queue(new(-40, 0, 120), null);
        Queue(new(40, 0, 80), new() { Transport = TransportOrder.UnloadUnderSmoke });
        town.Run(20);
        Assert.InRange(Flat(town.Position(vehicle) - town.Ground(new(-60, 0, 60))), 0, 2);
        Until(town, 400, () => squads.All(squad => town.Entities.HasComponent<Passenger>(squad)));
        Until(town, 900, () => squads.All(squad => !town.Entities.HasComponent<Passenger>(squad)));
        Assert.InRange(Flat(town.Position(vehicle) - town.Ground(new(40, 0, 80))), 0, 4);
        Assert.Equal(1, town.Entities.GetComponent<SmokeLauncher>(vehicle).Charges);
        Assert.Equal(SmokeLauncher.CloudsPerCharge, town.Entities.GetComponentCount<SmokeCloud>());
        Assert.True(Flat(town.Position(squads[0]) - town.Position(squads[1])) > 2);
        town.Run(60);
        Assert.False(town.Entities.HasComponent<UnloadOrder>(vehicle) || town.Entities.HasComponent<QueuedUnitOrders>(vehicle));

        void Queue(Vector3 place, MoveShape? shape) => town.Match.Simulation.SubmitCommand(new QueuedOrdersCommand(Blue, all,
            new(QueuedOrderKind.Move, town.Ground(place), default, FormationTemplate.Compact, default, shape), QueuedOrderEdit.Append, false, town.Match.Simulation.CurrentTick,
            town.Match.Intelligence), town.Match.Simulation.CurrentTick.Next());
    }

    [Fact]
    public void ANewOrderEndsBoardingAndAFullOrLostVehicleLeavesTheSquadsWhereTheyAre()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId vehicle = Vehicle(town, new(-60, 0, 60)), other = Vehicle(town, new(60, 0, 60));
        EntityId[] squads = [.. Enumerable.Range(0, 3).Select(i => Squad(town, new(-80 + i * 20, 0, 10)))];
        Order(town, [squads[0], squads[1]], default, new() { Transport = TransportOrder.Board, Vehicle = vehicle });
        Order(town, [squads[2]], default, new() { Transport = TransportOrder.Board, Vehicle = other });
        town.Run(20);
        Assert.Equal(0, TransportRules.FreePlaces(town.Entities, vehicle));
        Order(town, [squads[0]], new(-80, 0, 0), null);
        town.Entities.SetComponent(other, new HealthState(0, 340));
        town.Run(3);
        Assert.False(town.Entities.HasComponent<BoardOrder>(squads[0]) || town.Entities.HasComponent<BoardOrder>(squads[2]));
        Assert.True(town.Entities.HasComponent<BoardOrder>(squads[1]));
        Vector3 stopped = town.Position(squads[2]);
        town.Run(260);
        Assert.InRange(Flat(town.Position(squads[2]) - stopped), 0, 2);
        Assert.InRange(Flat(town.Position(squads[0]) - town.Ground(new(-80, 0, 0))), 0, 3);
        Assert.True(town.Entities.HasComponent<Passenger>(squads[1]));
        // A vehicle that drives off is followed.
        Order(town, [squads[0]], default, new() { Transport = TransportOrder.Board, Vehicle = vehicle });
        town.Run(2);
        Order(town, [vehicle], new(-20, 0, 100), null);
        Until(town, 900, () => town.Entities.HasComponent<Passenger>(squads[0]));
    }

    [Fact]
    public void ALostVehicleLeavesPinnedSquadsWithHeavyLossesAtALegalPlace()
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 567,
            composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)) with { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        EntityRegistry entities = match.Simulation.Entities;
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        NavigationCapabilities foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
        var places = new List<(Vector3 Place, float Heading)>();
        foreach (BattlefieldCrossingDefinition crossing in match.Battlefield.Crossings)
            foreach (float heading in (float[])[0, 1.6f, 3.1f, 4.7f]) places.Add((crossing.Position, heading));
        // Streets, and places right next to houses.
        foreach (SettlementStreet street in match.Battlefield.Settlement.Streets)
        {
            Vector2 middle = (street.Start + street.End) / 2, along = street.End - street.Start;
            places.Add((new(middle.X, 0, middle.Y), MathF.Atan2(along.X, along.Y)));
        }
        for (int i = 0; i < match.Battlefield.Settlement.Obstacles.Count; i += 24)
        {
            AxisAlignedBounds wall = match.Battlefield.Settlement.Obstacles[i];
            places.Add((new(wall.Maximum.X + 4, 0, (wall.Minimum.Z + wall.Maximum.Z) / 2), i));
        }
        int tried = 0;
        foreach ((Vector3 place, float heading) in places)
        {
            Vector3 ground = place;
            if (!match.Terrain.TrySampleHeight(place.X, place.Z, out ground.Y) || !grid.IsOpenGround(ground, NavigationCapabilities.For(NavigationMovementClass.Tracked)) ||
                !grid.TryWorldToCell(ground, out NavigationCellCoordinate cell) || !grid.IsTraversable(cell, NavigationCapabilities.For(NavigationMovementClass.Tracked))) continue;
            EntityId vehicle = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.InfantryFightingVehicle], ground, Blue);
            entities.SetComponent(vehicle, entities.GetComponent<GroundMovementState>(vehicle) with { HeadingRadians = heading });
            entities.SetComponent(vehicle, entities.GetComponent<WorldTransform>(vehicle) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            EntityId[] squads = [.. Enumerable.Range(0, 2).Select(_ => match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], ground, Blue))];
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [.. squads, vehicle], ground, match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Board }), match.Simulation.CurrentTick.Next());
            for (int tick = 0; tick < 500 && !squads.All(entities.HasComponent<Passenger>); tick++) Run(match, 1);
            Assert.All(squads, squad => Assert.True(entities.HasComponent<Passenger>(squad), $"{place} {heading}: {entities.GetComponent<WorldTransform>(vehicle)} {entities.GetComponent<WorldTransform>(squad)} {(entities.TryGetComponent(squad, out BoardOrder b) ? b : "no order")} {entities.HasComponent<MovementOrder>(squad)} {entities.GetComponent<GroundMovementState>(squad)}"));
            entities.SetComponent(vehicle, new HealthState(0, 340));
            Run(match, 3);
            foreach (EntityId squad in squads)
            {
                Assert.False(entities.HasComponent<Passenger>(squad));
                HealthState health = entities.GetComponent<HealthState>(squad);
                Assert.Equal(health.Maximum * (1 - TransportRules.WreckDamage), health.Current, 1);
                Assert.Equal(SuppressionLevel.Pinned, entities.GetComponent<SuppressionState>(squad).Level);
                Vector3 position = entities.GetComponent<WorldTransform>(squad).Position;
                Assert.True(grid.IsOpenGround(position, foot) || Flat(position - ground) < 1, $"{place}: {position}");
                Assert.InRange(Flat(position - ground), 0, 50);
            }
            foreach (EntityId squad in squads) entities.SetComponent(squad, new HealthState(0, 100));
            Run(match, 2);
            tried++;
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"{tried} places of {places.Count}, streets {match.Battlefield.Settlement.Streets.Count}, walls {match.Battlefield.Settlement.Obstacles.Count}");
        Assert.True(tried > 15, $"{tried}");
    }

    [Fact]
    public void EightSquadsDriveAKilometreInFourVehiclesWithoutLosingAnybody()
    {
        int runs = int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_TRANSPORT_RUNS"), out int wanted) ? wanted : 2;
        int first = int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_TRANSPORT_FIRST"), out int begin) ? begin : 0;
        for (int run = first; run < first + runs; run++)
        {
            using MatchRuntime match = Match(1000 + run);
            EntityRegistry entities = match.Simulation.Entities;
            var random = new Random(run);
            Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
            (Vector3 start, Vector3 end) = FindRoute(match, random);
            EntityId Unit(UnitId kind, int index)
            {
                Vector3 place = start + new Vector3(index % 4 * 12 - 18 + random.NextSingle() * 4, 0, kind == UnitIds.RifleSquad ? -25 - index / 4 * 8 : 0);
                match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
                EntityId unit = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Blue);
                Refuel(unit);
                return unit;
            }
            EntityId[] vehicles = [.. Enumerable.Range(0, 4).Select(i => Unit(UnitIds.InfantryFightingVehicle, i))], squads = [.. Enumerable.Range(0, 8).Select(i => Unit(UnitIds.RifleSquad, i))];
            Submit(match, [.. squads, .. vehicles], start, new() { Transport = TransportOrder.Board });
            Wait(400, () => squads.All(entities.HasComponent<Passenger>), "board");
            Submit(match, vehicles, end, new() { Transport = TransportOrder.Unload });
            Wait(6000, () => !squads.Any(entities.HasComponent<Passenger>) && !vehicles.Any(entities.HasComponent<UnloadOrder>), "arrive");
            Assert.All(squads, squad => Assert.InRange(Flat(entities.GetComponent<WorldTransform>(squad).Position - end), 0, 60));
            // Everybody can go on.
            Submit(match, squads, start + (end - start) * .7f, null);
            Vector3[] left = [.. squads.Select(squad => entities.GetComponent<WorldTransform>(squad).Position)];
            Run(match, 160);
            for (int i = 0; i < squads.Length; i++) Assert.True(Flat(entities.GetComponent<WorldTransform>(squads[i]).Position - left[i]) > 5, $"run {run}: squad {i} is stuck");

            // The way around obstacles may be longer than a tank lasts.
            void Refuel(EntityId unit)
            {
                InventoryId fuel = entities.GetComponent<UnitFuelState>(unit).InventoryId;
                match.Inventories.Add(fuel, ResourceIds.Fuel, match.Inventories.GetAddableQuantity(fuel, ResourceIds.Fuel, 1000));
            }

            void Wait(int ticks, Func<bool> done, string what)
            {
                for (int tick = 0; tick < ticks && !done(); tick++)
                {
                    Run(match, 1);
                    if (tick % 1000 == 999) foreach (EntityId vehicle in vehicles) Refuel(vehicle);
                }
                Assert.True(done(), $"run {run}: {what} from {start} to {end}; inside {squads.Count(entities.HasComponent<Passenger>)}, on the way {squads.Count(entities.HasComponent<BoardOrder>)}, " +
                    string.Join('\n', Describe(entities, vehicles)));
            }
        }
    }

    [Fact]
    public void PassengersSurviveSaveAndReplayAtEveryStage()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7567);
        MatchComposition basis = settings.Composition;
        EntityId vehicle = default;
        EntityId[] squads = [];
        MatchComposition composition = basis with { Key = "transport-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 30);
            vehicle = factory.Create(content.Units[UnitIds.InfantryFightingVehicle], place, Blue);
            squads = [.. Enumerable.Range(0, 2).Select(i => factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(i * 6, 0, -22), Blue))];
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        Run(original, 5);
        EntityRegistry entities = original.Simulation.Entities;
        Vector3 at = entities.GetComponent<WorldTransform>(vehicle).Position;
        Assert.True(gateway.SubmitMovement(Blue, [.. squads, vehicle], at, original.Simulation.CurrentTick, FormationTemplate.Compact, new() { Transport = TransportOrder.Board }).Accepted);
        Run(original, 20);
        Check(() => entities.HasComponent<BoardOrder>(squads[0]));
        Run(original, 200);
        Check(() => squads.All(entities.HasComponent<Passenger>));
        Assert.True(gateway.SubmitMovement(Blue, [vehicle], at + new Vector3(0, 0, 25), original.Simulation.CurrentTick, FormationTemplate.Compact, new() { Transport = TransportOrder.UnloadUnderSmoke }).Accepted);
        for (int tick = 0; tick < 400 && squads.All(entities.HasComponent<Passenger>); tick++) Run(original, 1);
        Check(() => squads.Count(entities.HasComponent<Passenger>) == 1);

        void Check(Func<bool> stage)
        {
            Assert.True(stage());
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
            Assert.All((MatchRuntime[])[original, restored, replayed], runtime => Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256()));
        }
    }

    private static MatchRuntime Match(int seed) => MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, (ulong)seed) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);

    // Two open places about a kilometre apart.
    private static (Vector3 Start, Vector3 End) FindRoute(MatchRuntime match, Random random)
    {
        for (int attempt = 0; attempt < 20000; attempt++)
        {
            var start = new Vector3(200 + random.NextSingle() * 2600, 0, 200 + random.NextSingle() * 2600);
            float turn = random.NextSingle() * MathF.Tau;
            Vector3 end = start + new Vector3(MathF.Cos(turn), 0, MathF.Sin(turn)) * 1000;
            if (Open(start) && Open(end)) return (start, end);
        }
        throw new InvalidOperationException("No open places.");

        bool Open(Vector3 place)
        {
            NavigationCapabilities tracked = NavigationCapabilities.For(NavigationMovementClass.Tracked);
            for (int x = -40; x <= 40; x += 10)
                for (int z = -40; z <= 40; z += 10)
                {
                    Vector3 at = place + new Vector3(x, 0, z);
                    if (!match.Terrain.TrySampleHeight(at.X, at.Z, out _) || !match.Services.Navigation.World.Grid.IsOpenGround(at, tracked) ||
                        !match.Services.Navigation.World.Grid.TryWorldToCell(at, out NavigationCellCoordinate cell) || !match.Services.Navigation.World.Grid.IsTraversable(cell, tracked)) return false;
                }
            return true;
        }
    }

    private static EntityId Vehicle(SolidObstacleTests.Town town, Vector3 place, PlayerId? owner = null) => town.Unit(UnitIds.InfantryFightingVehicle, owner ?? Blue, place);
    private static EntityId Squad(SolidObstacleTests.Town town, Vector3 place) => town.Unit(UnitIds.RifleSquad, Blue, place);

    private static void Order(SolidObstacleTests.Town town, EntityId[] units, Vector3 place, MoveShape? shape) => Submit(town.Match, units, town.Ground(place), shape);

    private static void Submit(MatchRuntime match, EntityId[] units, Vector3 place, MoveShape? shape)
    {
        match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, place, match.Simulation.CurrentTick, shape: shape), match.Simulation.CurrentTick.Next());
    }

    private static void Until(SolidObstacleTests.Town town, int ticks, Func<bool> done, params EntityId[] watched)
    {
        for (int tick = 0; tick < ticks && !done(); tick++) town.Run(1);
        Assert.True(done(), string.Join('\n', Describe(town.Entities, watched)));
    }

    private static List<string> Describe(EntityRegistry e, IEnumerable<EntityId> units)
    {
        var lines = new List<string>();
        foreach (EntityId unit in units)
            lines.Add($"{unit} at {e.GetComponent<WorldTransform>(unit).Position}: order {e.HasComponent<MovementOrder>(unit)}, group {e.HasComponent<MovementGroupMember>(unit)}, unload {e.HasComponent<UnloadOrder>(unit)}, waits {e.HasComponent<AwaitsPassengers>(unit)}, " +
                $"queue {e.HasComponent<QueuedUnitOrders>(unit)}, failed {(e.TryGetComponent(unit, out NavigationFailureState f) ? f.ToString() : "no")}, movable {e.HasComponent<GroundMovement>(unit)}, {e.GetComponent<GroundMovementState>(unit)}");
        return lines;    }

    private static void Run(MatchRuntime match, int ticks) => match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
    private static float Flat(Vector3 way) => MathF.Sqrt(way.X * way.X + way.Z * way.Z);
}
