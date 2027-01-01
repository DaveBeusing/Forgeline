using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public readonly record struct BattlefieldSupplyMetrics(
    int SuppliedUnitCount,
    int LowSupplyUnitCount,
    int CriticalUnitCount,
    int UnsuppliedUnitCount,
    int ProviderCount,
    int SupplyDepotCount,
    int SupplyTruckCount,
    double FuelTransferredThisTick,
    double AmmunitionTransferredThisTick,
    double TotalFuelTransferred,
    double TotalAmmunitionTransferred);

public readonly record struct BattlefieldSupplyUnitReadModel(
    EntityId Entity,
    BattlefieldSupplyStatus Status,
    BattlefieldSupplyPriority Priority,
    double FuelFraction,
    double AmmunitionFraction,
    Vector3 WorldPosition,
    EntityId ResupplyProvider);

public readonly record struct BattlefieldSupplyProviderReadModel(
    EntityId Entity,
    bool IsDepot,
    bool IsTruck,
    double FuelQuantity,
    double AmmunitionQuantity,
    float ResupplyRangeMeters,
    Vector3 WorldPosition);

public sealed class BattlefieldSupplyDebugSnapshot
{
    private readonly BattlefieldSupplyUnitReadModel[] _units;
    private readonly BattlefieldSupplyProviderReadModel[] _providers;

    internal BattlefieldSupplyDebugSnapshot(
        BattlefieldSupplyMetrics metrics,
        BattlefieldSupplyUnitReadModel[] units,
        BattlefieldSupplyProviderReadModel[] providers)
    {
        Metrics = metrics;
        _units = units;
        _providers = providers;
    }

    public static BattlefieldSupplyDebugSnapshot Empty { get; } =
        new(default, [], []);

    public BattlefieldSupplyMetrics Metrics { get; }

    public IReadOnlyList<BattlefieldSupplyUnitReadModel> Units => _units;

    public IReadOnlyList<BattlefieldSupplyProviderReadModel> Providers =>
        _providers;
}

public sealed class BattlefieldSupplySystem : ISimulationSystem
{
    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;
    internal GameplayProgressJournal? Progress { get; set; }

    private const double QuantityEpsilon = 0.000000001;

    private readonly VehicleDockingService _docks;
    private readonly InventoryStore _inventories;
    private readonly List<EntityId> _fuelUnits = new();
    private readonly List<EntityId> _supplyTrucks = new();
    private readonly List<RecipientCandidate> _recipients = new();
    private readonly List<ProviderCandidate> _providers = new();
    private ulong? _executedTick;
    private double _totalFuelTransferred;
    private double _totalAmmunitionTransferred;

    public BattlefieldSupplySystem(InventoryStore inventories, VehicleDockingService? docking = null)
    {
        _docks = docking ?? new VehicleDockingService();
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
    }

    public SimulationPhase Phase => SimulationPhase.Supply;

    public BattlefieldSupplyMetrics Metrics { get; private set; }

    public bool DebugCaptureEnabled { get; set; }

