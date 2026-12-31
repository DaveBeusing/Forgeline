using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed class BuildingCommandProcessingSystem : ISimulationSystem
{
    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    private readonly BuildingDefinitionCatalog _definitions;
    private readonly BuildingPlacementService _placement;
    private readonly InventoryStore _inventories;
    private readonly SpatialGridIndex _spatialIndex;
    private readonly List<EntityId> _pendingRequests = new();
    private readonly Dictionary<PlayerId, BuildCommandResult> _lastResultsByPlayer =
        new();
    private readonly Dictionary<PlayerCommandCorrelationId, BuildCommandResult>
        _resultsByCorrelation = new();
    private long _acceptedCommands;
    private long _rejectedCommands;
    private BuildCommandRejectionReason _lastRejection;
    private BuildingPlacementFailureReason _lastPlacementFailure;
    private EntityId _lastCreatedSite;

    public BuildingCommandProcessingSystem(
        BuildingDefinitionCatalog definitions,
        BuildingPlacementService placement,
        InventoryStore inventories,
        SpatialGridIndex spatialIndex)
    {
        _definitions = definitions ??
            throw new ArgumentNullException(nameof(definitions));
        _placement = placement ??
            throw new ArgumentNullException(nameof(placement));
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
        _spatialIndex = spatialIndex ??
            throw new ArgumentNullException(nameof(spatialIndex));
    }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public BuildCommandMetrics Metrics =>
        new(
            _acceptedCommands,
            _rejectedCommands,
            _lastRejection,
            _lastPlacementFailure,
            _lastCreatedSite);

    public bool TryGetLastResult(
        PlayerId player,
        out BuildCommandResult result)
    {
        result = default;

        return player.IsSpecified &&
            _lastResultsByPlayer.TryGetValue(
                player,
                out result);
    }

    public bool TryTakeResult(
        PlayerCommandCorrelationId correlationId,
        out BuildCommandResult result)
    {
        if (!correlationId.IsSpecified)
        {
            result = default;
            return false;
        }

        if (!_resultsByCorrelation.Remove(
                correlationId,
                out result))
        {
            result = default;
            return false;
        }

        return true;
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _pendingRequests.Clear();
        foreach (EntityId entity in
                 context.Entities.Query<BuildingBuildRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _pendingRequests.Add(entity);
        }

        for (int index = 0; index < _pendingRequests.Count; index++)
        {
            EntityId requestEntity = _pendingRequests[index];
            if (!context.Entities.IsAlive(requestEntity) ||
                !context.Entities.TryGetComponent(
                    requestEntity,
                    out BuildingBuildRequest request))
            {
                continue;
            }

            ProcessRequest(context, requestEntity, request);
        }
    }

    private void ProcessRequest(
        SimulationContext context,
        EntityId requestEntity,
        in BuildingBuildRequest request)
    {
        if (!_definitions.TryGet(
                request.BuildingId,
                out BuildingDefinition? definition))
        {
            Reject(
                context,
                requestEntity,
                request,
                BuildCommandRejectionReason.UnknownBuilding,
                BuildingPlacementFailureReason.UnknownBuilding);
            return;
        }

        BuildingPlacementResult placement = _placement.Evaluate(
            context.Entities,
            request.Issuer,
            request.BuildingId,
            request.Position,
            request.Orientation,
            playerGrid: request.PlayerGrid);

        if (!placement.IsValid)
        {
            Reject(
                context,
                requestEntity,
                request,
                BuildCommandRejectionReason.PlacementInvalid,
                placement.Failure);
            return;
        }

        if (!TryResolveSourceInventory(
                context.Entities,
                request,
                out InventoryId inventoryId))
        {
            Reject(
                context,
                requestEntity,
                request,
                BuildCommandRejectionReason.InvalidSourceInventory,
                BuildingPlacementFailureReason.None);
            return;
        }

        if (!IsSourceInventoryOwnedBy(
                context.Entities,
                request.SourceInventory,
                request.Issuer))
        {
            Reject(
                context,
                requestEntity,
                request,
                BuildCommandRejectionReason.SourceInventoryOwnershipMismatch,
                BuildingPlacementFailureReason.None);
            return;
        }

        bool materialsWaived = CostPolicy.WaivesMaterials(request.Issuer);
        // Material that a helicopter brought to the place comes first.
        if (!materialsWaived && AirSupplyRules.TryFindMaterial(context.Entities, _inventories, request.Issuer, placement.Bounds.Center,
                [.. definition.Costs.Select(static cost => (cost.ResourceId, cost.Quantity))], out InventoryId nearby)) inventoryId = nearby;
        if (!materialsWaived && !TryReserveCosts(inventoryId, definition))
        {
            Reject(
                context,
                requestEntity,
                request,
                BuildCommandRejectionReason.InsufficientResources,
                BuildingPlacementFailureReason.None);
            return;
        }

        ResourceId extractedResourceId = ResourceId.None;
        if (placement.ResourceDeposit.IsValid &&
            context.Entities.TryGetComponent(
                placement.ResourceDeposit,
                out ResourceDeposit deposit))
        {
            extractedResourceId = deposit.ResourceId;
        }

        EntityId site = context.Entities.CreateEntity();
        Vector3 visualScale = new(
            definition.Footprint.Width,
            definition.Footprint.Height,
            definition.Footprint.Depth);
        var transform = new WorldTransform(
            placement.Bounds.Center,
            BuildingFootprint.GetRotation(request.Orientation),
            visualScale);
        Vector3 halfExtents =
            (placement.Bounds.Maximum - placement.Bounds.Minimum) * 0.5f;
        var presence = new SpatialPresence(
            halfExtents,
            new SpatialEntryMetadata(
                request.Issuer.Value,
                (ulong)ControllableEntityCategory.Building,
                Fortification.IsPassable(definition.Fortification) ? SpatialMobility.Passable : SpatialMobility.Static));

        context.Entities.AddComponent(site, transform);
        context.Entities.AddComponent(site, new VisualIdentity(definition.VisualId));
        context.Entities.AddComponent(
            site,
            new ControllableEntity(
                request.Issuer,
                ControllableEntityCategory.Building));
        context.Entities.AddComponent(site, presence);
        if (definition.Fortification != FortificationKind.None)
        {
            context.Entities.AddComponent(site, new Fortification(definition.Fortification));
            context.Entities.AddComponent(site, default(SiteCrew));
        }
        if (definition.Fortification == FortificationKind.Minefield)
            context.Entities.AddComponent(site, new Minefield(Minefield.MinesPerSegment, default, 0));
        if (definition.LoadingDock is BuildingLoadingDock dock)
            context.Entities.AddComponent(site, dock);
        context.Entities.AddComponent(
            site,
            new ConstructionSite(
                request.BuildingId,
                request.Issuer,
                inventoryId,
                context.Tick,
                definition.ConstructionTicks,
                progressTicks: 0,
                extractedResourceId,
                placement.ResourceDeposit)
            {
                MaterialsWaived = materialsWaived
            });

        _spatialIndex.Upsert(presence.CreateEntry(site, transform));

        _acceptedCommands++;
        _lastRejection = BuildCommandRejectionReason.None;
        _lastPlacementFailure = BuildingPlacementFailureReason.None;
        _lastCreatedSite = site;
        var result =
            new BuildCommandResult(
                request.Issuer,
                request.BuildingId,
                Accepted: true,
                BuildCommandRejectionReason.None,
                BuildingPlacementFailureReason.None,
                site,
                context.Tick)
            {
                CorrelationId =
                    request.CorrelationId
            };
        _lastResultsByPlayer[request.Issuer] =
            result;
        StoreCorrelatedResult(result);

        context.Entities.DestroyEntity(requestEntity);
    }

    private static bool IsSourceInventoryOwnedBy(
        EntityRegistry entities,
        EntityId source,
        PlayerId issuer)
    {
        if (entities.TryGetComponent(
                source,
                out CompletedBuilding completed))
        {
            return completed.Owner == issuer;
        }

        if (entities.TryGetComponent(
                source,
                out StorageDepot storageDepot) &&
            storageDepot.Owner.IsSpecified)
        {
            return storageDepot.Owner.Value == issuer.Value;
        }

        if (entities.TryGetComponent(
                source,
                out SupplyDepot supplyDepot))
        {
            return supplyDepot.Owner == issuer;
        }

        if (entities.TryGetComponent(
                source,
                out ControllableEntity controllable))
        {
            return controllable.Owner == issuer;
        }

        return true;
    }

    private bool TryResolveSourceInventory(
        EntityRegistry entities,
        in BuildingBuildRequest request,
        out InventoryId inventoryId)
    {
        if (!entities.IsAlive(request.SourceInventory) ||
            !entities.TryGetComponent(
                request.SourceInventory,
                out InventoryStorage storage) ||
            !_inventories.Contains(storage.InventoryId))
        {
            inventoryId = InventoryId.None;
            return false;
        }

        inventoryId = storage.InventoryId;
        return true;
    }

    private bool TryReserveCosts(
        InventoryId inventoryId,
        BuildingDefinition definition)
    {
        int reservedCount = 0;

        for (int index = 0; index < definition.Costs.Count; index++)
        {
            BuildingResourceCost cost = definition.Costs[index];
            InventoryOperationResult result =
                _inventories.Reserve(
                    inventoryId,
                    cost.ResourceId,
                    cost.Quantity);

            if (result.Succeeded)
            {
                reservedCount++;
                continue;
            }

            for (int rollbackIndex = reservedCount - 1;
                 rollbackIndex >= 0;
                 rollbackIndex--)
            {
                BuildingResourceCost reserved =
                    definition.Costs[rollbackIndex];
                InventoryOperationResult rollback =
                    _inventories.ReleaseReservation(
                        inventoryId,
                        reserved.ResourceId,
                        reserved.Quantity);

                EngineInvariant.Require(
                    rollback.Succeeded,
                    DiagnosticCategory.Simulation,
                    "CONSTRUCTION_RESERVATION_ROLLBACK_FAILED",
                    $"Failed to roll back construction reservation for inventory {inventoryId}.");
            }

            return false;
        }

        return true;
    }

    private void StoreCorrelatedResult(
        in BuildCommandResult result)
    {
        if (!result.CorrelationId.IsSpecified)
        {
            return;
        }

        _resultsByCorrelation[result.CorrelationId] =
            result;
    }

    private void Reject(
        SimulationContext context,
        EntityId requestEntity,
        in BuildingBuildRequest request,
        BuildCommandRejectionReason rejection,
        BuildingPlacementFailureReason placementFailure)
    {
        _rejectedCommands++;
        _lastRejection = rejection;
        _lastPlacementFailure = placementFailure;
        _lastCreatedSite = EntityId.Invalid;
        var result =
            new BuildCommandResult(
                request.Issuer,
                request.BuildingId,
                Accepted: false,
                rejection,
                placementFailure,
                EntityId.Invalid,
                context.Tick)
            {
                CorrelationId =
                    request.CorrelationId
            };
        _lastResultsByPlayer[request.Issuer] =
            result;
        StoreCorrelatedResult(result);

        context.Entities.DestroyEntity(requestEntity);
    }
}

