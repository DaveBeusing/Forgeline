using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
namespace ForgeLine.Game.Tests;

public sealed class StalledUnitReliefTests
{
    [Fact]
    public void ASquadAndADepartingTruckDoNotHoldEachOtherInPlace()
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(1);
        var units = DirectorateContent.CreateUnitCatalog();
        // Captured from a match: the squad walked into the turning truck and both waited until the end.
        var departing = scene.UnitFactory.Create(units[UnitIds.CargoTruck], new(490.58f, 6.0818f, 1550.72f), owner);
        entities.SetComponent(departing, new WorldTransform(new(490.58f, 6.0818f, 1550.72f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, .07f), new(3.2f, 2.4f, 6.4f)));
        entities.SetComponent(departing, GroundMovementState.Stationary(.07f));
        var squad = scene.UnitFactory.Create(units[UnitIds.RifleSquad], new(488.13f, 6.09f, 1554.88f), owner);
        entities.SetComponent(squad, GroundMovementState.Stationary(1.68f));
        var bay = scene.GetBase(owner).CommandCore;
        var pose = new VehicleDockPose(new(454.8f, 6.23956f, 1550.5f), new(470, 6.17f, 1550.5f),
            new(485.2f, 6.11201f, 1550.5f), MathF.PI / 2, 3.2f, 1.6f, new(439.4f, 6.28666f, 1550.5f));
        entities.AddComponent(bay, new VehicleDockSlot(departing, 1, pose, owner));
        entities.AddComponent(departing, new VehicleDockVisit(bay, 1, VehicleDockStatus.Exiting, VehicleDockBlockReason.None, pose,
            ExitTurning: true, LaneEntered: true, DepartureDistance: 5.2f));
        Assert.True(scene.Terrain.TrySampleHeight(688, 1664, out float ground));
        entities.AddComponent(squad, new MovementOrder(owner, new(688, ground + 1, 1664), SimulationTick.Zero, new(1)));

        for (int tick = 0; tick < 2400; tick++) scene.Simulation.AdvanceOneTick();

