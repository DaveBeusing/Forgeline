using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AutomatedDistributionSystemTests
{
    private static readonly PlayerId LocalPlayer = new(1);
    private static readonly FactionId LocalFaction = new(1);

    [Fact]
    public void OutstandingRequestTracksPolicyPriorityAfterTheMinimumIsCovered()
    {
        var fixture = CreateFixture(sourceQuantity: 100);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 80, 100, LogisticsStockPriority.Critical);
        fixture.Simulation.AdvanceOneTick();
        Assert.Equal(LogisticsStockPriority.Critical, Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests).Priority);
        foreach (var entity in fixture.Simulation.Entities.Query<LogisticsStockPolicy>())
            fixture.Simulation.Entities.SetComponent(entity, new LogisticsStockPolicy(fixture.DestinationEntity,
                ResourceIds.FerrousOre, 20, 80, 100, LogisticsStockPriority.High));
        fixture.Simulation.AdvanceOneTick();
        var request = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsStockPriority.High, request.Priority);
        Assert.Equal(80, request.RequestedQuantity);
    }

    [Fact]
    public void ChangingStockPriorityDoesNotReprioritizeAnAssignedShipment()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 80, 100, LogisticsStockPriority.High);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.AdvanceOneTick();
        var assigned = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestState.Assigned, assigned.State);
        Assert.Equal(LogisticsStockPriority.High, assigned.Priority);
        Assert.Equal(truck, assigned.AssignedTruck);

        EntityId policyEntity = EntityId.Invalid;
        foreach (EntityId candidate in fixture.Simulation.Entities.Query<LogisticsStockPolicy>())
        {
            policyEntity = candidate;
            break;
        }
        Assert.True(policyEntity.IsValid);
        fixture.Simulation.Entities.SetComponent(
            policyEntity,
            new LogisticsStockPolicy(
                fixture.DestinationEntity, ResourceIds.FerrousOre,
                20, 80, 100, LogisticsStockPriority.Low));
        fixture.Simulation.AdvanceOneTick();

        var shipment = fixture.Distribution.LastDebugSnapshot.Requests
            .Single(request => request.RequestId == assigned.RequestId);
        Assert.True(shipment.State is LogisticsTransportRequestState.Assigned or
            LogisticsTransportRequestState.InTransit);
        Assert.Equal(LogisticsStockPriority.High, shipment.Priority);
        Assert.Equal(LogisticsStockPriority.High, shipment.EffectivePriority);
        Assert.Equal(truck, shipment.AssignedTruck);
        Assert.Equal(100, fixture.TotalConservedQuantity(truck));
        Assert.Equal(LogisticsStockPriority.Low,
            fixture.Simulation.Entities.GetComponent<LogisticsStockPolicy>(policyEntity).Priority);
    }

    [Fact]
    public void WaitingLowPriorityDemandReportsItsAgedSchedulingClass()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 0.0);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 80, 100, LogisticsStockPriority.Low);
        fixture.Simulation.RunTicks(61, TestContext.Current.CancellationToken);

        var request = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestState.RetryPending, request.State);
        Assert.Equal(LogisticsStockPriority.Low, request.Priority);
        Assert.Equal(LogisticsStockPriority.High, request.EffectivePriority);
        Assert.Equal(0, fixture.Distribution.Metrics.CommittedDispatchCountThisTick);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedTruckCanBeReassignedOnlyWhenItsCargoIsEmpty(bool hasCargo)
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, 20.0, 60.0, 100.0, LogisticsStockPriority.Normal);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        CargoTransport transport = fixture.Simulation.Entities.GetComponent<CargoTransport>(truck);
        fixture.Simulation.AdvanceOneTick();
        Assert.True(fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck));
        Assert.True(fixture.Simulation.Entities.HasComponent<CargoTransportReservation>(truck));
        if (hasCargo)
        {
            Assert.True(fixture.Inventories.Add(transport.CargoInventory, ResourceIds.FerrousOre, 10.0).Succeeded);
        }
        fixture.Simulation.Entities.SetComponent(truck, CargoTransportRuntimeState.Idle with
        {
            Lifecycle = CargoTransportLifecycleState.Failed,
            FailureReason = CargoTransportFailureReason.TransferFailed
        });
        double total = fixture.TotalConservedQuantity(truck);

        fixture.Simulation.RunTicks(600, TestContext.Current.CancellationToken);

        Assert.Equal(hasCargo ? 0.0 : 60.0,
            fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(total, fixture.TotalConservedQuantity(truck));
        Assert.Equal(hasCargo ? 10.0 : 0.0,
            fixture.Inventories.GetQuantity(transport.CargoInventory, ResourceIds.FerrousOre));
    }

    [Fact]
    public void ATruckWithoutAnOrderBringsItsGoodsToTheNextPlaceThatWaits()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 0.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, 20.0, 60.0, 100.0, LogisticsStockPriority.Normal);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        // What a truck looks like after its way was blocked: no order, but the load is still on board.
        InventoryId cargo = fixture.Simulation.Entities.GetComponent<CargoTransport>(truck).CargoInventory;
        Assert.True(fixture.Inventories.Add(cargo, ResourceIds.FerrousOre, 60.0).Succeeded);

        fixture.Simulation.RunTicks(1_200, TestContext.Current.CancellationToken);

        Assert.Equal(60.0, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(0.0, fixture.Inventories.GetQuantity(cargo, ResourceIds.FerrousOre));
        Assert.Equal(1, fixture.Distribution.Metrics.CompletedRequestCount);
    }

    [Fact]
    public void ReplenishesDestinationToConfiguredTargetThroughPhysicalTruck()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);
        EntityId truck =
            fixture.CreateTruck(fixture.SourcePosition);

        double conservedBefore =
            fixture.TotalConservedQuantity(truck);

        RunUntil(
            fixture,
            () =>
                fixture.Inventories.GetQuantity(
                    fixture.DestinationInventory,
                    ResourceIds.FerrousOre) >= 60.0 &&
                fixture.Distribution.Metrics.CompletedRequestCount >= 1,
            maximumTicks: 600);

        double conservedAfter =
            fixture.TotalConservedQuantity(truck);

        Assert.Equal(conservedBefore, conservedAfter);
        Assert.Equal(
            40.0,
            fixture.Inventories.GetQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            60.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            0.0,
            fixture.Inventories.GetReservedQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            1L,
            fixture.Distribution.Metrics.CompletedRequestCount);
    }

    [Fact]
    public void AnAutomaticDeliveryDoesNotWaitForeverAtAFullBuilding()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 500.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        InventoryId cargo = fixture.Simulation.Entities.GetComponent<CargoTransport>(truck).CargoInventory;
        fixture.AddPolicy(fixture.DestinationEntity, 20, 40, 40, LogisticsStockPriority.High);
        for (int tick = 0; tick < 2_000 && fixture.Inventories.GetTotalQuantity(cargo) == 0; tick++)
            fixture.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.True(fixture.Inventories.GetTotalQuantity(cargo) > 0);

        // The building fills up by other means while the truck is on its way. The source still has room.
        double missing = 40.0 - fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre);
        Assert.True(fixture.Inventories.Add(fixture.DestinationInventory, ResourceIds.FerrousOre, missing).Succeeded);
        fixture.Simulation.RunTicks(3_000, TestContext.Current.CancellationToken);

        Assert.Equal(0, fixture.Inventories.GetTotalQuantity(cargo));
        Assert.Equal(500.0, fixture.Inventories.GetQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        Assert.False(fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck));
    }

    [Theory]
    [InlineData(true, 20.0)]
    [InlineData(false, 0.0)]
    public void ALoadedTruckThatLostItsOrderBringsItsLoadToABuildingWithRoom(bool wasDelivering, double delivered)
    {
        // The source is full, so only the other depot has room.
        DistributionFixture fixture = CreateFixture(sourceQuantity: 1_000.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        InventoryId cargo = fixture.Simulation.Entities.GetComponent<CargoTransport>(truck).CargoInventory;
        Assert.True(fixture.Inventories.Add(cargo, ResourceIds.FerrousOre, 20).Succeeded);
        CargoTransportRuntimeState idle = CargoTransportRuntimeState.Idle with { StateChangedAtTick = new SimulationTick(wasDelivering ? 1UL : 0UL) };
        if (fixture.Simulation.Entities.HasComponent<CargoTransportRuntimeState>(truck)) fixture.Simulation.Entities.SetComponent(truck, idle);
        else fixture.Simulation.Entities.AddComponent(truck, idle);

        fixture.Simulation.RunTicks(900, TestContext.Current.CancellationToken);

        Assert.Equal(delivered, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(20.0 - delivered, fixture.Inventories.GetTotalQuantity(cargo));
        Assert.Equal(1_000.0, fixture.Inventories.GetQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void ATruckLeavesWithAFullLoadOnAnOrdinaryRoad(bool largerBed)
    {
        // A road that carries 120 each second once cut every load to 120, whatever the truck could hold.
        DistributionFixture fixture = CreateFixture(sourceQuantity: 900);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode, capacityPerSecond: 120);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 800, 900, LogisticsStockPriority.Normal);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        CargoTransport transport = fixture.Simulation.Entities.GetComponent<CargoTransport>(truck);
        double capacity = DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck].CargoCapacity * (largerBed ? 1.5 : 1);
        fixture.Inventories.RaiseTotalCapacity(transport.CargoInventory, capacity);
        fixture.Simulation.Entities.SetComponent(truck, new CargoTransport(transport.CargoInventory, capacity, transport.Owner));

        fixture.Simulation.AdvanceOneTick();

        Assert.Equal(capacity, fixture.Simulation.Entities.GetComponent<CargoTransportOrder>(truck).RequestedQuantity);
    }

    [Fact]
    public void ShipmentQuantityRespectsRouteThroughputWindow()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode,
            capacityPerSecond: 40.0);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 80.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);
        _ = fixture.CreateTruck(
            fixture.SourcePosition);

        RunUntil(
            fixture,
            () =>
                fixture.Inventories.GetQuantity(
                    fixture.DestinationInventory,
                    ResourceIds.FerrousOre) >= 80.0 &&
                fixture.Distribution.Metrics.CompletedRequestCount >= 1,
            maximumTicks: 1_200);

        Assert.Equal(
            80.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            20.0,
            fixture.Inventories.GetQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            1L,
            fixture.Distribution.Metrics.CompletedRequestCount);
    }

    [Fact]
    public void ResupplyingTruckIsNotDispatchedForCargo()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);
        EntityId truck =
            fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.Entities.AddComponent(
            truck,
            new ResupplyOrder(
                fixture.DestinationEntity,
                SimulationTick.Zero,
                SimulationTick.Zero));

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel request =
            Assert.Single(
                fixture.Distribution.LastDebugSnapshot.Requests);

        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            request.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoTruckAvailable,
            request.FailureReason);
        Assert.False(
            fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(
                truck));
    }

    [Fact]
    public void DoesNotSourceCargoFromAnotherFaction()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 0.0);

        EntityId foreignSource =
            fixture.CreateStorageNode(
                new Vector3(28.0f, 0.0f, 4.0f),
                new FactionId(2),
                out InventoryId foreignInventory,
                out LogisticsNodeId foreignNode);
        _ = foreignSource;

        Assert.True(
            fixture.Inventories.Add(
                foreignInventory,
                ResourceIds.FerrousOre,
                100.0).Succeeded);

        fixture.Connect(
            foreignNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);
        _ = fixture.CreateTruck(
            fixture.SourcePosition);

        fixture.Simulation.RunTicks(
            200,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            0.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            100.0,
            fixture.Inventories.GetQuantity(
                foreignInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            0L,
            fixture.Distribution.Metrics.CompletedRequestCount);
    }

    [Fact]
    public void TargetLargerThanTruckCapacityUsesMultiplePhysicalShipments()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 300.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 220.0,
            maximum: 300.0,
            LogisticsStockPriority.Normal);
        EntityId truck =
            fixture.CreateTruck(fixture.SourcePosition);

        double conservedBefore =
            fixture.TotalConservedQuantity(truck);

        RunUntil(
            fixture,
            () =>
                fixture.Inventories.GetQuantity(
                    fixture.DestinationInventory,
                    ResourceIds.FerrousOre) >= 220.0 &&
                fixture.Distribution.Metrics.CompletedRequestCount >= 1,
            maximumTicks: 1_800);

        Assert.Equal(
            conservedBefore,
            fixture.TotalConservedQuantity(truck));
        Assert.Equal(
            220.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            80.0,
            fixture.Inventories.GetQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            1L,
            fixture.Distribution.Metrics.CompletedRequestCount);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(6, 3)]
    public void UpToHalfOfTheTrucksBringTheSameMaterialWhileMuchOfItIsMissing(int trucks, int together)
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 900);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, minimum: 20, target: 800, maximum: 900, LogisticsStockPriority.Normal);
        EntityId[] fleet = Enumerable.Range(0, trucks).Select(_ => fixture.CreateTruck(fixture.SourcePosition)).ToArray();

        int most = 0;
        for (int tick = 0; tick < 6_000; tick++)
        {
            fixture.Simulation.AdvanceOneTick();
            most = Math.Max(most, fleet.Count(truck => fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck)));
        }

        Assert.Equal(together, most);
        // The goods on the road count, so the last trucks bring no more than the rest.
        Assert.Equal(800, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(100, fixture.Inventories.GetQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
    }

    [Fact]
    public void RepeatedDeficitDetectionCoalescesWithoutDuplicateRequests()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);

        fixture.Simulation.RunTicks(
            100,
            TestContext.Current.CancellationToken);

        Assert.Single(
            fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            fixture.Distribution.LastDebugSnapshot.Requests[0].State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoTruckAvailable,
            fixture.Distribution.LastDebugSnapshot.Requests[0].FailureReason);
        Assert.Equal(
            0.0,
            fixture.Inventories.GetReservedQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
    }

    [Fact]
    public void DestroyedAssignedTruckReleasesSourceReservation()
    {
        DistributionFixture fixture =
            CreateFixture(
                sourceQuantity: 100.0,
                destinationPosition:
                    new Vector3(52.0f, 0.0f, 4.0f));

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);

        EntityId truck =
            fixture.CreateTruck(
                new Vector3(52.0f, 0.0f, 24.0f));

        fixture.Simulation.AdvanceOneTick();

        Assert.Equal(
            60.0,
            fixture.Inventories.GetReservedQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.True(
            fixture.Simulation.Entities.DestroyEntity(truck));

        fixture.Simulation.AdvanceOneTick();

        Assert.Equal(
            0.0,
            fixture.Inventories.GetReservedQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            fixture.Distribution.LastDebugSnapshot.Requests[0].State);
    }

    [Fact]
    public void HigherPriorityDeficitReceivesSingleAvailableTruckFirst()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 200.0);

        EntityId lowDestination =
            fixture.CreateStorageNode(
                new Vector3(52.0f, 0.0f, 20.0f),
                out InventoryId lowInventory,
                out LogisticsNodeId lowNode);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.Connect(
            fixture.SourceNode,
            lowNode);

        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 10.0,
            target: 40.0,
            maximum: 80.0,
            LogisticsStockPriority.Critical);
        fixture.AddPolicy(
            lowDestination,
            minimum: 10.0,
            target: 40.0,
            maximum: 80.0,
            LogisticsStockPriority.Low);

        _ = lowInventory;
        fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel critical =
            fixture.Distribution.LastDebugSnapshot.Requests
                .Single(
                    request =>
                        request.Destination ==
                        fixture.DestinationNode);
        LogisticsTransportRequestReadModel low =
            fixture.Distribution.LastDebugSnapshot.Requests
                .Single(
                    request =>
                        request.Destination ==
                        lowNode);

        Assert.Equal(
            LogisticsTransportRequestState.Assigned,
            critical.State);
        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            low.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoTruckAvailable,
            low.FailureReason);
    }

    [Fact]
    public void CriticalDeficitCanConsumeLowerPrioritySourceReserve()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.SourceEntity,
            minimum: 20.0,
            target: 80.0,
            maximum: 100.0,
            LogisticsStockPriority.High);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 10.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Critical);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);

        RunUntil(
            fixture,
            () => fixture.Inventories.GetQuantity(
                    fixture.DestinationInventory,
                    ResourceIds.FerrousOre) >= 60.0,
            maximumTicks: 600);

        Assert.Equal(
            60.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            40.0,
            fixture.Inventories.GetQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(100.0, fixture.TotalConservedQuantity(truck));
    }

    [Fact]
    public void CriticalDeficitPreservesEqualPrioritySourceReserve()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.SourceEntity,
            minimum: 20.0,
            target: 80.0,
            maximum: 100.0,
            LogisticsStockPriority.Critical);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 10.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Critical);
        _ = fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.RunTicks(
            600,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            20.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            80.0,
            fixture.Inventories.GetQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
    }

    [Fact]
    public void AgingDoesNotPromoteLowerPriorityDemandAheadOfCriticalRecovery()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 200.0);

        EntityId lowDestination =
            fixture.CreateStorageNode(
                new Vector3(52.0f, 0.0f, 20.0f),
                out _,
                out LogisticsNodeId lowNode);
        fixture.Connect(
            fixture.SourceNode,
            lowNode);
        fixture.AddPolicy(
            lowDestination,
            minimum: 10.0,
            target: 40.0,
            maximum: 80.0,
            LogisticsStockPriority.Low);

        fixture.Simulation.RunTicks(
            60,
            TestContext.Current.CancellationToken);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 10.0,
            target: 40.0,
            maximum: 80.0,
            LogisticsStockPriority.Critical);
        fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel low =
            fixture.Distribution.LastDebugSnapshot.Requests
                .Single(
                    request =>
                        request.Destination == lowNode);
        LogisticsTransportRequestReadModel critical =
            fixture.Distribution.LastDebugSnapshot.Requests
                .Single(
                    request =>
                        request.Destination ==
                        fixture.DestinationNode);

        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            low.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoTruckAvailable,
            low.FailureReason);
        Assert.Equal(
            LogisticsTransportRequestState.Assigned,
            critical.State);
    }

    [Fact]
    public void AgingStillPromotesLowPriorityDemandToCompeteWithHighDemand()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 200.0);

        EntityId lowDestination =
            fixture.CreateStorageNode(
                new Vector3(52.0f, 0.0f, 20.0f),
                out _,
                out LogisticsNodeId lowNode);
        fixture.Connect(
            fixture.SourceNode,
            lowNode);
        fixture.AddPolicy(
            lowDestination,
            minimum: 10.0,
            target: 40.0,
            maximum: 80.0,
            LogisticsStockPriority.Low);

        fixture.Simulation.RunTicks(
            60,
            TestContext.Current.CancellationToken);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 10.0,
            target: 40.0,
            maximum: 80.0,
            LogisticsStockPriority.High);
        fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel low =
            fixture.Distribution.LastDebugSnapshot.Requests
                .Single(
                    request =>
                        request.Destination == lowNode);
        LogisticsTransportRequestReadModel high =
            fixture.Distribution.LastDebugSnapshot.Requests
                .Single(
                    request =>
                        request.Destination ==
                        fixture.DestinationNode);

        Assert.Equal(
            LogisticsTransportRequestState.Assigned,
            low.State);
        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            high.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoTruckAvailable,
            high.FailureReason);
    }

    [Fact]
    public void DeliveredBulkLoadYieldsToNewCriticalDemand()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 1_000.0);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, 20.0, 600.0, 800.0, LogisticsStockPriority.Low);
        fixture.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();
        EntityId critical = fixture.CreateStorageNode(new Vector3(52.0f, 0.0f, 20.0f), out _, out LogisticsNodeId criticalNode);
        fixture.Connect(fixture.SourceNode, criticalNode);
        fixture.AddPolicy(critical, 10.0, 40.0, 80.0, LogisticsStockPriority.Critical);
        RunUntil(fixture, () => fixture.Cargo.Metrics.CompletedOrderCount == 1, maximumTicks: 600);
        fixture.Simulation.AdvanceOneTick();

        Assert.Equal(criticalNode,
            fixture.Simulation.Entities.GetComponent<CargoTransportOrder>(truck).Destination);
        Assert.InRange(fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre), 1.0, 599.0);
    }

    [Theory]
    [InlineData(true, 3.0, true)]
    [InlineData(true, 0.5, false)]
    [InlineData(false, 3.0, false)]
    public void RefineryInputCanUseFuelReserveButStillRequiresEnoughForTheTrip(
        bool refinery, double fuelQuantity, bool shouldDispatch)
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 0.0);
        Assert.True(fixture.Inventories.Add(fixture.SourceInventory, ResourceIds.Volatiles, 80.0).Succeeded);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        if (refinery)
        {
            InventoryId output = fixture.Inventories.CreateInventory(new InventorySpecification(200.0));
            fixture.Simulation.Entities.AddComponent(fixture.DestinationEntity,
                new ProductionFacility(fixture.DestinationInventory, output, ProductionCapability.FuelProcessing, SimulationTick.Zero));
        }

        EntityId policy = fixture.Simulation.Entities.CreateEntity();
        fixture.Simulation.Entities.AddComponent(policy,
            new LogisticsStockPolicy(fixture.DestinationEntity, ResourceIds.Volatiles, 20.0, 40.0, 80.0, LogisticsStockPriority.Critical));
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        InventoryId fuel = fixture.Inventories.CreateInventory(new InventorySpecification(20.0));
        Assert.True(fixture.Inventories.Add(fuel, ResourceIds.Fuel, fuelQuantity).Succeeded);
        fixture.Simulation.Entities.AddComponent(truck, new UnitFuelState(fuel, 20.0, 0.02));

        fixture.Simulation.AdvanceOneTick();

        Assert.Equal(shouldDispatch, fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck));
    }

    [Fact]
    public void MissingRouteRetriesWithoutReservingStock()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);
        fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel request =
            Assert.Single(
                fixture.Distribution.LastDebugSnapshot.Requests);

        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            request.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoRoute,
            request.FailureReason);
        Assert.Equal(
            0.0,
            fixture.Inventories.GetReservedQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
    }

    [Fact]
    public void SaturatedRouteCreatesBacklogAndRecoversAfterCapacityWindow()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 200.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.Normal);
        fixture.CreateTruck(fixture.SourcePosition);

        LogisticsRoute route =
            fixture.Network.FindRoute(
                fixture.SourceNode,
                fixture.DestinationNode).Route!;

        Assert.True(
            fixture.Distribution.CapacityTracker.TryReserveRoute(
                fixture.Network,
                route,
                quantity: 260.0,
                SimulationTick.Zero,
                out _,
                out _));

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel blocked =
            Assert.Single(
                fixture.Distribution.LastDebugSnapshot.Requests);

        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            blocked.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.CapacitySaturated,
            blocked.FailureReason);
        Assert.Equal(
            LogisticsBottleneckReason.SaturatedLinkOrHub,
            blocked.BottleneckReason);
        Assert.Equal(
            1,
            fixture.Distribution.Metrics.BacklogRequestCount);
        Assert.Equal(
            60.0,
            fixture.Distribution.Metrics.BacklogQuantity);
        Assert.Equal(
            1,
            fixture.Distribution.Metrics.CapacityBlockedRequestCount);

        RunUntil(
            fixture,
            () =>
                fixture.Inventories.GetQuantity(
                    fixture.DestinationInventory,
                    ResourceIds.FerrousOre) >= 60.0 &&
                fixture.Distribution.Metrics.CompletedRequestCount >= 1,
            maximumTicks: 700);

        Assert.Equal(
            60.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(
            0,
            fixture.Distribution.Metrics.BacklogRequestCount);
    }

    [Fact]
    public void DisabledCriticalLinkBlocksDeliveryUntilRestored()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);
        LogisticsEdgeId criticalEdge =
            Assert.Single(fixture.Network.GetEdges()).Id;

        Assert.True(
            fixture.Network.SetEdgeEnabled(
                criticalEdge,
                enabled: false));

        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.High);
        fixture.CreateTruck(fixture.SourcePosition);

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel disconnected =
            Assert.Single(
                fixture.Distribution.LastDebugSnapshot.Requests);

        Assert.Equal(
            LogisticsTransportRequestState.RetryPending,
            disconnected.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.NoRoute,
            disconnected.FailureReason);
        Assert.Equal(
            LogisticsBottleneckReason.DisconnectedRoute,
            disconnected.BottleneckReason);
        Assert.Equal(
            0.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));

        Assert.True(
            fixture.Network.SetEdgeEnabled(
                criticalEdge,
                enabled: true));

        RunUntil(
            fixture,
            () =>
                fixture.Inventories.GetQuantity(
                    fixture.DestinationInventory,
                    ResourceIds.FerrousOre) >= 60.0 &&
                fixture.Distribution.Metrics.CompletedRequestCount >= 1,
            maximumTicks: 700);

        Assert.Equal(
            60.0,
            fixture.Inventories.GetQuantity(
                fixture.DestinationInventory,
                ResourceIds.FerrousOre));
        Assert.Equal(1, fixture.Network.EdgeCount);
        Assert.Equal(
            0.0,
            fixture.Inventories.GetReservedQuantity(
                fixture.SourceInventory,
                ResourceIds.FerrousOre));
    }

    [Fact]
    public void SourceSelectionUsesAvailableCapacityAcrossRoutableSources()
    {
        DistributionFixture fixture =
            CreateFixture(sourceQuantity: 100.0);

        fixture.Connect(
            fixture.SourceNode,
            fixture.DestinationNode);

        _ = fixture.CreateStorageNode(
            new Vector3(4.0f, 0.0f, 28.0f),
            out InventoryId alternateInventory,
            out LogisticsNodeId alternateSource);

        Assert.True(
            fixture.Inventories.Add(
                alternateInventory,
                ResourceIds.FerrousOre,
                100.0).Succeeded);

        fixture.Connect(
            alternateSource,
            fixture.DestinationNode);

        LogisticsRoute primaryRoute =
            fixture.Network.FindRoute(
                fixture.SourceNode,
                fixture.DestinationNode).Route!;

        Assert.True(
            fixture.Distribution.CapacityTracker.TryReserveRoute(
                fixture.Network,
                primaryRoute,
                quantity: 260.0,
                SimulationTick.Zero,
                out _,
                out _));

        fixture.AddPolicy(
            fixture.DestinationEntity,
            minimum: 20.0,
            target: 60.0,
            maximum: 100.0,
            LogisticsStockPriority.High);
        fixture.CreateTruck(
            new Vector3(4.0f, 0.0f, 28.0f));

        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel request =
            Assert.Single(
                fixture.Distribution.LastDebugSnapshot.Requests);

        Assert.Equal(
            LogisticsTransportRequestState.Assigned,
            request.State);
        Assert.Equal(
            LogisticsTransportRequestFailureReason.None,
            request.FailureReason);
        Assert.Equal(
            LogisticsBottleneckReason.None,
            request.BottleneckReason);
        Assert.Equal(
            alternateSource,
            request.Origin);
        Assert.True(
            request.CapacityReservationId.IsSpecified);
    }

    [Fact]
    public void PendingDeficitUsesUpdatedTargetWithoutResettingItsOriginalRequestIdentity()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 80, 100, LogisticsStockPriority.Normal);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();

        LogisticsTransportRequestReadModel oldest = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestState.RetryPending, oldest.State);
        Assert.Equal(LogisticsTransportRequestFailureReason.NoRoute, oldest.FailureReason);
        Assert.Equal(80, oldest.RequestedQuantity);

        EntityId policyEntity = EntityId.Invalid;
        foreach (EntityId entity in fixture.Simulation.Entities.Query<LogisticsStockPolicy>())
        {
            Assert.False(policyEntity.IsValid);
            policyEntity = entity;
        }
        Assert.True(policyEntity.IsValid);
        fixture.Simulation.Entities.SetComponent(policyEntity,
            new LogisticsStockPolicy(fixture.DestinationEntity, ResourceIds.FerrousOre, 20, 30, 100,
                LogisticsStockPriority.Normal));
        fixture.Simulation.AdvanceOneTick();
        var revised = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(oldest.RequestId, revised.RequestId);
        Assert.Equal(oldest.CreatedAtTick, revised.CreatedAtTick);
        Assert.Equal(oldest.WaitingSinceTick, revised.WaitingSinceTick);
        Assert.Equal(30, revised.RequestedQuantity);
        Assert.Equal(0, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));

        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        RunUntil(fixture, () => fixture.Inventories.GetQuantity(fixture.DestinationInventory,
            ResourceIds.FerrousOre) >= 30 && fixture.Cargo.Metrics.CompletedOrderCount > 0, 900);
        Assert.Equal(30, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(70, fixture.Inventories.GetQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        Assert.Equal(100, fixture.TotalConservedQuantity(truck));
    }

    [Fact]
    public void ReplenishedWaitingDeficitDoesNotReserveOrDispatchObsoleteDemand()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 60, 100, LogisticsStockPriority.Normal);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();
        var initial = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestState.RetryPending, initial.State);

        Assert.True(fixture.Inventories.Add(fixture.DestinationInventory, ResourceIds.FerrousOre, 60).Succeeded);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.Simulation.RunTicks(20, TestContext.Current.CancellationToken);

        Assert.False(fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck));
        Assert.Equal(60, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(0, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        Assert.Equal(0, fixture.Distribution.Metrics.CompletedRequestCount);
        Assert.Equal(0, fixture.Distribution.Metrics.BacklogRequestCount);
    }

    [Fact]
    public void DisabledPendingPolicyCannotDispatchAfterItsRouteRecovers()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 60, 100, LogisticsStockPriority.High);
        var truck = fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();
        var initial = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestState.RetryPending, initial.State);

        EntityId policyEntity = EntityId.Invalid;
        foreach (EntityId entity in fixture.Simulation.Entities.Query<LogisticsStockPolicy>())
            policyEntity = entity;
        var current = fixture.Simulation.Entities.GetComponent<LogisticsStockPolicy>(policyEntity);
        fixture.Simulation.Entities.SetComponent(policyEntity,
            new LogisticsStockPolicy(current.TargetEntity, current.ResourceId,
                current.DesiredMinimum, current.DesiredTarget, current.DesiredMaximum,
                current.Priority, enabled: false));
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.Simulation.RunTicks(20, TestContext.Current.CancellationToken);

        Assert.False(fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck));
        Assert.Equal(0, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
        Assert.Equal(0, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        Assert.Equal(0, fixture.Distribution.Metrics.CompletedRequestCount);
        Assert.Equal(0, fixture.Distribution.Metrics.BacklogRequestCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneHundredEqualPriorityDeficitsDispatchInOriginalRequestIdOrder(bool reverseDestinations)
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 1000);
        var destinations = new EntityId[100];
        var nodeIds = new LogisticsNodeId[100];
        for (int i = 0; i < destinations.Length; i++)
        {
            destinations[i] = fixture.CreateStorageNode(new Vector3(52, 0, 4 + (i % 10)),
                out _, out nodeIds[i]);
            fixture.Connect(fixture.SourceNode, nodeIds[i]);
        }
        for (int i = 0; i < destinations.Length; i++)
        {
            int index = reverseDestinations ? destinations.Length - i - 1 : i;
            fixture.AddPolicy(destinations[index], 1, 10, 20, LogisticsStockPriority.Normal);
        }
        fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();
        var requests = fixture.Distribution.LastDebugSnapshot.Requests;
        Assert.Equal(100, requests.Count);
        var assigned = Assert.Single(requests, request => request.State == LogisticsTransportRequestState.Assigned);
        Assert.Equal(requests.Min(request => request.RequestId.Value), assigned.RequestId.Value);
        Assert.Equal(99, requests.Count(request => request.State == LogisticsTransportRequestState.RetryPending));
        Assert.Equal(10, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
    }

    [Fact]
    public void FuelLimitedTruckIsDistinguishedFromMissingFleetAndRecoversWithoutDuplicateStock()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100);
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 40, 100, LogisticsStockPriority.High);
        EntityId truck = fixture.CreateTruck(fixture.SourcePosition);
        InventoryId fuelInventory = fixture.Inventories.CreateInventory(new InventorySpecification(20));
        fixture.Simulation.Entities.AddComponent(truck, new UnitFuelState(fuelInventory, 20, .02));
        fixture.Simulation.AdvanceOneTick();

        var blocked = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestFailureReason.NoDriveFuel, blocked.FailureReason);
        Assert.Equal(LogisticsBottleneckReason.DriveFuelUnavailable, blocked.BottleneckReason);
        Assert.Equal(1, fixture.Distribution.Metrics.FuelBlockedRequestCount);
        Assert.Equal(0, fixture.Distribution.Metrics.TruckBlockedRequestCount);
        Assert.Equal(0, fixture.Distribution.Metrics.CommittedDispatchCountThisTick);
        Assert.Equal(0, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        Assert.True(fixture.Simulation.Entities.HasComponent<CargoFuelServiceDemand>(truck));

        Assert.True(fixture.Inventories.Add(fuelInventory, ResourceIds.Fuel, 20).Succeeded);
        for (int i = 0; i < 10 &&
            !fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(truck); i++)
            fixture.Simulation.AdvanceOneTick();
        var assigned = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(LogisticsTransportRequestState.Assigned, assigned.State);
        Assert.Equal(blocked.RequestId, assigned.RequestId);
        Assert.Equal(blocked.WaitingSinceTick, assigned.WaitingSinceTick);
        Assert.Equal(40, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        Assert.Equal(1, fixture.Distribution.Metrics.CommittedDispatchCountThisTick);
        Assert.Equal(40, fixture.Distribution.Metrics.CommittedDispatchQuantityThisTick);
    }

    [Fact]
    public void BacklogAgeTracksOriginalRequestAcrossRetryWhileNoShipmentIsCounted()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 100);
        fixture.AddPolicy(fixture.DestinationEntity, 20, 50, 100, LogisticsStockPriority.Normal);
        fixture.Simulation.AdvanceOneTick();
        var first = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        fixture.Simulation.RunTicks(25, TestContext.Current.CancellationToken);
        var last = Assert.Single(fixture.Distribution.LastDebugSnapshot.Requests);
        Assert.Equal(first.RequestId, last.RequestId);
        Assert.Equal(first.CreatedAtTick, last.CreatedAtTick);
        Assert.Equal(first.WaitingSinceTick, last.WaitingSinceTick);
        Assert.Equal(LogisticsTransportRequestFailureReason.NoRoute, last.FailureReason);
        Assert.True(last.LastEvaluatedAtTick.Value > first.LastEvaluatedAtTick.Value);
        Assert.True(fixture.Distribution.Metrics.OldestBacklogWaitTicks >= 25);
        Assert.Equal(1, fixture.Distribution.Metrics.RouteBlockedRequestCount);
        Assert.Equal(0, fixture.Distribution.Metrics.CommittedDispatchCountThisTick);
    }

    [Fact]
    public void UnroutableOldestRequestDoesNotBlockIndependentNewerDelivery()
    {
        DistributionFixture fixture = CreateFixture(sourceQuantity: 200);
        EntityId later = fixture.CreateStorageNode(new Vector3(52, 0, 20), out _, out LogisticsNodeId routable);
        fixture.Connect(fixture.SourceNode, routable);
        fixture.AddPolicy(fixture.DestinationEntity, 10, 40, 80, LogisticsStockPriority.Normal);
        fixture.AddPolicy(later, 10, 40, 80, LogisticsStockPriority.Normal);
        fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();

        var requests = fixture.Distribution.LastDebugSnapshot.Requests.OrderBy(x => x.RequestId.Value).ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal(LogisticsTransportRequestFailureReason.NoRoute, requests[0].FailureReason);
        Assert.Equal(LogisticsTransportRequestState.RetryPending, requests[0].State);
        Assert.Equal(LogisticsTransportRequestState.Assigned, requests[1].State);
        Assert.Equal(routable, requests[1].Destination);
        Assert.Equal(40, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
    }

    [Fact]
    public void DifferentResourcesCannotOvercommitTheSameDestinationInventory()
    {
        var fixture = CreateFixture(sourceQuantity: 100);
        var destination = CreateStorageEntity(fixture.Simulation, fixture.Inventories,
            new Vector3(52, 0, 4), 100, out var inventory);
        var target = fixture.Network.AddNode(destination, new Vector3(52, 0, 4),
            LogisticsNodeKind.StorageDepot, LogisticsNodeCapabilities.CargoDestination | LogisticsNodeCapabilities.Storage);
        fixture.Connect(fixture.SourceNode, target, capacityPerSecond: 1000);
        Assert.True(fixture.Inventories.Add(fixture.SourceInventory, ResourceIds.Steel, 100).Succeeded);
        fixture.AddPolicy(destination, 50, 100, 100, LogisticsStockPriority.Normal);
        var steelPolicy = fixture.Simulation.Entities.CreateEntity();
        fixture.Simulation.Entities.AddComponent(steelPolicy,
            new LogisticsStockPolicy(destination, ResourceIds.Steel, 50, 100, 100));
        var first = fixture.CreateTruck(fixture.SourcePosition);
        var second = fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();

        var requests = fixture.Distribution.LastDebugSnapshot.Requests;
        Assert.Single(requests, row => row.State == LogisticsTransportRequestState.Assigned);
        Assert.Single(requests, row => row.FailureReason == LogisticsTransportRequestFailureReason.DestinationFull);
        RunUntil(fixture, () => fixture.Distribution.Metrics.CompletedRequestCount == 1, 1000);
        Assert.Equal(100, fixture.Inventories.GetTotalQuantity(inventory));
        Assert.False(fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(first));
        Assert.False(fixture.Simulation.Entities.HasComponent<CargoTransportOrder>(second));
        Assert.Equal(200, fixture.Inventories.GetTotalQuantity(fixture.SourceInventory) +
            fixture.Inventories.GetTotalQuantity(inventory));
    }

    [Theory]
    [InlineData(false, LogisticsStockPriority.Normal, 20)]
    [InlineData(false, LogisticsStockPriority.Low, 40)]
    [InlineData(true, LogisticsStockPriority.Normal, 40)]
    public void SourceRetentionAppliesOnlyToTheInventoryOwnedByThePolicy(
        bool separateOutput, LogisticsStockPriority sourcePriority, double expectedLoad)
    {
        var fixture = CreateFixture(sourceQuantity: 80);
        var exported = fixture.SourceInventory;
        if (separateOutput)
        {
            exported = fixture.Inventories.CreateInventory(new InventorySpecification(1000));
            Assert.True(fixture.Inventories.Add(exported, ResourceIds.FerrousOre, 80).Succeeded);
            fixture.Simulation.Entities.AddComponent(fixture.SourceEntity,
                new ProductionFacility(fixture.SourceInventory, exported,
                    ProductionCapability.SteelProcessing, SimulationTick.Zero));
        }
        fixture.Connect(fixture.SourceNode, fixture.DestinationNode, capacityPerSecond: 1000);
        fixture.AddPolicy(fixture.SourceEntity, 10, 60, 100, sourcePriority);
        fixture.AddPolicy(fixture.DestinationEntity, 10, 40, 100, LogisticsStockPriority.Normal);
        var truck = fixture.CreateTruck(fixture.SourcePosition);
        fixture.Simulation.AdvanceOneTick();

        var order = fixture.Simulation.Entities.GetComponent<CargoTransportOrder>(truck);
        Assert.Equal(expectedLoad, order.RequestedQuantity);
        Assert.Equal(expectedLoad, fixture.Inventories.GetReservedQuantity(exported, ResourceIds.FerrousOre));
        if (separateOutput)
            Assert.Equal(0, fixture.Inventories.GetReservedQuantity(fixture.SourceInventory, ResourceIds.FerrousOre));
        RunUntil(fixture, () => fixture.Cargo.Metrics.CompletedOrderCount > 0, 1000);
        Assert.Equal(expectedLoad, fixture.Inventories.GetQuantity(fixture.DestinationInventory, ResourceIds.FerrousOre));
    }

    private static DistributionFixture CreateFixture(
        double sourceQuantity,
        Vector3? sourcePosition = null,
        Vector3? destinationPosition = null)
    {
        TerrainWorld terrain =
            CreateFlatWorld();

        NavigationWorld navigationWorld =
            NavigationWorld.Build(
                terrain,
                gridSettings:
                    new NavigationGridSettings
                    {
                        CellSizeMeters = 4.0f
                    },
                sectorSettings:
                    new NavigationSectorSettings
                    {
                        SectorSizeCells = 4
                    });

        var simulation =
            new SimulationCoordinator(
                ticksPerSecond: 20);
        var inventories =
            new InventoryStore();
        var network =
            new LogisticsNetwork();
        var cargo =
            new CargoTransportSystem(
                network,
                inventories);
        var distribution =
            new AutomatedDistributionSystem(
                network,
                inventories,
                cargo,
                retryDelayTicks: 5,
                fairnessAgingTicks: 20);

        simulation.RegisterSystem(
            new HierarchicalNavigationSystem(
                new HierarchicalPathfinder(
                    navigationWorld)));
        simulation.RegisterSystem(
            new GroundMovementSystem(
                terrain));
        simulation.RegisterSystem(distribution);
        simulation.RegisterSystem(cargo);

        Vector3 source =
            sourcePosition ??
            new Vector3(4.0f, 0.0f, 4.0f);
        Vector3 destination =
            destinationPosition ??
            new Vector3(52.0f, 0.0f, 4.0f);

        EntityId sourceEntity =
            CreateStorageEntity(
                simulation,
                inventories,
                source,
                capacity: 1_000.0,
                out InventoryId sourceInventory);
        EntityId destinationEntity =
            CreateStorageEntity(
                simulation,
                inventories,
                destination,
                capacity: 1_000.0,
                out InventoryId destinationInventory);

        Assert.True(
            inventories.Add(
                sourceInventory,
                ResourceIds.FerrousOre,
                sourceQuantity).Succeeded);

        LogisticsNodeId sourceNode =
            network.AddNode(
                sourceEntity,
                source,
                LogisticsNodeKind.StorageDepot,
                LogisticsNodeCapabilities.CargoSource |
                LogisticsNodeCapabilities.CargoDestination |
                LogisticsNodeCapabilities.Storage |
                LogisticsNodeCapabilities.Distribution);
        LogisticsNodeId destinationNode =
            network.AddNode(
                destinationEntity,
                destination,
                LogisticsNodeKind.StorageDepot,
                LogisticsNodeCapabilities.CargoSource |
                LogisticsNodeCapabilities.CargoDestination |
                LogisticsNodeCapabilities.Storage |
                LogisticsNodeCapabilities.Distribution);

        return new DistributionFixture(
            simulation,
            inventories,
            network,
            cargo,
            distribution,
            sourceEntity,
            destinationEntity,
            sourceInventory,
            destinationInventory,
            sourceNode,
            destinationNode,
            source);
    }

    private static EntityId CreateStorageEntity(
        SimulationCoordinator simulation,
        InventoryStore inventories,
        Vector3 position,
        double capacity,
        out InventoryId inventoryId,
        FactionId owner = default)
    {
        inventoryId =
            inventories.CreateInventory(
                new InventorySpecification(capacity));

        EntityId entity =
            simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(
            entity,
            new WorldTransform(
                position,
                Quaternion.Identity,
                Vector3.One));
        simulation.Entities.AddComponent(
            entity,
            new InventoryStorage(inventoryId));
        simulation.Entities.AddComponent(
            entity,
            new StorageDepot(
                inventoryId,
                owner.IsSpecified
                    ? owner
                    : LocalFaction));
        return entity;
    }

    private static void RunUntil(
        DistributionFixture fixture,
        Func<bool> condition,
        int maximumTicks)
    {
        for (int tick = 0;
             tick < maximumTicks && !condition();
             tick++)
        {
            fixture.Simulation.AdvanceOneTick();
        }

        Assert.True(
            condition(),
            $"Condition was not reached within {maximumTicks} simulation ticks.");
    }

    private static TerrainWorld CreateFlatWorld()
    {
        var settings =
            new WorldGridSettings
            {
                ChunkSizeMeters = 32.0f,
                HeightSamplesPerSide = 9
            };

        var chunks =
            new List<TerrainChunk>();

        for (int x = 0; x < 3; x++)
        {
            int sampleCount =
                settings.HeightSamplesPerSide *
                settings.HeightSamplesPerSide;

            chunks.Add(
                new TerrainChunk(
                    new ChunkCoordinate(x, 0),
                    new TerrainHeightfield(
                        settings.HeightSamplesPerSide,
                        settings.ChunkSizeMeters,
                        new float[sampleCount])));
        }

        return new TerrainWorld(
            settings,
            chunks);
    }

    private sealed class DistributionFixture
    {
        public DistributionFixture(
            SimulationCoordinator simulation,
            InventoryStore inventories,
            LogisticsNetwork network,
            CargoTransportSystem cargo,
            AutomatedDistributionSystem distribution,
            EntityId sourceEntity,
            EntityId destinationEntity,
            InventoryId sourceInventory,
            InventoryId destinationInventory,
            LogisticsNodeId sourceNode,
            LogisticsNodeId destinationNode,
            Vector3 sourcePosition)
        {
            Simulation = simulation;
            Inventories = inventories;
            Network = network;
            Cargo = cargo;
            Distribution = distribution;
            SourceEntity = sourceEntity;
            DestinationEntity = destinationEntity;
            SourceInventory = sourceInventory;
            DestinationInventory = destinationInventory;
            SourceNode = sourceNode;
            DestinationNode = destinationNode;
            SourcePosition = sourcePosition;
        }

        public SimulationCoordinator Simulation { get; }

        public InventoryStore Inventories { get; }

        public LogisticsNetwork Network { get; }

        public CargoTransportSystem Cargo { get; }

        public AutomatedDistributionSystem Distribution { get; }

        public EntityId SourceEntity { get; }

        public EntityId DestinationEntity { get; }

        public InventoryId SourceInventory { get; }

        public InventoryId DestinationInventory { get; }

        public LogisticsNodeId SourceNode { get; }

        public LogisticsNodeId DestinationNode { get; }

        public Vector3 SourcePosition { get; }

        public void AddPolicy(
            EntityId destination,
            double minimum,
            double target,
            double maximum,
            LogisticsStockPriority priority)
        {
            EntityId policy =
                Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(
                policy,
                new LogisticsStockPolicy(
                    destination,
                    ResourceIds.FerrousOre,
                    minimum,
                    target,
                    maximum,
                    priority));
        }

        public EntityId CreateTruck(Vector3 position) =>
            CargoTruckFactory.Create(
                Simulation.Entities,
                Inventories,
                position,
                LocalPlayer,
                Cargo);

        public void Connect(
            LogisticsNodeId source,
            LogisticsNodeId destination,
            double capacityPerSecond = 100.0)
        {
            Assert.True(
                Network.TryGetNode(
                    source,
                    out LogisticsNode sourceNode));
            Assert.True(
                Network.TryGetNode(
                    destination,
                    out LogisticsNode destinationNode));

            double distance =
                Vector3.Distance(
                    sourceNode.WorldPosition,
                    destinationNode.WorldPosition);

            Network.AddEdge(
                source,
                destination,
                LogisticsTransportMode.GroundRoad,
                distanceMeters: distance,
                baseCost: distance,
                capacityPerSecond: capacityPerSecond);
        }

        public EntityId CreateStorageNode(
            Vector3 position,
            out InventoryId inventoryId,
            out LogisticsNodeId nodeId) =>
            CreateStorageNode(
                position,
                LocalFaction,
                out inventoryId,
                out nodeId);

        public EntityId CreateStorageNode(
            Vector3 position,
            FactionId owner,
            out InventoryId inventoryId,
            out LogisticsNodeId nodeId)
        {
            EntityId entity =
                CreateStorageEntity(
                    Simulation,
                    Inventories,
                    position,
                    1_000.0,
                    out inventoryId,
                    owner);

            nodeId =
                Network.AddNode(
                    entity,
                    position,
                    LogisticsNodeKind.StorageDepot,
                    LogisticsNodeCapabilities.CargoSource |
                    LogisticsNodeCapabilities.CargoDestination |
                    LogisticsNodeCapabilities.Storage |
                    LogisticsNodeCapabilities.Distribution);
            return entity;
        }

        public double TotalConservedQuantity(
            EntityId truck)
        {
            double total =
                Inventories.GetTotalQuantity(SourceInventory) +
                Inventories.GetTotalQuantity(DestinationInventory);

            if (Simulation.Entities.IsAlive(truck) &&
                Simulation.Entities.TryGetComponent(
                    truck,
                    out CargoTransport transport) &&
                Inventories.Contains(transport.CargoInventory))
            {
                total +=
                    Inventories.GetTotalQuantity(
                        transport.CargoInventory);
            }

            return total;
        }
    }
}
