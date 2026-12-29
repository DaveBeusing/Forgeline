using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class GarrisonTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly GarrisonPlace House = GarrisonPlace.OfHouse(0);

    [Fact]
    public void HousesHoldOneToSixSquadsAndTowersNone()
    {
        int Capacity(string name) => GarrisonRules.CapacityOf(SettlementCatalog.Models[SettlementCatalog.IndexOf(name)], 1000, out _);
        Assert.Equal((1, 6, 6), (Capacity("house_cottage"), Capacity("apartment_long"), Capacity("apartment_brick")));
        Assert.Equal((0, 0, 0), (Capacity("silo"), Capacity("water_tower"), Capacity("shed_wood")));
        Assert.All(SettlementCatalog.Models, model => Assert.InRange(GarrisonRules.CapacityOf(model, 1000, out int storeys), 0, storeys > 0 ? 6 : 0));
    }

    [Fact]
    public void AGroupFillsTheHouseLeavesItAndMovesOnToAnother()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId[] squads = [.. Enumerable.Range(0, 4).Select(i => town.Unit(UnitIds.RifleSquad, Blue, new(-10 + i * 5, 0, 35)))];
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(20, 0, 40));
        float sight = town.Entities.GetComponent<VisualSensorState>(squads[0]).RangeMeters;
        Enter(town, [.. squads, tank]);
        town.Run(400);
        EntityId[] inside = [.. squads.Where(squad => town.Entities.HasComponent<Garrison>(squad))];
        SolidBox walls = town.Match.Services.Obstacles.Fixed[0];
        Assert.Equal(2, inside.Length);
        Assert.Equal([0, 1], inside.Select(squad => town.Entities.GetComponent<Garrison>(squad).Slot).Order());
        Assert.All(inside, squad => Assert.True(walls.Covers(town.Position(squad).X, town.Position(squad).Z)));
        Assert.All(squads, squad => Assert.False(town.Entities.HasComponent<GarrisonOrder>(squad)));
        Assert.All(squads.Except(inside), squad => Assert.False(walls.Covers(town.Position(squad).X, town.Position(squad).Z)));
        Assert.False(town.Entities.HasComponent<Garrison>(tank));
        EntityId top = inside.First(squad => town.Entities.GetComponent<Garrison>(squad).Slot == 0);
        Assert.Equal(sight * 1.2f, town.Entities.GetComponent<VisualSensorState>(top).RangeMeters, .01f);

        // A stop does not make them leave, a move does.
        town.Match.Simulation.SubmitCommand(new StopCombatCommand(Blue, inside, town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());
        town.Run(40);
        Assert.All(inside, squad => Assert.True(town.Entities.HasComponent<Garrison>(squad)));
        Vector3 away = town.Ground(new(-45, 0, 30));
        Move(town, inside, away);
        town.Run(2);
        Assert.All(inside, squad => Assert.False(walls.Covers(town.Position(squad).X, town.Position(squad).Z)));
        town.Run(400);
        Assert.All(inside, squad => Assert.InRange(Flat(town.Position(squad) - away), 0, 15));
        Assert.Equal(sight, town.Entities.GetComponent<VisualSensorState>(top).RangeMeters, .01f);
        Assert.InRange(town.Position(top).Y - town.Ground(town.Position(top) - town.Ground(default)).Y, 0, 3);
    }

    [Fact]
    public void AQueueEntersAfterTheMoveAndANewOrderOnTheWayWins()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, new(-10, 0, 45)), other = town.Unit(UnitIds.RifleSquad, Blue, new(10, 0, 45));
        void Queue(QueuedOrderEdit edit, Vector3 place, MoveShape? shape) => town.Match.Simulation.SubmitCommand(new QueuedOrdersCommand(Blue, [squad],
            new(QueuedOrderKind.Move, place, default, FormationTemplate.Compact, default, shape), edit, false, town.Match.Simulation.CurrentTick,
            town.Match.Intelligence), town.Match.Simulation.CurrentTick.Next());
        Queue(QueuedOrderEdit.Replace, town.Ground(new(-25, 0, 45)), null);
        town.Run(1);
        Queue(QueuedOrderEdit.Append, town.Ground(default), new MoveShape { Enter = House });
        Enter(town, [other]);
        town.Run(20);
        Assert.True(town.Entities.HasComponent<GarrisonOrder>(other));
        town.Match.Simulation.SubmitCommand(new HoldPositionCommand(Blue, [other], town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());
        town.Run(500);
        Assert.True(town.Entities.HasComponent<Garrison>(squad));
        Assert.False(town.Entities.HasComponent<Garrison>(other));
        Assert.False(town.Entities.HasComponent<GarrisonOrder>(other));
    }

    [Fact]
    public void WallsStopMostOfTheFireButTheBuildingPassesItsDamageOn()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 10);
        EntityId squad = InHouse(town), open = town.Unit(UnitIds.RifleSquad, Blue, new(-80, 0, 60)), enemy = town.Unit(UnitIds.RifleSquad, Red, new(120, 0, 90));
        town.Entities.SetComponent(open, new FirePolicyState(FirePolicy.HoldFire));
        double inside = town.Health(squad), outside = town.Health(open);
        foreach (EntityId unit in (EntityId[])[squad, open])
            town.Match.Services.CombatRuntime.QueueDamage(enemy, unit, default, WeaponIds.Rifle, town.Position(unit), Vector3.UnitX, new DamagePayload(10));
        town.Match.Services.CombatRuntime.QueueDamage(enemy, squad, default, WeaponIds.MobileArtillery, town.Position(squad), -Vector3.UnitY, new DamagePayload(30));
        town.Run(1);
        Assert.Equal((outside - town.Health(open)) * .4, inside - town.Health(squad), 3);

        inside = town.Health(squad);
        town.Match.Services.SettlementBuildings.ApplyDamage(0, 40);
        town.Run(2);
        Assert.Equal(inside - 10, town.Health(squad), 3);
    }

    [Theory]
    [InlineData("house_cottage", 750)]
    [InlineData("apartment_long", 6000)]
    public void ACollapseThrowsTheSurvivorsOutToWhereTheyCanWalkOn(string model, ushort yaw)
    {
        using var town = new SolidObstacleTests.Town(model, yaw, reach: 28);
        EntityId squad = InHouse(town);
        double before = town.Health(squad);
        town.Match.Services.SettlementBuildings.ApplyDamage(0, int.MaxValue);
        town.Match.Services.SettlementBuildings.FlushGeometry();
        town.Run(3);
        Assert.False(town.Entities.HasComponent<Garrison>(squad));
        Assert.InRange(town.Health(squad), 1, before * .5);
        Assert.Equal(SuppressionLevel.Pinned, town.Entities.GetComponent<SuppressionState>(squad).Level);
        NavigationGrid grid = town.Match.Services.Navigation.World.Grid;
        Assert.True(grid.IsOpenGround(town.Position(squad), NavigationCapabilities.For(NavigationMovementClass.Infantry)));
        Vector3 away = town.Ground(new(-60, 0, 45));
        town.Run(200);
        Move(town, [squad], away);
        town.Run(900);
        Assert.InRange(Flat(town.Position(squad) - away), 0, 5);
        // Nobody can enter the rubble.
        Enter(town, [squad]);
        town.Run(3);
        Assert.False(town.Entities.HasComponent<GarrisonOrder>(squad));
    }

    [Fact]
    public void AnIdentifiedSquadInAHouseIsFoughtWithTheGunThatBreaksTheHouse()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId squad = InHouse(town);
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Red, new(5, 0, 70));
        double before = town.Health(squad);
        town.Run(500);
        Assert.True(town.Match.Services.SettlementBuildings.GetCondition(0).Health < town.Match.Services.SettlementBuildings.GetCondition(0).MaximumHealth);
        Assert.True(town.Health(squad) < before);
        Assert.True(town.Entities.IsAlive(tank));
    }

    [Fact]
    public void ATruckInFrontOfTheHouseSuppliesTheSquadInside()
    {
        using var town = new SolidObstacleTests.Town("house_row", 0, reach: 10);
        EntityId squad = InHouse(town), truck = town.Unit(UnitIds.SupplyTruck, Blue, new(0, 0, 14));
        InventoryStore stock = town.Match.Inventories;
        InventoryId own = town.Entities.GetComponent<AmmunitionState>(squad).InventoryId;
        double held = stock.GetQuantity(own, ResourceIds.Ammunition);
        Assert.True(stock.Remove(own, ResourceIds.Ammunition, held).Succeeded);
        Assert.True(stock.Add(town.Entities.GetComponent<InventoryStorage>(truck).InventoryId, ResourceIds.Ammunition, 100).Succeeded);
        town.Run(200);
        Assert.True(stock.GetQuantity(own, ResourceIds.Ammunition) > held * .5);
        Assert.True(town.Entities.HasComponent<Garrison>(squad));
    }

    [Fact]
    public void EnemiesCannotShareAHouse()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 10);
        EntityId squad = InHouse(town), enemy = town.Unit(UnitIds.RifleSquad, Red, new(0, 0, 14));
        foreach (EntityId unit in (EntityId[])[squad, enemy]) town.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        Enter(town, [enemy], Red);
        town.Run(200);
        Assert.False(town.Entities.HasComponent<Garrison>(enemy));
        Assert.True(town.Entities.HasComponent<Garrison>(squad));
    }

    [Fact]
    public void AnOwnBuildingCanBeHeldAndTheMatchReplaysTheSame()
    {
        using var runtime = EngagementPolicyTests.Create();
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity, 8, intelligence: runtime.Intelligence,
            weapons: runtime.Services.Weapons, artilleryWeapons: runtime.Services.ArtilleryWeapons);
        runtime.Simulation.RegisterTickObserver(gateway);
        var home = runtime.GetBase(Blue);
        EntityId squad = home.StartingUnits.First(unit => GarrisonRules.CanEnter(runtime.Simulation.Entities, unit));
        Vector3 place = runtime.Simulation.Entities.GetComponent<WorldTransform>(home.CommandCore).Position;
        Assert.True(gateway.SubmitMovement(Blue, [squad], place, runtime.Simulation.CurrentTick, FormationTemplate.Compact,
            shape: new MoveShape { Enter = GarrisonPlace.OfBuilding(home.CommandCore) }).Accepted);
        runtime.Simulation.RunTicks(600, TestContext.Current.CancellationToken);
        Assert.Equal(home.CommandCore, runtime.Simulation.Entities.GetComponent<Garrison>(squad).Place.Building);

        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        using var restored = MatchPersistenceService.Restore(save);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(runtime));
        string expected = MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
    }

    private static EntityId InHouse(SolidObstacleTests.Town town)
    {
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, new(0, 0, 32));
        Enter(town, [squad]);
        town.Run(500);
        Assert.True(town.Entities.HasComponent<Garrison>(squad), "The squad did not enter.");
        return squad;
    }

    private static void Enter(SolidObstacleTests.Town town, EntityId[] units, PlayerId? owner = null) => town.Match.Simulation.SubmitCommand(
        new MoveEntitiesCommand(owner ?? Blue, units, town.Ground(default), town.Match.Simulation.CurrentTick, shape: new MoveShape { Enter = House }),
        town.Match.Simulation.CurrentTick.Next());

    private static void Move(SolidObstacleTests.Town town, EntityId[] units, Vector3 place) => town.Match.Simulation.SubmitCommand(
        new MoveEntitiesCommand(Blue, units, place, town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());

    private static float Flat(Vector3 way) => new Vector2(way.X, way.Z).Length();
}