        var position = entities.GetComponent<WorldTransform>(squad).Position;
        Assert.True(Vector3.Distance(position, new(488.13f, 6.09f, 1554.88f)) > 50, $"squad={position}");
    }

    [Fact]
    public void ATruckSomeMillimetresAboveItsHeightStillMakesWay()
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(1);
        Vector3 start = entities.GetComponent<WorldTransform>(scene.GetBase(owner).CommandCore).Position + new Vector3(300, 0, 100);
        var truck = scene.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck], start, owner);
        WorldTransform transform = entities.GetComponent<WorldTransform>(truck);
        Assert.True(scene.Terrain.TrySampleHeight(start.X, start.Z, out float ground));
        // Long ways leave such a difference. Every step was refused because of it, and the truck stood there for good.
        entities.SetComponent(truck, transform with { Position = new(start.X, ground + entities.GetComponent<GroundMovement>(truck).HeightOffset + .008f, start.Z) });
        var detour = new MovementOrder(owner, start + Vector3.UnitZ * 20, SimulationTick.Zero, SimulationTick.Zero, MovementOrderKind.LocalApproach, 0);
        entities.AddComponent(truck, detour);
        entities.AddComponent(truck, new StalledUnitDetour(detour, new(owner, start, SimulationTick.Zero, SimulationTick.Zero), new(200)));

        scene.Simulation.RunTicks(160, TestContext.Current.CancellationToken);

        Assert.True(entities.GetComponent<WorldTransform>(truck).Position.Z > start.Z + 5);
    }

    [Fact]
    public void ARescueTruckKeepsItsRecipientWhileSteppingAside()
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(1);
        var units = DirectorateContent.CreateUnitCatalog();
        Vector3 start = entities.GetComponent<WorldTransform>(scene.GetBase(owner).CommandCore).Position + new Vector3(300, 0, 100);
        var truck = scene.UnitFactory.Create(units[UnitIds.SupplyTruck], start, owner);
        SupplyTruck supply = entities.GetComponent<SupplyTruck>(truck);
        Assert.True(scene.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
        var squad = scene.UnitFactory.Create(units[UnitIds.RifleSquad], start + Vector3.UnitX * 200, owner);
        UnitFuelState fuel = entities.GetComponent<UnitFuelState>(squad);
        Assert.True(scene.Inventories.Remove(fuel.InventoryId, ResourceIds.Fuel,
            scene.Inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel)).Succeeded);
        scene.Simulation.SubmitCommand(PlayerLogisticsActionCommand.SetAutomaticResupplyPolicy(owner, squad,
            0.2, 0.4, enabled: true, scene.Simulation.CurrentTick), scene.Simulation.CurrentTick.Next());
        scene.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        MovementOrder journey = entities.GetComponent<SupplyRescueAssignment>(truck).Movement;
        Vector3 position = entities.GetComponent<WorldTransform>(truck).Position;
        var detour = new MovementOrder(owner, position + Vector3.UnitZ * 20, scene.Simulation.CurrentTick,
            scene.Simulation.CurrentTick, MovementOrderKind.LocalApproach, 0);
        if (entities.HasComponent<NavigationRouteState>(truck)) entities.RemoveComponent<NavigationRouteState>(truck);
        entities.SetComponent(truck, detour);
        entities.AddComponent(truck, new StalledUnitDetour(detour, journey, new(scene.Simulation.CurrentTick.Value + 200)));

        for (int tick = 0; tick < 260; tick++)
        {
            scene.Simulation.AdvanceOneTick();
            Assert.True(entities.TryGetComponent(truck, out SupplyRescueAssignment assignment) && assignment.Recipient == squad, $"tick={tick}");
        }

        Assert.True(entities.GetComponent<WorldTransform>(truck).Position.Z > position.Z + 5);
        Assert.False(entities.HasComponent<StalledUnitDetour>(truck));
        Assert.True(entities.HasComponent<ResupplyOrder>(squad));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATruckInTheLaneOfABlockedBayMakesRoom(bool waitsForTheSameBay)
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(1);
        var bay = scene.GetBase(owner).CommandCore;
        var units = DirectorateContent.CreateUnitCatalog();
        var first = scene.UnitFactory.Create(units[UnitIds.SupplyTruck], new(429, 6.3f, 1550.5f), owner);
        var second = scene.UnitFactory.Create(units[UnitIds.SupplyTruck], new(487, 6.1f, 1551), owner);
        Assert.True(scene.Inventories.Add(entities.GetComponent<InventoryStorage>(bay).InventoryId, ResourceIds.Fuel, 300).Succeeded);
        entities.AddComponent(first, new SupplyLoadingOrder(bay, scene.Simulation.CurrentTick));
        scene.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        if (waitsForTheSameBay) entities.AddComponent(second, new SupplyLoadingOrder(bay, scene.Simulation.CurrentTick));

        SupplyTruck supply = entities.GetComponent<SupplyTruck>(first);
        double loaded = scene.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel);
        for (int tick = 0; tick < 4000 && loaded < 1; tick++)
        {
            scene.Simulation.AdvanceOneTick();
            loaded = scene.Inventories.GetQuantity(supply.InventoryId, ResourceIds.Fuel);
        }

        Assert.True(loaded >= 1, $"first={entities.GetComponent<WorldTransform>(first).Position} " +
            $"{(entities.TryGetComponent(first, out VehicleDockVisit visit) ? visit : default)}; second={entities.GetComponent<WorldTransform>(second).Position}");
    }

    [Fact]
    public void ATruckThatCannotTurnBacksOffInsteadOfRocking()
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(2);
        // Captured from a match: every step back was undone by the next one forward, so three trucks held each other
        // in place until the end, and the base ran out of steel behind them.
        Place(2543.699f, 1556.2025f, -.32f);
        Place(2536.5796f, 1555.7235f, .76f);
        var truck = Place(2542.0479f, 1562.9053f, -2.93f);
        Vector3 start = entities.GetComponent<WorldTransform>(truck).Position;
        var journey = new MovementOrder(owner, OnGround(2539.4f, 1500), SimulationTick.Zero, new(1));
        var detour = new MovementOrder(owner, OnGround(2555.714f, 1576.6f), SimulationTick.Zero, new(1), MovementOrderKind.LocalApproach, MathF.PI / 4);
        entities.AddComponent(truck, detour);
        entities.AddComponent(truck, new StalledUnitDetour(detour, journey, new(200)));

        scene.Simulation.RunTicks(80, TestContext.Current.CancellationToken);

        Vector3 end = entities.GetComponent<WorldTransform>(truck).Position;
        Assert.True(Vector3.Distance(start, end) > 2, $"start={start}; end={end}");

        EntityId Place(float x, float z, float heading)
        {
            var placed = scene.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck], OnGround(x, z), owner);
            entities.SetComponent(placed, new WorldTransform(OnGround(x, z), Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading), new(3.2f, 2.4f, 6.4f)));
            entities.SetComponent(placed, GroundMovementState.Stationary(heading));
            return placed;
        }
        Vector3 OnGround(float x, float z)
        {
            Assert.True(scene.Terrain.TrySampleHeight(x, z, out float height));
            return new(x, height + 1.1f, z);
        }
    }

    [Fact]
    public void ATruckThatOnlyRocksBackAndForthCountsAsStalled()
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(1);
        Vector3 start = entities.GetComponent<WorldTransform>(scene.GetBase(owner).CommandCore).Position + new Vector3(300, 0, 100);
        var truck = scene.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck], start, owner);
        entities.AddComponent(truck, new MovementOrder(owner, start + Vector3.UnitX * 400, SimulationTick.Zero, new(1)));
        WorldTransform parked = entities.GetComponent<WorldTransform>(truck);

        // A neighbour that pushes back keeps the truck within three metres.
        bool relieved = false;
        for (int tick = 0; tick < 1300 && !relieved; tick++)
        {
            entities.SetComponent(truck, parked with { Position = parked.Position + Vector3.UnitX * (1.4f * MathF.Sin(tick * .05f)) });
            scene.Simulation.AdvanceOneTick();
            relieved = entities.HasComponent<StalledUnitDetour>(truck);
        }

        Assert.True(relieved);
    }

    [Fact]
    public void ATruckBesideADockExitRollsClearOfTheDepartingTruck()
    {
        using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = scene.Simulation.Entities;
        var owner = new PlayerId(1);
        var units = DirectorateContent.CreateUnitCatalog();
        // Captured from a match: neither truck could turn, so the command core stayed blocked.
        var departing = Place(UnitIds.CargoTruck, new(493.0265f, 6.0717f, 1550.5f), MathF.PI / 2);
        var beside = Place(UnitIds.SupplyTruck, new(495.4435f, 6.0861f, 1554.3759f), 1.47f);
        var bay = scene.GetBase(owner).CommandCore;
        var pose = new VehicleDockPose(new(454.8f, 6.23956f, 1550.5f), new(470, 6.17f, 1550.5f),
            new(485.2f, 6.11201f, 1550.5f), MathF.PI / 2, 3.2f, 1.6f, new(439.4f, 6.28666f, 1550.5f));
        entities.AddComponent(bay, new VehicleDockSlot(departing, 1, pose, owner));
        entities.AddComponent(departing, new VehicleDockVisit(bay, 1, VehicleDockStatus.Exiting, VehicleDockBlockReason.ExitBlocked, pose,
            ExitTurning: false, LaneEntered: true, DepartureDistance: 18.8f));
        Assert.True(scene.Terrain.TrySampleHeight(1005, 1649, out float ground));
        entities.AddComponent(beside, new MovementOrder(owner, new(1005, ground + 1.1f, 1649), SimulationTick.Zero, new(1)));

        for (int tick = 0; tick < 2400 && entities.HasComponent<VehicleDockSlot>(bay); tick++)
            scene.Simulation.AdvanceOneTick();

        Assert.False(entities.HasComponent<VehicleDockSlot>(bay),
            $"departing={entities.GetComponent<WorldTransform>(departing)}; beside={entities.GetComponent<WorldTransform>(beside)}");

        EntityId Place(UnitId unit, Vector3 position, float heading)
        {
            var truck = scene.UnitFactory.Create(units[unit], position, owner);
            entities.SetComponent(truck, new WorldTransform(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading), new(3.2f, 2.4f, 6.4f)));
            entities.SetComponent(truck, GroundMovementState.Stationary(heading));
            return truck;
        }
    }
}