public sealed class BuildingConstructionSystem : ISimulationSystem
{
    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    /// <summary>The direction of a runway depends on them.</summary>
    internal ForgeLine.World.AxisAlignedBounds? MapBounds { get; init; }

    /// <summary>What a scout recognizes a finished building by.</summary>
    public static uint IdentityKeyOf(BuildingId building) => 0x8000_0000u | checked((uint)building.Value);

    private readonly BuildingDefinitionCatalog _definitions;
    private readonly InventoryStore _inventories;
    private readonly SpatialGridIndex _spatialIndex;
    private readonly List<EntityId> _sites = new();
    private long _cancelledSites;
    private long _completedBuildings;

    public BuildingConstructionSystem(
        BuildingDefinitionCatalog definitions,
        InventoryStore inventories,
        SpatialGridIndex spatialIndex)
    {
        _definitions = definitions ??
            throw new ArgumentNullException(nameof(definitions));
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
        _spatialIndex = spatialIndex ??
            throw new ArgumentNullException(nameof(spatialIndex));
    }

    public SimulationPhase Phase => SimulationPhase.Economy;

    public BuildingConstructionMetrics Metrics { get; private set; }

    public void CancelForSourceInventories(
        SimulationContext context,
        IReadOnlyCollection<InventoryId> destroyedInventories)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(destroyedInventories);
        _sites.Clear();
        foreach (EntityId entity in context.Entities.Query<ConstructionSite>(QueryIterationOrder.StableByEntityIndex))
        {
            ConstructionSite site = context.Entities.GetComponent<ConstructionSite>(entity);
            if (destroyedInventories.Contains(site.SourceInventory))
                _sites.Add(entity);
        }