    public BattlefieldSupplyDebugSnapshot LastDebugSnapshot
    {
        get;
        private set;
    } = BattlefieldSupplyDebugSnapshot.Empty;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_executedTick == context.Tick.Value) return;
        _executedTick = context.Tick.Value;
        _docks.Cleanup(context.Entities);

        ConsumeMovementFuel(context);
        if (CostPolicy.FreeSupply) KeepSupplied(context);
        double loadedFuel = 0.0;
        double loadedAmmunition = 0.0;
        LoadSupplyTrucks(
            context,
            ref loadedFuel,
            ref loadedAmmunition);

        CaptureProviders(context);
        CaptureRecipients(context);

        double transferredFuel = loadedFuel;
        double transferredAmmunition = loadedAmmunition;
        ResupplyRecipients(
            context,
            ref transferredFuel,
            ref transferredAmmunition);

        _totalFuelTransferred += transferredFuel;
        _totalAmmunitionTransferred += transferredAmmunition;

        UpdateOperationalStatesAndDiagnostics(
            context,
            transferredFuel,
            transferredAmmunition);
    }

    private void ConsumeMovementFuel(SimulationContext context)
    {
        _fuelUnits.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<UnitFuelState>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            if (context.Entities.HasComponent<WorldTransform>(entity))
            {
                _fuelUnits.Add(entity);
            }
        }

        for (int index = 0; index < _fuelUnits.Count; index++)
        {
            EntityId entity = _fuelUnits[index];

            if (!context.Entities.TryGetComponent(
                    entity,
                    out UnitFuelState fuel) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform) ||
                !_inventories.Contains(fuel.InventoryId))
            {
                continue;
            }

            // Whoever is carried burns nothing.
            if (fuel.HasObservedPosition && !context.Entities.HasComponent<Passenger>(entity))
            {
                double distance =
                    HorizontalDistance(
                        fuel.ObservedPosition,
                        transform.Position);
                double requested =
                    distance * fuel.ConsumptionPerMeter;
                double available =
                    _inventories.GetAvailableQuantity(
                        fuel.InventoryId,
                        ResourceIds.Fuel);
                double consumed =
                    Math.Min(
                        requested,
                        available);

                if (consumed > QuantityEpsilon)
                {
                    InventoryOperationResult result =
                        _inventories.Remove(
                            fuel.InventoryId,
                            ResourceIds.Fuel,
                            consumed);
                    EngineInvariant.Require(
                        result.Succeeded,
                        DiagnosticCategory.Simulation,
                        "BATTLEFIELD_FUEL_CONSUMPTION_FAILED",
                        $"Validated fuel consumption failed for entity {entity}.");
                }
            }

            context.Entities.SetComponent(
                entity,
                fuel.WithObservedPosition(
                    transform.Position));
        }
    }

    // Test matches only: units of a human player keep full fuel, ammunition and smoke without a supplier.
    private void KeepSupplied(SimulationContext context)
    {
        _fuelUnits.Clear();
        foreach (EntityId entity in context.Entities.Query<ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
            if (CostPolicy.WaivesSupply(context.Entities.GetComponent<ControllableEntity>(entity).Owner)) _fuelUnits.Add(entity);

        foreach (EntityId entity in _fuelUnits)
        {
            if (context.Entities.TryGetComponent(entity, out UnitFuelState fuel))
                Fill(fuel.InventoryId, ResourceIds.Fuel, fuel.Capacity);
            if (context.Entities.TryGetComponent(entity, out AmmunitionState ammunition))
                Fill(ammunition.InventoryId, ResourceIds.Ammunition, ammunition.Capacity);
            if (context.Entities.TryGetComponent(entity, out SmokeLauncher launcher) && launcher.Charges < launcher.MaximumCharges)
                context.Entities.SetComponent(entity, launcher with { Charges = launcher.MaximumCharges });
        }
    }

    private void Fill(InventoryId inventory, ResourceId resource, double capacity)
    {
        if (!_inventories.Contains(inventory)) return;
        double missing = capacity - _inventories.GetQuantity(inventory, resource);
        if (missing <= QuantityEpsilon) return;
        double quantity = _inventories.GetAddableQuantity(inventory, resource, missing);
        if (quantity > QuantityEpsilon) _inventories.Add(inventory, resource, quantity);
    }

    private void LoadSupplyTrucks(
        SimulationContext context,
        ref double fuelTransferred,
        ref double ammunitionTransferred)
    {
        _supplyTrucks.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<SupplyTruck>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _supplyTrucks.Add(entity);
        }

        for (int index = 0; index < _supplyTrucks.Count; index++)
        {
            EntityId truckEntity = _supplyTrucks[index];

            if (!context.Entities.TryGetComponent(
                    truckEntity,
                    out SupplyTruck truck))
            {
                continue;
            }
            if (!context.Entities.TryGetComponent(truckEntity, out WorldTransform truckTransform) || !_inventories.Contains(truck.InventoryId))
            {
                VehicleDockingService.Cancel(context.Entities, truckEntity);
                continue;
            }

            if (!context.Entities.TryGetComponent(truckEntity, out SupplyLoadingOrder order) ||
                context.Entities.HasComponent<CargoTransportOrder>(truckEntity) ||
                context.Entities.HasComponent<SupplyRescueAssignment>(truckEntity) ||
                context.Entities.HasComponent<ResupplyOrder>(truckEntity)) continue;
            if (context.Entities.TryGetComponent(truckEntity, out VehicleDockVisit exit) && exit.Status == VehicleDockStatus.Exiting)
            {
                if (_docks.Exit(context, truckEntity))
                {
                    if (order.WaitReason == VehicleDockBlockReason.None) context.Entities.RemoveComponent<SupplyLoadingOrder>(truckEntity);
                    else VehicleDockingService.Put(context.Entities, truckEntity, order with
                    {
                        RetryAtTick = context.Tick.Value + (ulong)Math.Ceiling(1 / context.TickDuration.TotalSeconds)
                    });
                }
                CargoDeliveryFuelPolicy.PrepareDockMovement(context, _inventories, truckEntity);
                continue;
            }
            if (!context.Entities.IsAlive(order.Source) ||
                !context.Entities.TryGetComponent(order.Source, out CompletedBuilding sourceBuilding) || sourceBuilding.Owner != truck.Owner)
            {
                VehicleDockingService.Cancel(context.Entities, truckEntity);
                continue;
            }
            InventoryId loadingInventory = InventoryId.None;
            if (context.Entities.TryGetComponent(order.Source, out SupplyDepot depot) && depot.State == SupplyDepotState.Operational)
                loadingInventory = depot.InventoryId;
            else if (context.Entities.HasComponent<CommandFacility>(order.Source) &&
                context.Entities.TryGetComponent(order.Source, out SupplyProvider provider) && provider.Enabled)
                loadingInventory = provider.InventoryId;
            if (!_inventories.Contains(loadingInventory))
            {
                VehicleDockingService.Cancel(context.Entities, truckEntity);
                continue;
            }
            double fuel = Math.Max(0, truck.FuelTarget - _inventories.GetQuantity(truck.InventoryId, ResourceIds.Fuel));
            double ammunition = Math.Max(0, truck.AmmunitionTarget - _inventories.GetQuantity(truck.InventoryId, ResourceIds.Ammunition));
            double quantity = Math.Min(20, Math.Min(fuel, _inventories.GetAvailableQuantity(loadingInventory, ResourceIds.Fuel))) +
                Math.Min(20, Math.Min(ammunition, _inventories.GetAvailableQuantity(loadingInventory, ResourceIds.Ammunition)));
            bool full = _inventories.GetAddableQuantity(truck.InventoryId, ResourceIds.Fuel, 1) <= QuantityEpsilon &&
                _inventories.GetAddableQuantity(truck.InventoryId, ResourceIds.Ammunition, 1) <= QuantityEpsilon;
            var waitReason = full ? VehicleDockBlockReason.TargetFull : VehicleDockBlockReason.SourceEmpty;
            if (order.WaitReason != VehicleDockBlockReason.None)
            {
                if (fuel + ammunition <= QuantityEpsilon) { VehicleDockingService.Cancel(context.Entities, truckEntity); continue; }
                if (context.Tick.Value < order.RetryAtTick) continue;
                if (quantity <= QuantityEpsilon || full)
                {
                    VehicleDockingService.Put(context.Entities, truckEntity, order with { WaitReason = waitReason,
                        RetryAtTick = context.Tick.Value + (ulong)Math.Ceiling(1 / context.TickDuration.TotalSeconds) });
                    continue;
                }
                VehicleDockingService.Put(context.Entities, truckEntity, order with { WaitReason = VehicleDockBlockReason.None, RetryAtTick = 0 });
            }
            bool docked = _docks.Approach(context, truckEntity, order.Source, truck.Owner);
            CargoDeliveryFuelPolicy.PrepareDockMovement(context, _inventories, truckEntity);
            if (!docked) continue;
            var visit = context.Entities.GetComponent<VehicleDockVisit>(truckEntity);
            if (fuel + ammunition <= QuantityEpsilon) { _docks.Exit(context, truckEntity); CargoDeliveryFuelPolicy.PrepareDockMovement(context, _inventories, truckEntity); continue; }
            if (quantity <= QuantityEpsilon || full)
            {
                VehicleDockingService.Put(context.Entities, truckEntity, visit with
                {
                    Reason = waitReason, ServiceStartedTick = 0, ServiceProgress = 0
                });
                VehicleDockingService.Put(context.Entities, truckEntity, order with { WaitReason = waitReason });
                _docks.Exit(context, truckEntity);
                CargoDeliveryFuelPolicy.PrepareDockMovement(context, _inventories, truckEntity);
                continue;
            }
            if (!_docks.CanTransfer(context, truckEntity, visit.Generation, quantity)) continue;
            double loadedFuel = TransferTowardTarget(loadingInventory, truck.InventoryId, ResourceIds.Fuel, truck.FuelTarget);
            double loadedAmmunition = TransferTowardTarget(loadingInventory, truck.InventoryId, ResourceIds.Ammunition, truck.AmmunitionTarget);
            Progress?.Record(context.Tick, truck.Owner, GameplayProgressKind.SupplyLoadedFuel, truckEntity, order.Source,
                truckEntity, visit.Generation, ResourceIds.Fuel, loadedFuel, sourceBuilding.BuildingId.Value);
            Progress?.Record(context.Tick, truck.Owner, GameplayProgressKind.SupplyLoadedAmmunition, truckEntity, order.Source,
                truckEntity, visit.Generation, ResourceIds.Ammunition, loadedAmmunition, sourceBuilding.BuildingId.Value);
            fuelTransferred += loadedFuel;
            ammunitionTransferred += loadedAmmunition;
            if (loadedFuel + loadedAmmunition > QuantityEpsilon) VehicleDockingService.RecordTransfer(context, truckEntity, visit.Generation);
            // Field distribution runs after this phase. Confirm the completed
            // load next tick so its final batch can serve nearby recipients first.
        }
    }

    private double TransferTowardTarget(
        InventoryId source,
        InventoryId destination,
        ResourceId resource,
        double targetQuantity)
    {
        if (!_inventories.Contains(source) ||
            !_inventories.Contains(destination))
        {
            return 0.0;
        }

        double current =
            _inventories.GetQuantity(
                destination,
                resource);
        double deficit =
            Math.Min(20, Math.Max(
                0.0,
                targetQuantity - current));

        return TransferAvailable(
            source,
            destination,
            resource,
            deficit);
    }

    private void CaptureProviders(SimulationContext context)
    {
        _providers.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<SupplyProvider>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            SupplyProvider provider =
                context.Entities.GetComponent<SupplyProvider>(entity);

            if (context.Entities.HasComponent<SupplyTruck>(entity) && context.Entities.HasComponent<CargoTransportOrder>(entity)) continue;
            if (!provider.Enabled ||
                !_inventories.Contains(provider.InventoryId) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform))
            {
                continue;
            }

            bool isDepot =
                context.Entities.TryGetComponent(
                    entity,
                    out SupplyDepot depot);
            if (isDepot &&
                depot.State != SupplyDepotState.Operational)
            {
                continue;
            }

            _providers.Add(
                new ProviderCandidate(
                    entity,
                    provider,
                    transform.Position,
                    isDepot,
                    context.Entities.HasComponent<SupplyTruck>(entity)));
        }
    }

    private void CaptureRecipients(SimulationContext context)
    {
        _recipients.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<ControllableEntity>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            ControllableEntity controllable =
                context.Entities.GetComponent<ControllableEntity>(entity);

            if (!controllable.IsControllable ||
                !context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform))
            {
                continue;
            }

            bool hasFuel =
                context.Entities.HasComponent<UnitFuelState>(entity);
            bool hasAmmunition =
                context.Entities.HasComponent<AmmunitionState>(entity);

            // Nothing on the ground can fill a unit in flight.
            if (!hasFuel && !hasAmmunition ||
                context.Entities.TryGetComponent(entity, out AirMovementState flight) && flight.IsAirborne)
            {
                continue;
            }

            BattlefieldSupplyPriority priority =
                context.Entities.TryGetComponent(
                    entity,
                    out UnitSupplyPriority configuredPriority)
                    ? configuredPriority.Priority
                    : BattlefieldSupplyPriority.Normal;

            _recipients.Add(
                new RecipientCandidate(
                    entity,
                    controllable.Owner,
                    transform.Position,
                    priority,
                    hasFuel,
                    hasAmmunition));
        }

        _recipients.Sort(
            static (left, right) =>
            {
                int priority =
                    left.Priority.CompareTo(right.Priority);
                return priority != 0
                    ? priority
                    : left.Entity.CompareTo(right.Entity);
            });
    }

    private void ResupplyRecipients(
        SimulationContext context,
        ref double fuelTransferred,
        ref double ammunitionTransferred)
    {
        for (int index = 0; index < _recipients.Count; index++)
        {
            RecipientCandidate recipient =
                _recipients[index];

            EntityId preferredProvider =
                context.Entities.TryGetComponent(
                    recipient.Entity,
                    out ResupplyOrder order)
                    ? order.Provider
                    : EntityId.Invalid;

            if (recipient.HasFuel &&
                context.Entities.TryGetComponent(
                    recipient.Entity,
                    out UnitFuelState fuel) &&
                _inventories.Contains(fuel.InventoryId))
            {
                double deficit =
                    Math.Max(
                        0.0,
                        fuel.Capacity -
                        _inventories.GetQuantity(
                            fuel.InventoryId,
                            ResourceIds.Fuel));

                bool cargoDrive = context.Entities.HasComponent<CargoTransport>(recipient.Entity) &&
                    !context.Entities.HasComponent<SupplyTruck>(recipient.Entity);
                bool mobileRescue = cargoDrive && context.Entities.HasComponent<ResupplyOrder>(recipient.Entity) &&
                    (!context.Entities.TryGetComponent(recipient.Entity, out CargoFuelServiceState service) ||
                     service.Phase == CargoFuelServicePhase.AwaitingFuelRescue);
                if (deficit > QuantityEpsilon &&
                    (!cargoDrive || mobileRescue) &&
                    !CargoDeliveryFuelPolicy.ShouldDeferRefueling(context.Entities, _inventories, recipient.Entity) &&
                    TrySelectProvider(
                        recipient,
                        ResourceIds.Fuel,
                        preferredProvider,
                        cargoDrive,
                        out ProviderCandidate provider))
                {
                    double actual = TransferAvailable(provider.Provider.InventoryId, fuel.InventoryId, ResourceIds.Fuel, deficit);
                    fuelTransferred += actual;
                    UnitExperienceRules.RecordSupport(context.Entities, provider.Entity, recipient.Entity, UnitExperienceRules.SupplyPoints * actual / fuel.Capacity, context.Tick);
                    if (context.Entities.HasComponent<SupplyTruck>(provider.Entity))
                        Progress?.Record(context.Tick, recipient.Owner, GameplayProgressKind.FieldFuelTransferred, provider.Entity,
                            provider.Entity, recipient.Entity, context.Tick.Value, ResourceIds.Fuel, actual);
                }
            }

            if (recipient.HasAmmunition &&
                context.Entities.TryGetComponent(
                    recipient.Entity,
                    out AmmunitionState ammunition) &&
                _inventories.Contains(ammunition.InventoryId))
            {
                double deficit =
                    Math.Max(
                        0.0,
                        ammunition.Capacity -
                        _inventories.GetQuantity(
                            ammunition.InventoryId,
                            ResourceIds.Ammunition));

                if (deficit > QuantityEpsilon &&
                    TrySelectProvider(
                        recipient,
                        ResourceIds.Ammunition,
                        preferredProvider,
                        false,
                        out ProviderCandidate provider))
                {
                    double actual = TransferAvailable(provider.Provider.InventoryId, ammunition.InventoryId, ResourceIds.Ammunition, deficit);
                    ammunitionTransferred += actual;
                    UnitExperienceRules.RecordSupport(context.Entities, provider.Entity, recipient.Entity, UnitExperienceRules.SupplyPoints * actual / ammunition.Capacity, context.Tick);
                    if (context.Entities.HasComponent<SupplyTruck>(provider.Entity))
                        Progress?.Record(context.Tick, recipient.Owner, GameplayProgressKind.FieldAmmunitionTransferred, provider.Entity,
                            provider.Entity, recipient.Entity, context.Tick.Value, ResourceIds.Ammunition, actual);
                }
            }

            RefillSmoke(context, recipient, preferredProvider);
        }
    }

    // Smoke comes after fuel and ammunition, one charge at a time, from the ammunition of the provider.
    private void RefillSmoke(SimulationContext context, in RecipientCandidate recipient, EntityId preferredProvider)
    {
        if (!context.Entities.TryGetComponent(recipient.Entity, out SmokeLauncher launcher) ||
            launcher.Charges >= launcher.MaximumCharges || context.Tick < launcher.NextRefillTick ||
            !TrySelectProvider(recipient, ResourceIds.Ammunition, preferredProvider, false, out ProviderCandidate provider) ||
            _inventories.GetAvailableQuantity(provider.Provider.InventoryId, ResourceIds.Ammunition) < SmokeLauncher.AmmunitionPerCharge ||
            !_inventories.Remove(provider.Provider.InventoryId, ResourceIds.Ammunition, SmokeLauncher.AmmunitionPerCharge).Succeeded) return;
        context.Entities.SetComponent(recipient.Entity, launcher with
        {
            Charges = launcher.Charges + 1,
            NextRefillTick = new(context.Tick.Value + SmokeLauncher.RefillTicks)
        });
    }

    private bool TrySelectProvider(
        in RecipientCandidate recipient,
        ResourceId resource,
        EntityId preferredProvider,
        bool mobileOnly,
        out ProviderCandidate selected)
    {
        selected = default;
        float bestDistanceSquared = float.PositiveInfinity;

        for (int index = 0; index < _providers.Count; index++)
        {
            ProviderCandidate candidate =
                _providers[index];

            if (candidate.Entity == recipient.Entity || mobileOnly && !candidate.IsTruck)
            {
                continue;
            }

            if (candidate.Provider.Owner != recipient.Owner)
            {
                continue;
            }

            float distanceSquared =
                HorizontalDistanceSquared(
                    recipient.Position,
                    candidate.Position);
            float maximumDistanceSquared =
                candidate.Provider.ResupplyRangeMeters *
                candidate.Provider.ResupplyRangeMeters;

            // Most providers are out of range, and the distance is cheaper than a look into the stock.
            if (distanceSquared > maximumDistanceSquared ||
                _inventories.GetAvailableQuantity(
                    candidate.Provider.InventoryId,
                    resource) <= QuantityEpsilon)
            {
                continue;
            }

            if (preferredProvider.IsValid)
            {
                if (candidate.Entity == preferredProvider)
                {
                    selected = candidate;
                    return true;
                }

                continue;
            }

            if (!selected.Entity.IsValid ||
                distanceSquared < bestDistanceSquared ||
                (distanceSquared == bestDistanceSquared &&
                 candidate.Entity < selected.Entity))
            {
                selected = candidate;
                bestDistanceSquared = distanceSquared;
            }
        }

        return selected.Entity.IsValid;
    }

    private double TransferAvailable(
        InventoryId source,
        InventoryId destination,
        ResourceId resource,
        double requestedQuantity)
    {
        if (requestedQuantity <= QuantityEpsilon ||
            !_inventories.Contains(source) ||
            !_inventories.Contains(destination))
        {
            return 0.0;
        }

        double available =
            _inventories.GetAvailableQuantity(
                source,
                resource);
        double addable =
            _inventories.GetAddableQuantity(
                destination,
                resource,
                requestedQuantity);
        double quantity =
            Math.Min(
                requestedQuantity,
                Math.Min(
                    available,
                    addable));

        if (quantity <= QuantityEpsilon)
        {
            return 0.0;
        }

        InventoryOperationResult result =
            _inventories.Transfer(
                source,
                destination,
                resource,
                quantity);

        EngineInvariant.Require(
            result.Succeeded,
            DiagnosticCategory.Simulation,
            "BATTLEFIELD_SUPPLY_TRANSFER_FAILED",
            $"Validated battlefield supply transfer failed for resource {resource}.");

        return quantity;
    }

    private void UpdateOperationalStatesAndDiagnostics(
        SimulationContext context,
        double fuelTransferred,
        double ammunitionTransferred)
    {
        int supplied = 0;
        int low = 0;
        int critical = 0;
        int unsupplied = 0;

        BattlefieldSupplyUnitReadModel[]? unitModels =
            DebugCaptureEnabled
                ? new BattlefieldSupplyUnitReadModel[_recipients.Count]
                : null;

        for (int index = 0; index < _recipients.Count; index++)
        {
            RecipientCandidate recipient = _recipients[index];

            double fuelFraction = 1.0;
            if (recipient.HasFuel &&
                context.Entities.TryGetComponent(
                    recipient.Entity,
                    out UnitFuelState fuel))
            {
                fuelFraction =
                    GetResourceFraction(
                        fuel.InventoryId,
                        ResourceIds.Fuel,
                        fuel.Capacity);

                SupplyMovementConstraint constraint =
                    BattlefieldSupplyFactory.CreateMovementConstraint(
                        fuelFraction,
                        CargoDeliveryFuelPolicy.MayCrawl(
                            context.Entities,
                            recipient.Entity));

                if (context.Entities.HasComponent<
                        SupplyMovementConstraint>(recipient.Entity))
                {
                    context.Entities.SetComponent(
                        recipient.Entity,
                        constraint);
                }
                else
                {
                    context.Entities.AddComponent(
                        recipient.Entity,
                        constraint);
                }
            }

            double ammunitionFraction = 1.0;
            if (recipient.HasAmmunition &&
                context.Entities.TryGetComponent(
                    recipient.Entity,
                    out AmmunitionState ammunition))
            {
                ammunitionFraction =
                    GetResourceFraction(
                        ammunition.InventoryId,
                        ResourceIds.Ammunition,
                        ammunition.Capacity);
            }

            BattlefieldSupplyStatus status =
                BattlefieldSupplyFactory.ResolveStatus(
                    fuelFraction,
                    ammunitionFraction);

            var state =
                new UnitSupplyState(
                    fuelFraction,
                    ammunitionFraction,
                    status,
                    context.Tick);

            if (context.Entities.HasComponent<UnitSupplyState>(
                    recipient.Entity))
            {
                context.Entities.SetComponent(
                    recipient.Entity,
                    state);
            }
            else
            {
                context.Entities.AddComponent(
                    recipient.Entity,
                    state);
            }

            if (context.Entities.TryGetComponent(
                    recipient.Entity,
                    out ResupplyOrder activeOrder) &&
                IsResupplyOrderSatisfied(
                    activeOrder,
                    recipient.HasFuel,
                    fuelFraction,
                    recipient.HasAmmunition,
                    ammunitionFraction))
            {
                CompleteResupplyOrderIfPresent(
                    context,
                    recipient.Entity);
            }

            switch (status)
            {
                case BattlefieldSupplyStatus.Supplied:
                    supplied++;
                    break;
                case BattlefieldSupplyStatus.LowSupply:
                    low++;
                    break;
                case BattlefieldSupplyStatus.Critical:
                    critical++;
                    break;
                case BattlefieldSupplyStatus.Unsupplied:
                    unsupplied++;
                    break;
            }

            EntityId provider =
                context.Entities.TryGetComponent(
                    recipient.Entity,
                    out ResupplyOrder resupplyOrder)
                    ? resupplyOrder.Provider
                    : EntityId.Invalid;

            if (unitModels is not null)
            {
                unitModels[index] =
                    new BattlefieldSupplyUnitReadModel(
                        recipient.Entity,
                        status,
                        recipient.Priority,
                        fuelFraction,
                        ammunitionFraction,
                        recipient.Position,
                        provider);
            }
        }

        BattlefieldSupplyProviderReadModel[]? providerModels =
            DebugCaptureEnabled
                ? new BattlefieldSupplyProviderReadModel[_providers.Count]
                : null;
        int depotCount = 0;
        int truckCount = 0;

        for (int index = 0; index < _providers.Count; index++)
        {
            ProviderCandidate provider =
                _providers[index];

            if (provider.IsDepot)
            {
                depotCount++;
            }

            if (provider.IsTruck)
            {
                truckCount++;
            }

            if (providerModels is not null)
            {
                providerModels[index] =
                    new BattlefieldSupplyProviderReadModel(
                        provider.Entity,
                        provider.IsDepot,
                        provider.IsTruck,
                        _inventories.GetQuantity(
                            provider.Provider.InventoryId,
                            ResourceIds.Fuel),
                        _inventories.GetQuantity(
                            provider.Provider.InventoryId,
                            ResourceIds.Ammunition),
                        provider.Provider.ResupplyRangeMeters,
                        provider.Position);
            }
        }

        Metrics =
            new BattlefieldSupplyMetrics(
                supplied,
                low,
                critical,
                unsupplied,
                _providers.Count,
                depotCount,
                truckCount,
                fuelTransferred,
                ammunitionTransferred,
                _totalFuelTransferred,
                _totalAmmunitionTransferred);

        LastDebugSnapshot =
            DebugCaptureEnabled
                ? new BattlefieldSupplyDebugSnapshot(
                    Metrics,
                    unitModels!,
                    providerModels!)
                : BattlefieldSupplyDebugSnapshot.Empty;
    }

    private double GetResourceFraction(
        InventoryId inventory,
        ResourceId resource,
        double capacity)
    {
        if (!_inventories.Contains(inventory) ||
            capacity <= 0.0)
        {
            return 0.0;
        }

        return Math.Clamp(
            _inventories.GetQuantity(
                inventory,
                resource) / capacity,
            0.0,
            1.0);
    }

    private static bool IsResupplyOrderSatisfied(
        in ResupplyOrder order,
        bool hasFuel,
        double fuelFraction,
        bool hasAmmunition,
        double ammunitionFraction)
    {
        BattlefieldSupplyResource requested =
            order.RequestedResources == BattlefieldSupplyResource.None
                ? BattlefieldSupplyResource.All
                : order.RequestedResources;

        bool fuelSatisfied =
            !requested.HasFlag(BattlefieldSupplyResource.Fuel) ||
            !hasFuel ||
            fuelFraction >= 1.0 - QuantityEpsilon;
        bool ammunitionSatisfied =
            !requested.HasFlag(BattlefieldSupplyResource.Ammunition) ||
            !hasAmmunition ||
            ammunitionFraction >= 1.0 - QuantityEpsilon;

        return fuelSatisfied && ammunitionSatisfied;
    }

    private static void CompleteResupplyOrderIfPresent(
        SimulationContext context,
        EntityId entity)
    {
        if (!context.Entities.HasComponent<ResupplyOrder>(entity))
        {
            return;
        }

        context.Entities.RemoveComponent<ResupplyOrder>(entity);

        if (context.Entities.HasComponent<MovementOrder>(entity))
        {
            context.Entities.RemoveComponent<MovementOrder>(entity);
        }

        if (context.Entities.HasComponent<NavigationPendingPath>(entity))
        {
            context.Entities.RemoveComponent<NavigationPendingPath>(entity);
        }

        if (context.Entities.HasComponent<NavigationRouteState>(entity))
        {
            context.Entities.RemoveComponent<NavigationRouteState>(entity);
        }

        if (context.Entities.HasComponent<NavigationFailureState>(entity))
        {
            context.Entities.RemoveComponent<NavigationFailureState>(entity);
        }
    }

    private static double HorizontalDistance(
        Vector3 left,
        Vector3 right) =>
        Math.Sqrt(
            HorizontalDistanceSquared(
                left,
                right));

    private static float HorizontalDistanceSquared(
        Vector3 left,
        Vector3 right)
    {
        float x = left.X - right.X;
        float z = left.Z - right.Z;
        return x * x + z * z;
    }

    private readonly record struct RecipientCandidate(
        EntityId Entity,
        PlayerId Owner,
        Vector3 Position,
        BattlefieldSupplyPriority Priority,
        bool HasFuel,
        bool HasAmmunition);

    private readonly record struct ProviderCandidate(
        EntityId Entity,
        SupplyProvider Provider,
        Vector3 Position,
        bool IsDepot,
        bool IsTruck);
}
