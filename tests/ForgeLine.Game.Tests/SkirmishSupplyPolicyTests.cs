using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SkirmishSupplyPolicyTests
{
    [Theory]
    [InlineData(54.0, 120.0, 0.8, 1.0, true, true, false)]
    [InlineData(110.0, 29.0, 1.0, 0.8, true, true, false)]
    [InlineData(0.0, 120.0, 0.1, 1.0, true, true, true)]
    [InlineData(110.0, 0.0, 1.0, 0.1, true, true, true)]
    [InlineData(54.0, 120.0, 1.0, 1.0, false, true, true)]
    [InlineData(110.0, 29.0, 1.0, 1.0, false, true, true)]
    [InlineData(54.0, 120.0, 1.0, 1.0, true, false, true)]
    [InlineData(110.0, 29.0, 1.0, 1.0, true, false, true)]
    public void CommittedReconnaissanceDoesNotAbandonSupportedScoutForOptionalCargoTopUps(
        double cargoFuel, double cargoAmmo, double scoutFuel, double scoutAmmo, bool committed, bool offensiveCommitted, bool loading)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(2));
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = offensiveCommitted });
        Vector3 forward = entities.GetComponent<WorldTransform>(side.CommandCore).Position - Vector3.UnitX * 600;
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId scout = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], forward, side.Player);
        EntityId escort = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], forward + Vector3.UnitZ * 5, side.Player);
        SupplyTruck truck = entities.GetComponent<SupplyTruck>(escort);
        SetStock(truck.InventoryId, ResourceIds.Fuel, truck.FuelTarget);
        SetStock(truck.InventoryId, ResourceIds.Ammunition, truck.AmmunitionTarget);
        scenario.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        EntityId group = entities.GetComponent<MovementGroupMember>(scout).Group;
        Assert.Equal(group, entities.GetComponent<MovementGroupMember>(escort).Group);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(scout);
        AmmunitionState ammunition = entities.GetComponent<AmmunitionState>(scout);
        SetStock(fuel.InventoryId, ResourceIds.Fuel, fuel.Capacity * scoutFuel);
        SetStock(ammunition.InventoryId, ResourceIds.Ammunition, ammunition.Capacity * scoutAmmo);
        SetStock(truck.InventoryId, ResourceIds.Fuel, cargoFuel);
        SetStock(truck.InventoryId, ResourceIds.Ammunition, cargoAmmo);
        if (!committed)
            scenario.Simulation.SubmitCommand(new StopMovementCommand(side.Player, [escort], scenario.Simulation.CurrentTick),
                scenario.Simulation.CurrentTick.Next());

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        Assert.Equal(loading, entities.HasComponent<SupplyLoadingOrder>(escort));
        if (!loading)
        {
            Assert.Equal(group, entities.GetComponent<MovementGroupMember>(escort).Group);
            Assert.Equal(group, entities.GetComponent<MovementGroupMember>(scout).Group);
            Assert.InRange(scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / fuel.Capacity,
                scenario.RuntimeSettings.Scenario.OpponentConfigurations[side.Player.Value].ResupplyThreshold, 1.0);
        }
        void SetStock(InventoryId inventory, ResourceId resource, double quantity)
        {
            double current = scenario.Inventories.GetQuantity(inventory, resource);
            if (current > quantity) Assert.True(scenario.Inventories.Remove(inventory, resource, current - quantity).Succeeded);
            else if (current < quantity) Assert.True(scenario.Inventories.Add(inventory, resource, quantity - current).Succeeded);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SquadsNearAnUndefendedBaseFinishTheAttackWithoutWaitingForFuel(bool defended)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        var enemy = scenario.GetBase(new PlayerId(2));
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = true });
        Vector3 enemyCore = entities.GetComponent<WorldTransform>(enemy.CommandCore).Position;
        Vector3 forward = enemyCore + new Vector3(-230, 0, 250);
        var catalog = DirectorateContent.CreateUnitCatalog();
        var squads = new List<EntityId>();
        for (int index = 0; index < 4; index++)
        {
            EntityId squad = scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad], forward + Vector3.UnitX * (index * 8), side.Player);
            UnitFuelState fuel = entities.GetComponent<UnitFuelState>(squad);
            Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
                scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * 0.22).Succeeded);
            squads.Add(squad);
        }
        for (int index = 0; defended && index < squads.Count; index++)
            scenario.UnitFactory.Create(catalog[UnitIds.MobileArtillery], forward + new Vector3(60, 0, -60 - index * 12), enemy.Player);

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        Assert.All(squads, squad => Assert.Equal(!defended,
            entities.TryGetComponent(squad, out CombatOrderState order) &&
            order.Kind is CombatOrderKind.Attack or CombatOrderKind.AttackMove));
    }

    [Theory]
    [InlineData(4, 5u, true, false, true)]
    [InlineData(4, 3_600u, true, false, false)]
    [InlineData(1, 5u, true, false, false)]
    // The first attack needs a tank, but after a long wait no full supply truck.
    [InlineData(4, 1u, false, true, true)]
    [InlineData(4, 5u, false, false, false)]
    [InlineData(4, 3_600u, false, true, false)]
    public void AfterALongWaitSquadsAttackWithoutSupplyTruck(int count, uint patience, bool attackedBefore, bool tank, bool attacks)
    {
        MatchScenarioSettings settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        settings = settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>
            {
                [1] = settings.OpponentConfigurations[1] with { OffensivePatienceTicks = patience },
                [2] = settings.OpponentConfigurations[2]
            }
        };
        using var scenario = CentralDivideScenario.Create(settings);
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = attackedBefore });
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        var catalog = DirectorateContent.CreateUnitCatalog();
        for (int index = 0; index < count; index++)
            scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad], home + new Vector3(900, 0, 100 + index * 8), side.Player);
        if (tank) scenario.UnitFactory.Create(catalog[UnitIds.MainBattleTank], home + new Vector3(880, 0, 100), side.Player);

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);
        Assert.Equal(attacks, scenario.GetOpponentState(side.Player).ActiveGoal == SkirmishStrategicGoal.AttackObjective);

        // The attack must go on, although it is not a long wait any more.
        scenario.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        Assert.Equal(attacks, scenario.GetOpponentState(side.Player).ActiveGoal == SkirmishStrategicGoal.AttackObjective);
        Assert.Equal(attacks, scenario.GetOpponentState(side.Player).LastPush);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void AdvancingSquadsKeepTheirOwnSupplyTruck(int trucks, bool escorted)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = true });
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        var catalog = DirectorateContent.CreateUnitCatalog();
        for (int index = 0; index < 3; index++)
            CreateWithFuel(UnitIds.RifleSquad, home + new Vector3(900, 0, 100 + index * 8), 0.4);
        EntityId tank = CreateWithFuel(UnitIds.MainBattleTank, home + new Vector3(800, 0, 100), 0);
        for (int index = 0; index < trucks; index++)
        {
            EntityId unit = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], home + new Vector3(150, 0, 100 + index * 20), side.Player);
            SupplyTruck truck = entities.GetComponent<SupplyTruck>(unit);
            Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Fuel, truck.FuelTarget).Succeeded);
            Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Ammunition, truck.AmmunitionTarget).Succeeded);
        }

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        var escorts = new List<EntityId>();
        foreach (EntityId unit in entities.Query<AssaultSupplyEscort>()) escorts.Add(unit);
        Assert.Equal(escorted ? 1 : 0, escorts.Count);
        if (!escorted) return;
        Assert.True(entities.TryGetComponent(tank, out ResupplyOrder rescue));
        Assert.NotEqual(escorts[0], rescue.Provider);

        scenario.Simulation.RunTicks(1_600, TestContext.Current.CancellationToken);
        Assert.True(Vector3.Distance(entities.GetComponent<WorldTransform>(escorts[0]).Position, home) > 700);

        EntityId CreateWithFuel(UnitId type, Vector3 position, double share)
        {
            EntityId unit = scenario.UnitFactory.Create(catalog[type], position, side.Player);
            UnitFuelState fuel = entities.GetComponent<UnitFuelState>(unit);
            Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
                scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * share).Succeeded);
            // The way back home is too far for the rest, so only a Supply Truck can help.
            entities.SetComponent(unit, new UnitFuelState(fuel.InventoryId, fuel.Capacity, fuel.ConsumptionPerMeter * 4));
            return unit;
        }
    }

    [Theory]
    [InlineData(true, 4, 0.95, false)]
    [InlineData(true, 8, 0.5, false)]
    [InlineData(true, 8, 0.95, true)]
    [InlineData(false, 8, 0.5, true)]
    public void SquadsLeaveHomeTogetherWithFullTanksAfterTheOpeningAttack(
        bool opened, int squadCount, double fuelShare, bool leaving)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        var catalog = DirectorateContent.CreateUnitCatalog();
        var squads = new List<EntityId>();
        for (int index = 0; index < squadCount; index++)
        {
            EntityId squad = scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad],
                home + new Vector3(200, 0, 100 + index * 8), side.Player);
            UnitFuelState fuel = entities.GetComponent<UnitFuelState>(squad);
            Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
                scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel)).Succeeded);
            Assert.True(scenario.Inventories.Add(fuel.InventoryId, ResourceIds.Fuel, fuel.Capacity * fuelShare).Succeeded);
            squads.Add(squad);
        }
        EntityId provider = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], home + new Vector3(150, 0, 60), side.Player);
        SupplyTruck truck = entities.GetComponent<SupplyTruck>(provider);
        Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Fuel, truck.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Ammunition, truck.AmmunitionTarget).Succeeded);
        foreach (EntityId controller in entities.Query<SkirmishOpponentState>())
            entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                { DeepOffensiveCommitted = opened });

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        Assert.All(squads, squad => Assert.Equal(leaving,
            entities.TryGetComponent(squad, out CombatOrderState order) && order.Kind == CombatOrderKind.AttackMove));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArtilleryShellsAScoutedEnemyCoreWithoutSight(bool scouted)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        EntityId core = scenario.GetBase(new PlayerId(2)).CommandCore;
        Vector3 target = entities.GetComponent<WorldTransform>(core).Position;
        double health = entities.GetComponent<HealthState>(core).Current;
        EntityId gun = scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.MobileArtillery],
            target + new Vector3(-600, 0, 0), side.Player);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(gun);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel)).Succeeded);
        if (scouted)
            scenario.Intelligence.Observe(new FactionId(1), core, entities.GetComponent<IntelligenceSignature>(core),
                target, IntelligenceState.Identified, scenario.Simulation.CurrentTick);

        for (int tick = 0; tick < 1_200 && entities.GetComponent<HealthState>(core).Current == health; tick++)
            scenario.Simulation.AdvanceOneTick();

        Assert.Equal(scouted, entities.GetComponent<HealthState>(core).Current < health);
    }

    [Theory]
    [InlineData(3, 1, true)]
    [InlineData(5, 1, true)]
    [InlineData(5, 0, false)]
    [InlineData(20, 1, false)]
    public void ParkedSquadMakesWayForAVehicleItHoldsUp(float distance, int attempts, bool moves)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + new Vector3(200, 0, 100);
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId squad = scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad], position + Vector3.UnitX * distance, side.Player);
        EntityId truck = scenario.UnitFactory.Create(catalog[UnitIds.CargoTruck], position, side.Player);
        scenario.Simulation.SubmitCommand(new HoldPositionCommand(side.Player, [squad], scenario.Simulation.CurrentTick),
            scenario.Simulation.CurrentTick.Next());
        scenario.Simulation.RunTicks(300, TestContext.Current.CancellationToken);
        Vector3 parked = entities.GetComponent<WorldTransform>(squad).Position;

        Vector3 anchor = entities.GetComponent<WorldTransform>(truck).Position;
        entities.AddComponent(truck, new StalledUnit(anchor, SimulationTick.Zero, attempts));
        for (int tick = 0; tick < 300; tick++) scenario.Simulation.AdvanceOneTick();

        float moved = Vector3.Distance(parked, entities.GetComponent<WorldTransform>(squad).Position);
        Assert.True(moves ? moved > 8 : moved < 1, $"moved={moved}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASpareScoutAlsoMakesWay(bool keepsAnOrderToItsOwnPlace)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + new Vector3(200, 0, 100);
        var catalog = DirectorateContent.CreateUnitCatalog();
        // The first scout goes to look for the enemy. Nobody has a task for the second one.
        scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], position + new Vector3(0, 0, 60), side.Player);
        EntityId spare = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], position + Vector3.UnitX * 6, side.Player);
        EntityId truck = scenario.UnitFactory.Create(catalog[UnitIds.CargoTruck], position, side.Player);
        scenario.Simulation.RunTicks(300, TestContext.Current.CancellationToken);
        Assert.False(entities.HasComponent<CombatOrderState>(spare));
        Vector3 parked = entities.GetComponent<WorldTransform>(spare).Position;
        // This is how a scout waits for its supply truck.
        if (keepsAnOrderToItsOwnPlace)
            entities.AddComponent(spare, new MovementOrder(side.Player, parked, SimulationTick.Zero, scenario.Simulation.CurrentTick));

        entities.AddComponent(truck, new StalledUnit(entities.GetComponent<WorldTransform>(truck).Position, SimulationTick.Zero, 1));
        for (int tick = 0; tick < 300; tick++) scenario.Simulation.AdvanceOneTick();

        float moved = Vector3.Distance(parked, entities.GetComponent<WorldTransform>(spare).Position);
        Assert.True(moved > 8, $"moved={moved}");
    }

    [Theory]
    [InlineData(VehicleDockStatus.Exiting, true)]
    [InlineData(VehicleDockStatus.Servicing, false)]
    public void ParkedSquadMakesWayForATruckThatCannotLeaveItsBay(VehicleDockStatus status, bool moves)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + new Vector3(200, 0, 100);
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId squad = scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad], position + Vector3.UnitX * 5, side.Player);
        EntityId truck = scenario.UnitFactory.Create(catalog[UnitIds.CargoTruck], position, side.Player);
        scenario.Simulation.SubmitCommand(new HoldPositionCommand(side.Player, [squad], scenario.Simulation.CurrentTick),
            scenario.Simulation.CurrentTick.Next());
        scenario.Simulation.RunTicks(300, TestContext.Current.CancellationToken);
        Vector3 parked = entities.GetComponent<WorldTransform>(squad).Position;

        WorldTransform bay = entities.GetComponent<WorldTransform>(truck);
        var visit = new VehicleDockVisit(side.CommandCore, 1, status, default, default);
        for (int tick = 0; tick < 1_300; tick++)
        {
            // The truck stays in its bay, waiting for room to turn.
            entities.SetComponent(truck, bay);
            if (entities.HasComponent<VehicleDockVisit>(truck)) entities.SetComponent(truck, visit);
            else entities.AddComponent(truck, visit);
            entities.SetComponent(truck, entities.GetComponent<GroundMovementState>(truck) with { Status = GroundMovementStatus.TacticallyPaused });
            entities.SetComponent(truck, entities.GetComponent<CargoTransportRuntimeState>(truck) with { StateChangedAtTick = SimulationTick.Zero });
            scenario.Simulation.AdvanceOneTick();
        }

        float moved = Vector3.Distance(parked, entities.GetComponent<WorldTransform>(squad).Position);
        Assert.True(moves ? moved > 8 : moved < 1, $"moved={moved}");
    }

    [Theory]
    [InlineData(700, 1.0, false)]
    [InlineData(700, 0.8, false)]
    [InlineData(700, 1.0, true)]
    public void AnUnescortedScoutSpotsForArtilleryOnItsWay(float distance, double fill, bool otherStranded)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 target = entities.GetComponent<WorldTransform>(scenario.GetBase(new PlayerId(2)).CommandCore).Position;
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId scout = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], target + new Vector3(-distance, 0, 0), side.Player);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(scout);
        scenario.Inventories.Add(fuel.InventoryId, ResourceIds.Fuel,
            fuel.Capacity * fill - scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel));
        if (otherStranded)
        {
            EntityId stranded = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], target + new Vector3(-900, 0, -200), side.Player);
            UnitFuelState empty = entities.GetComponent<UnitFuelState>(stranded);
            Assert.True(scenario.Inventories.Remove(empty.InventoryId, ResourceIds.Fuel,
                scenario.Inventories.GetQuantity(empty.InventoryId, ResourceIds.Fuel)).Succeeded);
            Vector3 lookout = scenario.Battlefield.Starts.Single(start => start.Player != side.Player).Position - Vector3.UnitX * 220;
            scenario.Simulation.SubmitCommand(new MoveEntitiesCommand(side.Player, [stranded], lookout,
                scenario.Simulation.CurrentTick), scenario.Simulation.CurrentTick.Next());
            scenario.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
            Assert.Equal(GroundMovementStatus.OutOfFuel, entities.GetComponent<GroundMovementState>(stranded).Status);
        }

        scenario.UnitFactory.Create(catalog[UnitIds.MobileArtillery], target + new Vector3(-660, 0, 60), side.Player);

        bool scouted = false;
        for (int tick = 0; tick < 2_400 && !scouted; tick++)
        {
            scenario.Simulation.AdvanceOneTick();
            scouted = scenario.Intelligence.Capture(new FactionId(1)).Contacts.Any(contact =>
                contact.IsIdentified && CentralDivideStartingBaseFactory.IsCommandCoreIdentity(contact.IdentityKey));
        }

        Assert.True(scouted);
    }

    [Theory]
    [InlineData(640)]
    [InlineData(120)]
    public void RefuelledArtilleryDrivesOnWhileSquadsStillFormUp(float distance)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = true });
        var catalog = DirectorateContent.CreateUnitCatalog();
        for (int index = 0; index < 4; index++)
            scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad], home + new Vector3(80, 0, index * 8), side.Player);
        EntityId gun = scenario.UnitFactory.Create(catalog[UnitIds.MobileArtillery], home + new Vector3(distance, 0, 110), side.Player);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(gun);
        scenario.Inventories.Add(fuel.InventoryId, ResourceIds.Fuel,
            fuel.Capacity - scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel));
        Vector3 start = entities.GetComponent<WorldTransform>(gun).Position;

        for (int tick = 0; tick < 900; tick++) scenario.Simulation.AdvanceOneTick();

        Vector3 reached = entities.GetComponent<WorldTransform>(gun).Position;
        Assert.True(Vector3.Distance(start, reached) > 150, $"{start} -> {reached}");
    }

    [Fact]
    public void AdvancingArtilleryKeepsItsOwnSupplyTruck()
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = true });
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId gun = scenario.UnitFactory.Create(catalog[UnitIds.MobileArtillery], home + new Vector3(700, 0, 110), side.Player);
        for (int index = 0; index < 2; index++)
        {
            EntityId truck = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], home + new Vector3(560, 0, 90 + index * 20), side.Player);
            InventoryId cargo = entities.GetComponent<SupplyTruck>(truck).InventoryId;
            SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
            Assert.True(scenario.Inventories.Add(cargo, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
            Assert.True(scenario.Inventories.Add(cargo, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
        }

        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(gun);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * 0.28).Succeeded);

        bool escorted = false;
        double highest = 0.0;
        for (int tick = 0; tick < 1_800 && highest < fuel.Capacity * 0.8; tick++)
        {
            scenario.Simulation.AdvanceOneTick();
            foreach (EntityId truck in entities.Query<AssaultSupplyEscort>())
                escorted |= entities.GetComponent<AssaultSupplyEscort>(truck).Charge == gun;
            highest = Math.Max(highest, scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel));
        }

        Assert.True(escorted);
        Assert.True(highest >= fuel.Capacity * 0.8, $"fuel={highest}");
    }

    [Theory]
    [InlineData(600)]
    [InlineData(800)]
    public void ArtilleryReachesItsFiringPositionAndShellsTheEnemyCore(float distance)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == side.Player)
                entities.SetComponent(controller, entities.GetComponent<SkirmishOpponentState>(controller) with
                    { DeepOffensiveCommitted = true });
        EntityId core = scenario.GetBase(new PlayerId(2)).CommandCore;
        Vector3 target = entities.GetComponent<WorldTransform>(core).Position;
        double health = entities.GetComponent<HealthState>(core).Current;
        var catalog = DirectorateContent.CreateUnitCatalog();
        for (int index = 0; index < 4; index++)
            scenario.UnitFactory.Create(catalog[UnitIds.RifleSquad], target + new Vector3(-72, 0, index * 6), side.Player);
        EntityId gun = scenario.UnitFactory.Create(catalog[UnitIds.MobileArtillery], target + new Vector3(-distance, 0, 110), side.Player);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(gun);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * 0.35).Succeeded);

        for (int tick = 0; tick < 2_400 && entities.GetComponent<HealthState>(core).Current == health; tick++)
            scenario.Simulation.AdvanceOneTick();

        Assert.True(entities.GetComponent<HealthState>(core).Current < health,
            $"gun={entities.GetComponent<WorldTransform>(gun).Position}");
    }

    [Fact]
    public void AttackingVanguardDoesNotFormUpWithDistantReinforcements()
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId[] vanguard = CreatePair(home + new Vector3(900, 0, 100));
        EntityId[] rear = CreatePair(home + new Vector3(500, 0, 100));
        EntityId provider = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], home + new Vector3(150, 0, 160), side.Player);
        SupplyTruck truck = entities.GetComponent<SupplyTruck>(provider);
        Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Fuel, truck.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Ammunition, truck.AmmunitionTarget).Succeeded);

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        EntityId front = entities.GetComponent<MovementGroupMember>(vanguard[0]).Group;
        Assert.Equal(front, entities.GetComponent<MovementGroupMember>(vanguard[1]).Group);
        Assert.NotEqual(front, entities.GetComponent<MovementGroupMember>(rear[0]).Group);

        EntityId[] CreatePair(Vector3 position) =>
        [
            scenario.UnitFactory.Create(catalog[UnitIds.MainBattleTank], position, side.Player),
            scenario.UnitFactory.Create(catalog[UnitIds.MainBattleTank], position + Vector3.UnitZ * 20, side.Player)
        ];
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public void ActiveCombatRescueCountsAsForwardSupportWithoutBorrowingLogisticsOrReconRescues(
        int recipientKind, bool supplyReady)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 forward = entities.GetComponent<WorldTransform>(side.CommandCore).Position + Vector3.UnitX * 900;
        var catalog = DirectorateContent.CreateUnitCatalog();
        for (int index = 0; index < 3; index++)
            scenario.UnitFactory.Create(catalog[UnitIds.MainBattleTank], forward + Vector3.UnitZ * (20 + index * 20), side.Player);
        UnitId recipientType = recipientKind switch {
            0 => UnitIds.MainBattleTank, 1 => UnitIds.CargoTruck, _ => UnitIds.ScoutVehicle
        };
        EntityId recipient = scenario.UnitFactory.Create(catalog[recipientType], forward, side.Player);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(recipient);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * 0.01).Succeeded);
        EntityId provider = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], forward + Vector3.UnitX * 300, side.Player);
        SupplyTruck truck = entities.GetComponent<SupplyTruck>(provider);
        Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Fuel, truck.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(truck.InventoryId, ResourceIds.Ammunition, truck.AmmunitionTarget).Succeeded);
        var command = new ResupplyCommand(side.Player, [recipient], scenario.Simulation.CurrentTick);
        scenario.Simulation.SubmitCommand(command, scenario.Simulation.CurrentTick.Next());

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        Assert.Equal(1, command.AcceptedTargetCount);
        Assert.Equal(recipient, entities.GetComponent<SupplyRescueAssignment>(provider).Recipient);
        Assert.Equal(provider, entities.GetComponent<ResupplyOrder>(recipient).Provider);
        Assert.Equal(supplyReady, scenario.Opponents.DebugSnapshot.Single(item => item.Player == side.Player)
            .OffensiveAdmission.ForwardSupplyReady);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WaitingReconnaissanceRecoversDepartureFuelWithoutChangingAnAdvancingScout(bool advancing)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings);
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(2));
        Vector3 forward = entities.GetComponent<WorldTransform>(side.CommandCore).Position - Vector3.UnitX * 900;
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId scout = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], forward, side.Player);
        scenario.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        forward = entities.GetComponent<WorldTransform>(scout).Position;
        var policy = new AutomaticResupplyPolicy(
            settings.OpponentConfigurations[side.Player.Value].ResupplyThreshold,
            settings.OpponentConfigurations[side.Player.Value].ResupplyThreshold, enabled: true);
        if (entities.HasComponent<AutomaticResupplyPolicy>(scout)) entities.SetComponent(scout, policy);
        else entities.AddComponent(scout, policy);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(scout);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * 0.30).Succeeded);
        scenario.Simulation.SubmitCommand(new AttackMoveCommand(side.Player, [scout],
            advancing ? forward - Vector3.UnitX * 300 : forward, scenario.Simulation.CurrentTick,
            FormationTemplate.Column, pursuitLeashMeters: 90), scenario.Simulation.CurrentTick.Next());

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        double remaining = scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / fuel.Capacity;
        if (advancing)
            Assert.InRange(remaining, settings.OpponentConfigurations[side.Player.Value].ResupplyThreshold, 0.30);
        else
        {
            Vector3 waiting = entities.GetComponent<WorldTransform>(scout).Position;
            EntityId escort = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], waiting + Vector3.UnitZ * 300, side.Player);
            SupplyTruck supply = entities.GetComponent<SupplyTruck>(escort);
            Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
            Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
            scenario.Simulation.RunTicks(2UL * settings.OpponentConfigurations[side.Player.Value].ReactionCadenceTicks,
                TestContext.Current.CancellationToken);
            Assert.True(entities.TryGetComponent(scout, out ResupplyOrder requested),
                "Waiting reconnaissance did not request its available physical provider.");
            Assert.Equal(escort, requested.Provider);
            // A 300m trip already needs over 23s at the truck's authored top
            // speed, before terrain, turns, final approach and transfers.
            // Measured physical arrival occurs after the old 60-second limit.
            scenario.Simulation.RunTicks(2400, TestContext.Current.CancellationToken);
            remaining = scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / fuel.Capacity;
            Assert.True(remaining > settings.OpponentConfigurations[side.Player.Value].OffensiveFuelThreshold,
                $"Waiting reconnaissance remained stranded at fuel {remaining:F4}; " +
                $"policy={entities.GetComponent<AutomaticResupplyPolicy>(scout)}; " +
                $"order={(entities.TryGetComponent(scout, out CombatOrderState diagnosticOrder) ? diagnosticOrder : default)}; " +
                $"readiness={entities.GetComponent<UnitCombatReadiness>(scout)}; " +
                $"provider={entities.GetComponent<WorldTransform>(escort).Position}; " +
                $"resupply={entities.HasComponent<ResupplyOrder>(scout)}.");
        }
    }

    [Fact]
    public void ReconnaissanceWaitsForReplacementAfterItsPhysicalEscortIsLost()
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(2));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        Vector3 forward = home - Vector3.UnitX * 900;
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId scout = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], forward, side.Player);
        EntityId escort = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], forward + Vector3.UnitZ * 10, side.Player);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(escort);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
        scenario.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Assert.Equal(entities.GetComponent<MovementGroupMember>(scout).Group,
            entities.GetComponent<MovementGroupMember>(escort).Group);
        Assert.True(entities.DestroyEntity(escort));
        Vector3 waiting = entities.GetComponent<WorldTransform>(scout).Position;

        scenario.Simulation.RunTicks(100, TestContext.Current.CancellationToken);

        Vector3 position = entities.GetComponent<WorldTransform>(scout).Position;
        Assert.InRange(Vector2.Distance(new Vector2(waiting.X, waiting.Z), new Vector2(position.X, position.Z)), 0, 4);
        Assert.True(entities.GetComponent<UnitCombatReadiness>(scout).Fuel > 0.5);
        Assert.False(entities.HasComponent<ResupplyOrder>(scout));
    }

    [Theory]
    [InlineData(2, 1, true, true)]
    [InlineData(1, 2, true, true)]
    [InlineData(2, 0, true, true)]
    [InlineData(0, 3, true, false)]
    [InlineData(2, 1, false, false)]
    public void VanguardArrivalKeepsRouteProgressBeforeRecoveryAndRearReinforcements(
        int tanks, int infantry, bool attackOrdered, bool committed)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings);
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(2));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        float center = scenario.Battlefield.Metadata.WidthMeters * 0.5f;
        Vector3 waypoint = scenario.Battlefield.Sites.Where(site =>
            (site.Kind is BattlefieldSiteKind.ForwardOperatingBase or BattlefieldSiteKind.Expansion or BattlefieldSiteKind.MiningOutpost) &&
            site.Position.X <= center).OrderBy(site => Vector2.DistanceSquared(new Vector2(home.X, home.Z),
                new Vector2(site.Position.X, site.Position.Z))).ThenByDescending(site => site.Position.X)
            .ThenBy(site => site.Key, StringComparer.Ordinal).Skip(1).First().Position;
        var catalog = DirectorateContent.CreateUnitCatalog();
        var arrived = new List<EntityId>();
        for (int index = 0; index < tanks + infantry; index++)
        {
            EntityId unit = scenario.UnitFactory.Create(catalog[index < tanks ? UnitIds.MainBattleTank : UnitIds.RifleSquad],
                waypoint + Vector3.UnitZ * (index * 12), side.Player);
            UnitFuelState fuel = entities.GetComponent<UnitFuelState>(unit);
            Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
                scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - fuel.Capacity * 0.20).Succeeded);
            arrived.Add(unit);
        }
        scenario.UnitFactory.Create(catalog[UnitIds.MainBattleTank], home + Vector3.UnitZ * 40, side.Player);
        if (attackOrdered)
            scenario.Simulation.SubmitCommand(new AttackMoveCommand(side.Player, arrived.ToArray(), waypoint,
                SimulationTick.Zero, FormationTemplate.Column), SimulationTick.Zero.Next());

        scenario.Simulation.RunTicks(2, TestContext.Current.CancellationToken);

        Assert.Equal(committed, scenario.GetOpponentState(side.Player).DeepOffensiveCommitted);
        Assert.False(scenario.Opponents.DebugSnapshot.Single(item => item.Player == side.Player).OffensiveAdmission.IsReady);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(32)]
    public void ReconnaissanceAssignmentSurvivesLowerIndexScoutReplacement(int ticks)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(2));
        Vector3 home = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        Vector3 forward = home - Vector3.UnitX * 900;
        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId retired = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], home + Vector3.UnitZ * 30, side.Player);
        EntityId scout = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], forward, side.Player);
        Assert.True(entities.DestroyEntity(retired));
        EntityId replacement = scenario.UnitFactory.Create(catalog[UnitIds.ScoutVehicle], home + Vector3.UnitZ * 30, side.Player);
        Assert.Equal(retired.Index, replacement.Index);
        Assert.NotEqual(retired.Generation, replacement.Generation);
        Assert.True(replacement.Index < scout.Index);
        EntityId escort = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck], forward + Vector3.UnitZ * 10, side.Player);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(escort);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
        scenario.Simulation.SubmitCommand(new AttackMoveCommand(side.Player, [scout], forward,
            SimulationTick.Zero, FormationTemplate.Column, pursuitLeashMeters: 90.0f), SimulationTick.Zero.Next());

        scenario.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);

        CombatOrderState mission = entities.GetComponent<CombatOrderState>(scout);
        Assert.Equal(CombatOrderKind.AttackMove, mission.Kind);
        Assert.True(mission.Destination.X < forward.X - 100.0f);
        Assert.Equal(entities.GetComponent<MovementGroupMember>(scout).Group,
            entities.GetComponent<MovementGroupMember>(escort).Group);
        Assert.False(entities.TryGetComponent(replacement, out CombatOrderState replacementOrder) &&
            replacementOrder.Kind == CombatOrderKind.AttackMove);
    }

    [Theory]
    [InlineData(0.0, 40.0, 600.0, true)]
    [InlineData(0.0, 40.0, 70.0, true)]
    [InlineData(0.0, 40.0, 54.0, false)]
    [InlineData(0.0, 29.0, 600.0, false)]
    [InlineData(80.0, 0.0, 600.0, true)]
    [InlineData(54.0, 0.0, 600.0, false)]
    public void SupplySourceCoverageIgnoresTopUpsOfAlreadyDispatchableResources(double fuel, double ammunition, double stock, bool nearby)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + Vector3.UnitX * 200;
        InventoryId inventory = scenario.Inventories.CreateInventory(new InventorySpecification(4_000));
        Assert.True(scenario.Inventories.Add(inventory, fuel == 0.0 ? ResourceIds.Fuel : ResourceIds.Ammunition, stock).Succeeded);
        EntityId depot = entities.CreateEntity();
        entities.AddComponent(depot, new WorldTransform(position, Quaternion.Identity, Vector3.One));
        entities.AddComponent(depot, new CompletedBuilding(BuildingIds.SupplyDepot, side.Player, SimulationTick.Zero));
        entities.AddComponent(depot, new ControllableEntity(side.Player, ControllableEntityCategory.Building));
        entities.AddComponent(depot, new InventoryStorage(inventory));
        entities.AddComponent(depot, new SupplyDepot(inventory, side.Player));
        entities.AddComponent(depot, Assert.IsType<BuildingLoadingDock>(DirectorateContent.CreateBuildingCatalog()[BuildingIds.SupplyDepot].LoadingDock));
        EntityId truck = scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck],
            position + Vector3.UnitZ * 30, side.Player);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, fuel).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, ammunition).Succeeded);

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        Assert.Equal(nearby ? depot : side.CommandCore, entities.GetComponent<SupplyLoadingOrder>(truck).Source);
        Assert.Equal(fuel, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel));
        Assert.Equal(ammunition, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Ammunition));
    }

    [Theory]
    [InlineData(0.0, 30.0)]
    [InlineData(29.0, 1.0)]
    [InlineData(30.0, 0.0)]
    public void CoreLoadingSourceRequestsPhysicalAmmunitionForWaitingSupplyTrucks(double cargo, double minimum)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Assert.True(scenario.Inventories.Remove(side.StartingInventory, ResourceIds.Ammunition,
            scenario.Inventories.GetAvailableQuantity(side.StartingInventory, ResourceIds.Ammunition)).Succeeded);
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + Vector3.UnitX * 200;
        EntityId truck = scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck], position, side.Player);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, cargo).Succeeded);
        entities.AddComponent(truck, new SupplyLoadingOrder(side.CommandCore, SimulationTick.Zero,
            VehicleDockBlockReason.SourceEmpty, 1_000));

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);

        LogisticsStockPolicy policy = FindStockPolicy(entities, side.CommandCore, ResourceIds.Ammunition);
        Assert.Equal(minimum, policy.DesiredMinimum);
        Assert.Equal(minimum > 0 ? LogisticsStockPriority.Critical : LogisticsStockPriority.High, policy.Priority);
        Assert.Equal(0.0, scenario.Inventories.GetQuantity(side.StartingInventory, ResourceIds.Ammunition));
        Assert.Equal(cargo, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Ammunition));
    }

    [Theory]
    [InlineData(100, 80, false, true)]
    [InlineData(55, 30, false, true)]
    [InlineData(0, 0, false, false)]
    [InlineData(54, 80, false, false)]
    [InlineData(100, 29, false, false)]
    [InlineData(100, 80, true, true)]
    [InlineData(54, 80, true, false)]
    public void ExhaustedLoadCompletesWithDispatchableCargoBeforeSeekingAnotherSource(
        double fuel, double ammunition, bool stockedAlternative, bool completed)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + Vector3.UnitX * 200;
        var inventory = scenario.Inventories.CreateInventory(new InventorySpecification(4_000));
        EntityId depot = entities.CreateEntity();
        entities.AddComponent(depot, new WorldTransform(position, Quaternion.Identity, Vector3.One));
        entities.AddComponent(depot, new CompletedBuilding(BuildingIds.SupplyDepot, side.Player, SimulationTick.Zero));
        entities.AddComponent(depot, new ControllableEntity(side.Player, ControllableEntityCategory.Building));
        entities.AddComponent(depot, new InventoryStorage(inventory));
        entities.AddComponent(depot, new SupplyDepot(inventory, side.Player));
        entities.AddComponent(depot, Assert.IsType<BuildingLoadingDock>(DirectorateContent.CreateBuildingCatalog()[BuildingIds.SupplyDepot].LoadingDock));
        if (!stockedAlternative)
            Assert.True(scenario.Inventories.Remove(side.StartingInventory, ResourceIds.Ammunition,
                scenario.Inventories.GetAvailableQuantity(side.StartingInventory, ResourceIds.Ammunition)).Succeeded);
        EntityId truck = scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck],
            position + Vector3.UnitZ * 30, side.Player);
        var supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, fuel).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, ammunition).Succeeded);
        entities.AddComponent(truck, new SupplyLoadingOrder(depot, SimulationTick.Zero,
            VehicleDockBlockReason.SourceEmpty, 1_000));
        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);
        Assert.Equal(!completed, entities.HasComponent<SupplyLoadingOrder>(truck));
        Assert.Equal(fuel, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel));
        Assert.Equal(ammunition, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Ammunition));
        if (stockedAlternative && !completed)
            Assert.Equal(side.CommandCore, entities.GetComponent<SupplyLoadingOrder>(truck).Source);
        if (completed)
        {
            Assert.False(entities.HasComponent<VehicleDockVisit>(truck));
            Assert.False(entities.HasComponent<VehicleQueueEntry>(truck));
        }
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public void StrategicCadenceReconsidersAnEmptySourceEvenWhenSupplyRetriesFallBetweenDecisions(
        bool sourceEmpty, bool retryDue, bool coreStocked)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        var position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + Vector3.UnitX * 200;
        var inventory = scenario.Inventories.CreateInventory(new InventorySpecification(4_000));
        EntityId depot = entities.CreateEntity();
        entities.AddComponent(depot, new WorldTransform(position, Quaternion.Identity, Vector3.One));
        entities.AddComponent(depot, new CompletedBuilding(BuildingIds.SupplyDepot, side.Player, SimulationTick.Zero));
        entities.AddComponent(depot, new ControllableEntity(side.Player, ControllableEntityCategory.Building));
        entities.AddComponent(depot, new InventoryStorage(inventory));
        entities.AddComponent(depot, new SupplyDepot(inventory, side.Player));
        entities.AddComponent(depot, Assert.IsType<BuildingLoadingDock>(DirectorateContent.CreateBuildingCatalog()[BuildingIds.SupplyDepot].LoadingDock));
        if (!coreStocked)
            foreach (var resource in new[] { ResourceIds.Fuel, ResourceIds.Ammunition })
                Assert.True(scenario.Inventories.Remove(side.StartingInventory, resource,
                    scenario.Inventories.GetAvailableQuantity(side.StartingInventory, resource)).Succeeded);
        EntityId truck = scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck],
            position + Vector3.UnitZ * 30, side.Player);
        var supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, sourceEmpty && coreStocked ? 54 : 100).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, 80).Succeeded);
        var original = new SupplyLoadingOrder(depot, SimulationTick.Zero,
            sourceEmpty ? VehicleDockBlockReason.SourceEmpty : VehicleDockBlockReason.TargetFull,
            sourceEmpty ? (retryDue ? 0UL : 2UL) : 1_000UL);
        entities.AddComponent(truck, original);
        scenario.Simulation.RunTicks(52, TestContext.Current.CancellationToken);
        if (sourceEmpty && !coreStocked)
        {
            Assert.False(entities.HasComponent<SupplyLoadingOrder>(truck));
            Assert.False(entities.HasComponent<VehicleDockVisit>(truck));
            Assert.False(entities.HasComponent<VehicleQueueEntry>(truck));
        }
        else
        {
            var current = entities.GetComponent<SupplyLoadingOrder>(truck);
            Assert.Equal(sourceEmpty && coreStocked ? side.CommandCore : depot, current.Source);
            if (current.Source == side.CommandCore) Assert.Equal(VehicleDockBlockReason.None, current.WaitReason);
        }
        Assert.Equal(sourceEmpty && coreStocked ? 54 : 100, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel));
        Assert.Equal(80, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Ammunition));
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public void SupplyLoadingPrefersAStockedSourceBeforeDistanceAndRetainsPartialFallback(
        bool depotHasAmmunition, bool coreHasAmmunition, bool truckHasAmmunition, bool useCore)
    {
        using MatchRuntime scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(1));
        var position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + Vector3.UnitX * 200;
        if (!coreHasAmmunition)
            Assert.True(scenario.Inventories.Remove(side.StartingInventory, ResourceIds.Ammunition,
                scenario.Inventories.GetAvailableQuantity(side.StartingInventory, ResourceIds.Ammunition)).Succeeded);
        var inventory = scenario.Inventories.CreateInventory(new InventorySpecification(4_000));
        EntityId depot = entities.CreateEntity();
        entities.AddComponent(depot, new WorldTransform(position, Quaternion.Identity, Vector3.One));
        entities.AddComponent(depot, new CompletedBuilding(BuildingIds.SupplyDepot, side.Player, SimulationTick.Zero));
        entities.AddComponent(depot, new ControllableEntity(side.Player, ControllableEntityCategory.Building));
        entities.AddComponent(depot, new InventoryStorage(inventory));
        entities.AddComponent(depot, new SupplyDepot(inventory, side.Player));
        entities.AddComponent(depot, Assert.IsType<BuildingLoadingDock>(DirectorateContent.CreateBuildingCatalog()[BuildingIds.SupplyDepot].LoadingDock));
        var definition = DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck];
        Assert.True(scenario.Inventories.Add(inventory, ResourceIds.Fuel, definition.SupplyFuelTarget).Succeeded);
        if (depotHasAmmunition)
            Assert.True(scenario.Inventories.Add(inventory, ResourceIds.Ammunition, definition.SupplyAmmunitionTarget).Succeeded);
        EntityId truck = scenario.UnitFactory.Create(definition, position + Vector3.UnitZ * 30, side.Player);
        if (truckHasAmmunition)
            Assert.True(scenario.Inventories.Add(entities.GetComponent<SupplyTruck>(truck).InventoryId,
                ResourceIds.Ammunition, definition.SupplyAmmunitionTarget).Succeeded);
        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);
        Assert.Equal(useCore ? side.CommandCore : depot, entities.GetComponent<SupplyLoadingOrder>(truck).Source);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpansionFundingKeepsPartialHubCostsAheadOfOptionalExtractors(bool enoughHubs)
    {
        using var scenario = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation), seed: 2026);
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new PlayerId(2));
        // This policy test supplies a stable power reserve. The end-to-end
        // strategic-loop tests retain the unmodified economy/bootstrap path.
        entities.AddComponent(side.CommandCore, new PowerGenerator(100.0));
        SkirmishScenarioHarness.EnsureCargoForPolicyFixture(scenario, side.Player, 3);
        bool funded = scenario.RunUntil(current => SkirmishScenarioHarness.HasExpansionFundingPrerequisites(current, side.Player),
            36_000, TestContext.Current.CancellationToken);
        var queueDiagnostics = new List<string>();
        if (!funded)
            foreach (var truck in entities.Query<VehicleDockVisit, WorldTransform>())
            {
                Vector3 position = entities.GetComponent<WorldTransform>(truck).Position;
                var neighbors = new List<string>();
                foreach (var other in entities.Query<SpatialPresence, WorldTransform>())
                {
                    var otherTransform = entities.GetComponent<WorldTransform>(other);
                    if (other == truck || Vector3.DistanceSquared(otherTransform.Position, position) >= 70 * 70) continue;
                    var bounds = entities.GetComponent<SpatialPresence>(other).CreateEntry(other, otherTransform).Bounds;
                    neighbors.Add($"{other}@{otherTransform.Position}: {bounds.Minimum}..{bounds.Maximum}");
                }
                queueDiagnostics.Add($"{truck}: {position}; {entities.GetComponent<VehicleDockVisit>(truck)}; " +
                    (entities.TryGetComponent(truck, out VehicleQueueEntry entry) ? entry.ToString() : "unregistered") +
                    $"; motion={entities.GetComponent<GroundMovementState>(truck)}; " +
                    (entities.TryGetComponent(truck, out MovementOrder movement) ? movement.ToString() : "no movement") +
                    "; neighbors=" + string.Join(" | ", neighbors));
            }
        Assert.True(funded, string.Join("\n", queueDiagnostics));
        SkirmishScenarioHarness.EnsureExpansionForceForPolicyFixture(scenario, side.Player);
        void SetAvailable(ResourceId resource, double quantity)
        {
            double current = scenario.Inventories.GetAvailableQuantity(side.StartingInventory, resource);
            if (current < quantity) Assert.True(scenario.Inventories.Add(side.StartingInventory, resource, quantity - current).Succeeded);
            else if (current > quantity) Assert.True(scenario.Inventories.Remove(side.StartingInventory, resource, current - quantity).Succeeded);
        }
        List<ConstructionSite> Sites()
        {
            var result = new List<ConstructionSite>();
            foreach (var entity in entities.Query<ConstructionSite>())
            {
                var site = entities.GetComponent<ConstructionSite>(entity);
                // Trenches cost nothing, so they take nothing from the hub.
                if (site.Owner == side.Player && !entities.HasComponent<Fortification>(entity)) result.Add(site);
            }
            return result;
        }
        var costs = scenario.Services.BuildingDefinitions[BuildingIds.LogisticsHub].Costs;
        if (enoughHubs)
        {
            // They stand close to the base, as on a small place where no site is far away.
            AddBuilding(scenario, side.Player, BuildingIds.LogisticsHub, out _);
            AddBuilding(scenario, side.Player, BuildingIds.LogisticsHub, out _);
            foreach (var cost in costs) SetAvailable(cost.ResourceId, cost.Quantity);
            scenario.Simulation.RunTicks(24, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(Sites(), site => site.BuildingId == BuildingIds.LogisticsHub);
            return;
        }

        double oreRequired = costs.Single(cost => cost.ResourceId == ResourceIds.FerrousOre).Quantity;
        double partial = scenario.Services.BuildingDefinitions[BuildingIds.Extractor].Costs.Single(cost => cost.ResourceId == ResourceIds.FerrousOre).Quantity;
        Assert.True(partial < oreRequired);
        foreach (var cost in costs) SetAvailable(cost.ResourceId, cost.ResourceId == ResourceIds.FerrousOre ? partial : cost.Quantity);
        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);
        Assert.Empty(Sites());
        Assert.Equal(LogisticsStockPriority.Critical, FindStockPolicy(entities, side.CommandCore, ResourceIds.FerrousOre).Priority);
        Assert.Equal(LogisticsStockPriority.High, FindStockPolicy(entities, side.CommandCore, ResourceIds.Silicates).Priority);
        Assert.Equal(LogisticsStockPriority.High, FindStockPolicy(entities, side.CommandCore, ResourceIds.Volatiles).Priority);
        Assert.InRange(scenario.Inventories.GetAvailableQuantity(side.StartingInventory, ResourceIds.FerrousOre), partial, oreRequired - 1);
        SetAvailable(ResourceIds.FerrousOre, oreRequired);
        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);
        Assert.Contains(Sites(), site => site.BuildingId == BuildingIds.LogisticsHub && site.SourceInventory == side.StartingInventory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PowerRecoveryKeepsPartialTruckloadsInsteadOfBuildingMoreUnpoweredExtractors(bool alreadyUnderpowered)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.OpponentConfigurations)
            {
                [1] = settings.OpponentConfigurations[1] with { ReactionCadenceTicks = 1 }
            }
        });
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new ForgeLine.Game.PlayerId(1));
        var catalog = scenario.Services.BuildingDefinitions;
        double partial = catalog[BuildingIds.Extractor].Costs.Single(cost => cost.ResourceId == ResourceIds.FerrousOre).Quantity;
        double required = catalog[BuildingIds.PowerPlant].Costs.Single(cost => cost.ResourceId == ResourceIds.FerrousOre).Quantity;
        Assert.True(partial < required);
        Assert.True(scenario.Inventories.Remove(side.StartingInventory, ResourceIds.FerrousOre,
            scenario.Inventories.GetQuantity(side.StartingInventory, ResourceIds.FerrousOre)).Succeeded);
        Assert.True(scenario.Inventories.Add(side.StartingInventory, ResourceIds.FerrousOre, partial).Succeeded);
        var membership = entities.GetComponent<PowerNetworkMembership>(side.CommandCore);
        var competingStock = scenario.Inventories.CreateInventory(new InventorySpecification(1_000));
        var store = entities.CreateEntity();
        entities.AddComponent(store, entities.GetComponent<WorldTransform>(side.CommandCore) with
            { Position = entities.GetComponent<WorldTransform>(side.CommandCore).Position + new Vector3(0, 0, 100) });
        entities.AddComponent(store, new CompletedBuilding(BuildingIds.StorageDepot, side.Player, SimulationTick.Zero));
        entities.AddComponent(store, new InventoryStorage(competingStock));
        entities.AddComponent(store, new StorageDepot(competingStock, side.Faction));
        var policy = entities.CreateEntity();
        entities.AddComponent(policy, new LogisticsStockPolicy(store, ResourceIds.FerrousOre, required, required, required * 2,
            LogisticsStockPriority.Critical));
        foreach (var id in new[] { BuildingIds.PowerPlant, BuildingIds.Radar })
        {
            var entity = entities.CreateEntity();
            entities.AddComponent(entity, entities.GetComponent<WorldTransform>(side.CommandCore));
            entities.AddComponent(entity, new CompletedBuilding(id, side.Player, SimulationTick.Zero));
            entities.AddComponent(entity, membership);
            if (id == BuildingIds.PowerPlant) entities.AddComponent(entity, new PowerGenerator(catalog[id].PowerGeneration));
            else entities.AddComponent(entity, new PowerConsumer(alreadyUnderpowered ? 100_000 :
                catalog[BuildingIds.PowerPlant].PowerGeneration - catalog[BuildingIds.CommandCore].PowerDemand - 9,
                PowerPriority.Industrial));
        }
        scenario.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
        if (!alreadyUnderpowered)
        {
            var economy = scenario.Opponents.DebugSnapshot.Single(item => item.Player == side.Player).Economy;
            Assert.Equal(9, economy.PowerGeneration - economy.PowerDemand);
            Assert.Equal(0, economy.OfflineConsumers);
        }
        Assert.Equal(partial, scenario.Inventories.GetQuantity(side.StartingInventory, ResourceIds.FerrousOre));
        var sites = new List<ConstructionSite>();
        foreach (EntityId entity in entities.Query<ConstructionSite>())
            if (entities.GetComponent<ConstructionSite>(entity).Owner == side.Player)
                sites.Add(entities.GetComponent<ConstructionSite>(entity));
        Assert.Empty(sites);
        Assert.True(scenario.Inventories.Add(side.StartingInventory, ResourceIds.FerrousOre, required - partial).Succeeded);
        scenario.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        foreach (EntityId entity in entities.Query<ConstructionSite>())
            if (entities.GetComponent<ConstructionSite>(entity).Owner == side.Player)
                sites.Add(entities.GetComponent<ConstructionSite>(entity));
        Assert.Contains(sites, site => site.BuildingId == BuildingIds.PowerPlant);
        Assert.Equal(0, scenario.Inventories.GetAvailableQuantity(side.StartingInventory, ResourceIds.FerrousOre));
        Assert.Equal(required, scenario.Inventories.GetReservedQuantity(side.StartingInventory, ResourceIds.FerrousOre));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(100, false)]
    public void AnEmptyAmmunitionPlantComesBeforeTheTanks(double stored, bool plantFirst)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.OpponentConfigurations)
            {
                [1] = settings.OpponentConfigurations[1] with { ReactionCadenceTicks = 1 }
            }
        });
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new ForgeLine.Game.PlayerId(1));
        Assert.True(scenario.Inventories.Remove(side.StartingInventory, ResourceIds.Ammunition,
            scenario.Inventories.GetAvailableQuantity(side.StartingInventory, ResourceIds.Ammunition) - stored).Succeeded);
        Vector3 position = entities.GetComponent<WorldTransform>(side.CommandCore).Position;
        scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck], position + Vector3.UnitX * 200, side.Player);
        for (int truck = 0; truck < 4; truck++)
            scenario.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck], position + new Vector3(220, 0, truck * 20), side.Player);

        EntityId plant = AddPlant(scenario, side.Player, BuildingIds.AmmunitionPlant, ProductionCapability.AmmunitionProcessing);
        EntityId factory = AddBuilding(scenario, side.Player, BuildingIds.VehicleFactory, out InventoryId factoryInput);
        entities.AddComponent(factory, new UnitProductionFacility(factoryInput, UnitProductionCapability.Vehicle, side.Player, Vector3.UnitZ * 32, SimulationTick.Zero));
        scenario.Simulation.SubmitCommand(new QueueUnitProductionCommand(side.Player, factory, UnitIds.MainBattleTank, SimulationTick.Zero, ProductionPriority.High),
            SimulationTick.Zero.Next());
        scenario.Simulation.RunTicks(4, TestContext.Current.CancellationToken);

        Assert.Equal(ProductionStatus.NoInput, entities.GetComponent<ProductionFacility>(plant).Status);
        Assert.Equal(LogisticsStockPriority.Critical, FindStockPolicy(entities, plant, ResourceIds.Steel).Priority);
        Assert.Equal(plantFirst ? LogisticsStockPriority.High : LogisticsStockPriority.Critical, FindStockPolicy(entities, factory, ResourceIds.Steel).Priority);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SatisfiedUnitCostDoesNotKeepOptionalStockBufferCritical(bool queuedSuccessor)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.OpponentConfigurations)
            {
                [1] = settings.OpponentConfigurations[1] with { ReactionCadenceTicks = 1, MaximumQueuedUnitsPerFacility = 1 }
            }
        });
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new ForgeLine.Game.PlayerId(1));
        var input = scenario.Inventories.CreateInventory(new InventorySpecification(4_000));
        var tank = DirectorateContent.CreateUnitCatalog()[UnitIds.MainBattleTank];
        foreach (UnitResourceCost cost in tank.Costs)
            if (cost.ResourceId != ResourceIds.Steel)
                Assert.True(scenario.Inventories.Add(input, cost.ResourceId, cost.Quantity).Succeeded);
        EntityId factory = entities.CreateEntity();
        entities.AddComponent(factory, entities.GetComponent<WorldTransform>(side.CommandCore));
        entities.AddComponent(factory, new CompletedBuilding(BuildingIds.VehicleFactory, side.Player, SimulationTick.Zero));
        entities.AddComponent(factory, new ControllableEntity(side.Player, ControllableEntityCategory.Building));
        entities.AddComponent(factory, new InventoryStorage(input));
        entities.AddComponent(factory, new UnitProductionFacility(input, UnitProductionCapability.Vehicle,
            side.Player, Vector3.UnitZ * 32, SimulationTick.Zero));
        entities.AddComponent(factory, new PowerNetworkMembership(new PowerNetworkId(10_001)));
        entities.AddComponent(factory, new PowerGenerator(10));
        entities.AddComponent(factory, new PowerConsumer(1, PowerPriority.Industrial));
        var queue = new QueueUnitProductionCommand(side.Player, factory, UnitIds.MainBattleTank, SimulationTick.Zero, ProductionPriority.High);
        scenario.Simulation.SubmitCommand(queue, SimulationTick.Zero.Next());
        QueueUnitProductionCommand? next = null;
        if (queuedSuccessor)
        {
            next = new QueueUnitProductionCommand(side.Player, factory, UnitIds.ScoutVehicle, SimulationTick.Zero, ProductionPriority.Normal);
            scenario.Simulation.SubmitCommand(next, SimulationTick.Zero.Next());
        }
        scenario.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.True(queue.Accepted);
        if (next is not null) Assert.True(next.Accepted);
        Assert.Equal(UnitProductionStatus.NoInput, entities.GetComponent<UnitProductionFacility>(factory).Status);
        Assert.Equal(UnitIds.MainBattleTank, entities.GetComponent<UnitProductionFacility>(factory).ActiveUnit);
        LogisticsStockPolicy ammunition = FindStockPolicy(entities, factory, ResourceIds.Ammunition);
        Assert.Equal(queuedSuccessor ? LogisticsStockPriority.Critical : LogisticsStockPriority.High, ammunition.Priority);
        Assert.Equal(queuedSuccessor ? 60 : 50, ammunition.DesiredMinimum);
        Assert.Equal(120, ammunition.DesiredTarget);
        Assert.Equal(240, ammunition.DesiredMaximum);
        Assert.Equal(LogisticsStockPriority.Critical, FindStockPolicy(entities, factory, ResourceIds.Steel).Priority);
        Assert.Equal(20, scenario.Inventories.GetQuantity(input, ResourceIds.Ammunition));
    }
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void UnaffordableForwardRetreatWaitsForPhysicalMobileResupply(bool reconnaissance, bool partialRecovery, bool deepOffensive)
    {
        using MatchRuntime scenario = CentralDivideScenario.Create(
            CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var owner = scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player;
        Vector3 home = entities.GetComponent<WorldTransform>(scenario.GetBase(owner).CommandCore).Position;
        foreach (EntityId controller in entities.Query<SkirmishOpponentController, SkirmishOpponentState>())
        {
            if (entities.GetComponent<SkirmishOpponentController>(controller).Player == owner)
            {
                var state = entities.GetComponent<SkirmishOpponentState>(controller);
                entities.SetComponent(controller, state with { DeepOffensiveCommitted = deepOffensive });
            }
        }

        var catalog = DirectorateContent.CreateUnitCatalog();
        EntityId unit = scenario.UnitFactory.Create(
            catalog[reconnaissance ? UnitIds.ScoutVehicle : UnitIds.MainBattleTank],
            home + new Vector3(700.0f, 0.0f, 0.0f), owner);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(unit);
        // The way back home is too far for the rest, so only a Supply Truck can help.
        entities.SetComponent(unit, new UnitFuelState(fuel.InventoryId, fuel.Capacity, fuel.ConsumptionPerMeter * 4));
        double initialFuel = fuel.Capacity * (partialRecovery ? 0.30 : 0.05);
        double removed = scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) - initialFuel;
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel, removed).Succeeded);
        if (partialRecovery)
        {
            scenario.Simulation.SubmitCommand(new HoldPositionCommand(owner, [unit], SimulationTick.Zero),
                SimulationTick.Zero.Next());
        }

        scenario.Simulation.RunTicks(22, TestContext.Current.CancellationToken);

        Assert.Equal(CombatOrderKind.HoldPosition, entities.GetComponent<CombatOrderState>(unit).Kind);
        Assert.Equal(initialFuel, scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel), precision: 6);
        Assert.False(entities.HasComponent<MovementGroupMember>(unit));

        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        EntityId truck = scenario.UnitFactory.Create(catalog[UnitIds.SupplyTruck],
            position + new Vector3(partialRecovery ? 80.0f : 15.0f, 0.0f, 0.0f), owner);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
        Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);

        scenario.Simulation.RunTicks(partialRecovery ? 400UL : 100UL, TestContext.Current.CancellationToken);

        Assert.True(scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) > initialFuel,
            $"fuel={scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel)}; " +
            $"policy={entities.GetComponent<AutomaticResupplyPolicy>(unit)}; " +
            $"resupply={entities.HasComponent<ResupplyOrder>(unit)}; " +
            $"position={entities.GetComponent<WorldTransform>(unit).Position}; " +
            $"provider={entities.GetComponent<WorldTransform>(truck).Position}");
        Assert.True(scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel) < supply.FuelTarget);
    }

    [Fact]
    public void ContinuingRecoveryPreservesAcceptedRetreatOrder()
    {
        using MatchRuntime scenario = CentralDivideScenario.Create(
            CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        var owner = scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player;
        Vector3 home = entities.GetComponent<WorldTransform>(scenario.GetBase(owner).CommandCore).Position;
        EntityId unit = scenario.UnitFactory.Create(
            DirectorateContent.CreateUnitCatalog()[UnitIds.RifleSquad],
            home + new Vector3(160.0f, 0.0f, 0.0f), owner);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(unit);
        double quantity = scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel, quantity * 0.8).Succeeded);
        Assert.True(scenario.Inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) >= 160 * fuel.ConsumptionPerMeter);
        scenario.Simulation.SubmitCommand(new RetreatCommand(owner, [unit], home,
            SimulationTick.Zero, FormationTemplate.Column), SimulationTick.Zero.Next());

        scenario.Simulation.RunTicks(12, TestContext.Current.CancellationToken);
        CombatOrderState initial = entities.GetComponent<CombatOrderState>(unit);
        Assert.Equal(CombatOrderKind.Retreat, initial.Kind);
        Assert.Equal(1UL, initial.AcceptedAtTick.Value);

        scenario.Simulation.RunTicks(10, TestContext.Current.CancellationToken);

        Assert.Equal(initial.AcceptedAtTick,
            entities.GetComponent<CombatOrderState>(unit).AcceptedAtTick);
    }

    [Fact]
    public void EmptySupplyTruckAvoidsBlockedLoadingFaceAndLoadsPhysicalStock()
    {
        MatchRuntime scenario = CentralDivideScenario.Create(
            CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        var entities = scenario.Simulation.Entities;
        InventoryId inventory = scenario.Inventories.CreateInventory(new InventorySpecification(2_500.0));
        Assert.True(scenario.Inventories.Add(inventory, ResourceIds.Fuel, 600.0).Succeeded);
        Assert.True(scenario.Inventories.Add(inventory, ResourceIds.Ammunition, 800.0).Succeeded);
        EntityId depot = entities.CreateEntity();
        entities.AddComponent(depot, new WorldTransform(new Vector3(420.0f, 0.0f, 1800.0f), Quaternion.Identity, Vector3.One));
        entities.AddComponent(depot, new CompletedBuilding(BuildingIds.SupplyDepot, scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player, SimulationTick.Zero));
        entities.AddComponent(depot, new BuildingLoadingDock(new(0, 0, 12.5f), Vector3.UnitX, 18));
        entities.AddComponent(depot, new SupplyDepot(inventory, scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player));
        entities.AddComponent(depot, new SpatialPresence(new Vector3(8.0f, 4.0f, 8.0f),
            new SpatialEntryMetadata(scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player.Value, 0, SpatialMobility.Static)));

        EntityId blockedFace = entities.CreateEntity();
        entities.AddComponent(
            blockedFace,
            new WorldTransform(
                new Vector3(401.0f, 0.0f, 1800.0f),
                Quaternion.Identity,
                Vector3.One));
        entities.AddComponent(
            blockedFace,
            new SpatialPresence(
                new Vector3(6.0f, 4.0f, 6.0f),
                new SpatialEntryMetadata(
                    scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player.Value,
                    0,
                    SpatialMobility.Static)));

        EntityId truck = scenario.UnitFactory.Create(
            DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck],
            new Vector3(360.0f, 0.0f, 1800.0f), scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);

        scenario.Simulation.RunTicks(600, TestContext.Current.CancellationToken);

        Assert.True(scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel) > 0, $"pose={entities.GetComponent<WorldTransform>(truck)}; dock={DockState(entities, truck)}; operational={entities.HasComponent<ResupplyOrder>(truck)}; load={entities.HasComponent<SupplyLoadingOrder>(truck)}");
        Assert.Equal(supply.FuelTarget, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel), precision: 6);
        Assert.Equal(supply.AmmunitionTarget, scenario.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Ammunition), precision: 6);
        Assert.Equal(600.0 - supply.FuelTarget, scenario.Inventories.GetQuantity(inventory, ResourceIds.Fuel), precision: 6);
        Assert.Equal(800.0 - supply.AmmunitionTarget, scenario.Inventories.GetQuantity(inventory, ResourceIds.Ammunition), precision: 6);
        if (entities.HasComponent<MovementOrder>(truck))
        {
            var exiting = entities.GetComponent<VehicleDockVisit>(truck);
            Assert.Equal(VehicleDockStatus.Exiting, exiting.Status);
            Assert.Equal(truck, entities.GetComponent<VehicleDockSlot>(depot).Truck);
        }
        else Assert.False(entities.HasComponent<SupplyLoadingOrder>(truck));
        Assert.False(
            entities.HasComponent<NavigationPendingPath>(
                truck));
        Assert.False(
            entities.HasComponent<NavigationRouteState>(
                truck));
    }

    [Fact]
    public void ResupplyInProgressDoesNotStopAnotherEscort()
    {
        using MatchRuntime scenario = CentralDivideScenario.Create(
            CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        EntityRegistry entities = scenario.Simulation.Entities;
        var owner = scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player;
        UnitDefinitionCatalog units = DirectorateContent.CreateUnitCatalog();

        EntityId recipient = scenario.UnitFactory.Create(units[UnitIds.RifleSquad],
            new Vector3(420.0f, 0.0f, 1800.0f), owner);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(recipient);
        Assert.True(scenario.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scenario.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel)).Succeeded);

        EntityId provider = CreateLoadedTruck(new Vector3(560.0f, 0.0f, 1800.0f));
        EntityId escort = CreateLoadedTruck(new Vector3(560.0f, 0.0f, 1900.0f));
        entities.AddComponent(recipient, new ResupplyOrder(provider, SimulationTick.Zero, SimulationTick.Zero));
        var destination = new Vector3(900.0f, 0.0f, 1900.0f);
        scenario.Simulation.SubmitCommand(new MoveEntitiesCommand(owner, [escort], destination, SimulationTick.Zero),
            SimulationTick.Zero.Next());

        scenario.Simulation.RunTicks(80, TestContext.Current.CancellationToken);

        Assert.True(entities.HasComponent<ResupplyOrder>(recipient));
        Assert.Equal(provider, entities.GetComponent<ResupplyOrder>(recipient).Provider);
        Assert.True(entities.GetComponent<WorldTransform>(escort).Position.X > 580.0f,
            $"The escort stopped at {entities.GetComponent<WorldTransform>(escort).Position}.");

        EntityId CreateLoadedTruck(Vector3 position)
        {
            EntityId truck = scenario.UnitFactory.Create(units[UnitIds.SupplyTruck], position, owner);
            SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
            Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
            Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
            return truck;
        }
    }

    [Fact]
    public void CombatRecoveryDoesNotCancelSupplyTruckLoadingMovement()
    {
        MatchRuntime scenario = CentralDivideScenario.Create(
            CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation));
        EntityRegistry entities = scenario.Simulation.Entities;

        InventoryId depotInventory =
            scenario.Inventories.CreateInventory(
                new InventorySpecification(2_500.0));
        Assert.True(
            scenario.Inventories.Add(
                depotInventory,
                ResourceIds.Fuel,
                600.0).Succeeded);
        Assert.True(
            scenario.Inventories.Add(
                depotInventory,
                ResourceIds.Ammunition,
                800.0).Succeeded);

        EntityId depot = entities.CreateEntity();
        entities.AddComponent(
            depot,
            new WorldTransform(
                new Vector3(420.0f, 0.0f, 1800.0f),
                Quaternion.Identity,
                Vector3.One));
        entities.AddComponent(
            depot,
            new CompletedBuilding(
                BuildingIds.SupplyDepot,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                SimulationTick.Zero));
        entities.AddComponent(depot, new BuildingLoadingDock(new(0, 0, 12.5f), Vector3.UnitX, 18));
        entities.AddComponent(
            depot,
            new SupplyDepot(
                depotInventory,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player));
        entities.AddComponent(
            depot,
            new SpatialPresence(
                new Vector3(8.0f, 4.0f, 8.0f),
                new SpatialEntryMetadata(
                    scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player.Value,
                    0,
                    SpatialMobility.Static)));

        UnitDefinitionCatalog units =
            DirectorateContent.CreateUnitCatalog();
        EntityId recoveryUnit =
            scenario.UnitFactory.Create(
                units[UnitIds.RifleSquad],
                new Vector3(500.0f, 0.0f, 1800.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        UnitFuelState recoveryFuel =
            entities.GetComponent<UnitFuelState>(
                recoveryUnit);
        double initialRecoveryFuel =
            scenario.Inventories.GetQuantity(
                recoveryFuel.InventoryId,
                ResourceIds.Fuel);
        Assert.True(
            scenario.Inventories.Remove(
                recoveryFuel.InventoryId,
                ResourceIds.Fuel,
                initialRecoveryFuel).Succeeded);

        EntityId truck =
            scenario.UnitFactory.Create(
                units[UnitIds.SupplyTruck],
                new Vector3(360.0f, 0.0f, 1800.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        SupplyTruck supply =
            entities.GetComponent<SupplyTruck>(
                truck);

        scenario.Simulation.RunTicks(
            600,
            TestContext.Current.CancellationToken);

        double truckFuel =
            scenario.Inventories.GetQuantity(
                supply.InventoryId,
                ResourceIds.Fuel);
        double recoveredFuel =
            scenario.Inventories.GetQuantity(
                recoveryFuel.InventoryId,
                ResourceIds.Fuel);
        double remainingDepotFuel =
            scenario.Inventories.GetQuantity(
                depotInventory,
                ResourceIds.Fuel);

        Assert.True(
            remainingDepotFuel < 600.0,
            "The Supply Truck never reached a loading source while combat recovery was active.");
        Assert.True(
            truckFuel > 0.0 ||
            recoveredFuel > 0.0,
            "Loaded Fuel was neither retained by the Supply Truck nor delivered to the recovering combat unit.");
    }

    [Fact]
    public void FieldSupplyTruckPreservesFrontlineAvailabilityBeforeSelfRefuel()
    {
        using MatchRuntime scenario =
            CentralDivideScenario.Create(
                CentralDivideScenario.CreateSettings(
                    MatchScenarioProfile.Validation));
        EntityRegistry entities =
            scenario.Simulation.Entities;
        UnitDefinitionCatalog units =
            DirectorateContent.CreateUnitCatalog();
        WorldTransform core =
            entities.GetComponent<WorldTransform>(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore);

        EntityId cargo =
            scenario.UnitFactory.Create(
                units[UnitIds.CargoTruck],
                core.Position +
                    new Vector3(20.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        EntityId supply =
            scenario.UnitFactory.Create(
                units[UnitIds.SupplyTruck],
                core.Position +
                    new Vector3(30.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        EntityId combat =
            scenario.UnitFactory.Create(
                units[UnitIds.RifleSquad],
                core.Position +
                    new Vector3(40.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        EntityId scout =
            scenario.UnitFactory.Create(
                units[UnitIds.ScoutVehicle],
                core.Position +
                    new Vector3(50.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);

        scenario.Simulation.RunTicks(
            25,
            TestContext.Current.CancellationToken);

        AutomaticResupplyPolicy cargoPolicy =
            entities.GetComponent<AutomaticResupplyPolicy>(
                cargo);
        AutomaticResupplyPolicy supplyPolicy =
            entities.GetComponent<AutomaticResupplyPolicy>(
                supply);
        AutomaticResupplyPolicy combatPolicy =
            entities.GetComponent<AutomaticResupplyPolicy>(
                combat);
        AutomaticResupplyPolicy scoutPolicy =
            entities.GetComponent<AutomaticResupplyPolicy>(
                scout);

        Assert.Equal(
            0.55,
            cargoPolicy.FuelThreshold,
            precision: 6);
        Assert.Equal(
            0.35,
            supplyPolicy.FuelThreshold,
            precision: 6);
        Assert.True(
            supplyPolicy.FuelThreshold <
            cargoPolicy.FuelThreshold);
        Assert.Equal(
            scenario.RuntimeSettings.Scenario.OpponentConfigurations[1].OffensiveFuelThreshold,
            combatPolicy.FuelThreshold,
            precision: 6);
        Assert.Equal(
            scenario.RuntimeSettings.Scenario.OpponentConfigurations[1].ResupplyThreshold,
            combatPolicy.AmmunitionThreshold,
            precision: 6);
        Assert.Equal(
            scenario.RuntimeSettings.Scenario.OpponentConfigurations[1].ResupplyThreshold,
            scoutPolicy.FuelThreshold,
            precision: 6);
        Assert.Equal(
            scenario.RuntimeSettings.Scenario.OpponentConfigurations[1].ResupplyThreshold,
            scoutPolicy.AmmunitionThreshold,
            precision: 6);
        Assert.True(
            scoutPolicy.FuelThreshold <
            combatPolicy.FuelThreshold);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, false, false, true)]
    public void ReconnaissanceAdvanceSharesRouteWithPhysicalSupplyEscort(
        bool unrelatedEnemyDetected,
        bool scoutRecovered,
        bool scoutAdvanceCompleted = false,
        bool scoutBetweenWaypoints = false,
        bool escortSeparated = false)
    {
        using MatchRuntime scenario =
            CentralDivideScenario.Create(
                CentralDivideScenario.CreateSettings(
                    MatchScenarioProfile.Validation));
        EntityRegistry entities =
            scenario.Simulation.Entities;
        UnitDefinitionCatalog units =
            DirectorateContent.CreateUnitCatalog();
        WorldTransform core =
            entities.GetComponent<WorldTransform>(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore);

        EntityId scout =
            scenario.UnitFactory.Create(
                units[UnitIds.ScoutVehicle],
                core.Position +
                    new Vector3(unrelatedEnemyDetected || scoutRecovered || escortSeparated ? 600.0f : 30.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        EntityId supply =
            scenario.UnitFactory.Create(
                units[UnitIds.SupplyTruck],
                core.Position +
                    new Vector3(unrelatedEnemyDetected || scoutRecovered ? 605.0f : 35.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        SupplyTruck supplyState =
            entities.GetComponent<SupplyTruck>(
                supply);
        if (unrelatedEnemyDetected)
        {
            scenario.UnitFactory.Create(units[UnitIds.RifleSquad],
                core.Position + new Vector3(900.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(2)).Player);
        }
        if (scoutRecovered)
        {
            scenario.Simulation.SubmitCommand(new RetreatCommand(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                [scout], core.Position, SimulationTick.Zero, FormationTemplate.Column),
                SimulationTick.Zero.Next());
        }
        if (scoutAdvanceCompleted)
        {
            Vector3 scoutPosition = entities.GetComponent<WorldTransform>(scout).Position;
            scenario.Simulation.SubmitCommand(new AttackMoveCommand(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                [scout], scoutPosition, SimulationTick.Zero, FormationTemplate.Column),
                SimulationTick.Zero.Next());
        }

        Assert.True(
            scenario.Inventories.Add(
                supplyState.InventoryId,
                ResourceIds.Fuel,
                supplyState.FuelTarget).Succeeded);
        Assert.True(
            scenario.Inventories.Add(
                supplyState.InventoryId,
                ResourceIds.Ammunition,
                supplyState.AmmunitionTarget).Succeeded);

        scenario.Simulation.RunTicks(
            30,
            TestContext.Current.CancellationToken);

        if (escortSeparated)
        {
            Assert.False(entities.HasComponent<MovementGroupMember>(scout));
            Vector3 waitingPosition = entities.GetComponent<WorldTransform>(scout).Position;
            Assert.InRange(Vector2.Distance(new Vector2(core.Position.X + 600.0f, core.Position.Z),
                new Vector2(waitingPosition.X, waitingPosition.Z)), 0.0f, 3.0f);
            Assert.Equal(GroundMovementStatus.Moving,
                entities.GetComponent<GroundMovementState>(supply).Status);
            for (int tick = 0; tick < 2_000 && !entities.HasComponent<MovementGroupMember>(scout); tick++)
            {
                scenario.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
            }
            scenario.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
        }

        Assert.True(
            entities.TryGetComponent(
                scout,
                out CombatOrderState scoutOrder) &&
            scoutOrder.Kind ==
                CombatOrderKind.AttackMove);

        MovementGroupMember scoutGroup =
            entities.GetComponent<MovementGroupMember>(
                scout);
        MovementGroupMember supplyGroup =
            entities.GetComponent<MovementGroupMember>(
                supply);

        Assert.Equal(
            scoutGroup.Group,
            supplyGroup.Group);
        Assert.True(scoutGroup.Group.IsValid);
        Vector3 opposingCore = entities.GetComponent<WorldTransform>(
            scenario.GetBase(new ForgeLine.Game.PlayerId(2)).CommandCore).Position;
        float identificationRange = units[UnitIds.ScoutVehicle].RadarIdentificationRangeMeters;
        Assert.InRange(Vector2.Distance(new Vector2(scoutOrder.Destination.X, scoutOrder.Destination.Z),
            new Vector2(opposingCore.X, opposingCore.Z)), 0.0f, identificationRange);
        Assert.True(entities.GetComponent<GroundMovementState>(supply).Status == GroundMovementStatus.Moving,
            $"Scout={scout} {entities.GetComponent<WorldTransform>(scout)} {entities.GetComponent<GroundMovementState>(scout)}; Supply={supply} {entities.GetComponent<WorldTransform>(supply)}; State={entities.GetComponent<GroundMovementState>(supply)}; Order={entities.GetComponent<MovementOrder>(supply)}; Vetoes={string.Join(';', scenario.Services.GroundMovement.CaptureLegacyNavigationVetoes())}");
        if (scoutBetweenWaypoints)
        {
            // Arriving at a formation slot clears the local order before
            // the shared route advances to its next waypoint.
            entities.RemoveComponent<MovementOrder>(scout);
            scenario.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
            Assert.Equal(scoutGroup.Group,
                entities.GetComponent<MovementGroupMember>(scout).Group);
        }
        if (unrelatedEnemyDetected)
        {
            Assert.Contains(scenario.Intelligence.Capture(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Faction).Contacts,
                contact => contact.IsCurrent);
        }
    }

    [Fact]
    public void PartiallyLoadedSupplyTruckReturnsForOffensiveReserve()
    {
        using MatchRuntime scenario =
            CentralDivideScenario.Create(
                CentralDivideScenario.CreateSettings(
                    MatchScenarioProfile.Validation));
        EntityRegistry entities =
            scenario.Simulation.Entities;
        UnitDefinitionCatalog units =
            DirectorateContent.CreateUnitCatalog();
        WorldTransform core =
            entities.GetComponent<WorldTransform>(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore);

        EntityId truck =
            scenario.UnitFactory.Create(
                units[UnitIds.SupplyTruck],
                core.Position +
                    new Vector3(120.0f, 0.0f, 0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        SupplyTruck supply =
            entities.GetComponent<SupplyTruck>(
                truck);

        Assert.True(
            scenario.Inventories.Add(
                supply.InventoryId,
                ResourceIds.Fuel,
                supply.FuelTarget * 0.40).Succeeded);
        Assert.True(
            scenario.Inventories.Add(
                supply.InventoryId,
                ResourceIds.Ammunition,
                supply.AmmunitionTarget * 0.30).Succeeded);

        double initialFuel =
            scenario.Inventories.GetQuantity(
                supply.InventoryId,
                ResourceIds.Fuel);
        Vector3 staleForwardTarget =
            core.Position +
            new Vector3(500.0f, 0.0f, 0.0f);

        entities.AddComponent(
            truck,
            new MovementOrder(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                staleForwardTarget,
                scenario.Simulation.CurrentTick,
                scenario.Simulation.CurrentTick));

        scenario.Simulation.RunTicks(
            40,
            TestContext.Current.CancellationToken);

        double currentFuel =
            scenario.Inventories.GetQuantity(
                supply.InventoryId,
                ResourceIds.Fuel);

        bool loadedFuel =
            currentFuel > initialFuel;
        bool retaskedToLoadingSource =
            entities.TryGetComponent(
                truck,
                out MovementOrder loadingOrder) &&
            loadingOrder.WorldTarget !=
                staleForwardTarget &&
            Vector3.DistanceSquared(
                loadingOrder.WorldTarget,
                core.Position) <
            Vector3.DistanceSquared(
                staleForwardTarget,
                core.Position);

        Assert.True(
            loadedFuel ||
            retaskedToLoadingSource,
            "A Supply Truck below the offensive Fuel reserve retained unrelated forward movement instead of returning to a loading source.");
    }


    [Fact]
    public void SupplyTruckRetargetsFromRemoteDepotToCloserCommandCore()
    {
        using MatchRuntime scenario =
            CentralDivideScenario.Create(
                CentralDivideScenario.CreateSettings(
                    MatchScenarioProfile.Validation));
        EntityRegistry entities =
            scenario.Simulation.Entities;
        UnitDefinitionCatalog units =
            DirectorateContent.CreateUnitCatalog();
        WorldTransform core =
            entities.GetComponent<WorldTransform>(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore);
        SupplyProvider coreProvider =
            entities.GetComponent<SupplyProvider>(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore);

        Assert.True(
            scenario.Inventories.GetAvailableQuantity(
                coreProvider.InventoryId,
                ResourceIds.Fuel) >
            0.0);

        InventoryId remoteInventory =
            scenario.Inventories.CreateInventory(
                new InventorySpecification(
                    2_500.0));
        Assert.True(
            scenario.Inventories.Add(
                remoteInventory,
                ResourceIds.Fuel,
                600.0).Succeeded);

        Vector3 remotePosition =
            core.Position +
            new Vector3(
                700.0f,
                0.0f,
                0.0f);
        EntityId remoteDepot =
            entities.CreateEntity();
        entities.AddComponent(
            remoteDepot,
            new WorldTransform(
                remotePosition,
                Quaternion.Identity,
                Vector3.One));
        entities.AddComponent(
            remoteDepot,
            new CompletedBuilding(
                BuildingIds.SupplyDepot,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                SimulationTick.Zero));
        entities.AddComponent(
            remoteDepot,
            new SupplyDepot(
                remoteInventory,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player));

        EntityId truck =
            scenario.UnitFactory.Create(
                units[UnitIds.SupplyTruck],
                core.Position +
                    new Vector3(
                        120.0f,
                        0.0f,
                        0.0f),
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player);
        SupplyTruck supply =
            entities.GetComponent<SupplyTruck>(
                truck);

        Vector3 remoteLoadingTarget =
            remotePosition;
        entities.AddComponent(
            truck,
            new MovementOrder(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                remoteLoadingTarget,
                scenario.Simulation.CurrentTick,
                scenario.Simulation.CurrentTick));

        scenario.Simulation.RunTicks(
            40,
            TestContext.Current.CancellationToken);

        double loadedFuel =
            scenario.Inventories.GetQuantity(
                supply.InventoryId,
                ResourceIds.Fuel);

        bool retaskedTowardCore =
            entities.TryGetComponent(
                truck,
                out MovementOrder loadingOrder) &&
            Vector3.DistanceSquared(
                loadingOrder.WorldTarget,
                core.Position) <
            Vector3.DistanceSquared(
                remoteLoadingTarget,
                core.Position);

        Assert.True(
            loadedFuel > 0.0 ||
            retaskedTowardCore,
            "A depleted Supply Truck retained a farther loading route instead of using the closer stocked Command Core.");
    }


    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FuelRecoveryPoliciesPrioritizeFieldSupplyAndLiveCargoRecovery(
        bool cargoLost,
        bool replacementQueued)
    {
        MatchScenarioSettings validation = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using MatchRuntime scenario = CentralDivideScenario.Create(validation with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(validation.OpponentConfigurations)
            {
                [1] = validation.OpponentConfigurations[1] with { ReactionCadenceTicks = 1 }
            }
        });
        EntityRegistry entities = scenario.Simulation.Entities;
        WorldTransform transform =
            entities.GetComponent<WorldTransform>(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore);

        InventoryId refineryInput =
            scenario.Inventories.CreateInventory(
                new InventorySpecification(1_000.0));
        InventoryId refineryOutput =
            scenario.Inventories.CreateInventory(
                new InventorySpecification(1_000.0));
        EntityId refinery = entities.CreateEntity();
        entities.AddComponent(refinery, transform);
        entities.AddComponent(
            refinery,
            new CompletedBuilding(
                BuildingIds.Refinery,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                SimulationTick.Zero));
        entities.AddComponent(
            refinery,
            new ControllableEntity(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                ControllableEntityCategory.Building));
        entities.AddComponent(
            refinery,
            new ProductionFacility(
                refineryInput,
                refineryOutput,
                ProductionCapability.FuelProcessing,
                SimulationTick.Zero));

        InventoryId depotInventory =
            scenario.Inventories.CreateInventory(
                new InventorySpecification(2_500.0));
        EntityId supplyDepot = entities.CreateEntity();
        entities.AddComponent(supplyDepot, transform);
        entities.AddComponent(
            supplyDepot,
            new CompletedBuilding(
                BuildingIds.SupplyDepot,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                SimulationTick.Zero));
        entities.AddComponent(
            supplyDepot,
            new ControllableEntity(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                ControllableEntityCategory.Building |
                    ControllableEntityCategory.Logistics));
        entities.AddComponent(
            supplyDepot,
            new SupplyDepot(
                depotInventory,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player));

        InventoryId factoryInput =
            scenario.Inventories.CreateInventory(
                new InventorySpecification(4_000.0));
        EntityId vehicleFactory = entities.CreateEntity();
        entities.AddComponent(vehicleFactory, transform);
        entities.AddComponent(
            vehicleFactory,
            new CompletedBuilding(
                BuildingIds.VehicleFactory,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                SimulationTick.Zero));
        entities.AddComponent(
            vehicleFactory,
            new ControllableEntity(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                ControllableEntityCategory.Building));
        entities.AddComponent(
            vehicleFactory,
            new UnitProductionFacility(
                factoryInput,
                UnitProductionCapability.Vehicle |
                UnitProductionCapability.Logistics,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                Vector3.Zero,
                SimulationTick.Zero));

        if (cargoLost)
        {
            EntityId cargo = default;
            foreach (EntityId entity in entities.Query<ControllableEntity, UnitIdentity>())
            {
                if (entities.GetComponent<ControllableEntity>(entity).Owner ==
                    scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player &&
                    entities.GetComponent<UnitIdentity>(entity).UnitId == UnitIds.CargoTruck)
                {
                    cargo = entity;
                    break;
                }
            }
            Assert.True(entities.DestroyEntity(cargo));
        }

        QueueUnitProductionCommand? replacement = null;
        if (replacementQueued)
        {
            var network = new PowerNetworkId(10_001);
            entities.AddComponent(vehicleFactory, new PowerNetworkMembership(network));
            entities.AddComponent(vehicleFactory, new PowerGenerator(10.0));
            entities.AddComponent(vehicleFactory, new PowerConsumer(1.0, PowerPriority.Industrial, enabled: true));
            replacement = new QueueUnitProductionCommand(
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player,
                vehicleFactory,
                cargoLost ? UnitIds.CargoTruck : UnitIds.SupplyTruck,
                SimulationTick.Zero,
                ProductionPriority.High);
            scenario.Simulation.SubmitCommand(replacement, SimulationTick.Zero.Next());
        }

        scenario.Simulation.RunTicks(replacementQueued ? 2UL : 1UL, TestContext.Current.CancellationToken);
        if (replacement is not null)
        {
            Assert.True(replacement.Accepted);
            bool queued = false;
            foreach (EntityId entity in entities.Query<UnitProductionRequest>())
            {
                UnitProductionRequest request = entities.GetComponent<UnitProductionRequest>(entity);
                queued |= request.Facility == vehicleFactory && request.UnitId ==
                    (cargoLost ? UnitIds.CargoTruck : UnitIds.SupplyTruck);
            }
            Assert.True(queued);
        }

        LogisticsStockPolicy coreSteel =
            FindStockPolicy(
                entities,
                scenario.GetBase(new ForgeLine.Game.PlayerId(1)).CommandCore,
                ResourceIds.Steel);

        Assert.Equal(
            220.0,
            coreSteel.DesiredMinimum,
            precision: 6);
        Assert.Equal(
            500.0,
            coreSteel.DesiredTarget,
            precision: 6);

        LogisticsStockPriority refineryVolatilesPriority =
            FindStockPolicy(
                entities,
                refinery,
                ResourceIds.Volatiles).Priority;

        Assert.True(
            refineryVolatilesPriority is
                LogisticsStockPriority.High or
                LogisticsStockPriority.Critical,
            "Fuel processing input must remain elevated while field supply recovery stays Critical.");
        Assert.Equal(
            LogisticsStockPriority.Critical,
            FindStockPolicy(
                entities,
                supplyDepot,
                ResourceIds.Fuel).Priority);
        Assert.Equal(
            LogisticsStockPriority.High,
            FindStockPolicy(
                entities,
                supplyDepot,
                ResourceIds.Ammunition).Priority);
        LogisticsStockPolicy factoryFuel =
            FindStockPolicy(
                entities,
                vehicleFactory,
                ResourceIds.Fuel);

        Assert.Equal(
            cargoLost || replacementQueued ? LogisticsStockPriority.Critical : LogisticsStockPriority.High,
            factoryFuel.Priority);
        Assert.Equal(
            cargoLost ? 360.0 : DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck].Costs
                .Single(cost => cost.ResourceId == ResourceIds.Fuel).Quantity,
            factoryFuel.DesiredMinimum,
            precision: 6);
        Assert.Equal(
            cargoLost ? 360.0 : Math.Max(160.0, DirectorateContent.CreateUnitCatalog()[UnitIds.SupplyTruck].Costs
                .Single(cost => cost.ResourceId == ResourceIds.Fuel).Quantity),
            factoryFuel.DesiredTarget,
            precision: 6);
        foreach (ResourceId resource in new[] { ResourceIds.Steel, ResourceIds.Electronics })
        {
            Assert.Equal(cargoLost || replacementQueued ? LogisticsStockPriority.Critical : LogisticsStockPriority.High,
                FindStockPolicy(entities, vehicleFactory, resource).Priority);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SteelInputRecoveryDoesNotRetainConstructionStockWhenProductionIsBlocked(
        bool outputStockSatisfied)
    {
        MatchScenarioSettings validation = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using MatchRuntime scenario = CentralDivideScenario.Create(validation with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(validation.OpponentConfigurations)
            {
                [1] = validation.OpponentConfigurations[1] with { ReactionCadenceTicks = 1 }
            }
        });
        EntityRegistry entities = scenario.Simulation.Entities;
        var player = scenario.GetBase(new ForgeLine.Game.PlayerId(1)).Player;
        InventoryId input = scenario.Inventories.CreateInventory(new InventorySpecification(1_000.0));
        InventoryId output = scenario.Inventories.CreateInventory(new InventorySpecification(1_000.0));
        if (outputStockSatisfied)
        {
            // Automatic processors do not stop at the legacy desired-stock target.
            // Supply one cycle of input and fill actual output capacity instead.
            Assert.True(scenario.Inventories.Add(input, ResourceIds.FerrousOre, 40.0).Succeeded);
            Assert.True(scenario.Inventories.Add(output, ResourceIds.Steel, 1_000.0).Succeeded);
        }
        EntityId smelter = entities.CreateEntity();
        entities.AddComponent(smelter, entities.GetComponent<WorldTransform>(scenario.GetBase(player).CommandCore));
        entities.AddComponent(smelter, new CompletedBuilding(BuildingIds.Smelter, player, SimulationTick.Zero));
        entities.AddComponent(smelter, new ControllableEntity(player, ControllableEntityCategory.Building));
        entities.AddComponent(smelter, new ProductionFacility(input, output, ProductionCapability.SteelProcessing, SimulationTick.Zero));
        entities.AddComponent(smelter, new PowerNetworkMembership(new PowerNetworkId(10_002)));
        entities.AddComponent(smelter, new PowerGenerator(10.0));
        entities.AddComponent(smelter, new PowerConsumer(1.0, PowerPriority.Industrial, enabled: true));

        scenario.Simulation.RunTicks(100, TestContext.Current.CancellationToken);

        ProductionFacility facility = entities.GetComponent<ProductionFacility>(smelter);
        Assert.Equal(outputStockSatisfied ? ProductionStatus.OutputFull : ProductionStatus.NoInput, facility.Status);
        LogisticsStockPolicy policy = FindStockPolicy(entities, smelter, ResourceIds.FerrousOre);
        Assert.Equal(outputStockSatisfied ? LogisticsStockPriority.High : LogisticsStockPriority.Critical, policy.Priority);
        Assert.Equal(80.0, policy.DesiredMinimum);
        Assert.Equal(240.0, policy.DesiredTarget);
        Assert.Equal(650.0,
            FindStockPolicy(entities, scenario.GetBase(player).CommandCore, ResourceIds.FerrousOre).DesiredTarget);
    }

    [Theory]
    [InlineData(2, 0UL, false)]
    [InlineData(4, 0UL, true)]
    // Whoever still has too few trucks after a quarter of an hour must arm all the same.
    [InlineData(2, 18_000UL, true)]
    public void TheFirstTrucksComeBeforeStocksAndBarracks(int trucks, ulong start, bool others)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.OpponentConfigurations)
            {
                [1] = settings.OpponentConfigurations[1] with { ReactionCadenceTicks = (uint)start + 1 }
            }
        });
        var entities = scenario.Simulation.Entities;
        var side = scenario.GetBase(new ForgeLine.Game.PlayerId(1));
        SkirmishScenarioHarness.EnsureCargoForPolicyFixture(scenario, side.Player, trucks);
        EntityId smelter = AddPlant(scenario, side.Player, BuildingIds.Smelter, ProductionCapability.SteelProcessing);
        AddPlant(scenario, side.Player, BuildingIds.Refinery, ProductionCapability.FuelProcessing);
        EntityId ammunition = AddPlant(scenario, side.Player, BuildingIds.AmmunitionPlant, ProductionCapability.AmmunitionProcessing);
        EntityId factory = AddFactory(BuildingIds.VehicleFactory, UnitProductionCapability.Vehicle | UnitProductionCapability.Logistics);
        EntityId barracks = AddFactory(BuildingIds.Barracks, UnitProductionCapability.Infantry);

        scenario.Simulation.RunTicks(start + 4, TestContext.Current.CancellationToken);

        Assert.Equal(trucks, scenario.CountUnits(side.Player, UnitIds.CargoTruck));
        Assert.True(FindStockPolicy(entities, factory, ResourceIds.Steel).Enabled);
        Assert.True(FindStockPolicy(entities, smelter, ResourceIds.FerrousOre).Enabled);
        foreach (EntityId later in new[] { side.CommandCore, ammunition, barracks })
            Assert.Equal(others, FindStockPolicy(entities, later, ResourceIds.Steel).Enabled);

        EntityId AddFactory(BuildingId id, UnitProductionCapability capability)
        {
            EntityId building = AddBuilding(scenario, side.Player, id, out InventoryId input);
            entities.AddComponent(building, new UnitProductionFacility(input, capability, side.Player, Vector3.UnitZ * 32, SimulationTick.Zero));
            return building;
        }
    }

    [Theory]
    [InlineData(0, LogisticsStockPriority.Critical)]
    [InlineData(150, LogisticsStockPriority.Low)]
    public void APlantWhoseProductLiesUnusedGetsItsMaterialLast(double stored, LogisticsStockPriority priority)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var scenario = CentralDivideScenario.Create(settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.OpponentConfigurations)
            {
                [1] = settings.OpponentConfigurations[1] with { ReactionCadenceTicks = 1 }
            }
        });
        var player = new ForgeLine.Game.PlayerId(1);
        EntityId plant = AddPlant(scenario, player, BuildingIds.AmmunitionPlant, ProductionCapability.AmmunitionProcessing);
        if (stored > 0)
            Assert.True(scenario.Inventories.Add(scenario.Simulation.Entities.GetComponent<ProductionFacility>(plant).OutputInventory,
                ResourceIds.Ammunition, stored).Succeeded);

        scenario.Simulation.RunTicks(4, TestContext.Current.CancellationToken);

        Assert.Equal(priority, FindStockPolicy(scenario.Simulation.Entities, plant, ResourceIds.Steel).Priority);
        Assert.Equal(priority, FindStockPolicy(scenario.Simulation.Entities, plant, ResourceIds.Electronics).Priority);
    }

    private static EntityId AddPlant(MatchRuntime scenario, ForgeLine.Game.PlayerId player, BuildingId id, ProductionCapability capability)
    {
        EntityId plant = AddBuilding(scenario, player, id, out InventoryId input);
        scenario.Simulation.Entities.AddComponent(plant, new ProductionFacility(input,
            scenario.Inventories.CreateInventory(new InventorySpecification(1_000)), capability, SimulationTick.Zero));
        return plant;
    }

    private static EntityId AddBuilding(MatchRuntime scenario, ForgeLine.Game.PlayerId player, BuildingId id, out InventoryId input)
    {
        var entities = scenario.Simulation.Entities;
        EntityId core = scenario.GetBase(player).CommandCore;
        input = scenario.Inventories.CreateInventory(new InventorySpecification(4_000));
        EntityId building = entities.CreateEntity();
        entities.AddComponent(building, entities.GetComponent<WorldTransform>(core));
        entities.AddComponent(building, new CompletedBuilding(id, player, SimulationTick.Zero));
        entities.AddComponent(building, new ControllableEntity(player, ControllableEntityCategory.Building));
        entities.AddComponent(building, new InventoryStorage(input));
        entities.AddComponent(building, entities.GetComponent<PowerNetworkMembership>(core));
        entities.AddComponent(building, new PowerGenerator(500));
        entities.AddComponent(building, new PowerConsumer(1, PowerPriority.Industrial));
        return building;
    }

    private static LogisticsStockPolicy FindStockPolicy(
        EntityRegistry entities,
        EntityId target,
        ResourceId resource)
    {
        Assert.True(target.IsValid);

        foreach (EntityId entity in entities.Query<LogisticsStockPolicy>())
        {
            LogisticsStockPolicy policy =
                entities.GetComponent<LogisticsStockPolicy>(entity);

            if (policy.TargetEntity == target &&
                policy.ResourceId == resource)
            {
                return policy;
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"No stock policy found for target {target} and resource {resource}.");
    }
    private static string DockState(EntityRegistry entities, EntityId truck) => entities.TryGetComponent(truck, out VehicleDockVisit dock) ? dock.ToString() : "none";
}