        foreach (EntityId entity in _sites)
            Cancel(context, entity, context.Entities.GetComponent<ConstructionSite>(entity));
        Metrics = new BuildingConstructionMetrics(
            context.Entities.GetComponentCount<ConstructionSite>(), _cancelledSites, _completedBuildings);
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _sites.Clear();
        foreach (EntityId entity in
                 context.Entities.Query<ConstructionSite>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _sites.Add(entity);
        }

        for (int index = 0; index < _sites.Count; index++)
        {
            EntityId entity = _sites[index];
            if (!context.Entities.IsAlive(entity) ||
                !context.Entities.TryGetComponent(
                    entity,
                    out ConstructionSite site))
            {
                continue;
            }

            if (context.Entities.HasComponent<ConstructionCancellationRequest>(entity))
            {
                Cancel(context, entity, site);
                continue;
            }

            uint ticks = 1;
            if (context.Entities.TryGetComponent(entity, out SiteCrew crew))
            {
                (int done, int rest) = Math.DivRem(crew.Rest + crew.Work, FieldWork.EngineerWork);
                ticks = (uint)done;
                if (rest != crew.Rest) context.Entities.SetComponent(entity, crew with { Rest = rest });
            }

            ConstructionSite advanced = site.Advance(CostPolicy.FinishesInstantly(site.Owner), ticks);
            if (!advanced.IsComplete)
            {
                context.Entities.SetComponent(entity, advanced);
                continue;
            }

            Complete(context, entity, advanced);
        }

