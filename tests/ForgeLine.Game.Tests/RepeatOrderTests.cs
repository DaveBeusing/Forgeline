using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class RepeatOrderTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void TheFactoryPaysEveryUnitWaitsForMaterialWithoutHoldingAnyAndGoesOn()
    {
        var factory = new Factory(units: 2);
        factory.Submit(PlayerUnitProductionActionCommand.SetRepeat(Blue, factory.Entity, UnitIds.ScoutVehicle, default));
        factory.Run(2 * Factory.Scout.ProductionTicks + 5);
        Assert.Equal(2, factory.Built);
        Assert.All(Factory.Scout.Costs, cost => Assert.Equal(0, factory.Inventories.GetQuantity(factory.Stock, cost.ResourceId)));
        Assert.Equal(UnitProductionBlockReason.NoInput, factory.State.BlockReason);
        Assert.Equal(0, factory.Entities.GetComponentCount<UnitProductionRequest>());

        // One material alone changes nothing and stays free for others.
        UnitResourceCost first = Factory.Scout.Costs[0];
        factory.Inventories.Add(factory.Stock, first.ResourceId, first.Quantity);
        factory.Run(20);
        Assert.Equal(first.Quantity, factory.Inventories.GetAvailableQuantity(factory.Stock, first.ResourceId));
        foreach (UnitResourceCost cost in Factory.Scout.Costs.Skip(1)) factory.Inventories.Add(factory.Stock, cost.ResourceId, cost.Quantity);
        factory.Run(Factory.Scout.ProductionTicks + 2);
        Assert.Equal(3, factory.Built);
    }

    [Fact]
    public void OtherOrdersGoFirstAndCancellingTheRepeatedUnitEndsIt()
    {
        var factory = new Factory(units: 8);
        factory.Submit(PlayerUnitProductionActionCommand.SetRepeat(Blue, factory.Entity, UnitIds.ScoutVehicle, default));
        factory.Run(5);
        factory.Submit(PlayerUnitProductionActionCommand.Queue(Blue, factory.Entity, UnitIds.ScoutVehicle, default, count: 5));
        factory.Run(1);
        Assert.Equal(6, factory.Entities.GetComponentCount<UnitProductionRequest>());
        factory.Run(5 * Factory.Scout.ProductionTicks);
        Assert.Equal(5, factory.Built);
        factory.Run(Factory.Scout.ProductionTicks + 5);
        Assert.Equal(6, factory.Built);
        EntityId running = factory.State.ActiveRequest;
        Assert.Equal(running, factory.Entities.GetComponent<RepeatOrder>(factory.Entity).Request);
        factory.Submit(PlayerUnitProductionActionCommand.Cancel(Blue, running, default));
        factory.Run(3);
        Assert.False(factory.Entities.HasComponent<RepeatOrder>(factory.Entity));
        Assert.Equal(UnitProductionStatus.Idle, factory.State.Status);
        Assert.All(Factory.Scout.Costs, cost => Assert.Equal(2 * cost.Quantity, factory.Inventories.GetAvailableQuantity(factory.Stock, cost.ResourceId)));
    }

    [Fact]
    public void OnlyTheOwnerSetsItAndOnlyForAUnitThatTheFactoryBuilds()
    {
        var factory = new Factory(units: 2);
        PlayerUnitProductionActionCommand foreign = factory.Submit(PlayerUnitProductionActionCommand.SetRepeat(Red, factory.Entity, UnitIds.ScoutVehicle, default));
        factory.Run(1);
        Assert.False(foreign.Accepted);
        foreach (UnitId wrong in (UnitId[])[UnitIds.RifleSquad, UnitIds.AssaultTank])
        {
            factory.Submit(PlayerUnitProductionActionCommand.SetRepeat(Blue, factory.Entity, wrong, default));
            factory.Run(3);
            Assert.Equal(UnitId.None, RepeatOrder.Of(factory.Entities, factory.Entity));
        }

        factory.Submit(PlayerUnitProductionActionCommand.SetRepeat(Blue, factory.Entity, UnitIds.ScoutVehicle, default));
        factory.Run(3);
        factory.Submit(PlayerUnitProductionActionCommand.SetRepeat(Blue, factory.Entity, UnitId.None, default));
        factory.Run(Factory.Scout.ProductionTicks + 5);
        Assert.Equal(1, factory.Built);
        Assert.Throws<ArgumentOutOfRangeException>(() => PlayerUnitProductionActionCommand.Queue(Blue, factory.Entity, UnitIds.ScoutVehicle, default, count: RepeatOrder.MaximumBatch + 1));
    }

    [Fact]
    public void SaveAndReplayKeepTheRepeatOrderAndTheBatch()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7689);
        MatchComposition basis = settings.Composition;
        EntityId facility = default;
        MatchComposition composition = basis with { Key = "repeat-order", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            SkirmishStartingBase result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            InventoryId inventory = inventories.CreateInventory(new InventorySpecification(1000));
            facility = entities.CreateEntity();
            entities.AddComponent(facility, new UnitProductionFacility(inventory, UnitProductionCapability.Vehicle, Blue, Vector3.Zero, SimulationTick.Zero));
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        SimulationTick next = original.Simulation.CurrentTick.Next();
        original.Simulation.SubmitCommand(PlayerUnitProductionActionCommand.SetRepeat(Blue, facility, UnitIds.ScoutVehicle, original.Simulation.CurrentTick), next);
        original.Simulation.SubmitCommand(PlayerUnitProductionActionCommand.Queue(Blue, facility, UnitIds.ScoutVehicle, original.Simulation.CurrentTick, count: 5), next);
        original.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        MatchReplayData replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(original)));
        using MatchRuntime restored = MatchPersistenceService.Restore(save, Resolve), replayed = MatchPersistenceService.PlayReplay(replay, Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(UnitIds.ScoutVehicle, RepeatOrder.Of(runtime.Simulation.Entities, facility));
            int orders = 0;
            foreach (EntityId request in runtime.Simulation.Entities.Query<UnitProductionRequest>())
                if (runtime.Simulation.Entities.GetComponent<UnitProductionRequest>(request).Facility == facility) orders++;
            Assert.Equal(5, orders);
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }
    }

    [Fact]
    public void EveryUnitHasTheGroupOfItsTask()
    {
        Dictionary<UnitId, UnitGroup> groups = DirectorateContent.CreateUnitCatalog().Definitions.ToDictionary(unit => unit.Id, UnitGroups.Of);
        Assert.All(groups, entry => Assert.True(Enum.IsDefined(entry.Value)));
        Assert.Equal(UnitGroups.Count, Enum.GetValues<UnitGroup>().Length);
        (UnitId, UnitGroup)[] expected = [(UnitIds.RifleSquad, UnitGroup.Infantry), (UnitIds.ScoutVehicle, UnitGroup.LightVehicle), (UnitIds.PatrolVehicle, UnitGroup.LightVehicle),
            (UnitIds.MissileCarrier, UnitGroup.LightVehicle), (UnitIds.AssaultTank, UnitGroup.Tank), (UnitIds.MobileArtillery, UnitGroup.Tank), (UnitIds.TroopTruck, UnitGroup.Transport),
            (UnitIds.InfantryFightingVehicle, UnitGroup.Transport), (UnitIds.CargoTruck, UnitGroup.Transport), (UnitIds.FlakTank, UnitGroup.AirDefence)];
        Assert.All(expected, entry => Assert.Equal(entry.Item2, groups[entry.Item1]));
    }

    private sealed class Factory
    {
        internal static readonly UnitDefinition Scout = DirectorateContent.CreateUnitCatalog()[UnitIds.ScoutVehicle];
        private readonly SimulationCoordinator _simulation = new();

        internal Factory(int units)
        {
            Stock = Inventories.CreateInventory(new InventorySpecification(100_000));
            foreach (UnitResourceCost cost in Scout.Costs) Assert.True(Inventories.Add(Stock, cost.ResourceId, cost.Quantity * units).Succeeded);
            var builder = new UnitFactory(Entities, Inventories, new CargoTransportSystem(new LogisticsNetwork(), Inventories));
            _simulation.RegisterSystem(new UnitProductionSystem(DirectorateContent.CreateUnitCatalog(), Inventories, builder));
            Entity = Entities.CreateEntity();
            Entities.AddComponent(Entity, new WorldTransform(new(50, 0, 50), Quaternion.Identity, new(20, 10, 20)));
            Entities.AddComponent(Entity, new UnitProductionFacility(Stock, UnitProductionCapability.Vehicle, Blue, new(0, 0, 18), SimulationTick.Zero));
            Entities.AddComponent(Entity, new PowerConsumer(40, allocatedPower: 40, state: PowerOperationalState.Powered));
        }

        internal EntityRegistry Entities => _simulation.Entities;
        internal InventoryStore Inventories { get; } = new();
        internal InventoryId Stock { get; }
        internal EntityId Entity { get; }
        internal UnitProductionFacility State => Entities.GetComponent<UnitProductionFacility>(Entity);
        internal int Built => (int)State.CompletedUnits;

        internal PlayerUnitProductionActionCommand Submit(PlayerUnitProductionActionCommand command)
        {
            _simulation.SubmitCommand(command, _simulation.CurrentTick.Next());
            return command;
        }

        internal void Run(uint ticks) => _simulation.RunTicks(ticks, TestContext.Current.CancellationToken);
    }
}
