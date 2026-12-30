using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class CargoAutonomousFuelServiceTests
{
    private static readonly PlayerId Owner = new(1);

    [Fact]
    public void ADeferredFinalApproachClearsItsOccupiedBayBeforeWaitingForFuel()
    {
        var f = new Fixture(providerFuel: 0, initialFuel: 24.05);
        var entities = f.Simulation.Entities;
        entities.SetComponent(f.Truck, new UnitFuelState(f.DriveInventory, 120, 0.12));
        EntityId destination = entities.CreateEntity();
        entities.AddComponent(destination, new InventoryStorage(f.Inventories.CreateInventory(new InventorySpecification(500))));
        entities.AddComponent(destination, new WorldTransform(new(120, 0, 0), Quaternion.Identity, Vector3.One));
        var origin = f.Network.AddNode(f.Provider, Vector3.Zero, LogisticsNodeKind.StorageDepot,
            LogisticsNodeCapabilities.CargoSource | LogisticsNodeCapabilities.CargoDestination);
        var target = f.Network.AddNode(destination, new(120, 0, 0), LogisticsNodeKind.StorageDepot,
            LogisticsNodeCapabilities.CargoDestination);
        f.Network.AddEdge(origin, target, LogisticsTransportMode.GroundRoad, 120, 120, 100);
        f.Inventories.Add(f.ProviderInventory, ResourceIds.Steel, 40);
        f.Inventories.Reserve(f.ProviderInventory, ResourceIds.Steel, 40);
        var order = new CargoTransportOrder(origin, target, ResourceIds.Steel, 40, SimulationTick.Zero);
        Assert.True(f.Cargo.TryAssignOrder(entities, f.Truck, order, SimulationTick.Zero));
        var reservation = new CargoTransportReservation(new LogisticsTransportRequestId(77), f.ProviderInventory, ResourceIds.Steel, 40);
        entities.AddComponent(f.Truck, reservation);
        bool initialized = false;
        f.Simulation.RegisterSystem(new Callback(context =>
        {
            if (initialized) return;
            initialized = true;
            Assert.True(new VehicleDockingService().TryReserve(context, f.Truck, f.Provider, Owner, out var visit));
            entities.SetComponent(f.Truck, entities.GetComponent<WorldTransform>(f.Truck) with
            { Position = visit.Pose.Entry, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, visit.Pose.Heading) });
            entities.SetComponent(f.Truck, GroundMovementState.Stationary(visit.Pose.Heading));
            entities.SetComponent(f.Truck, visit with { Status = VehicleDockStatus.Approaching, LaneEntered = true });
            var movement = new MovementOrder(Owner, visit.Pose.Service, context.Tick, context.Tick,
                MovementOrderKind.LocalApproach, visit.Pose.Heading);
            entities.AddComponent(f.Truck, new CargoDeliveryFuelDeferral(movement, 26, 24.05, default, context.Tick));
        }));
        // Shorter than the minute after which a waiting truck may use its reserve.
        f.Simulation.RunTicks(1100, TestContext.Current.CancellationToken);
        Assert.False(entities.HasComponent<VehicleDockSlot>(f.Provider));
        Assert.Equal(order, entities.GetComponent<CargoTransportOrder>(f.Truck));
        Assert.Equal(reservation, entities.GetComponent<CargoTransportReservation>(f.Truck));
        Assert.Equal(40, f.Inventories.GetReservedQuantity(f.ProviderInventory, ResourceIds.Steel));
        Assert.Equal(0, f.Inventories.GetQuantity(f.ProviderInventory, ResourceIds.Fuel));
        Assert.InRange(f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel), 0.01, 24.049);
    }

    private sealed class Callback(Action<SimulationContext> action) : ISimulationSystem
    {
        public SimulationPhase Phase => SimulationPhase.AiDecisions;
        public void Execute(SimulationContext context) => action(context);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.1)]
    public void ATruckWithAnEmptyTankStillClearsTheExitOfTheBay(double fuel)
    {
        var f = new Fixture(providerFuel: 0, initialFuel: fuel);
        var entities = f.Simulation.Entities;
        bool left = false;
        f.Simulation.RegisterSystem(new Callback(context =>
        {
            if (left) return;
            left = true;
            var docks = new VehicleDockingService();
            Assert.True(docks.TryReserve(context, f.Truck, f.Provider, Owner, out var visit));
            entities.SetComponent(f.Truck, entities.GetComponent<WorldTransform>(f.Truck) with
            { Position = visit.Pose.Service, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, visit.Pose.Heading) });
            entities.SetComponent(f.Truck, GroundMovementState.Stationary(visit.Pose.Heading));
            entities.SetComponent(f.Truck, visit with { Status = VehicleDockStatus.Docked, LaneEntered = true });
            entities.AddComponent(f.Truck, new CargoFuelServiceState(f.Provider, CargoFuelServicePhase.Exiting,
                CargoFuelServiceReason.None, context.Tick));
        }));
        f.Simulation.RunTicks(1100, TestContext.Current.CancellationToken);
        Assert.False(entities.HasComponent<VehicleDockSlot>(f.Provider));
        Assert.InRange(f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel), 0, fuel);
    }

    [Fact]
    public void EmptyTruckAtOwnedDepotPhysicallyRefuelsWithoutCreatingFuel()
    {
        var f = new Fixture(providerFuel: 300, initialFuel: 0);
        double before = f.Inventories.GetQuantity(f.ProviderInventory, ResourceIds.Fuel);
        bool sawService = false;
        bool sawExclusiveDock = false;

        for (int tick = 0; tick < 2000; tick++)
        {
            f.Simulation.AdvanceOneTick();
            if (!f.Simulation.Entities.TryGetComponent(f.Truck, out CargoFuelServiceState state))
                continue;
            sawService = true;
            if (f.Simulation.Entities.TryGetComponent(f.Provider, out VehicleDockSlot slot))
            {
                sawExclusiveDock = true;
                Assert.Equal(f.Truck, slot.Truck);
            }
            if (state.Phase == CargoFuelServicePhase.Exiting &&
                f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel) > 0)
                break;
        }

        Assert.True(sawService);
        Assert.True(sawExclusiveDock);
        Assert.Equal(before - 120, f.Inventories.GetQuantity(f.ProviderInventory, ResourceIds.Fuel), 5);
        Assert.Equal(120, f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel), 5);
        Assert.Equal(0, f.Inventories.GetQuantity(f.CargoInventory, ResourceIds.Fuel));
    }

    [Fact]
    public void RefuelingKeepsCargoOrderAndStockReservationUnchanged()
    {
        var f = new Fixture(providerFuel: 300, initialFuel: 0);
        EntityId destination = f.Simulation.Entities.CreateEntity();
        var destinationInventory = f.Inventories.CreateInventory(new InventorySpecification(500));
        f.Simulation.Entities.AddComponent(destination, new InventoryStorage(destinationInventory));
        f.Simulation.Entities.AddComponent(destination, new WorldTransform(new(120, 0, 0),
            Quaternion.Identity, Vector3.One));
        var origin = f.Network.AddNode(f.Provider, Vector3.Zero, LogisticsNodeKind.StorageDepot,
            LogisticsNodeCapabilities.CargoSource | LogisticsNodeCapabilities.CargoDestination);
        var target = f.Network.AddNode(destination, new(120, 0, 0), LogisticsNodeKind.StorageDepot,
            LogisticsNodeCapabilities.CargoDestination);
        f.Network.AddEdge(origin, target, LogisticsTransportMode.GroundRoad,
            distanceMeters: 120, baseCost: 120, capacityPerSecond: 100);
        Assert.True(f.Inventories.Add(f.ProviderInventory, ResourceIds.Steel, 40).Succeeded);
        Assert.True(f.Inventories.Reserve(f.ProviderInventory, ResourceIds.Steel, 40).Succeeded);
        var order = new CargoTransportOrder(origin, target, ResourceIds.Steel, 40, SimulationTick.Zero);
        Assert.True(f.Cargo.TryAssignOrder(f.Simulation.Entities, f.Truck, order, SimulationTick.Zero));
        var reservation = new CargoTransportReservation(new LogisticsTransportRequestId(76),
            f.ProviderInventory, ResourceIds.Steel, 40);
        f.Simulation.Entities.AddComponent(f.Truck, reservation);

        for (int tick = 0; tick < 500 && f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel) < 120; tick++)
            f.Simulation.AdvanceOneTick();

        Assert.Equal(order, f.Simulation.Entities.GetComponent<CargoTransportOrder>(f.Truck));
        Assert.Equal(reservation, f.Simulation.Entities.GetComponent<CargoTransportReservation>(f.Truck));
        Assert.Equal(40, f.Inventories.GetReservedQuantity(f.ProviderInventory, ResourceIds.Steel));
        Assert.Equal(0, f.Inventories.GetQuantity(f.CargoInventory, ResourceIds.Steel));
        Assert.Equal(120, f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel), 5);

        for (int tick = 0; tick < 6000 &&
             f.Simulation.Entities.HasComponent<CargoTransportOrder>(f.Truck); tick++)
            f.Simulation.AdvanceOneTick();

        Assert.False(f.Simulation.Entities.HasComponent<CargoTransportOrder>(f.Truck));
        Assert.False(f.Simulation.Entities.HasComponent<CargoFuelServiceState>(f.Truck));
        Assert.Equal(40, f.Inventories.GetQuantity(destinationInventory, ResourceIds.Steel));
        Assert.Equal(0, f.Inventories.GetQuantity(f.CargoInventory, ResourceIds.Steel));
        Assert.Equal(0, f.Inventories.GetReservedQuantity(f.ProviderInventory, ResourceIds.Steel));
        Assert.Equal(1, f.Cargo.Metrics.CompletedOrderCount);
    }

    [Fact]
    public void ATruckThatWaitsForFuelInVainCrawlsOnAndRefuelsLater()
    {
        var f = new Fixture(providerFuel: 0, initialFuel: 0);
        var entities = f.Simulation.Entities;
        EntityId destination = entities.CreateEntity();
        var destinationInventory = f.Inventories.CreateInventory(new InventorySpecification(500));
        entities.AddComponent(destination, new InventoryStorage(destinationInventory));
        entities.AddComponent(destination, new WorldTransform(new(120, 0, 0), Quaternion.Identity, Vector3.One));
        var origin = f.Network.AddNode(f.Provider, Vector3.Zero, LogisticsNodeKind.StorageDepot,
            LogisticsNodeCapabilities.CargoSource | LogisticsNodeCapabilities.CargoDestination);
        var target = f.Network.AddNode(destination, new(120, 0, 0), LogisticsNodeKind.StorageDepot,
            LogisticsNodeCapabilities.CargoDestination);
        f.Network.AddEdge(origin, target, LogisticsTransportMode.GroundRoad,
            distanceMeters: 120, baseCost: 120, capacityPerSecond: 100);
        Assert.True(f.Inventories.Add(f.ProviderInventory, ResourceIds.Steel, 40).Succeeded);
        Assert.True(f.Cargo.TryAssignOrder(entities, f.Truck,
            new CargoTransportOrder(origin, target, ResourceIds.Steel, 40, SimulationTick.Zero), SimulationTick.Zero));

        f.Simulation.RunTicks(1100, TestContext.Current.CancellationToken);
        Assert.Equal(CargoFuelServicePhase.AwaitingFuelRescue, entities.GetComponent<CargoFuelServiceState>(f.Truck).Phase);
        for (int tick = 0; tick < 6000 && entities.HasComponent<CargoTransportOrder>(f.Truck); tick++)
            f.Simulation.AdvanceOneTick();
        Assert.Equal(40, f.Inventories.GetQuantity(destinationInventory, ResourceIds.Steel));
        Assert.Equal(0, f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel));
        Assert.True(entities.HasComponent<CargoFuelReserveRelease>(f.Truck));
    }

    [Fact]
    public void AnEmptyDepotEndsTheVisitOfATruckThatStillWaitsForItsTurn()
    {
        var f = new Fixture(providerFuel: 300, initialFuel: 20);
        var entities = f.Simulation.Entities;
        entities.SetComponent(f.Truck, entities.GetComponent<WorldTransform>(f.Truck) with { Position = new(-60, 1, 14) });
        entities.AddComponent(f.Truck, new CargoFuelServiceState(f.Provider, CargoFuelServicePhase.ToProvider,
            CargoFuelServiceReason.None, f.Simulation.CurrentTick));
        Assert.True(f.Inventories.Remove(f.ProviderInventory, ResourceIds.Fuel, 300).Succeeded);
        f.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.False(entities.HasComponent<VehicleDockVisit>(f.Truck));
        Assert.False(entities.TryGetComponent(f.Truck, out CargoFuelServiceState service) && service.Phase == CargoFuelServicePhase.ToProvider);
    }

    [Fact]
    public void ATruckWithBarelyTooLittleFuelStillSetsOffToRefuel()
    {
        // Captured from a match: the bay was in reach, the waiting place behind it was not.
        // The truck asked for the same route every tick and stood there until the end.
        double length = Drive(50, ticks: 40, out _);
        Assert.InRange(length, 200, 2500);
        Drive(length * 0.02 - 0.1, ticks: 6000, out double fuel);
        Assert.InRange(fuel, 100, 120);

        static double Drive(double initialFuel, int ticks, out double fuel)
        {
            using var scene = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
            var entities = scene.Simulation.Entities;
            InventoryId stock = entities.GetComponent<InventoryStorage>(scene.GetBase(Owner).CommandCore).InventoryId;
            Assert.True(scene.Inventories.Add(stock, ResourceIds.Fuel, 300).Succeeded);
            Assert.True(scene.Terrain.TrySampleHeight(1305.1f, 965.8f, out float ground));
            var truck = scene.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck],
                new(1305.1f, ground + 1.1f, 965.8f), Owner);
            InventoryId tank = entities.GetComponent<UnitFuelState>(truck).InventoryId;
            Assert.True(scene.Inventories.Remove(tank, ResourceIds.Fuel, scene.Inventories.GetQuantity(tank, ResourceIds.Fuel) - initialFuel).Succeeded);
            double length = 0;
            for (int tick = 0; tick < ticks && scene.Inventories.GetQuantity(tank, ResourceIds.Fuel) < 100; tick++)
            {
                scene.Simulation.AdvanceOneTick();
                if (length == 0 && entities.TryGetComponent(truck, out NavigationRouteState route))
                    length = route.Path.Diagnostics.RouteLengthMeters;
            }
            fuel = scene.Inventories.GetQuantity(tank, ResourceIds.Fuel);
            return length;
        }
    }

    [Fact]
    public void UnreachableOrEmptyProviderReportsRescueInsteadOfIdleOrFreeFuel()
    {
        var f = new Fixture(providerFuel: 0, initialFuel: 0);
        for (int tick = 0; tick < 100; tick++) f.Simulation.AdvanceOneTick();
        CargoFuelServiceState service = f.Simulation.Entities.GetComponent<CargoFuelServiceState>(f.Truck);
        Assert.Equal(CargoFuelServicePhase.AwaitingFuelRescue, service.Phase);
        Assert.Equal(CargoFuelServiceReason.NoEligibleProvider, service.Reason);
        Assert.Equal(0, f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel));
        Assert.False(f.Simulation.Entities.HasComponent<VehicleDockSlot>(f.Provider));
    }

    [Fact]
    public void OtherPlayerFuelCannotRefillCargoTruck()
    {
        var f = new Fixture(providerFuel: 300, initialFuel: 0, providerOwner: new(2));
        for (int tick = 0; tick < 100; tick++) f.Simulation.AdvanceOneTick();
        var status = f.Simulation.Entities.GetComponent<CargoFuelServiceState>(f.Truck);
        Assert.Equal(CargoFuelServicePhase.AwaitingFuelRescue, status.Phase);
        Assert.Equal(0, f.Inventories.GetQuantity(f.DriveInventory, ResourceIds.Fuel));
        Assert.Equal(300, f.Inventories.GetQuantity(f.ProviderInventory, ResourceIds.Fuel));
    }

    private sealed class Fixture
    {
        public Fixture(double providerFuel, double initialFuel, PlayerId providerOwner = default)
        {
            if (!providerOwner.IsSpecified) providerOwner = Owner;
            Network = new LogisticsNetwork();
            Cargo = new CargoTransportSystem(Network, Inventories);
            Simulation.RegisterSystem(new GroundMovementSystem());
            Simulation.RegisterSystem(new BattlefieldSupplySystem(Inventories));
            Simulation.RegisterSystem(Cargo);

            ProviderInventory = Inventories.CreateInventory(new InventorySpecification(1000));
            Assert.True(Inventories.Add(ProviderInventory, ResourceIds.Fuel, providerFuel).Succeeded);
            Provider = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(Provider, new WorldTransform(Vector3.Zero,
                Quaternion.Identity, Vector3.One));
            Simulation.Entities.AddComponent(Provider, new CompletedBuilding(
                BuildingIds.SupplyDepot, providerOwner, SimulationTick.Zero));
            Simulation.Entities.AddComponent(Provider, new InventoryStorage(ProviderInventory));
            Simulation.Entities.AddComponent(Provider, new BuildingLoadingDock(new(0, 0, 14),
                Vector3.UnitX, 18));
            Simulation.Entities.AddComponent(Provider, new SupplyDepot(ProviderInventory, providerOwner));
            Simulation.Entities.AddComponent(Provider, new SupplyProvider(ProviderInventory, providerOwner, 30));

            Truck = CargoTruckFactory.Create(Simulation.Entities, Inventories,
                new Vector3(0, 1, 14), Owner, Cargo);
            var position = Simulation.Entities.GetComponent<WorldTransform>(Truck);
            Simulation.Entities.SetComponent(Truck, position with
            {
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)
            });
            Simulation.Entities.SetComponent(Truck, GroundMovementState.Stationary(MathF.PI / 2));
            DriveInventory = Inventories.CreateInventory(new InventorySpecification(120));
            Assert.True(Inventories.Add(DriveInventory, ResourceIds.Fuel, initialFuel).Succeeded);
            Simulation.Entities.AddComponent(Truck, new UnitFuelState(DriveInventory, 120, 0.01));
            CargoInventory = Simulation.Entities.GetComponent<CargoTransport>(Truck).CargoInventory;
        }

        public SimulationCoordinator Simulation { get; } = new();
        public InventoryStore Inventories { get; } = new();
        public LogisticsNetwork Network { get; }
        public CargoTransportSystem Cargo { get; }
        public EntityId Provider { get; }
        public EntityId Truck { get; }
        public InventoryId ProviderInventory { get; }
        public InventoryId DriveInventory { get; }
        public InventoryId CargoInventory { get; }
    }
}