        int activeSites = 0;
        foreach (EntityId unused in
                 context.Entities.Query<ConstructionSite>())
        {
            _ = unused;
            activeSites++;
        }

        Metrics = new BuildingConstructionMetrics(
            activeSites,
            _cancelledSites,
            _completedBuildings);
    }

    private void Cancel(
        SimulationContext context,
        EntityId entity,
        in ConstructionSite site)
    {
        BuildingDefinition definition = _definitions[site.BuildingId];
        if (!site.MaterialsWaived)
            ReleaseReservations(site.SourceInventory, definition);

        _spatialIndex.Remove(entity);
        context.Entities.DestroyEntity(entity);
        _cancelledSites++;
    }

    private void Complete(
        SimulationContext context,
        EntityId entity,
        in ConstructionSite site)
    {
        BuildingDefinition definition = _definitions[site.BuildingId];

        if (!site.MaterialsWaived)
        {
            ValidateReservations(site.SourceInventory, definition);
            ConsumeReservations(site.SourceInventory, definition);
        }

        ActivateCapabilities(
            context.Entities,
            entity,
            site,
            definition,
            context.Tick);

        context.Entities.AddComponent(
            entity,
            new PaidBuildingMaterials(site.MaterialsWaived ? [] : definition.Costs.ToArray()));
        context.Entities.AddComponent(
            entity,
            new CompletedBuilding(
                site.BuildingId,
                site.Owner,
                context.Tick));
        context.Entities.RemoveComponent<ConstructionSite>(entity);
        if (context.Entities.HasComponent<SiteCrew>(entity)) context.Entities.RemoveComponent<SiteCrew>(entity);
        BuildingCombatInitialization.Initialize(context.Entities, entity, definition);

        _completedBuildings++;
    }

    private void ReleaseReservations(
        InventoryId inventoryId,
        BuildingDefinition definition)
    {
        for (int index = 0; index < definition.Costs.Count; index++)
        {
            BuildingResourceCost cost = definition.Costs[index];
            InventoryOperationResult result =
                _inventories.ReleaseReservation(
                    inventoryId,
                    cost.ResourceId,
                    cost.Quantity);

            EngineInvariant.Require(
                result.Succeeded,
                DiagnosticCategory.Simulation,
                "CONSTRUCTION_REFUND_FAILED",
                $"Failed to release construction resources from inventory {inventoryId}.");
        }
    }

    private void ValidateReservations(
        InventoryId inventoryId,
        BuildingDefinition definition)
    {
        EngineInvariant.Require(
            _inventories.Contains(inventoryId),
            DiagnosticCategory.Simulation,
            "CONSTRUCTION_SOURCE_INVENTORY_MISSING",
            $"Construction inventory {inventoryId} disappeared before completion.");

        for (int index = 0; index < definition.Costs.Count; index++)
        {
            BuildingResourceCost cost = definition.Costs[index];
            EngineInvariant.Require(
                _inventories.GetReservedQuantity(
                    inventoryId,
                    cost.ResourceId) >= cost.Quantity,
                DiagnosticCategory.Simulation,
                "CONSTRUCTION_RESERVATION_MISSING",
                $"Construction reservation for resource {cost.ResourceId} is incomplete.");
        }
    }

    private void ConsumeReservations(
        InventoryId inventoryId,
        BuildingDefinition definition)
    {
        for (int index = 0; index < definition.Costs.Count; index++)
        {
            BuildingResourceCost cost = definition.Costs[index];
            InventoryOperationResult result =
                _inventories.ConsumeReserved(
                    inventoryId,
                    cost.ResourceId,
                    cost.Quantity);

            EngineInvariant.Require(
                result.Succeeded,
                DiagnosticCategory.Simulation,
                "CONSTRUCTION_RESOURCE_COMMIT_FAILED",
                $"Failed to consume reserved construction resources from inventory {inventoryId}.");
        }
    }

    private void ActivateCapabilities(
        EntityRegistry entities,
        EntityId entity,
        in ConstructionSite site,
        BuildingDefinition definition,
        SimulationTick activatedAtTick)
    {
        FactionId owner = ToFactionId(site.Owner);

        bool usesPower =
            definition.Capabilities.HasFlag(BuildingCapability.PowerGeneration) ||
            definition.Capabilities.HasFlag(BuildingCapability.PowerConsumption);

        if (usesPower)
        {
            entities.AddComponent(
                entity,
                new PowerNetworkMembership(
                    ToPowerNetworkId(site.Owner)));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.PowerGeneration))
        {
            entities.AddComponent(
                entity,
                new PowerGenerator(definition.PowerGeneration));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.PowerConsumption))
        {
            entities.AddComponent(
                entity,
                new PowerConsumer(
                    definition.PowerDemand,
                    definition.PowerPriority));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Storage))
        {
            IEnumerable<ResourceId>? acceptedResources =
                definition.Capabilities.HasFlag(BuildingCapability.Extraction) &&
                site.ExtractedResourceId.IsSpecified
                    ? new[] { site.ExtractedResourceId }
                    : site.BuildingId == BuildingIds.AidStation ? [ResourceIds.Steel, ResourceIds.Electronics]
                    : site.BuildingId == BuildingIds.FieldHelipad ? [ResourceIds.Fuel, ResourceIds.Ammunition, ResourceIds.Steel] : null;

            InventoryId inventoryId =
                _inventories.CreateInventory(
                    new InventorySpecification(
                        definition.StorageCapacity,
                        acceptedResources));

            entities.AddComponent(
                entity,
                new InventoryStorage(inventoryId));

            if (site.BuildingId == BuildingIds.StorageDepot)
            {
                entities.AddComponent(
                    entity,
                    new StorageDepot(inventoryId, owner));
            }

            if (site.BuildingId == BuildingIds.LogisticsHub)
            {
                entities.AddComponent(
                    entity,
                    new LogisticsHub(inventoryId, owner));
            }

            if (site.BuildingId == BuildingIds.AidStation)
            {
                entities.AddComponent(entity, new TreatmentProvider(site.Owner, FieldMedicineRules.BuildingRangeMeters));
                entities.AddComponent(entity, new ReinforcementProvider(inventoryId, site.Owner, FieldMedicineRules.BuildingRangeMeters));
                CreateSupplyStockPolicy(entities, entity, ResourceIds.Steel, desiredMinimum: 40, desiredTarget: 80, desiredMaximum: 120);
                CreateSupplyStockPolicy(entities, entity, ResourceIds.Electronics, desiredMinimum: 15, desiredTarget: 30, desiredMaximum: 45);
            }

            if (site.BuildingId == BuildingIds.SupplyDepot)
            {
                entities.AddComponent(
                    entity,
                    new SupplyDepot(
                        inventoryId,
                        site.Owner));
                entities.AddComponent(
                    entity,
                    new SupplyProvider(
                        inventoryId,
                        site.Owner,
                        resupplyRangeMeters: 20.0f));
                entities.AddComponent(
                    entity,
                    new RepairProvider(
                        inventoryId,
                        site.Owner,
                        repairRangeMeters: 25.0f,
                        healthPerTick: 5.0,
                        ResourceIds.Steel,
                        resourcePerHealth: 0.2));

                CreateSupplyStockPolicy(
                    entities,
                    entity,
                    ResourceIds.Fuel,
                    desiredMinimum: 250.0,
                    desiredTarget: 600.0,
                    desiredMaximum: 900.0);
                CreateSupplyStockPolicy(
                    entities,
                    entity,
                    ResourceIds.Ammunition,
                    desiredMinimum: 350.0,
                    desiredTarget: 800.0,
                    desiredMaximum: 1_200.0);
            }
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Extraction))
        {
            EngineInvariant.Require(
                site.ResourceDeposit.IsValid &&
                site.ExtractedResourceId.IsSpecified,
                DiagnosticCategory.Simulation,
                "CONSTRUCTION_EXTRACTOR_BINDING_MISSING",
                "Extractor construction completed without a resource deposit binding.");

            entities.AddComponent(
                entity,
                new ResourceExtractor(
                    site.ResourceDeposit,
                    site.ExtractedResourceId,
                    definition.ExtractionRatePerSecond,
                    owner,
                    outputInventory: entity));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Command))
        {
            entities.AddComponent(entity, new CommandFacility());
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.UnitProduction))
        {
            InventoryId inputInventory =
                _inventories.CreateInventory(
                    new InventorySpecification(
                        definition.UnitProductionInputCapacity));

            entities.AddComponent(
                entity,
                new InventoryStorage(inputInventory));
            entities.AddComponent(
                entity,
                new UnitProductionFacility(
                    inputInventory,
                    definition.UnitProductionCapabilities,
                    site.Owner,
                    definition.UnitSpawnOffset,
                    activatedAtTick));
            if (definition.UnitProductionCapabilities.HasFlag(UnitProductionCapability.Infantry))
                entities.AddComponent(entity, new ReinforcementProvider(inputInventory, site.Owner, FieldMedicineRules.BuildingRangeMeters));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Helipad))
        {
            InventoryId stock = entities.GetComponent<InventoryStorage>(entity).InventoryId;
            entities.AddComponent(entity, new Helipad(stock, site.Owner, EntityId.Invalid));
            // The crew reaches only what stands on the deck.
            entities.AddComponent(entity, new RepairProvider(stock, site.Owner, repairRangeMeters: 8.0f, healthPerTick: 1.0, ResourceIds.Steel, resourcePerHealth: 0.2));
            CreateSupplyStockPolicy(entities, entity, ResourceIds.Fuel, desiredMinimum: 200.0, desiredTarget: 400.0, desiredMaximum: 600.0);
            CreateSupplyStockPolicy(entities, entity, ResourceIds.Ammunition, desiredMinimum: 150.0, desiredTarget: 300.0, desiredMaximum: 450.0);
            CreateSupplyStockPolicy(entities, entity, ResourceIds.Steel, desiredMinimum: 40.0, desiredTarget: 80.0, desiredMaximum: 160.0);
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Airfield))
        {
            entities.AddComponent(entity, new Airfield(entities.GetComponent<InventoryStorage>(entity).InventoryId, site.Owner, false, default, default, default, default, default)
            {
                Reversed = MapBounds is { } map && AirfieldRules.IsReversed(map, entities.GetComponent<WorldTransform>(entity))
            });
            CreateSupplyStockPolicy(entities, entity, ResourceIds.Fuel, desiredMinimum: 400.0, desiredTarget: 900.0, desiredMaximum: 1_400.0);
            CreateSupplyStockPolicy(entities, entity, ResourceIds.Ammunition, desiredMinimum: 300.0, desiredTarget: 600.0, desiredMaximum: 1_000.0);
            CreateSupplyStockPolicy(entities, entity, ResourceIds.Steel, desiredMinimum: 100.0, desiredTarget: 200.0, desiredMaximum: 400.0);
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Radar))
        {
            entities.AddComponent(
                entity,
                new RadarSensorState(
                    owner,
                    definition.RadarDetectionRangeMeters,
                    definition.RadarIdentificationRangeMeters,
                    definition.RadarUpdateIntervalTicks) { AirOnly = definition.RadarSeesOnlyAir });
        }

        if (definition.WeaponId.IsSpecified)
        {
            entities.AddComponent(entity, new WeaponState(definition.WeaponId, EntityId.Invalid));
            if (definition.Fortification == FortificationKind.AirDefencePosition)
            {
                Vector3 ahead = Vector3.Transform(Vector3.UnitZ, entities.GetComponent<WorldTransform>(entity).Rotation);
                entities.AddComponent(entity, new GunMount(MathF.Atan2(ahead.X, ahead.Z)));
            }
            entities.AddComponent(entity, FirePolicyState.FireAtWill);
            entities.AddComponent(entity, AutoTargetState.EnabledByDefault);
            entities.AddComponent(entity, new VisualSensorState(owner, definition.VisualSensorRangeMeters));
            BattlefieldSupplyFactory.AttachStructureAmmunition(
                entities, _inventories, entity, definition.AmmunitionCapacity, definition.InitialAmmunition);
        }

        entities.AddComponent(
            entity,
            new IntelligenceSignature(
                owner,
                IdentityKeyOf(site.BuildingId)));

        if (definition.Capabilities.HasFlag(BuildingCapability.Processing))
        {
            InventoryId inputInventory =
                _inventories.CreateInventory(
                    new InventorySpecification(
                        definition.ProductionInputCapacity));
            InventoryId outputInventory =
                _inventories.CreateInventory(
                    new InventorySpecification(
                        definition.ProductionOutputCapacity));

            entities.AddComponent(entity, new ProcessingFacility());
            entities.AddComponent(
                entity,
                new ProductionFacility(
                    inputInventory,
                    outputInventory,
                    definition.ProductionCapabilities,
                    activatedAtTick));

            if (definition.ProductionCapabilities.HasFlag(
                    ProductionCapability.FuelProcessing))
            {
                entities.AddComponent(
                    entity,
                    new SupplyProvider(
                        outputInventory,
                        site.Owner,
                        resupplyRangeMeters: 90.0f));
            }
        }
    }

    private static void CreateSupplyStockPolicy(
        EntityRegistry entities,
        EntityId depot,
        ResourceId resource,
        double desiredMinimum,
        double desiredTarget,
        double desiredMaximum)
    {
        EntityId policy = entities.CreateEntity();
        entities.AddComponent(
            policy,
            new LogisticsStockPolicy(
                depot,
                resource,
                desiredMinimum,
                desiredTarget,
                desiredMaximum,
                LogisticsStockPriority.High));
    }

    private static PowerNetworkId ToPowerNetworkId(PlayerId player)
    {
        EngineInvariant.Require(
            player.Value <= uint.MaxValue,
            DiagnosticCategory.Simulation,
            "BUILDING_OWNER_POWER_NETWORK_RANGE",
            $"Player {player} cannot be represented as a power network ID.");

        return new PowerNetworkId((uint)player.Value);
    }

    private static FactionId ToFactionId(PlayerId player)
    {
        EngineInvariant.Require(
            player.Value <= uint.MaxValue,
            DiagnosticCategory.Simulation,
            "BUILDING_OWNER_FACTION_RANGE",
            $"Player {player} cannot be represented as a faction ID.");

        return new FactionId((uint)player.Value);
    }
}
