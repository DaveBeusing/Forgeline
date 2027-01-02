using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem : ISimulationSystem
{
    private static readonly ResourceId[] RawResources =
    [
        ResourceIds.FerrousOre,
        ResourceIds.Volatiles,
        ResourceIds.Silicates
    ];

    private static readonly BuildingId[] IndustrialPlan =
    [
        BuildingIds.StorageDepot,
        BuildingIds.Smelter,
        BuildingIds.Refinery,
        BuildingIds.ElectronicsPlant,
        BuildingIds.LogisticsHub,
        BuildingIds.SupplyDepot,
        BuildingIds.Barracks,
        BuildingIds.VehicleFactory,
        BuildingIds.AmmunitionPlant,
        BuildingIds.Radar
    ];

    private readonly BuildingDefinitionCatalog _buildings;
    private readonly UnitDefinitionCatalog _units;
    private readonly InventoryStore _inventories;
    private readonly BuildingPlacementService _placement;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly BattlefieldDefinition _battlefield;
    private static readonly SkirmishOpponentConfiguration DefaultConfiguration =
        CreateDefaultConfiguration();

    private const int MaximumRetainedScratchCapacity = 4_096;
    private const int MaximumRecoveryPowerPlants = 6;
    private const double OffensiveFuelContinuationMargin = 0.15;
    private const float AdvanceGroupRangeMeters = 160.0f;
    private const int MaximumSupplyFleet = 5;
    private const int WaitingUnitsPerSupplyTruck = 2;
    private const float ReconnaissancePursuitLeashMeters = 90.0f;
    private const double VeteranHealthShare = .5;

    private readonly IReadOnlyDictionary<PlayerId, SkirmishOpponentConfiguration>
        _configurations;
    private readonly List<EntityId> _controllers = new();
    private readonly List<EntityId> _staleControllerScratch = new();
    private readonly Dictionary<EntityId, OwnedState> _ownedScratch = new();
    private readonly List<SkirmishOpponentDebugReadModel> _debug = new();

    private readonly SkirmishRaidPlanner? _raids;
    private readonly SkirmishResearchPlanner? _research;

    private SimulationTick _qualificationTick;

    private long _executions;
    private long _ownedStateCaptures;
    private long _intelligenceCaptures;
    private long _economyAssessments;
    private long _forceAssessments;
    private long _decisionEvaluations;
    private long _nonDecisionEvaluations;
    private long _scratchStatesCreated;
    private long _scratchStatesReleased;

    public SkirmishOpponentSystem(
        BuildingDefinitionCatalog buildings,
        UnitDefinitionCatalog units,
        InventoryStore inventories,
        BuildingPlacementService placement,
        FactionIntelligenceStore intelligence,
        BattlefieldDefinition battlefield,
        IReadOnlyDictionary<PlayerId, SkirmishOpponentConfiguration>? configurations = null,
        HierarchicalNavigationSystem? navigation = null,
        WeaponCatalog? weapons = null,
        TechnologyDefinitionCatalog? technologies = null,
        ArtilleryWeaponCatalog? artillery = null,
        VehicleDockingService? docking = null)
    {
        _artilleryWeapons = artillery;
        _docking = docking;
        _navigation = navigation;
        _weapons = weapons;
        _buildings = buildings ??
            throw new ArgumentNullException(nameof(buildings));
        _units = units ??
            throw new ArgumentNullException(nameof(units));
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
        _placement = placement ??
            throw new ArgumentNullException(nameof(placement));
        _intelligence = intelligence ??
            throw new ArgumentNullException(nameof(intelligence));
        _battlefield = battlefield ??
            throw new ArgumentNullException(nameof(battlefield));
        _configurations =
            configurations ??
            new Dictionary<PlayerId, SkirmishOpponentConfiguration>();

        if (navigation is not null && weapons is not null)
            _raids = new SkirmishRaidPlanner(inventories, weapons, intelligence, navigation);
        if (technologies is not null)
            _research = new SkirmishResearchPlanner(technologies, units, inventories);

        foreach (SkirmishOpponentConfiguration configuration in
                 _configurations.Values)
        {
            configuration.Validate();
        }
    }

    public SimulationPhase Phase =>
        SimulationPhase.AiDecisions;

    public bool DebugCaptureEnabled { get; set; }

    public SkirmishResearchReadModel CaptureResearch(EntityId controller) =>
        _research?.Capture(controller) ?? default;

    public IReadOnlyList<SkirmishOpponentDebugReadModel> DebugSnapshot =>
        _debug;

    public IReadOnlyList<OpponentDecisionDiagnostic> CaptureQualificationDecisions() =>
        !DebugCaptureEnabled ? Array.Empty<OpponentDecisionDiagnostic>() :
        Array.AsReadOnly(_debug.OrderBy(d => d.Player.Value).Take(16)
            .Select(d => OpponentDecisionDiagnostic.From(d, ResolveConfiguration(d.Player), _qualificationTick) with
                { Tools = [.. _toolUses.Values.Where(use => use.Player == d.Player.Value)], Units = [.. _unitChoices.Values.Where(use => use.Player == d.Player.Value)] }).ToArray());

    public SkirmishOpponentWorkMetrics WorkMetrics =>
        new(
            _executions,
            _ownedStateCaptures,
            _intelligenceCaptures,
            _economyAssessments,
            _forceAssessments,
            _decisionEvaluations,
            _nonDecisionEvaluations,
            _scratchStatesCreated,
            _scratchStatesReleased);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _qualificationTick = context.Tick;
        _executions++;
        _controllers.Clear();
        _debug.Clear();

        foreach (EntityId controller in
                 context.Entities.Query<
                     SkirmishOpponentController,
                     SkirmishOpponentState>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            _controllers.Add(controller);
        }

        ReleaseStaleControllerScratch();

        for (int index = 0;
             index < _controllers.Count;
             index++)
        {
            EvaluateController(
                context,
                _controllers[index]);
        }
    }

    private void EvaluateController(
        SimulationContext context,
        EntityId controllerEntity)
    {
        SkirmishOpponentController controller =
            context.Entities.GetComponent<SkirmishOpponentController>(
                controllerEntity);
        SkirmishOpponentState state =
            context.Entities.GetComponent<SkirmishOpponentState>(
                controllerEntity);
        SkirmishOpponentConfiguration configuration =
            ResolveConfiguration(controller.Player);
        if (TryLeadTownAttack(context, controllerEntity, controller, state, configuration)) return;
        _raids?.ExpireDue(context, controllerEntity, controller, configuration.Raids);
        bool decisionDue =
            IsDecisionDue(
                context.Tick,
                state.LastDecisionTick,
                configuration.ReactionCadenceTicks);

        OwnedState owned =
            CaptureOwnedState(
                context,
                controllerEntity,
                controller,
                state.DeepOffensiveCommitted);

        if (!decisionDue)
        {
            _nonDecisionEvaluations++;

            EnsureCriticalLogisticsRecovery(
                context,
                owned,
                configuration);

            if (!DebugCaptureEnabled)
            {
                return;
            }

            FactionIntelligenceSnapshot debugIntelligence =
                CaptureIntelligence(
                    controller.Faction);
            SkirmishEconomyAssessment debugEconomy =
                AssessEconomyMeasured(
                    context,
                    controller,
                    owned);
            SkirmishForceAssessment debugForce =
                AssessForceMeasured(
                    context,
                    owned,
                    debugIntelligence);

            CaptureDebug(
                context,
                controllerEntity,
                controller,
                state,
                debugEconomy,
                debugForce,
                owned,
                configuration,
                hasObjective: false,
                objective: Vector3.Zero);
            return;
        }

        _decisionEvaluations++;

        FactionIntelligenceSnapshot intelligence =
            CaptureIntelligence(
                controller.Faction);
        SkirmishEconomyAssessment economy =
            AssessEconomyMeasured(
                context,
                controller,
                owned);
        SkirmishForceAssessment force =
            AssessForceMeasured(
                context,
                owned,
                intelligence);
        owned.KnownEnemies = CountKnownEnemies(intelligence);
        owned.AirThreat = AssessAirThreat(context, intelligence);
        owned.TanksNearHome = CountTanksNearHome(context, controller, intelligence);
        owned.ThreatenedPlace = ThreatenedPlace(context, controllerEntity, controller, intelligence, configuration);
        CommandAirForce(context, controller, owned, intelligence, configuration);
        if (configuration.Tools.HasFlag(OpponentTools.Care)) SendForReplacements(context, controller, owned);
        SendEngineers(context, controller, owned);
        GiveUpUnstaffedSites(context, controller, owned);
        BuildAirDefencePosition(context, controller, owned, configuration);
        DigIn(context, controller, owned, intelligence, economy, configuration);
        if (context.Entities.GetComponentCount<TroopCarrier>() + context.Entities.GetComponentCount<ReinforceOrder>() +
            context.Entities.GetComponentCount<ClearObstacleOrder>() + context.Entities.GetComponentCount<FieldWorkOrder>() > 0)
            owned.CombatUnits.RemoveAll(unit => HasOwnTask(context.Entities, unit));

        bool raiding = context.Entities.TryGetComponent(controllerEntity, out SkirmishRaidState raid) && raid.IsActive;
        if (!raiding)
            SelectFinishingUnits(context, controller, owned, intelligence, configuration);
        SendArtillerySpotter(context, controller, owned, intelligence, configuration);
        EnsureTacticalBehavior(
            context,
            controller,
            owned,
            configuration,
            _raids is not null && configuration.Raids.Enabled);
        ClearIdleDockObstruction(context, controller, owned);
        ClearParkedGuard(context, controller, owned);
        HuntGuns(context, controller, owned, intelligence, configuration, raiding ? raid.Contains : null);
        DirectMortars(context, controller, owned, intelligence, configuration);
        PlaceAirDefence(context, controller, owned, intelligence, configuration);
        PlaceSupportTeams(context, controller, owned, intelligence, configuration);
        PlaceSpecialUnits(context, controller, owned, configuration);
        LaunchSmokeForSquads(context, controller, owned, intelligence, configuration);
        StormHouses(context, controller, owned, intelligence, configuration);
        HoldHouses(context, controller, owned, intelligence, configuration);
        TakeSectors(context, controller, owned, configuration);
        if (configuration.Tools.HasFlag(OpponentTools.Transports)) CarrySquads(context, controller, owned, configuration);
        EnsureEconomyPolicies(
            context,
            controller,
            owned,
            economy,
            configuration,
            NextAirBase(context, controllerEntity, owned, configuration));
        EnsureProductionPrograms(
            context,
            owned,
            configuration);
        EnsureSupplyTrucksLoaded(
            context,
            controller,
            owned,
            configuration);
        EnsureReconSupplySupport(
            context,
            controller,
            owned,
            intelligence);

        // Reaching a route stage is persistent progress. Record the vanguard's
        // arrival before recovery, without waiting for rear reinforcements.
        // Aircraft hold no ground, so against them nothing has to be secured on the way, and tanks that go alone are lost.
        if (!state.DeepOffensiveCommitted && configuration.Aggression < 0.70 &&
            (IsMostlyAirborne(owned) && owned.CombatUnits.Count >= configuration.MinimumAttackUnits ||
             HasVanguardReachedWaypoint(context, owned,
                SelectOffensiveWaypoint(controller, configuration.Aggression))))
            state = state with { DeepOffensiveCommitted = true };

        MaintainAssaultSupplyEscort(context, controller, owned);

        if (raiding)
            owned.CombatUnits.RemoveAll(raid.Contains);

        SkirmishStrategicState strategicState;
        SkirmishStrategicGoal goal;
        Vector3 objective = Vector3.Zero;
        bool hasObjective = false;

        SalvageForExtractors(context, controller, owned);
        if (TryRespondToCriticalEconomy(
                context,
                controller,
                owned,
                economy,
                out goal))
        {
            strategicState =
                SkirmishStrategicState.Recovering;
        }
        else if (TryAdvanceBootstrap(
                     context,
                     controller,
                     owned,
                     economy,
                     configuration,
                     out goal))
        {
            strategicState =
                SkirmishStrategicState.Bootstrap;
        }
        else if (TryDefend(
                     context,
                     controller,
                     owned,
                     intelligence,
                     configuration,
                     out objective))
        {
            strategicState =
                SkirmishStrategicState.Defending;
            goal =
                SkirmishStrategicGoal.Defend;
            hasObjective = true;
        }
        else if (TryExpand(
                     context,
                     controller,
                     owned,
                     economy,
                     force,
                     configuration,
                     ref state,
                     out objective))
        {
            strategicState =
                SkirmishStrategicState.Expanding;
            goal =
                SkirmishStrategicGoal.Expand;
            hasObjective = true;
        }
        else if (TryRecoverForce(
                     context,
                     controller,
                     owned,
                     force,
                     configuration,
                     state.DeepOffensiveCommitted))
        {
            strategicState =
                SkirmishStrategicState.Resupplying;
            goal =
                SkirmishStrategicGoal.RecoverSupply;
            objective =
                ResolveRecoveryPoint(
                    context,
                    controller,
                    owned,
                    owned.CombatUnits,
                    state.DeepOffensiveCommitted);
            hasObjective = true;
        }
        else
        {
            _raids?.Evaluate(context, controllerEntity, controller, owned.Units, intelligence, configuration, false);
            if (context.Entities.TryGetComponent(controllerEntity, out SkirmishRaidState selectedRaid) && selectedRaid.IsActive)
                owned.CombatUnits.RemoveAll(selectedRaid.Contains);
            if (owned.FinishingUnits.Count == 0 && TryScout(
                         context,
                         controller,
                         owned,
                         intelligence,
                         ref state,
                         out objective))
            {
                strategicState =
                    SkirmishStrategicState.Mobilizing;
                goal =
                    SkirmishStrategicGoal.Scout;
                hasObjective = true;
            }
            else if (TryAttack(
                         context,
                         controllerEntity,
                         controller,
                         owned,
                         intelligence,
                         force,
                         configuration,
                         ref state,
                         out objective))
            {
                strategicState =
                    SkirmishStrategicState.Attacking;
                goal =
                    SkirmishStrategicGoal.AttackObjective;
                hasObjective = true;
            }
            else
            {
                strategicState =
                    SkirmishStrategicState.Mobilizing;
                goal =
                    SkirmishStrategicGoal.PrepareOffensive;
            }
        }

        if (strategicState is SkirmishStrategicState.Defending or SkirmishStrategicState.Recovering or
            SkirmishStrategicState.Bootstrap or SkirmishStrategicState.Resupplying or SkirmishStrategicState.Expanding)
            _raids?.Evaluate(context, controllerEntity, controller, owned.Units, intelligence, configuration,
                strategicState != SkirmishStrategicState.Expanding);
        BuildAirBase(context, controllerEntity, controller, owned, configuration);

        if (context.Entities.TryGetComponent(controllerEntity, out SkirmishRaidState activeRaid) && activeRaid.IsActive)
            foreach (EntityId unit in owned.Units)
                if (activeRaid.Contains(unit) && context.Entities.TryGetComponent(unit, out CombatGroupMember membership) &&
                    membership.Group == activeRaid.Group)
                    context.Entities.RemoveComponent<TacticalTestOpponent>(unit);

        bool supplyEstablished = context.Entities.TryGetComponent(controllerEntity,
            out SkirmishResearchInfrastructure researchInfrastructure) && researchInfrastructure.SupplyEstablished;
        if (_research is not null && !supplyEstablished && GetUnitCount(owned, UnitIds.SupplyTruck) > 0)
        {
            context.Entities.AddComponent(controllerEntity, new SkirmishResearchInfrastructure(true));
            supplyEstablished = true;
        }
        _research?.Evaluate(context, controllerEntity, controller, owned.Buildings,
            strategicState is SkirmishStrategicState.Recovering or SkirmishStrategicState.Bootstrap || strategicState == SkirmishStrategicState.Defending && !NeedsTankDefenceResearch(context, owned, configuration) ||
            GetUnitCount(owned, UnitIds.CargoTruck) < configuration.MinimumCargoTrucks ||
            (supplyEstablished && GetUnitCount(owned, UnitIds.SupplyTruck) < configuration.MinimumSupplyTrucks),
            GetUnitCount(owned, UnitIds.MobileArtillery) + GetPendingUnitCount(owned, UnitIds.MobileArtillery) < 2,
            NeedsHeavyArmour(owned, configuration), NeedsUnmannedSystems(owned, configuration),
            AirResearch(context, controllerEntity, owned, configuration));

        TryIssueArtilleryMission(
            context,
            controller,
            owned,
            intelligence,
            configuration,
            ref state);

        state =
            state with
            {
                StrategicState = strategicState,
                ActiveGoal = goal,
                LastDecisionTick = context.Tick,
                LastOffensiveTick = goal == SkirmishStrategicGoal.AttackObjective ||
                    !state.DeepOffensiveCommitted && !CouldAttackWithoutSupplies(owned, configuration)
                    ? context.Tick
                    : state.LastOffensiveTick,
                DecisionsTaken =
                    checked(state.DecisionsTaken + 1)
            };

        context.Entities.SetComponent(
            controllerEntity,
            state);

        CaptureDebug(
            context,
            controllerEntity,
            controller,
            state,
            economy,
            force,
            owned,
            configuration,
            hasObjective,
            objective);
    }

    private SkirmishOpponentConfiguration ResolveConfiguration(
        PlayerId player)
    {
        if (_configurations.TryGetValue(
                player,
                out SkirmishOpponentConfiguration? configuration))
        {
            return configuration;
        }

        return DefaultConfiguration;
    }

    private static SkirmishOpponentConfiguration CreateDefaultConfiguration()
    {
        var configuration =
            new SkirmishOpponentConfiguration();
        configuration.Validate();
        return configuration;
    }

    private FactionIntelligenceSnapshot CaptureIntelligence(
        FactionId faction)
    {
        _intelligenceCaptures++;
        return _intelligence.Capture(faction, IsIgnoredIdentity);
    }

    private SkirmishEconomyAssessment AssessEconomyMeasured(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned)
    {
        _economyAssessments++;
        return AssessEconomy(
            context,
            controller,
            owned);
    }

    private SkirmishForceAssessment AssessForceMeasured(
        SimulationContext context,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence)
    {
        _forceAssessments++;
        return AssessForce(
            context,
            owned,
            intelligence);
    }

    private OwnedState CaptureOwnedState(
        SimulationContext context,
        EntityId controllerEntity,
        SkirmishOpponentController controller,
        bool deepOffensiveCommitted)
    {
        _ownedStateCaptures++;

        if (!_ownedScratch.TryGetValue(
                controllerEntity,
                out OwnedState? owned))
        {
            owned =
                new OwnedState(
                    controller.Player,
                    controller.Faction);
            _ownedScratch.Add(
                controllerEntity,
                owned);
            _scratchStatesCreated++;
        }
        else
        {
            owned.Reset(
                controller.Player,
                controller.Faction);
        }

        owned.DeepOffensiveCommitted = deepOffensiveCommitted;

        foreach (EntityId entity in
                 context.Entities.Query<CompletedBuilding>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            CompletedBuilding building =
                context.Entities.GetComponent<CompletedBuilding>(
                    entity);

            if (building.Owner != controller.Player)
            {
                continue;
            }

            owned.Buildings.Add(entity);
            owned.BuildingCounts.TryGetValue(
                building.BuildingId,
                out int count);
            owned.BuildingCounts[building.BuildingId] =
                count + 1;

            AddBuildingInventories(
                context,
                entity,
                owned.InventoryIds);

            if (context.Entities.TryGetComponent(
                    entity,
                    out PowerGenerator generator) &&
                generator.Enabled &&
                generator.State ==
                PowerGeneratorState.Generating)
            {
                owned.PowerGeneration +=
                    generator.MaximumGeneration;
            }

            if (context.Entities.TryGetComponent(
                    entity,
                    out PowerConsumer consumer) &&
                consumer.Enabled)
            {
                owned.PowerDemand +=
                    consumer.Demand;

                if (consumer.State !=
                    PowerOperationalState.Powered)
                {
                    owned.OfflineConsumers++;
                }
            }

            if (context.Entities.TryGetComponent(entity, out ResourceExtractor extractor) &&
                extractor.State == ResourceExtractorState.OutputBlocked)
                owned.FullExtractors++;

            if (context.Entities.HasComponent<ProductionFacility>(
                    entity))
            {
                owned.ProductionFacilities.Add(
                    entity);
            }

            if (context.Entities.HasComponent<UnitProductionFacility>(
                    entity))
            {
                owned.UnitProductionFacilities.Add(
                    entity);
            }

            if (building.BuildingId ==
                    BuildingIds.SupplyDepot &&
                context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform supplyTransform))
            {
                owned.SupplyDepots.Add(
                    (entity, supplyTransform.Position));
            }
        }

        foreach (EntityId site in
                 context.Entities.Query<ConstructionSite>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            ConstructionSite construction =
                context.Entities.GetComponent<ConstructionSite>(
                    site);

            if (construction.Owner ==
                controller.Player)
            {
                // Field defences are built by troops and must not hold up the base.
                if (context.Entities.HasComponent<Fortification>(site))
                {
                    owned.FieldSites.Add(site);
                    continue;
                }

                owned.ConstructionSites.Add(
                    site);
                owned.PendingBuildings.Add(
                    construction.BuildingId);
            }
        }

        foreach (EntityId entity in
                 context.Entities.Query<ControllableEntity, UnitIdentity>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            ControllableEntity controllable =
                context.Entities.GetComponent<ControllableEntity>(
                    entity);

            if (controllable.Owner !=
                controller.Player)
            {
                continue;
            }

            UnitIdentity identity =
                context.Entities.GetComponent<UnitIdentity>(
                    entity);

            owned.Units.Add(entity);
            owned.UnitByEntity[entity] =
                identity.UnitId;
            owned.UnitCounts.TryGetValue(
                identity.UnitId,
                out int count);
            owned.UnitCounts[identity.UnitId] =
                count + 1;

            UnitId unitId =
                identity.UnitId;

            // Medics look for their squads themselves.
            if (UnitRoles.Is(unitId, UnitRole.Medic | UnitRole.Truck))
            {
                continue;
            }

            if (context.Entities.HasComponent<Combatant>(
                    entity) &&
                context.Entities.HasComponent<HealthState>(
                    entity))
            {
                owned.CombatUnits.Add(
                    entity);
            }
        }

        owned.Opening = context.Tick.Value < LongestOpeningTicks && owned.SupplyDepots.Count <= 1 && owned.ProductionFacilities.Count >= 3 &&
            GetUnitCount(owned, UnitIds.ScoutVehicle) == 0 && GetUnitCount(owned, UnitIds.MainBattleTank) == 0 && GetUnitCount(owned, UnitIds.MobileArtillery) == 0;

        foreach (EntityId requestEntity in
                 context.Entities.Query<UnitProductionRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            UnitProductionRequest request =
                context.Entities.GetComponent<UnitProductionRequest>(
                    requestEntity);

            if (!context.Entities.TryGetComponent(
                    request.Facility,
                    out UnitProductionFacility facility) ||
                facility.Owner !=
                controller.Player)
            {
                continue;
            }

            owned.PendingUnitCounts.TryGetValue(
                request.UnitId,
                out int count);
            owned.PendingUnitCounts[request.UnitId] =
                count + 1;
            owned.PendingRequestsPerFacility.TryGetValue(
                request.Facility,
                out int facilityRequests);
            owned.PendingRequestsPerFacility[
                request.Facility] =
                facilityRequests + 1;
        }

        return owned;
    }

    private void ReleaseStaleControllerScratch()
    {
        if (_ownedScratch.Count == 0)
        {
            return;
        }

        _staleControllerScratch.Clear();

        foreach (EntityId controller in _ownedScratch.Keys)
        {
            bool active = false;

            for (int index = 0;
                 index < _controllers.Count;
                 index++)
            {
                if (_controllers[index] == controller)
                {
                    active = true;
                    break;
                }
            }

            if (!active)
            {
                _staleControllerScratch.Add(controller);
            }
        }

        for (int index = 0;
             index < _staleControllerScratch.Count;
             index++)
        {
            if (_ownedScratch.Remove(
                    _staleControllerScratch[index]))
            {
                _scratchStatesReleased++;
                _raids?.Forget(_staleControllerScratch[index]);
                _research?.Forget(_staleControllerScratch[index]);
            }
        }
    }

    private static void AddBuildingInventories(
        SimulationContext context,
        EntityId entity,
        HashSet<InventoryId> inventories)
    {
        if (context.Entities.TryGetComponent(
                entity,
                out InventoryStorage storage))
        {
            inventories.Add(
                storage.InventoryId);
        }

        if (context.Entities.TryGetComponent(
                entity,
                out ProductionFacility production))
        {
            inventories.Add(
                production.InputInventory);
            inventories.Add(
                production.OutputInventory);
        }

        if (context.Entities.TryGetComponent(
                entity,
                out UnitProductionFacility unitProduction))
        {
            inventories.Add(
                unitProduction.InputInventory);
        }
    }

    private SkirmishEconomyAssessment AssessEconomy(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned)
    {
        double ferrous = 0.0;
        double volatiles = 0.0;
        double silicates = 0.0;
        double steel = 0.0;
        double fuel = 0.0;
        double electronics = 0.0;
        double ammunition = 0.0;

        foreach (InventoryId inventory in
                 owned.InventoryIds)
        {
            if (!_inventories.Contains(
                    inventory))
            {
                continue;
            }

            ferrous +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.FerrousOre);
            volatiles +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.Volatiles);
            silicates +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.Silicates);
            steel +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.Steel);
            fuel +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.Fuel);
            electronics +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.Electronics);
            ammunition +=
                _inventories.GetQuantity(
                    inventory,
                    ResourceIds.Ammunition);
        }

        double rawScore =
            Math.Clamp(
                Math.Min(
                    ferrous / 350.0,
                    Math.Min(
                        volatiles / 220.0,
                        silicates / 220.0)),
                0.0,
                1.0);
        double processedScore =
            Math.Clamp(
                Math.Min(
                    steel / 220.0,
                    Math.Min(
                        electronics / 100.0,
                        Math.Min(
                            fuel / 160.0,
                            ammunition / 220.0))),
                0.0,
                1.0);
        double powerScore =
            owned.PowerDemand <= 0.0
                ? 1.0
                : Math.Clamp(
                    owned.PowerGeneration /
                    owned.PowerDemand,
                    0.0,
                    1.0);
        double healthScore =
            (rawScore +
             processedScore +
             powerScore) /
            3.0;

        return new SkirmishEconomyAssessment(
            ferrous,
            volatiles,
            silicates,
            steel,
            fuel,
            electronics,
            ammunition,
            owned.PowerGeneration,
            owned.PowerDemand,
            owned.OfflineConsumers,
            owned.ConstructionSites.Count,
            owned.ProductionFacilities.Count,
            owned.UnitProductionFacilities.Count,
            healthScore);
    }

    private static SkirmishForceAssessment AssessForce(
        SimulationContext context,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence)
    {
        double readinessTotal = 0.0;
        double minimumSupply =
            owned.CombatUnits.Count > 0
                ? 1.0
                : 0.0;
        int readinessCount = 0;

        for (int index = 0;
             index < owned.CombatUnits.Count;
             index++)
        {
            EntityId unit =
                owned.CombatUnits[index];

            if (context.Entities.TryGetComponent(
                    unit,
                    out UnitCombatReadiness readiness))
            {
                readinessTotal +=
                    readiness.OverallReadiness;
                minimumSupply =
                    Math.Min(
                        minimumSupply,
                        Math.Min(
                            readiness.Fuel,
                            readiness.Ammunition));
                readinessCount++;
            }
        }

        int currentContacts = 0;

        for (int index = 0;
             index < intelligence.Contacts.Count;
             index++)
        {
            if (intelligence.Contacts[index].IsCurrent)
            {
                currentContacts++;
            }
        }

        return new SkirmishForceAssessment(
            owned.Units.Count,
            owned.CombatUnits.Count,
            GetUnitCount(
                owned,
                UnitIds.ScoutVehicle),
            GetUnitCount(
                owned,
                UnitIds.MainBattleTank),
            GetUnitCount(
                owned,
                UnitIds.MobileArtillery),
            GetUnitCount(
                owned,
                UnitIds.CargoTruck),
            GetUnitCount(
                owned,
                UnitIds.SupplyTruck),
            readinessCount > 0
                ? readinessTotal /
                  readinessCount
                : owned.CombatUnits.Count > 0
                    ? 1.0
                    : 0.0,
            minimumSupply,
            intelligence.Contacts.Count,
            currentContacts);
    }

    private static bool IsDecisionDue(
        SimulationTick tick,
        SimulationTick lastDecisionTick,
        uint cadence)
    {
        if (lastDecisionTick ==
            SimulationTick.Zero)
        {
            return true;
        }

        return tick.Value >=
            checked(
                lastDecisionTick.Value +
                cadence);
    }

    private static bool RequiresPowerConstruction(OwnedState owned) =>
        owned.PowerDemand > 0 &&
        (owned.PowerGeneration < owned.PowerDemand + 20 || owned.OfflineConsumers > 0);

    private bool TryRespondToCriticalEconomy(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        in SkirmishEconomyAssessment economy,
        out SkirmishStrategicGoal goal)
    {
        if (RequiresPowerConstruction(owned))
        {
            if (TryRestoreBuildingMaterial(context, controller, owned))
            {
                goal = SkirmishStrategicGoal.SecureResources;
                return true;
            }

            if (GetBuildingCount(
                    owned,
                    BuildingIds.PowerPlant) <
                    MaximumRecoveryPowerPlants &&
                TryIssueBuilding(
                    context,
                    controller,
                    owned,
                    BuildingIds.PowerPlant,
                    requestedPosition: null))
            {
                goal =
                    SkirmishStrategicGoal.EstablishPower;
                return true;
            }
        }

        if (economy.RawResourceConstrained)
        {
            for (int index = 0;
                 index < RawResources.Length;
                 index++)
            {
                ResourceId resource =
                    RawResources[index];

                if (!NeedsExtractor(context, controller, owned, economy, resource))
                {
                    continue;
                }

                if (TryIssueExtractor(
                        context,
                        controller,
                        owned,
                        resource))
                {
                    goal =
                        SkirmishStrategicGoal.SecureResources;
                    return true;
                }
            }

            goal =
                SkirmishStrategicGoal.RecoverEconomy;
            return false;
        }

        goal =
            SkirmishStrategicGoal.RecoverEconomy;
        return false;
    }

    // The radar costs as much as two trucks. While ore waits, they are worth more than its view.
    private static bool WaitsForTrucks(OwnedState owned, BuildingId building, SkirmishOpponentConfiguration configuration) =>
        building == BuildingIds.Radar && GetBuildingCount(owned, BuildingIds.VehicleFactory) > 0 &&
        RequiresCargoReplacementReserve(owned, configuration);

    private bool TryAdvanceBootstrap(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        in SkirmishEconomyAssessment economy,
        SkirmishOpponentConfiguration configuration,
        out SkirmishStrategicGoal goal)
    {
        if (GetBuildingCount(
                owned,
                BuildingIds.PowerPlant) == 0 &&
            !HasPendingBuilding(
                owned,
                BuildingIds.PowerPlant))
        {
            goal =
                SkirmishStrategicGoal.EstablishPower;
            return TryIssueBuilding(
                context,
                controller,
                owned,
                BuildingIds.PowerPlant,
                requestedPosition: null);
        }

        for (int index = 0;
             index < RawResources.Length;
             index++)
        {
            ResourceId resource =
                RawResources[index];

            if (!NeedsExtractor(context, controller, owned, economy, resource))
            {
                continue;
            }

            goal =
                SkirmishStrategicGoal.SecureResources;
            return TryIssueExtractor(
                context,
                controller,
                owned,
                resource);
        }

        for (int index = 0;
             index < IndustrialPlan.Length;
             index++)
        {
            BuildingId building =
                IndustrialPlan[index];

            if (WaitsForTrucks(owned, building, configuration)) continue;

            if (GetBuildingCount(
                    owned,
                    building) > 0 ||
                HasPendingBuilding(
                    owned,
                    building))
            {
                continue;
            }

            if (economy.PowerDemand > 0.0 &&
                economy.PowerGeneration <
                economy.PowerDemand + 20.0 &&
                GetBuildingCount(
                    owned,
                    BuildingIds.PowerPlant) <
                    MaximumRecoveryPowerPlants &&
                !HasPendingBuilding(
                    owned,
                    BuildingIds.PowerPlant))
            {
                goal =
                    SkirmishStrategicGoal.EstablishPower;
                return TryIssueBuilding(
                    context,
                    controller,
                    owned,
                    BuildingIds.PowerPlant,
                    requestedPosition: null);
            }

            goal =
                building is
                    var id &&
                (id == BuildingIds.Barracks ||
                 id == BuildingIds.VehicleFactory)
                    ? SkirmishStrategicGoal.EstablishProduction
                    : SkirmishStrategicGoal.EstablishIndustry;

            return TryIssueBuilding(
                context,
                controller,
                owned,
                building,
                requestedPosition: null);
        }

        goal =
            SkirmishStrategicGoal.PrepareOffensive;
        return false;
    }

    private bool TryDefend(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence,
        SkirmishOpponentConfiguration configuration,
        out Vector3 objective)
    {
        objective = Vector3.Zero;

        if (owned.CombatUnits.Count == 0)
        {
            return false;
        }

        IntelligenceContact? threat =
            FindClosestCurrentContact(
                intelligence,
                controller.HomePosition,
                configuration.DefensiveRadiusMeters);

        if (!threat.HasValue && owned.ThreatenedPlace is null)
        {
            return false;
        }

        float defensiveRadiusSquared =
            configuration.DefensiveRadiusMeters *
            configuration.DefensiveRadiusMeters;
        EntityId[] defenders =
            owned.CombatUnits
                .Where(
                    unit =>
                        context.Entities.TryGetComponent(
                            unit,
                            out WorldTransform transform) &&
                        HorizontalDistanceSquared(
                            controller.HomePosition,
                            transform.Position) <=
                        defensiveRadiusSquared)
                .OrderBy(
                    static unit =>
                        unit)
                .ToArray();

        if (defenders.Length == 0)
        {
            return false;
        }

        objective =
            threat?.LastKnownPosition ?? owned.ThreatenedPlace!.Value;

        if (threat?.State ==
                IntelligenceState.Identified &&
            _intelligence.TryResolveCurrentlyIdentifiedEntity(
                controller.Faction,
                threat.Value.ContactKey,
                out EntityId target) &&
            context.Entities.IsAlive(target))
        {
            if (HaveCombatOrder(context, defenders, CombatOrderKind.Attack, objective, target))
            {
                return true;
            }

            var command =
                new AttackCommand(
                    controller.Player,
                    defenders,
                    target,
                    context.Tick,
                    configuration.ObjectivePressureLeashMeters);
            command.Execute(context);
        }
        else
        {
            if (HaveCombatOrder(context, defenders, CombatOrderKind.AttackMove, objective))
            {
                return true;
            }

            var command =
                new AttackMoveCommand(
                    controller.Player,
                    defenders,
                    objective,
                    context.Tick,
                    FormationTemplate.Line,
                    configuration.ObjectivePressureLeashMeters);
            command.Execute(context);
        }

        return true;
    }

    private bool TryRecoverForce(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        in SkirmishForceAssessment force,
        SkirmishOpponentConfiguration configuration,
        bool deepOffensiveCommitted)
    {
        if (owned.CombatUnits.Count == 0)
        {
            return false;
        }

        var retreatUnits =
            new List<EntityId>();
        int recoveringUnits = 0;
        int activeResupplyOrders = 0;

        for (int index = 0;
             index < owned.CombatUnits.Count;
             index++)
        {
            EntityId unit =
                owned.CombatUnits[index];

            if (owned.FinishingUnits.Contains(unit) ||
                !context.Entities.TryGetComponent(
                    unit,
                    out UnitCombatReadiness readiness))
            {
                continue;
            }

            bool reconnaissanceUnit =
                owned.UnitByEntity.TryGetValue(
                    unit,
                    out UnitId unitId) &&
                UnitRoles.Is(unitId, UnitRole.Scout);
            bool savedVeteran = configuration.Tools.HasFlag(OpponentTools.SaveVeterans) && readiness.Health < VeteranHealthShare &&
                UnitExperienceRules.RankOf(context.Entities, unit) >= UnitRank.Veteran;
            bool offensiveForceEstablished =
                force.CombatUnits >=
                    configuration.MinimumAttackUnits;
            double fuelThreshold =
                ResolveForceRecoveryFuelThreshold(
                    context,
                    unit,
                    reconnaissanceUnit,
                    offensiveForceEstablished,
                    configuration);

            if (!savedVeteran && readiness.OverallReadiness >=
                    configuration.RetreatThreshold &&
                readiness.Fuel >=
                    fuelThreshold &&
                readiness.Ammunition >=
                    configuration.ResupplyThreshold)
            {
                continue;
            }

            recoveringUnits++;

            if (context.Entities.HasComponent<ResupplyOrder>(
                    unit))
            {
                activeResupplyOrders++;
            }
            else
            {
                retreatUnits.Add(
                    unit);
            }
        }

        if (recoveringUnits == 0)
        {
            return false;
        }

        // Units with a resupply order already have their provider. Stopping the
        // escort for them would cancel each advance and strand the attack force.
        bool recoveryEscortsReleased = recoveringUnits > activeResupplyOrders &&
            ReleaseSupplyEscortMovementForRecovery(
                context,
                controller,
                owned);

        if (retreatUnits.Count > 0)
        {
            Vector3 recovery =
                ResolveRecoveryPoint(
                    context,
                    controller,
                    owned,
                    retreatUnits,
                    deepOffensiveCommitted);

            for (int index = retreatUnits.Count - 1; index >= 0; index--)
            {
                EntityId unit = retreatUnits[index];
                if (!context.Entities.TryGetComponent(unit, out WorldTransform transform) ||
                    BattlefieldResupplyPlanner.CanReachProvider(context, _inventories, unit,
                        HorizontalDistanceSquared(transform.Position, recovery), range: 0.0f))
                {
                    continue;
                }

                // Preserve the remaining fuel for mobile resupply rather
                // than starting a retreat that cannot reach its destination.
                if (!context.Entities.TryGetComponent(unit, out CombatOrderState order) ||
                    order.Kind != CombatOrderKind.HoldPosition)
                {
                    new HoldPositionCommand(controller.Player, [unit], context.Tick).Execute(context);
                }

                retreatUnits.RemoveAt(index);
            }

            EntityId[] newlyRecovering = SelectUnitsNeedingCombatOrder(
                context, retreatUnits.ToArray(), CombatOrderKind.Retreat, recovery);
            if (newlyRecovering.Length > 0)
            {
                foreach (EntityId unit in newlyRecovering)
                    if (configuration.Tools.HasFlag(OpponentTools.SaveVeterans) && UnitExperienceRules.RankOf(context.Entities, unit) >= UnitRank.Veteran)
                        Record(context, controller.Player, OpponentTools.SaveVeterans, OpponentToolReason.DamagedVeteran);
                var command =
                    new RetreatCommand(
                        controller.Player,
                        newlyRecovering,
                        recovery,
                        context.Tick,
                        FormationTemplate.Column);
                command.Execute(context);
            }
        }

        bool attackForceEstablished =
            force.CombatUnits >=
            configuration.MinimumAttackUnits;
        bool forceWideRecovery =
            attackForceEstablished &&
            activeResupplyOrders > 0 &&
            (
                force.AverageReadiness <
                    configuration.RetreatThreshold ||
                recoveringUnits ==
                    owned.CombatUnits.Count
            );

        // Give automatic resupply a tick to claim an escort whose advance
        // was just released, before offensive planning assigns it again.
        return forceWideRecovery || recoveryEscortsReleased;
    }

    private static bool CanPlanExpansion(OwnedState owned, in SkirmishEconomyAssessment economy,
        int totalUnits, SkirmishOpponentConfiguration configuration) =>
        IsBootstrapComplete(owned) && HasLiveCoreAssaultForce(owned, configuration) &&
        (economy.HealthScore >= configuration.ExpansionReadinessThreshold || economy.RawResourceConstrained) &&
        totalUnits >= 4 && !HasPendingBuilding(owned, BuildingIds.LogisticsHub) &&
        !HasPendingBuilding(owned, BuildingIds.SupplyDepot);

    private bool TryExpand(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        in SkirmishEconomyAssessment economy,
        in SkirmishForceAssessment force,
        SkirmishOpponentConfiguration configuration,
        ref SkirmishOpponentState state,
        out Vector3 objective)
    {
        objective = Vector3.Zero;

        if (!CanPlanExpansion(owned, economy, force.TotalUnits, configuration))
        {
            return false;
        }

        Vector3? unsupportedRemoteHub = FindHubWithoutDepot(context, controller, owned);

        if (unsupportedRemoteHub.HasValue)
        {
            objective =
                unsupportedRemoteHub.Value;

            return TryIssueBuilding(
                    context,
                    controller,
                    owned,
                    BuildingIds.SupplyDepot,
                    unsupportedRemoteHub.Value);
        }

        if (HasEveryHub(context, controller, owned)) return false;

        BattlefieldSiteDefinition? site =
            SelectExpansionSite(
                controller,
                state.ExpansionSiteCursor);

        if (!site.HasValue)
        {
            return false;
        }

        objective =
            site.Value.Position;

        // A cheaper fallback must not consume partial deliveries for a still-eligible hub.
        // Site alternatives are considered after its complete construction cost is available.
        if (!TrySelectConstructionSource(context, controller, owned, _buildings[BuildingIds.LogisticsHub], out _))
            return false;

        if (!TryIssueBuilding(
                context,
                controller,
                owned,
                BuildingIds.LogisticsHub,
                site.Value.Position))
        {
            if (TryIssueNearestContestedExtractor(
                    context,
                    controller,
                    owned,
                    site.Value.Position))
            {
                state =
                    state with
                    {
                        ExpansionSiteCursor =
                            checked(
                                state.ExpansionSiteCursor + 1)
                    };
                return true;
            }

            return false;
        }

        state =
            state with
            {
                ExpansionSiteCursor =
                    checked(
                        state.ExpansionSiteCursor + 1)
            };

        return true;
    }

    private bool IsEnemyCommandCoreIdentified(
        SimulationContext context,
        FactionId faction,
        FactionIntelligenceSnapshot intelligence) =>
        intelligence.Contacts.Any(contact =>
            contact.IsCurrent && contact.State == IntelligenceState.Identified &&
            _intelligence.TryResolveCurrentlyIdentifiedEntity(faction, contact.ContactKey, out EntityId entity) &&
            context.Entities.IsAlive(entity) &&
            context.Entities.TryGetComponent(entity, out CompletedBuilding building) &&
            building.BuildingId == BuildingIds.CommandCore);

    private bool TryScout(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence,
        ref SkirmishOpponentState state,
        out Vector3 objective)
    {
        objective = Vector3.Zero;

        bool enemyCommandCoreIdentified =
            IsEnemyCommandCoreIdentified(context, controller.Faction, intelligence);

        if (enemyCommandCoreIdentified)
        {
            return false;
        }

        EntityId scout =
            FindIdleUnit(
                context,
                owned,
                UnitIds.ScoutVehicle,
                ResolveConfiguration(controller.Player));

        if (!scout.IsValid)
        {
            return false;
        }

        BattlefieldSiteDefinition[] sites =
            GetOpponentFacingSites(
                controller);
        BattlefieldObjectiveDefinition? enemyObjective =
            _battlefield.Objectives
                .Where(
                    candidate =>
                        candidate.Owner != controller.Player)
                .OrderBy(
                    candidate =>
                        HorizontalDistanceSquared(
                            controller.HomePosition,
                            candidate.CommandCorePosition))
                .Cast<BattlefieldObjectiveDefinition?>()
                .FirstOrDefault();

        if (enemyObjective.HasValue)
        {
            Vector3 enemyPosition =
                enemyObjective.Value.CommandCorePosition;
            Vector3 towardHome =
                controller.HomePosition -
                enemyPosition;
            towardHome.Y = 0.0f;

            if (towardHome.LengthSquared() >
                0.0001f)
            {
                towardHome =
                    Vector3.Normalize(
                        towardHome);
            }

            objective =
                enemyPosition +
                towardHome * (_units[UnitIds.ScoutVehicle].RadarIdentificationRangeMeters * 0.5f);
        }
        else
        {
            if (sites.Length == 0)
            {
                return false;
            }

            int index =
                Math.Abs(
                    state.ScoutSiteCursor) %
                sites.Length;
            objective =
                sites[index].Position;
        }

        if (!TrySelectReconSupplyEscort(
                context,
                owned,
                scout,
                out EntityId escort))
        {
            return false;
        }

        Vector3 scoutPosition = context.Entities.GetComponent<WorldTransform>(scout).Position;
        Vector3 escortPosition = context.Entities.GetComponent<WorldTransform>(escort).Position;
        if (HorizontalDistanceSquared(scoutPosition, escortPosition) > 32.0f * 32.0f)
        {
            if (!HaveCombatOrder(context, [scout], CombatOrderKind.AttackMove, scoutPosition))
            {
                new AttackMoveCommand(controller.Player, [scout], scoutPosition, context.Tick,
                    FormationTemplate.Column, pursuitLeashMeters: ReconnaissancePursuitLeashMeters).Execute(context);
            }

            if (!TacticalCommandUtilities.TryGetMovementIntent(context, escort, out MovementOrder escortIntent) ||
                HorizontalDistanceSquared(escortIntent.WorldTarget, scoutPosition) > 16.0f)
            {
                new MoveEntitiesCommand(controller.Player, [escort], scoutPosition, context.Tick).Execute(context);
            }

            return true;
        }

        var command =
            new AttackMoveCommand(
                controller.Player,
                [scout],
                objective,
                context.Tick,
                FormationTemplate.Column,
                pursuitLeashMeters: ReconnaissancePursuitLeashMeters);
        command.Execute(context);

        var escortedMovement =
            new MoveEntitiesCommand(
                controller.Player,
                [scout, escort],
                objective,
                context.Tick,
                FormationTemplate.Column,
                preserveCombatIntent: true);
        escortedMovement.Execute(context);

        state =
            state with
            {
                ScoutSiteCursor =
                    checked(
                        state.ScoutSiteCursor + 1)
            };

        return true;
    }

    private bool TryAttack(
        SimulationContext context,
        EntityId controllerEntity,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence,
        in SkirmishForceAssessment force,
        SkirmishOpponentConfiguration configuration,
        ref SkirmishOpponentState state,
        out Vector3 objective)
    {
        objective = Vector3.Zero;
        int minimumUnits = SmallestAttack(owned, configuration);

        if (owned.CombatUnits.Count < minimumUnits)
        {
            return false;
        }

        EntityId reconReserve =
            ResolveReconReserveScout(
                context, owned);
        EntityId protectedReconScout =
            reconReserve;

        EntityId[] attackers =
            owned.CombatUnits
                .Where(
                    unit =>
                    {
                        if (unit == reconReserve)
                        {
                            return false;
                        }

                        if (owned.FinishingUnits.Contains(unit) ||
                            !context.Entities.TryGetComponent(
                                unit,
                                out UnitCombatReadiness readiness))
                        {
                            return true;
                        }

                        return
                            readiness.OverallReadiness >=
                                configuration.OffensiveReadinessThreshold &&
                            readiness.Fuel >=
                                ResolveAttackFuelThreshold(
                                    context,
                                    unit,
                                    configuration) &&
                            readiness.Ammunition >=
                                configuration.ResupplyThreshold;
                    })
                .OrderByDescending(
                    unit =>
                        owned.UnitByEntity.TryGetValue(
                            unit,
                            out UnitId unitId) &&
                        UnitRoles.Is(unitId, UnitRole.BattleTank))
                .ThenBy(
                    static unit =>
                        unit)
                .Take(
                    configuration.MaximumAttackUnits)
                .ToArray();

        int objectivePressureUnits =
            attackers.Count(
                unit =>
                    owned.UnitByEntity.TryGetValue(
                        unit,
                        out UnitId unitId) &&
                    UnitRoles.Is(unitId, UnitRole.BattleTank));

        bool fullyEquipped =
            attackers.Length >=
                configuration.MinimumAttackUnits &&
            (objectivePressureUnits >=
                 configuration.MinimumObjectivePressureUnits ||
             attackers.Length >= AssaultGroupSize) &&
            HasOperationalAttackSupplySupport(
                context,
                owned,
                protectedReconScout);
        bool lastPush =
            !fullyEquipped &&
            attackers.Length >= minimumUnits &&
            (IsMostlyAirborne(owned) || IsDueForLastPush(context, state, configuration));
        state = state with { LastPush = lastPush };

        if (owned.FinishingUnits.Count == 0 &&
            !fullyEquipped &&
            !lastPush)
        {
            return false;
        }

        MaintainForwardSupplySupport(
            context,
            owned,
            attackers,
            protectedReconScout);

        bool opening = !state.DeepOffensiveCommitted;
        if (configuration.Aggression >= 0.70)
        {
            state = state with { DeepOffensiveCommitted = true };
            owned.DeepOffensiveCommitted = true;
        }

        attackers = SelectDepartingUnits(context, controller, owned, attackers, configuration, opening, ref state);
        attackers = DirectArtillery(context, controller, intelligence, attackers);
        ForgetSupportingGroup(context.Entities, controller, owned);
        attackers = SendSupportingGroup(context, controller, owned, attackers, configuration);
        if (attackers.Length == 0)
        {
            objective = SelectOffensiveWaypoint(controller, configuration.Aggression);
            return true;
        }

        if (TryBreach(context, controllerEntity, controller, owned, attackers, configuration, out objective)) return true;

        IntelligenceContact? identified = null;
        EntityId identifiedTarget = EntityId.Invalid;
        bool identifiedIsCommandCore = false;
        float identifiedDistance = float.PositiveInfinity;

        for (int index = 0;
             index < intelligence.Contacts.Count;
             index++)
        {
            IntelligenceContact contact =
                intelligence.Contacts[index];

            if (!contact.IsCurrent ||
                contact.State != IntelligenceState.Identified ||
                !_intelligence.TryResolveCurrentlyIdentifiedEntity(
                    controller.Faction,
                    contact.ContactKey,
                    out EntityId candidate) ||
                !context.Entities.IsAlive(candidate))
            {
                continue;
            }

            bool isCommandCore =
                context.Entities.TryGetComponent(
                    candidate,
                    out CompletedBuilding objectiveBuilding) &&
                objectiveBuilding.BuildingId ==
                    BuildingIds.CommandCore;

            if (!isCommandCore)
            {
                continue;
            }

            float distance =
                HorizontalDistanceSquared(
                    controller.HomePosition,
                    contact.LastKnownPosition);

            if (!identified.HasValue ||
                (isCommandCore && !identifiedIsCommandCore) ||
                (isCommandCore == identifiedIsCommandCore &&
                 (distance < identifiedDistance ||
                  (distance == identifiedDistance &&
                   contact.ContactKey <
                   identified.Value.ContactKey))))
            {
                identified = contact;
                identifiedTarget = candidate;
                identifiedIsCommandCore = isCommandCore;
                identifiedDistance = distance;
            }
        }

        if (identified.HasValue &&
            identifiedTarget.IsValid)
        {
            objective =
                identified.Value.LastKnownPosition;

            if (identifiedIsCommandCore)
            {
                PartitionAttackForceByObjectivePressure(
                    context,
                    attackers,
                    objective,
                    configuration.ObjectivePressureLeashMeters,
                    out EntityId[] pressureUnits,
                    out EntityId[] approachUnits);

                EntityId[] pressureReinforcements =
                    SelectUnitsNeedingCombatOrder(
                        context,
                        pressureUnits,
                        CombatOrderKind.Attack,
                        objective,
                        identifiedTarget);

                if (pressureReinforcements.Length > 0)
                {
                    var pressureAttack =
                        new AttackCommand(
                            controller.Player,
                            pressureReinforcements,
                            identifiedTarget,
                            context.Tick,
                            configuration.ObjectivePressureLeashMeters);
                    pressureAttack.Execute(context);
                }

                if (approachUnits.Length > 0)
                {
                    Vector3 approachObjective =
                        ResolveObjectiveApproachPoint(
                            controller.HomePosition,
                            objective,
                            configuration.ObjectivePressureLeashMeters);
                    AdvanceInLocalGroups(
                        context,
                        controller,
                        approachUnits,
                        approachObjective,
                        configuration);
                }

                return true;
            }

            EntityId[] attackReinforcements =
                SelectUnitsNeedingCombatOrder(
                    context,
                    attackers,
                    CombatOrderKind.Attack,
                    objective,
                    identifiedTarget);

            if (attackReinforcements.Length > 0)
            {
                var attack =
                    new AttackCommand(
                        controller.Player,
                        attackReinforcements,
                        identifiedTarget,
                        context.Tick,
                        configuration.ObjectivePressureLeashMeters);
                attack.Execute(context);
            }

            return true;
        }

        Vector3 stagingObjective =
            SelectOffensiveWaypoint(
                controller,
                configuration.Aggression);

        if (!state.DeepOffensiveCommitted &&
            HasAttackForceReachedWaypoint(
                context,
                attackers,
                stagingObjective))
        {
            state =
                state with
                {
                    DeepOffensiveCommitted = true
                };
        }

        objective =
            state.DeepOffensiveCommitted
                ? SelectDeepOffensiveWaypoint(
                    controller)
                : stagingObjective;
        objective = PreferSector(controller, objective, configuration);

        AdvanceInLocalGroups(
            context,
            controller,
            attackers,
            objective,
            configuration);

        return true;
    }

    // One formation for the whole force would pull its vanguard back across the map
    // to meet reinforcements that are still near home.
    private static void AdvanceInLocalGroups(
        SimulationContext context,
        SkirmishOpponentController controller,
        EntityId[] units,
        Vector3 destination,
        SkirmishOpponentConfiguration configuration)
    {
        var remaining = new List<EntityId>(units);
        var group = new List<EntityId>();

        while (remaining.Count > 0)
        {
            group.Clear();
            group.Add(remaining[0]);
            remaining.RemoveAt(0);

            for (int member = 0; member < group.Count; member++)
            {
                for (int index = 0; index < remaining.Count;)
                {
                    if (AreWithinGroupRange(context, group[member], remaining[index]))
                    {
                        group.Add(remaining[index]);
                        remaining.RemoveAt(index);
                    }
                    else
                    {
                        index++;
                    }
                }
            }

            EntityId[] pending = SelectUnitsNeedingCombatOrder(
                context, group.ToArray(), CombatOrderKind.AttackMove, destination);
            if (pending.Length > 0)
            {
                new AttackMoveCommand(
                    controller.Player,
                    pending,
                    destination,
                    context.Tick,
                    FormationTemplate.Column,
                    configuration.ObjectivePressureLeashMeters).Execute(context);
            }
        }
    }

    private static bool AreWithinGroupRange(SimulationContext context, EntityId left, EntityId right) =>
        context.Entities.TryGetComponent(left, out WorldTransform first) &&
        context.Entities.TryGetComponent(right, out WorldTransform second) &&
        HorizontalDistanceSquared(first.Position, second.Position) <=
            AdvanceGroupRangeMeters * AdvanceGroupRangeMeters;

    private static bool ReleaseSupplyEscortMovementForRecovery(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned)
    {
        bool released = false;
        EntityId scout = ResolveReconReserveScout(context, owned);
        for (int index = 0; index < owned.Units.Count; index++)
        {
            EntityId candidate = owned.Units[index];

            if (!context.Entities.TryGetComponent(
                    candidate,
                    out SupplyTruck truck) ||
                context.Entities.HasComponent<ResupplyOrder>(
                    candidate) ||
                context.Entities.HasComponent<SupplyRescueAssignment>(
                    candidate) ||
                context.Entities.HasComponent<SupplyLoadingOrder>(candidate) ||
                context.Entities.HasComponent<AssaultSupplyEscort>(candidate) ||
                IsMakingWay(context, candidate) ||
                IsProtectingReconScout(context, candidate, scout) ||
                !TacticalCommandUtilities.TryGetMovementIntent(
                    context,
                    candidate,
                    out _))
            {
                continue;
            }

            if (HasSupplyLoadingMovement(context, candidate))
            {
                continue;
            }

            bool servingRecipient = false;

            foreach (EntityId recipient in
                     context.Entities.Query<ResupplyOrder>(
                         QueryIterationOrder.StableByEntityIndex))
            {
                if (context.Entities.GetComponent<ResupplyOrder>(
                        recipient).Provider == candidate)
                {
                    servingRecipient = true;
                    break;
                }
            }

            if (!servingRecipient)
            {
                new StopMovementCommand(
                    controller.Player,
                    [candidate],
                    context.Tick)
                    .Execute(context);
                released = true;
            }
        }
        return released;
    }

    private void EnsureReconSupplySupport(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence)
    {
        EntityId scout =
            ResolveReconReserveScout(
                context, owned);

        if (!scout.IsValid ||
            !context.Entities.TryGetComponent(
                scout,
                out CombatOrderState order) ||
            order.Kind !=
                CombatOrderKind.AttackMove ||
            !TacticalCommandUtilities.TryGetMovementIntent(
                context,
                scout,
                out _))
        {
            return;
        }

        ClearEscortAhead(context, controller, owned, scout);

        bool reconnaissanceEstablished =
            IsEnemyCommandCoreIdentified(context, controller.Faction, intelligence);

        if (reconnaissanceEstablished)
        {
            var escorts =
                new List<EntityId>();

            for (int index = 0;
                 index < owned.Units.Count;
                 index++)
            {
                EntityId candidate =
                    owned.Units[index];

                if (context.Entities.HasComponent<SupplyTruck>(
                        candidate) &&
                    IsProtectingReconScout(
                        context,
                        candidate,
                        scout))
                {
                    escorts.Add(candidate);
                }
            }

            if (escorts.Count > 0)
            {
                var continueScout =
                    new MoveEntitiesCommand(
                        controller.Player,
                        [scout],
                        order.Destination,
                        context.Tick,
                        order.Formation,
                        preserveCombatIntent: true);
                continueScout.Execute(context);

                for (int index = 0;
                     index < escorts.Count;
                     index++)
                {
                    new StopMovementCommand(
                        controller.Player,
                        [escorts[index]],
                        context.Tick)
                        .Execute(context);
                }
            }

            return;
        }

        for (int index = 0;
             index < owned.Units.Count;
             index++)
        {
            EntityId candidate =
                owned.Units[index];

            if (context.Entities.HasComponent<SupplyTruck>(
                    candidate) &&
                IsProtectingReconScout(
                    context,
                    candidate,
                    scout))
            {
                HoldBesideScout(context, controller, candidate, scout);
                return;
            }
        }

        // With no available escort, preserve the scout's fuel instead of
        // continuing an orphaned route while all providers are loading or rescuing.
        if (!TrySelectReconSupplyEscort(context, owned, scout, out _) &&
            context.Entities.TryGetComponent(scout, out WorldTransform scoutTransform) &&
            !HaveCombatOrder(context, [scout], CombatOrderKind.AttackMove, scoutTransform.Position))
        {
            new AttackMoveCommand(controller.Player, [scout], scoutTransform.Position,
                context.Tick, FormationTemplate.Column,
                pursuitLeashMeters: ReconnaissancePursuitLeashMeters).Execute(context);
        }

        MaintainForwardSupplySupport(
            context,
            owned,
            [scout]);
    }

    private bool TrySelectReconSupplyEscort(
        SimulationContext context,
        OwnedState owned,
        EntityId scout,
        out EntityId escort)
    {
        escort = EntityId.Invalid;

        if (!context.Entities.TryGetComponent(
                scout,
                out WorldTransform scoutTransform))
        {
            return false;
        }

        float bestDistanceSquared =
            float.PositiveInfinity;

        for (int index = 0;
             index < owned.Units.Count;
             index++)
        {
            EntityId candidate =
                owned.Units[index];

            if (!context.Entities.TryGetComponent(
                    candidate,
                    out SupplyTruck truck) ||
                !context.Entities.TryGetComponent(
                    candidate,
                    out WorldTransform transform) ||
                context.Entities.HasComponent<ResupplyOrder>(
                    candidate) ||
                context.Entities.HasComponent<SupplyRescueAssignment>(
                    candidate) ||
                context.Entities.HasComponent<SupplyLoadingOrder>(candidate) ||
                context.Entities.HasComponent<AssaultSupplyEscort>(candidate))
            {
                continue;
            }

            double availableFuel =
                _inventories.GetAvailableQuantity(
                    truck.InventoryId,
                    ResourceIds.Fuel);
            double availableAmmunition =
                _inventories.GetAvailableQuantity(
                    truck.InventoryId,
                    ResourceIds.Ammunition);

            if (availableFuel <
                    truck.FuelTarget * 0.50 ||
                availableAmmunition <
                    truck.AmmunitionTarget * 0.25)
            {
                continue;
            }

            if (context.Entities.TryGetComponent(
                    candidate,
                    out UnitFuelState propulsion) &&
                _inventories.Contains(
                    propulsion.InventoryId) &&
                _inventories.GetQuantity(
                    propulsion.InventoryId,
                    ResourceIds.Fuel) <
                propulsion.Capacity * 0.35)
            {
                continue;
            }

            bool servingRecipient = false;

            foreach (EntityId recipient in
                     context.Entities.Query<ResupplyOrder>(
                         QueryIterationOrder.StableByEntityIndex))
            {
                if (context.Entities.GetComponent<ResupplyOrder>(
                        recipient).Provider ==
                    candidate)
                {
                    servingRecipient = true;
                    break;
                }
            }

            if (servingRecipient)
            {
                continue;
            }

            float distanceSquared =
                HorizontalDistanceSquared(
                    transform.Position,
                    scoutTransform.Position);

            if (!escort.IsValid ||
                distanceSquared < bestDistanceSquared ||
                (distanceSquared == bestDistanceSquared &&
                 candidate < escort))
            {
                escort = candidate;
                bestDistanceSquared = distanceSquared;
            }
        }

        return escort.IsValid;
    }

    private bool HasOperationalAttackSupplySupport(
        SimulationContext context,
        OwnedState owned,
        EntityId protectedReconScout)
    {
        for (int index = 0;
             index < owned.Units.Count;
             index++)
        {
            EntityId candidate =
                owned.Units[index];

            if (!context.Entities.TryGetComponent(
                    candidate,
                    out SupplyTruck truck) ||
                context.Entities.HasComponent<ResupplyOrder>(
                    candidate) ||
                context.Entities.HasComponent<SupplyLoadingOrder>(candidate) ||
                IsProtectingReconScout(
                    context,
                    candidate,
                    protectedReconScout))
            {
                continue;
            }

            // Supporting the same combat force is operational field supply,
            // even while a real recipient is being rescued. Keep logistics and
            // the reserved reconnaissance mission independent of this admission.
            if (context.Entities.TryGetComponent(candidate, out SupplyRescueAssignment rescue) &&
                (rescue.Recipient == protectedReconScout ||
                 !owned.CombatUnits.Contains(rescue.Recipient) ||
                 !context.Entities.TryGetComponent(rescue.Recipient, out ResupplyOrder recipientOrder) ||
                 recipientOrder.Provider != candidate))
            {
                continue;
            }

            double cargoFuel =
                _inventories.GetAvailableQuantity(
                    truck.InventoryId,
                    ResourceIds.Fuel);
            double cargoAmmunition =
                _inventories.GetAvailableQuantity(
                    truck.InventoryId,
                    ResourceIds.Ammunition);

            if (cargoFuel <
                    truck.FuelTarget * 0.50 ||
                cargoAmmunition <
                    truck.AmmunitionTarget * 0.25)
            {
                continue;
            }

            if (context.Entities.TryGetComponent(
                    candidate,
                    out UnitFuelState movementFuel) &&
                _inventories.Contains(
                    movementFuel.InventoryId))
            {
                double propulsionFuel =
                    _inventories.GetQuantity(
                        movementFuel.InventoryId,
                        ResourceIds.Fuel);

                if (propulsionFuel <
                    movementFuel.Capacity * 0.35)
                {
                    continue;
                }
            }

            return true;
        }

        return false;
    }

    private void MaintainForwardSupplySupport(
        SimulationContext context,
        OwnedState owned,
        EntityId[] attackers,
        EntityId protectedReconScout = default)
    {
        if (attackers.Length == 0)
        {
            return;
        }

        Vector3 centroid = Vector3.Zero;
        int positionedAttackers = 0;

        for (int index = 0; index < attackers.Length; index++)
        {
            if (!context.Entities.TryGetComponent(
                    attackers[index],
                    out WorldTransform transform))
            {
                continue;
            }

            centroid += transform.Position;
            positionedAttackers++;
        }

        if (positionedAttackers == 0)
        {
            return;
        }

        centroid /= positionedAttackers;

        EntityId selected = EntityId.Invalid;
        SupplyTruck selectedTruck = default;
        float selectedDistanceSquared = float.PositiveInfinity;

        for (int index = 0; index < owned.Units.Count; index++)
        {
            EntityId candidate = owned.Units[index];

            if (!context.Entities.TryGetComponent(
                    candidate,
                    out SupplyTruck truck) ||
                !context.Entities.TryGetComponent(
                    candidate,
                    out WorldTransform transform) ||
                context.Entities.HasComponent<ResupplyOrder>(
                    candidate) ||
                context.Entities.HasComponent<SupplyRescueAssignment>(
                    candidate) ||
                context.Entities.HasComponent<SupplyLoadingOrder>(candidate) ||
                context.Entities.HasComponent<AssaultSupplyEscort>(candidate) ||
                IsMakingWay(context, candidate) ||
                IsProtectingReconScout(
                    context,
                    candidate,
                    protectedReconScout))
            {
                continue;
            }

            double availableFuel =
                _inventories.GetAvailableQuantity(
                    truck.InventoryId,
                    ResourceIds.Fuel);

            if (availableFuel <
                truck.FuelTarget * 0.50)
            {
                continue;
            }

            if (context.Entities.TryGetComponent(
                    candidate,
                    out UnitFuelState movementFuel) &&
                _inventories.Contains(
                    movementFuel.InventoryId) &&
                _inventories.GetQuantity(
                    movementFuel.InventoryId,
                    ResourceIds.Fuel) <
                movementFuel.Capacity * 0.35)
            {
                continue;
            }

            bool servingRecipient = false;

            foreach (EntityId recipient in
                     context.Entities.Query<ResupplyOrder>(
                         QueryIterationOrder.StableByEntityIndex))
            {
                if (context.Entities.GetComponent<ResupplyOrder>(
                        recipient).Provider == candidate)
                {
                    servingRecipient = true;
                    break;
                }
            }

            if (servingRecipient)
            {
                continue;
            }

            float distanceSquared =
                HorizontalDistanceSquared(
                    transform.Position,
                    centroid);

            if (!selected.IsValid ||
                distanceSquared < selectedDistanceSquared ||
                (distanceSquared == selectedDistanceSquared &&
                 candidate < selected))
            {
                selected = candidate;
                selectedTruck = truck;
                selectedDistanceSquared = distanceSquared;
            }
        }

        if (!selected.IsValid)
        {
            return;
        }

        float holdRadiusMeters = attackers.Length == 1 ? ScoutSupplyDistance(selectedTruck) : 12.0f;
        const float retargetDistanceMeters = 24.0f;

        if (selectedDistanceSquared <=
            holdRadiusMeters * holdRadiusMeters)
        {
            new StopMovementCommand(
                selectedTruck.Owner,
                [selected],
                context.Tick)
                .Execute(context);
            return;
        }

        if (!TacticalCommandUtilities.TryGetMovementIntent(
                context,
                selected,
                out MovementOrder movement) ||
            HorizontalDistanceSquared(
                movement.WorldTarget,
                centroid) >
            retargetDistanceMeters *
            retargetDistanceMeters)
        {
            var command =
                new MoveEntitiesCommand(
                    selectedTruck.Owner,
                    [selected],
                    centroid,
                    context.Tick);
            command.Execute(context);
        }

    }

    private static bool IsProtectingReconScout(
        SimulationContext context,
        EntityId supplyTruck,
        EntityId scout)
    {
        if (!scout.IsValid ||
            !context.Entities.TryGetComponent(
                scout,
                out CombatOrderState scoutOrder) ||
            scoutOrder.Kind != CombatOrderKind.AttackMove)
        {
            return false;
        }

        if (context.Entities.TryGetComponent(
                scout,
                out MovementGroupMember scoutMember) &&
            context.Entities.TryGetComponent(
                supplyTruck,
                out MovementGroupMember escortMember) &&
            scoutMember.Group == escortMember.Group)
        {
            return true;
        }

        if (!context.Entities.TryGetComponent(
                scout,
                out WorldTransform scoutTransform) ||
            !TacticalCommandUtilities.TryGetMovementIntent(
                context,
                supplyTruck,
                out MovementOrder escortMovement))
        {
            return false;
        }

        const float escortTargetToleranceMeters = 32.0f;

        return HorizontalDistanceSquared(
                   escortMovement.WorldTarget,
                   scoutTransform.Position) <=
               escortTargetToleranceMeters *
               escortTargetToleranceMeters;
    }

    private static Vector3 ResolveAttackForceCentroid(
        SimulationContext context,
        EntityId[] attackers)
    {
        Vector3 centroid = Vector3.Zero;
        int count = 0;

        for (int index = 0; index < attackers.Length; index++)
        {
            if (!context.Entities.TryGetComponent(
                    attackers[index],
                    out WorldTransform transform))
            {
                continue;
            }

            centroid += transform.Position;
            count++;
        }

        return count == 0
            ? Vector3.Zero
            : centroid / count;
    }

    private static Vector3 ResolveObjectiveApproachPoint(
        Vector3 home,
        Vector3 objective,
        float pressureRadiusMeters)
    {
        Vector3 direction =
            objective - home;
        direction.Y = 0.0f;

        float distanceSquared =
            direction.LengthSquared();
        if (distanceSquared <= 0.001f)
        {
            return objective;
        }

        float standOffMeters =
            MathF.Min(
                80.0f,
                MathF.Max(
                    24.0f,
                    pressureRadiusMeters * 0.6f));
        float distance =
            MathF.Sqrt(distanceSquared);

        if (distance <= standOffMeters)
        {
            return objective;
        }

        direction /= distance;

        return new Vector3(
            objective.X -
                direction.X * standOffMeters,
            objective.Y,
            objective.Z -
                direction.Z * standOffMeters);
    }

    private static void PartitionAttackForceByObjectivePressure(
        SimulationContext context,
        EntityId[] attackers,
        Vector3 objective,
        float pressureRadiusMeters,
        out EntityId[] pressureUnits,
        out EntityId[] approachUnits)
    {
        float pressureSquared =
            pressureRadiusMeters *
            pressureRadiusMeters;
        var inside =
            new List<EntityId>(
                attackers.Length);
        var outside =
            new List<EntityId>(
                attackers.Length);

        for (int index = 0;
             index < attackers.Length;
             index++)
        {
            EntityId attacker =
                attackers[index];

            if (context.Entities.TryGetComponent(
                    attacker,
                    out WorldTransform transform) &&
                HorizontalDistanceSquared(
                    transform.Position,
                    objective) <=
                pressureSquared)
            {
                inside.Add(
                    attacker);
            }
            else
            {
                outside.Add(
                    attacker);
            }
        }

        pressureUnits =
            inside.ToArray();
        approachUnits =
            outside.ToArray();
    }

    private static EntityId[] SelectUnitsNeedingCombatOrder(
        SimulationContext context,
        EntityId[] units,
        CombatOrderKind kind,
        Vector3 destination,
        EntityId target = default)
    {
        if (units.Length == 0)
        {
            return [];
        }

        var pending =
            new List<EntityId>();

        for (int index = 0;
             index < units.Length;
             index++)
        {
            EntityId unit =
                units[index];

            if (!HasCombatOrder(
                    context,
                    unit,
                    kind,
                    destination,
                    target))
            {
                pending.Add(unit);
            }
        }

        return pending.ToArray();
    }

    private static bool HasCombatOrder(
        SimulationContext context,
        EntityId unit,
        CombatOrderKind kind,
        Vector3 destination,
        EntityId target = default)
    {
        if (!context.Entities.TryGetComponent(
                unit,
                out CombatOrderState order) ||
            order.Kind != kind)
        {
            return false;
        }

        return kind == CombatOrderKind.Attack
            ? order.ExplicitTarget == target
            : order.HasDestination &&
              HorizontalDistanceSquared(
                  order.Destination,
                  destination) <=
              1.0f;
    }

    private static bool HaveCombatOrder(
        SimulationContext context,
        EntityId[] units,
        CombatOrderKind kind,
        Vector3 destination,
        EntityId target = default)
    {
        foreach (EntityId unit in units)
        {
            if (!context.Entities.TryGetComponent(unit, out CombatOrderState order) ||
                order.Kind != kind ||
                (kind == CombatOrderKind.Attack
                    ? order.ExplicitTarget != target
                    : !order.HasDestination || HorizontalDistanceSquared(order.Destination, destination) > 1.0f))
            {
                return false;
            }
        }

        return true;
    }

    private void ClearIdleDockObstruction(SimulationContext context,
        SkirmishOpponentController controller, OwnedState owned)
    {
        // A guard can obstruct admission before the bay obtains a reservation, or hold up a departure.
        // Inspect at most 32 owned visits and 32 idle guards; issue one ordinary order.
        for (int visitIndex = 0; visitIndex < Math.Min(32, owned.Units.Count); visitIndex++)
        {
            if (!context.Entities.TryGetComponent(owned.Units[visitIndex], out VehicleDockVisit visit) ||
                visit.Reason is not (VehicleDockBlockReason.Obstructed or VehicleDockBlockReason.ExitBlocked) ||
                !context.Entities.TryGetComponent(visit.Building, out CompletedBuilding building) ||
                building.Owner != controller.Player) continue;
            for (int index = 0; index < Math.Min(32, owned.CombatUnits.Count); index++)
            {
                EntityId unit = owned.CombatUnits[index];
                if (!context.Entities.TryGetComponent(unit, out CombatOrderState order) || order.Kind != CombatOrderKind.HoldPosition ||
                    !context.Entities.TryGetComponent(unit, out WorldTransform transform) ||
                    !context.Entities.TryGetComponent(unit, out SpatialPresence presence) ||
                    !context.Entities.TryGetComponent(unit, out GroundMovement movement) ||
                    !visit.Pose.IntersectsLane(presence.CreateEntry(unit, transform).Bounds)) continue;
                Vector3 forward = new(MathF.Sin(visit.Pose.Heading), 0, MathF.Cos(visit.Pose.Heading));
                Vector3 outward = new(forward.Z, 0, -forward.X);
                if (Vector3.Dot(outward, transform.Position - visit.Pose.Service) < 0) outward = -outward;
                float distance = visit.Pose.HalfWidth + movement.Radius + 8;
                if (context.Entities.TryGetComponent(unit, out UnitFuelState fuel) &&
                    (!_inventories.Contains(fuel.InventoryId) || _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) <
                        distance * fuel.ConsumptionPerMeter + fuel.Capacity * 0.15)) continue;
                Vector3 destination = transform.Position + outward * distance;
                if (context.Entities.TryGetComponent(unit, out ResupplyOrder resupply) &&
                    (!context.Entities.TryGetComponent(resupply.Provider, out SupplyProvider provider) ||
                     !context.Entities.TryGetComponent(resupply.Provider, out WorldTransform source) ||
                     Vector3.DistanceSquared(destination, source.Position) > provider.ResupplyRangeMeters * provider.ResupplyRangeMeters)) continue;
                new AttackMoveCommand(controller.Player, [unit], destination, context.Tick).Execute(context);
                return;
            }
        }
    }

    private static void EnsureTacticalBehavior(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration,
        bool deferLogisticsRaids)
    {
        var behavior =
            new TacticalTestOpponent(
                configuration.ResupplyThreshold,
                configuration.RetreatThreshold,
                configuration.ObjectivePressureLeashMeters)
            { LogisticsDefenseCenter = controller.HomePosition, LogisticsDefenseRadiusMeters = deferLogisticsRaids ? configuration.DefensiveRadiusMeters : 0 };
        var finishingBehavior =
            new TacticalTestOpponent(
                resupplyThreshold: 0.0,
                configuration.RetreatThreshold,
                configuration.ObjectivePressureLeashMeters);
        var combatResupplyPolicy =
            new AutomaticResupplyPolicy(
                ammunitionThreshold:
                    configuration.ResupplyThreshold,
                fuelThreshold:
                    configuration.OffensiveFuelThreshold,
                enabled: true);
        var finishingResupplyPolicy =
            new AutomaticResupplyPolicy(
                configuration.ResupplyThreshold,
                fuelThreshold: 0.0,
                enabled: true);
        var reconnaissanceResupplyPolicy =
            new AutomaticResupplyPolicy(
                ammunitionThreshold:
                    configuration.ResupplyThreshold,
                fuelThreshold:
                    configuration.ResupplyThreshold,
                enabled: true);
        // Top up while the truck is close. A squad that waits for an empty tank stops short of the enemy base.
        var escortedResupplyPolicy =
            new AutomaticResupplyPolicy(
                configuration.ResupplyThreshold,
                Math.Max(configuration.ResupplyThreshold, EscortedFuelThreshold),
                enabled: true);
        // A whole truck load fits only once the tank is nearly empty.
        var escortedGunResupplyPolicy =
            new AutomaticResupplyPolicy(
                configuration.ResupplyThreshold,
                Math.Max(configuration.ResupplyThreshold, EscortedGunFuelThreshold),
                enabled: true);
        var assemblyResupplyPolicy =
            new AutomaticResupplyPolicy(
                configuration.ResupplyThreshold,
                Math.Max(configuration.ResupplyThreshold, AssemblyFuelThreshold),
                enabled: true);
        var cargoResupplyPolicy =
            new AutomaticResupplyPolicy(
                configuration.ResupplyThreshold,
                fuelThreshold:
                    Math.Max(
                        configuration.ResupplyThreshold,
                        0.55),
                enabled: true);
        var supplyTruckResupplyPolicy =
            new AutomaticResupplyPolicy(
                configuration.ResupplyThreshold,
                fuelThreshold:
                    Math.Max(
                        configuration.ResupplyThreshold,
                        0.35),
                enabled: true);

        for (int index = 0;
             index < owned.Units.Count;
             index++)
        {
            EntityId unit =
                owned.Units[index];
            bool hasIdentity =
                owned.UnitByEntity.TryGetValue(
                    unit,
                    out UnitId unitId);
            bool reconnaissanceRecovering = hasIdentity && UnitRoles.Is(unitId, UnitRole.Scout) &&
                owned.CombatUnits.Contains(unit) &&
                context.Entities.TryGetComponent(unit, out CombatOrderState reconnaissanceOrder) &&
                reconnaissanceOrder.Kind is CombatOrderKind.HoldPosition or CombatOrderKind.Retreat;
            AutomaticResupplyPolicy resupplyPolicy =
                hasIdentity &&
                UnitRoles.Is(unitId, UnitRole.SupplyTruck)
                    ? supplyTruckResupplyPolicy
                    : hasIdentity &&
                      UnitRoles.Is(unitId, UnitRole.CargoTruck)
                        ? cargoResupplyPolicy
                        : hasIdentity &&
                          UnitRoles.Is(unitId, UnitRole.Scout)
                            ? reconnaissanceRecovering ? combatResupplyPolicy : reconnaissanceResupplyPolicy
                            : combatResupplyPolicy;
            if (owned.FinishingUnits.Contains(unit))
                resupplyPolicy = finishingResupplyPolicy;
            else if (hasIdentity && UnitRoles.Is(unitId, UnitRole.LineInfantry | UnitRole.SupportWeapon) && IsEscorted(context, owned, unit))
                resupplyPolicy = escortedResupplyPolicy;
            else if (hasIdentity && UnitRoles.Is(unitId, UnitRole.Artillery) && IsEscorted(context, owned, unit))
                resupplyPolicy = escortedGunResupplyPolicy;
            else if (IsAssembling(context, controller, owned, unit))
                resupplyPolicy = assemblyResupplyPolicy;

            BattlefieldSupplyPriority supplyPriority = ResolveAssaultSupplyPriority(
                controller, owned, unit, context.Entities.GetComponent<WorldTransform>(unit).Position);
            if (owned.CombatUnits.Contains(unit) && supplyPriority !=
                (context.Entities.TryGetComponent(unit, out UnitSupplyPriority assigned)
                    ? assigned.Priority
                    : BattlefieldSupplyPriority.Normal))
            {
                PlayerLogisticsActionCommand.SetSupplyPriority(
                    controller.Player,
                    unit,
                    supplyPriority,
                    context.Tick).Execute(context);
            }

            var policyCommand =
                PlayerLogisticsActionCommand.SetAutomaticResupplyPolicy(
                    controller.Player,
                    unit,
                    resupplyPolicy.AmmunitionThreshold,
                    resupplyPolicy.FuelThreshold,
                    resupplyPolicy.Enabled,
                    context.Tick);
            policyCommand.Execute(context);
        }

        for (int index = 0;
             index < owned.CombatUnits.Count;
             index++)
        {
            EntityId unit =
                owned.CombatUnits[index];

            if (owned.UnitByEntity.TryGetValue(
                    unit,
                    out UnitId unitId) &&
                UnitRoles.Is(unitId, UnitRole.Scout))
            {
                if (context.Entities.HasComponent<TacticalTestOpponent>(
                        unit))
                {
                    context.Entities.RemoveComponent<TacticalTestOpponent>(
                        unit);
                }

                continue;
            }

            if (context.Entities.HasComponent<TacticalTestOpponent>(
                    unit))
            {
                context.Entities.SetComponent(
                    unit,
                    owned.FinishingUnits.Contains(unit) ? finishingBehavior : behavior);
            }
            else
            {
                context.Entities.AddComponent(
                    unit,
                    owned.FinishingUnits.Contains(unit) ? finishingBehavior : behavior);
            }
        }
    }

    private bool HasSupportedReconnaissanceMission(
        SimulationContext context, OwnedState owned, EntityId provider, in SupplyTruck truck,
        SkirmishOpponentConfiguration configuration)
    {
        // Preserve the initial army's replenishment priority. Continuation
        // support applies after a real offensive stage has been secured.
        if (!owned.DeepOffensiveCommitted) return false;
        if (!context.Entities.TryGetComponent(provider, out MovementGroupMember providerMember) ||
            !context.Entities.IsAlive(providerMember.Group)) return false;
        double cargoFuel = _inventories.GetAvailableQuantity(truck.InventoryId, ResourceIds.Fuel);
        double cargoAmmo = _inventories.GetAvailableQuantity(truck.InventoryId, ResourceIds.Ammunition);
        if (cargoFuel <= 1e-9 && cargoAmmo <= 1e-9) return false;
        foreach (var unit in owned.UnitByEntity)
        {
            if (!UnitRoles.Is(unit.Value, UnitRole.Scout) ||
                !context.Entities.TryGetComponent(unit.Key, out MovementGroupMember scoutMember) ||
                scoutMember.Group != providerMember.Group ||
                !context.Entities.TryGetComponent(unit.Key, out CombatOrderState order) ||
                order.Kind != CombatOrderKind.AttackMove ||
                order.PursuitLeashMeters != ReconnaissancePursuitLeashMeters) continue;
            if (context.Entities.TryGetComponent(unit.Key, out UnitCombatReadiness readiness) &&
                readiness.Health < configuration.RetreatThreshold) return false;
            bool fuelCovered = !context.Entities.TryGetComponent(unit.Key, out UnitFuelState fuel) ||
                _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) + cargoFuel + 1e-9 >=
                    fuel.Capacity * configuration.ResupplyThreshold;
            bool ammunitionCovered = !context.Entities.TryGetComponent(unit.Key, out AmmunitionState ammunition) ||
                _inventories.GetAvailableQuantity(ammunition.InventoryId, ResourceIds.Ammunition) + cargoAmmo + 1e-9 >=
                    ammunition.Capacity * configuration.ResupplyThreshold;
            return fuelCovered && ammunitionCovered;
        }
        return false;
    }

    private void EnsureSupplyTrucksLoaded(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        foreach (EntityId entity in owned.Units)
        {
            if (!context.Entities.TryGetComponent(entity, out SupplyTruck truck) ||
                context.Entities.HasComponent<ResupplyOrder>(entity) ||
                context.Entities.HasComponent<AssaultSupplyEscort>(entity) ||
                !context.Entities.TryGetComponent(entity, out WorldTransform transform))
            {
                continue;
            }

            bool reconsiderSource = context.Entities.TryGetComponent(entity, out SupplyLoadingOrder loading);
            // Source selection is bounded by strategic decision cadence. The Supply phase
            // may renew its retry before every planning decision; sharing that deadline can starve selection forever.
            if (reconsiderSource && (loading.WaitReason != VehicleDockBlockReason.SourceEmpty ||
                context.Entities.HasComponent<VehicleDockVisit>(entity) ||
                context.Entities.HasComponent<VehicleQueueEntry>(entity)))
                continue;

            bool hasMovement =
                TacticalCommandUtilities.TryGetMovementIntent(
                    context,
                    entity,
                    out _);
            bool loadingMovement =
                hasMovement &&
                HasSupplyLoadingMovement(context, entity);
            bool needsFuel =
                _inventories.GetQuantity(
                    truck.InventoryId,
                    ResourceIds.Fuel) <
                truck.FuelTarget * 0.50 - 1e-9;
            bool needsAmmunition =
                _inventories.GetQuantity(
                    truck.InventoryId,
                    ResourceIds.Ammunition) <
                truck.AmmunitionTarget * 0.25 - 1e-9;

            if (!needsFuel && !needsAmmunition)
            {
                if (loadingMovement && !context.Entities.HasComponent<SupplyRescueAssignment>(entity))
                {
                    new StopMovementCommand(
                        truck.Owner,
                        [entity],
                        context.Tick)
                        .Execute(context);
                }

                // Physical loading has finished and this provider already meets
                // dispatch requirements. Do not start another trip just to top up.
                if (reconsiderSource)
                    context.Entities.RemoveComponent<SupplyLoadingOrder>(entity);
                continue;
            }

            // Launch reserves do not require an already committed convoy to
            // abandon its supported scout for optional mid-mission top-ups.
            // New missions still require the existing 50% / 25% dispatch stock.
            if (!reconsiderSource && HasSupportedReconnaissanceMission(context, owned, entity, truck, configuration))
                continue;

            bool servingRecipient = false;
            foreach (EntityId recipient in context.Entities.Query<ResupplyOrder>())
            {
                if (context.Entities.GetComponent<ResupplyOrder>(recipient).Provider == entity)
                {
                    servingRecipient = true;
                    break;
                }
            }

            if (servingRecipient)
            {
                continue;
            }

            EntityId loadingSource =
                EntityId.Invalid;
            Vector3 destination = default;
            float bestDistance = float.PositiveInfinity;
            bool bestCoversCargo = false;
            // Rank sources by the stock needed to become dispatchable. Optional
            // top-ups must not disqualify a nearby source of the missing cargo.
            double fuelDeficit = Math.Max(0, truck.FuelTarget * 0.50 - _inventories.GetQuantity(truck.InventoryId, ResourceIds.Fuel));
            double ammunitionDeficit = Math.Max(0, truck.AmmunitionTarget * 0.25 - _inventories.GetQuantity(truck.InventoryId, ResourceIds.Ammunition));
            foreach (var candidate in owned.SupplyDepots)
            {
                if (!context.Entities.TryGetComponent(candidate.Entity, out SupplyDepot depot) ||
                    depot.State != SupplyDepotState.Operational)
                {
                    continue;
                }

                bool depotHasNeededFuel =
                    needsFuel &&
                    _inventories.GetAvailableQuantity(
                        depot.InventoryId,
                        ResourceIds.Fuel) > 0.0;
                bool depotHasNeededAmmunition =
                    needsAmmunition &&
                    _inventories.GetAvailableQuantity(
                        depot.InventoryId,
                        ResourceIds.Ammunition) > 0.0;

                if (!depotHasNeededFuel &&
                    !depotHasNeededAmmunition)
                {
                    continue;
                }

                float distance =
                    HorizontalDistanceToSupplyLoadingSourceSquared(
                        context,
                        candidate.Entity,
                        candidate.Position,
                        transform.Position);
                bool coversCargo = _inventories.GetAvailableQuantity(depot.InventoryId, ResourceIds.Fuel) + 1e-9 >= fuelDeficit &&
                    _inventories.GetAvailableQuantity(depot.InventoryId, ResourceIds.Ammunition) + 1e-9 >= ammunitionDeficit;
                if (!loadingSource.IsValid || coversCargo && !bestCoversCargo || coversCargo == bestCoversCargo &&
                    (distance < bestDistance || distance == bestDistance && candidate.Entity < loadingSource))
                {
                    loadingSource =
                        candidate.Entity;
                    destination =
                        candidate.Position;
                    bestDistance =
                        distance;
                    bestCoversCargo = coversCargo;
                }
            }

            if (context.Entities.IsAlive(
                    controller.PreferredConstructionSource) &&
                context.Entities.TryGetComponent(
                    controller.PreferredConstructionSource,
                    out SupplyProvider commandCoreProvider) &&
                commandCoreProvider.Enabled &&
                commandCoreProvider.Owner == truck.Owner &&
                context.Entities.TryGetComponent(
                    controller.PreferredConstructionSource,
                    out WorldTransform commandCoreTransform) &&
                ((needsFuel &&
                  _inventories.GetAvailableQuantity(
                      commandCoreProvider.InventoryId,
                      ResourceIds.Fuel) > 0.0) ||
                 (needsAmmunition &&
                  _inventories.GetAvailableQuantity(
                      commandCoreProvider.InventoryId,
                      ResourceIds.Ammunition) > 0.0)))
            {
                float commandCoreDistance =
                    HorizontalDistanceToSupplyLoadingSourceSquared(
                        context,
                        controller.PreferredConstructionSource,
                        commandCoreTransform.Position,
                        transform.Position);

                bool coreCoversCargo = _inventories.GetAvailableQuantity(commandCoreProvider.InventoryId, ResourceIds.Fuel) + 1e-9 >= fuelDeficit &&
                    _inventories.GetAvailableQuantity(commandCoreProvider.InventoryId, ResourceIds.Ammunition) + 1e-9 >= ammunitionDeficit;
                if (!loadingSource.IsValid || coreCoversCargo && !bestCoversCargo || coreCoversCargo == bestCoversCargo && (
                    commandCoreDistance <
                        bestDistance ||
                    (commandCoreDistance ==
                        bestDistance &&
                     controller.PreferredConstructionSource <
                        loadingSource)))
                {
                    loadingSource =
                        controller.PreferredConstructionSource;
                    destination =
                        commandCoreTransform.Position;
                    bestDistance =
                        commandCoreDistance;
                    bestCoversCargo = coreCoversCargo;
                }
            }

            if (!float.IsFinite(bestDistance))
            {
                continue;
            }

            if (!context.Entities.HasComponent<BuildingLoadingDock>(loadingSource)) continue;
            if (reconsiderSource && loadingSource == loading.Source) continue;
            if (hasMovement) new StopMovementCommand(truck.Owner, [entity], context.Tick).Execute(context);
            VehicleDockingService.Put(context.Entities, entity, new SupplyLoadingOrder(loadingSource, context.Tick));
        }
    }
    private static bool HasSupplyLoadingMovement(SimulationContext context, EntityId entity) =>
        context.Entities.HasComponent<SupplyLoadingOrder>(entity);
    private static float HorizontalDistanceToSupplyLoadingSourceSquared(
        SimulationContext context,
        EntityId source,
        Vector3 sourcePosition,
        Vector3 loadingPosition)
    {
        float x =
            MathF.Abs(
                loadingPosition.X -
                sourcePosition.X);
        float z =
            MathF.Abs(
                loadingPosition.Z -
                sourcePosition.Z);

        if (context.Entities.TryGetComponent(
                source,
                out SpatialPresence presence))
        {
            x =
                MathF.Max(
                    0.0f,
                    x - presence.HalfExtents.X);
            z =
                MathF.Max(
                    0.0f,
                    z - presence.HalfExtents.Z);
        }

        return x * x + z * z;
    }

    private void EnsureEconomyPolicies(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        in SkirmishEconomyAssessment economy,
        SkirmishOpponentConfiguration configuration,
        BuildingId? airBase)
    {
        bool powerRecoveryRequired = RequiresPowerConstruction(owned);
        bool electronicsRecoveryReady = !powerRecoveryRequired;
        foreach (BuildingId building in IndustrialPlan)
            // Only the radar can come later. It needs electronics itself.
            if (building != BuildingIds.Radar && GetBuildingCount(owned, building) == 0)
            {
                electronicsRecoveryReady = false;
                break;
            }
        bool fuelProductionRecoveryRequired =
            !context.Entities.TryGetComponent(controller.PreferredConstructionSource, out InventoryStorage coreStorage) ||
            _inventories.GetAvailableQuantity(coreStorage.InventoryId, ResourceIds.Fuel) < 360;
        BuildingDefinition? nextConstruction = null;
        if (powerRecoveryRequired && GetBuildingCount(owned, BuildingIds.PowerPlant) < MaximumRecoveryPowerPlants &&
            !HasPendingBuilding(owned, BuildingIds.PowerPlant)) nextConstruction = _buildings[BuildingIds.PowerPlant];
        foreach (ResourceId resource in RawResources)
            if (nextConstruction is null && NeedsExtractor(context, controller, owned, economy, resource)) nextConstruction = _buildings[BuildingIds.Extractor];
        foreach (BuildingId building in IndustrialPlan)
            if (nextConstruction is null && GetBuildingCount(owned, building) == 0 && !HasPendingBuilding(owned, building) &&
                !WaitsForTrucks(owned, building, configuration))
                nextConstruction = _buildings[building];
        if (nextConstruction is null && !RequiresCargoReplacementReserve(owned, configuration) &&
            CanPlanExpansion(owned, economy, owned.Units.Count, configuration))
        {
            if (FindHubWithoutDepot(context, controller, owned).HasValue)
                nextConstruction = _buildings[BuildingIds.SupplyDepot];
            else if (!HasEveryHub(context, controller, owned))
                nextConstruction = _buildings[BuildingIds.LogisticsHub];
        }

        if (nextConstruction is null && airBase is { } next) nextConstruction = _buildings[next];

        bool ammunitionRecoveryRequired = !powerRecoveryRequired && NeedsAmmunitionInputsFirst(context, controller, owned);
        // Everything waits for material, and trucks bring it. The first ones pay for themselves with their first load.
        bool trucksFirst = !powerRecoveryRequired && owned.Opening && GetUnitCount(owned, UnitIds.CargoTruck) < TrucksBeforeStocks &&
            owned.UnitProductionFacilities.Any(factory => context.Entities.GetComponent<UnitProductionFacility>(factory).Supports(UnitProductionCapability.Logistics));
        bool mechanizedResearchFunding = _research is not null &&
            GetUnitCount(owned, UnitIds.ScoutVehicle) >= 1 &&
            GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks &&
            TechnologyStateQueries.IsCompleted(context.Entities, controller.Player, TechnologyIds.IndustrialStandardization) &&
            !TechnologyStateQueries.IsCompleted(context.Entities, controller.Player, TechnologyIds.MechanizedSystems);

        LogisticsStockPriority ConstructionPriority(ResourceId resource)
        {
            // Research, buildings and tanks take every ton of steel. The troops they are meant for cannot attack without
            // ammunition, so an empty ammunition plant gets its next batch before them.
            if (ammunitionRecoveryRequired && (resource == ResourceIds.Steel || resource == ResourceIds.Electronics))
                return LogisticsStockPriority.High;
            // Research pays from real storage. Routine factory/munition buffers
            // must not indefinitely outrank the core that funds the artillery unlock.
            if (mechanizedResearchFunding && (resource == ResourceIds.Steel || resource == ResourceIds.Electronics))
                return LogisticsStockPriority.Critical;
            if (nextConstruction is null || !context.Entities.TryGetComponent(controller.PreferredConstructionSource, out InventoryStorage storage))
                return LogisticsStockPriority.High;
            foreach (BuildingResourceCost cost in nextConstruction.Costs)
                if (cost.ResourceId == resource && (nextConstruction.Id == BuildingIds.PowerPlant ||
                    _inventories.GetAvailableQuantity(storage.InventoryId, resource) + 1e-9 < cost.Quantity))
                    return LogisticsStockPriority.Critical;
            return LogisticsStockPriority.High;
        }

        if (context.Entities.IsAlive(
                controller.PreferredConstructionSource))
        {
            // The core needs raw materials for buildings only. Without a building to come, they go straight to the plants.
            // While trucks are missing, the next building only waits for them.
            bool constructionAhead = nextConstruction is not null || RequiresCargoReplacementReserve(owned, configuration);
            SetStockPolicy(
                context,
                controller.Player,
                controller.PreferredConstructionSource,
                ResourceIds.FerrousOre,
                220.0,
                constructionAhead ? 650.0 : 220.0,
                1_100.0,
                ConstructionPriority(ResourceIds.FerrousOre),
                enabled: !trucksFirst);
            SetStockPolicy(
                context,
                controller.Player,
                controller.PreferredConstructionSource,
                ResourceIds.Volatiles,
                140.0,
                constructionAhead ? 450.0 : 140.0,
                800.0,
                ConstructionPriority(ResourceIds.Volatiles),
                enabled: !trucksFirst);
            SetStockPolicy(
                context,
                controller.Player,
                controller.PreferredConstructionSource,
                ResourceIds.Silicates,
                140.0,
                constructionAhead ? 450.0 : 140.0,
                800.0,
                ConstructionPriority(ResourceIds.Silicates),
                enabled: !trucksFirst);
            SetStockPolicy(
                context,
                controller.Player,
                controller.PreferredConstructionSource,
                ResourceIds.Steel,
                220.0,
                500.0,
                1_000.0,
                ConstructionPriority(ResourceIds.Steel),
                enabled: !trucksFirst);
            SetStockPolicy(
                context,
                controller.Player,
                controller.PreferredConstructionSource,
                ResourceIds.Electronics,
                160.0,
                360.0,
                600.0,
                ConstructionPriority(ResourceIds.Electronics),
                enabled: !trucksFirst);
            SetStockPolicy(
                context,
                controller.Player,
                controller.PreferredConstructionSource,
                ResourceIds.Fuel,
                360.0,
                600.0,
                900.0,
                LogisticsStockPriority.High,
                enabled: !trucksFirst);
        }

        // The core is also a field-supply loading source. Its ammunition must
        // have a physical inbound request when waiting trucks cannot dispatch.
        double coreAmmunitionMinimum = 0.0;
        double coreAmmunitionTarget = 0.0;
        foreach (EntityId truckEntity in owned.Units)
        {
            if (!context.Entities.TryGetComponent(truckEntity, out SupplyLoadingOrder loading) ||
                loading.Source != controller.PreferredConstructionSource ||
                !context.Entities.TryGetComponent(truckEntity, out SupplyTruck supply) ||
                !_inventories.Contains(supply.InventoryId)) continue;
            double cargo = _inventories.GetQuantity(supply.InventoryId, ResourceIds.Ammunition);
            coreAmmunitionMinimum += Math.Max(0.0, supply.AmmunitionTarget * 0.25 - cargo);
            coreAmmunitionTarget += Math.Max(0.0, supply.AmmunitionTarget - cargo);
        }
        SetStockPolicy(context, controller.Player, controller.PreferredConstructionSource,
            ResourceIds.Ammunition, coreAmmunitionMinimum, coreAmmunitionTarget,
            Math.Max(240.0, coreAmmunitionTarget),
            coreAmmunitionMinimum > 1e-9 ? LogisticsStockPriority.Critical : LogisticsStockPriority.High);

        for (int index = 0;
             index < owned.ProductionFacilities.Count;
             index++)
        {
            EntityId entity =
                owned.ProductionFacilities[index];
            ProductionFacility facility =
                context.Entities.GetComponent<ProductionFacility>(
                    entity);

            // While its product lies unused in the plant, more material for it can wait.
            bool Waits(ResourceId product) =>
                _inventories.GetAvailableQuantity(facility.OutputInventory, product) >= PlentyInStore;

            if (facility.Supports(
                    ProductionCapability.SteelProcessing))
            {
                SetStockPolicy(
                    context,
                    controller.Player,
                    entity,
                    ResourceIds.FerrousOre,
                    80.0,
                    240.0,
                    500.0,
                    facility.Status == ProductionStatus.NoInput
                        ? LogisticsStockPriority.Critical
                        : LogisticsStockPriority.High);
            }

            if (facility.Supports(
                    ProductionCapability.FuelProcessing))
            {
                SetStockPolicy(
                    context,
                    controller.Player,
                    entity,
                    ResourceIds.Volatiles,
                    // Every truck drives on what comes out here, so several of them bring the raw material at once.
                    240.0,
                    480.0,
                    600.0,
                    Waits(ResourceIds.Fuel) ? LogisticsStockPriority.Low : !powerRecoveryRequired && fuelProductionRecoveryRequired
                        ? LogisticsStockPriority.Critical
                        : LogisticsStockPriority.High);
            }

            if (facility.Supports(
                    ProductionCapability.ElectronicsProcessing))
            {
                SetStockPolicy(
                    context,
                    controller.Player,
                    entity,
                    ResourceIds.Silicates,
                    80.0,
                    220.0,
                    450.0,
                    Waits(ResourceIds.Electronics) ? LogisticsStockPriority.Low : electronicsRecoveryReady && facility.Status == ProductionStatus.NoInput
                        ? LogisticsStockPriority.Critical
                        : LogisticsStockPriority.High);
            }

            if (facility.Supports(
                    ProductionCapability.AmmunitionProcessing))
            {
                SetStockPolicy(
                    context,
                    controller.Player,
                    entity,
                    ResourceIds.Steel,
                    100.0,
                    260.0,
                    520.0,
                    Waits(ResourceIds.Ammunition) ? LogisticsStockPriority.Low : LogisticsStockPriority.Critical,
                    enabled: !trucksFirst);
                SetStockPolicy(
                    context,
                    controller.Player,
                    entity,
                    ResourceIds.Electronics,
                    40.0,
                    120.0,
                    260.0,
                    Waits(ResourceIds.Ammunition) ? LogisticsStockPriority.Low : LogisticsStockPriority.Critical,
                    enabled: !trucksFirst);
            }
        }

        for (int index = 0;
             index < owned.UnitProductionFacilities.Count;
             index++)
        {
            EntityId entity =
                owned.UnitProductionFacilities[index];
            UnitProductionFacility facility =
                context.Entities.GetComponent<UnitProductionFacility>(
                    entity);
            if (IsAirBase(facility))
            {
                SupplyAirBase(context, owned, entity, facility, configuration);
                continue;
            }

            UnitId plannedUnit =
                ResolveUnitProductionPlanningUnit(
                    context,
                    owned,
                    facility,
                    configuration);
            bool matureReconnaissanceRecovery =
                UnitRoles.Is(plannedUnit, UnitRole.Scout) &&
                GetUnitCount(
                    owned,
                    UnitIds.ScoutVehicle) == 0 &&
                GetUnitCount(
                    owned,
                    UnitIds.MainBattleTank) >=
                    configuration.MinimumObjectivePressureUnits;
            bool cargoFleetRecovery =
                facility.Supports(UnitProductionCapability.Logistics) &&
                RequiresCargoReplacementReserve(owned, configuration);
            bool blockedLogisticsProduction =
                facility.Supports(UnitProductionCapability.Logistics) &&
                facility.Status == UnitProductionStatus.NoInput;
            bool initialVehiclePipeline = facility.Status == UnitProductionStatus.Running &&
                facility.Supports(UnitProductionCapability.Vehicle) &&
                (GetUnitCount(owned, UnitIds.SupplyTruck) < configuration.MinimumSupplyTrucks ||
                 GetUnitCount(owned, UnitIds.ScoutVehicle) < 1 ||
                 GetUnitCount(owned, UnitIds.MainBattleTank) < configuration.MinimumObjectivePressureUnits);
            int initialInfantry = ResolveOffensiveInfantryTarget(owned, configuration);
            // Once the first tanks stand, a barracks that waits for a little ammunition would hold up all infantry for good.
            bool formingInitialForce = facility.Supports(UnitProductionCapability.Infantry) && plannedUnit.IsSpecified &&
                facility.Status == UnitProductionStatus.NoInput &&
                context.Entities.TryGetComponent(entity, out PowerConsumer productionPower) && productionPower.State == PowerOperationalState.Powered &&
                (!UnitRoles.Is(plannedUnit, UnitRole.LineInfantry) || GetUnitCount(owned, UnitIds.RifleSquad) < initialInfantry ||
                 GetUnitCount(owned, UnitIds.MainBattleTank) >= configuration.MinimumObjectivePressureUnits);
            bool paused = trucksFirst && !facility.Supports(UnitProductionCapability.Logistics);
            LogisticsStockPriority productionPriority =
                ammunitionRecoveryRequired && !cargoFleetRecovery
                    ? LogisticsStockPriority.High
                    : UnitRoles.Is(plannedUnit, UnitRole.BattleTank) ||
                matureReconnaissanceRecovery || cargoFleetRecovery || blockedLogisticsProduction || formingInitialForce || initialVehiclePipeline
                    ? LogisticsStockPriority.Critical
                    : LogisticsStockPriority.High;

            SetUnitProductionStockPolicy(
                context,
                entity,
                facility,
                plannedUnit,
                ResourceIds.Steel,
                80.0,
                240.0,
                420.0,
                productionPriority,
                cargoFleetRecovery,
                paused);
            SetUnitProductionStockPolicy(
                context,
                entity,
                facility,
                plannedUnit,
                ResourceIds.Electronics,
                30.0,
                80.0,
                160.0,
                productionPriority,
                cargoFleetRecovery,
                paused);
            LogisticsStockPriority fuelPriority =
                UnitRoles.Is(plannedUnit, UnitRole.BattleTank) ||
                matureReconnaissanceRecovery || cargoFleetRecovery || blockedLogisticsProduction || formingInitialForce || initialVehiclePipeline
                    ? LogisticsStockPriority.Critical
                    : LogisticsStockPriority.High;

            SetUnitProductionStockPolicy(
                context,
                entity,
                facility,
                plannedUnit,
                ResourceIds.Fuel,
                trucksFirst ? 80.0 : cargoFleetRecovery
                    ? 240.0
                    : 80.0,
                trucksFirst ? 240.0 : cargoFleetRecovery
                    ? 360.0
                    : 160.0,
                cargoFleetRecovery
                    ? 480.0
                    : 280.0,
                fuelPriority,
                cargoFleetRecovery,
                paused);
            SetUnitProductionStockPolicy(
                context,
                entity,
                facility,
                plannedUnit,
                ResourceIds.Ammunition,
                trucksFirst ? 0.0 : 50.0,
                trucksFirst ? 0.0 : 120.0,
                240.0,
                productionPriority,
                cargoFleetRecovery,
                paused);
        }

        for (int index = 0;
             index < owned.SupplyDepots.Count;
             index++)
        {
            EntityId entity =
                owned.SupplyDepots[index].Entity;
            bool supplied = !IsTooFarUnderAircraft(context.Entities, controller, owned, entity);

            SetStockPolicy(
                context,
                controller.Player,
                entity,
                ResourceIds.Fuel,
                250.0,
                600.0,
                900.0,
                LogisticsStockPriority.Critical,
                supplied && !trucksFirst);
            SetStockPolicy(
                context,
                controller.Player,
                entity,
                ResourceIds.Ammunition,
                350.0,
                800.0,
                1_200.0,
                // Supply trucks load here. Without ammunition the assault has to wait for them, but fuel comes first.
                context.Entities.TryGetComponent(entity, out InventoryStorage depotStorage) &&
                _inventories.GetAvailableQuantity(depotStorage.InventoryId, ResourceIds.Ammunition) < LowAmmunitionStock &&
                _inventories.GetAvailableQuantity(depotStorage.InventoryId, ResourceIds.Fuel) >= LowFuelStock
                    ? LogisticsStockPriority.Critical
                    : LogisticsStockPriority.High,
                supplied && !trucksFirst);
        }
    }

    // Enough for a supply truck to leave and for the first shots, not so much that the plant takes the steel for tanks.
    private const double LowAmmunitionStock = 40;
    private const double LowFuelStock = 100;

    /// <summary>The ammunition plant stands still, and the stores have too little left to load a supply truck.</summary>
    private bool NeedsAmmunitionInputsFirst(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        if (GetUnitCount(owned, UnitIds.SupplyTruck) == 0) return false;
        double stock = 0;
        bool plantWaits = false;
        void Count(EntityId entity)
        {
            if (context.Entities.TryGetComponent(entity, out InventoryStorage storage))
                stock += _inventories.GetAvailableQuantity(storage.InventoryId, ResourceIds.Ammunition);
        }

        foreach (EntityId entity in owned.ProductionFacilities)
        {
            ProductionFacility facility = context.Entities.GetComponent<ProductionFacility>(entity);
            if (!facility.Supports(ProductionCapability.AmmunitionProcessing)) continue;
            plantWaits |= facility.Status == ProductionStatus.NoInput;
            stock += _inventories.GetAvailableQuantity(facility.OutputInventory, ResourceIds.Ammunition);
        }

        if (!plantWaits) return false;
        Count(controller.PreferredConstructionSource);
        foreach (var depot in owned.SupplyDepots) Count(depot.Entity);
        return stock < LowAmmunitionStock;
    }

    private void SetUnitProductionStockPolicy(
        SimulationContext context,
        EntityId entity,
        in UnitProductionFacility facility,
        UnitId plannedUnit,
        ResourceId resource,
        double minimum,
        double target,
        double maximum,
        LogisticsStockPriority priority,
        bool reserveCargo,
        bool paused)
    {
        bool idleInfantry = !facility.ActiveUnit.IsSpecified && !plannedUnit.IsSpecified &&
            facility.Supports(UnitProductionCapability.Infantry) &&
            !facility.Supports(UnitProductionCapability.Vehicle) &&
            !facility.Supports(UnitProductionCapability.Logistics);
        if (idleInfantry)
        {
            // An idle barracks must not compete with the unfinished core force
            // for routine buffers. Explicit queued orders still receive their inputs.
            minimum = 0;
            foreach (EntityId requestEntity in context.Entities.Query<UnitProductionRequest>())
            {
                var request = context.Entities.GetComponent<UnitProductionRequest>(requestEntity);
                if (request.Facility == entity && !context.Entities.HasComponent<UnitProductionCancellationRequest>(requestEntity))
                    minimum = Math.Max(minimum, UnitCost(request.UnitId, resource));
            }
        }

        // A fixed refill threshold can leave stock above the minimum but below
        // the next unit's cost, permanently blocking an otherwise supplied factory.
        ApplyUnitCostMinimum(
            facility.ActiveUnit,
            resource,
            ref minimum);
        ApplyUnitCostMinimum(
            plannedUnit,
            resource,
            ref minimum);
        if (reserveCargo)
            ApplyLogisticsReplacementReserve(
                facility,
                plannedUnit,
                resource,
                ref minimum);

        double needed = Math.Max(UnitCost(plannedUnit, resource), UnitCost(facility.ActiveUnit, resource));
        UnitId successor = ResolveQueuedSuccessor(context.Entities, entity, facility);
        if (successor.IsSpecified)
            needed = UnitCost(facility.ActiveUnit, resource) + UnitCost(successor, resource);
        minimum = Math.Max(minimum, needed);
        target = Math.Max(target, minimum);
        maximum = Math.Max(maximum, target);
        if (priority == LogisticsStockPriority.Critical && facility.Status == UnitProductionStatus.NoInput &&
            (needed <= 1e-9 || _inventories.GetAvailableQuantity(facility.InputInventory, resource) + 1e-9 >= needed))
            priority = LogisticsStockPriority.High;
        SetStockPolicy(
            context,
            facility.Owner,
            entity,
            resource,
            minimum,
            target,
            maximum,
            priority,
            enabled: !paused && (!idleInfantry || minimum > 0));
    }

    private double UnitCost(UnitId unitId, ResourceId resource)
    {
        if (_units.TryGet(unitId, out UnitDefinition? unit))
            foreach (UnitResourceCost cost in unit.Costs)
                if (cost.ResourceId == resource) return cost.Quantity;
        return 0;
    }

    private static UnitId ResolveQueuedSuccessor(EntityRegistry entities, EntityId factory, in UnitProductionFacility facility)
    {
        if (!facility.ActiveRequest.IsValid) return UnitId.None;
        EntityId selected = EntityId.Invalid;
        UnitProductionRequest best = default;
        foreach (EntityId entity in entities.Query<UnitProductionRequest>(QueryIterationOrder.StableByEntityIndex))
        {
            var request = entities.GetComponent<UnitProductionRequest>(entity);
            if (request.Facility != factory || entity == facility.ActiveRequest ||
                entities.HasComponent<UnitProductionCancellationRequest>(entity)) continue;
            if (!selected.IsValid || request.Priority.CompareTo(best.Priority) < 0 ||
                request.Priority == best.Priority && (request.SubmittedAtTick < best.SubmittedAtTick ||
                    request.SubmittedAtTick == best.SubmittedAtTick && entity < selected))
            {
                selected = entity;
                best = request;
            }
        }
        return selected.IsValid ? best.UnitId : UnitId.None;
    }
    private UnitId ResolveUnitProductionPlanningUnit(
        SimulationContext context,
        OwnedState owned,
        in UnitProductionFacility facility,
        SkirmishOpponentConfiguration configuration)
    {
        if (facility.ActiveUnit.IsSpecified)
        {
            return facility.ActiveUnit;
        }

        UnitId critical =
            SelectCriticalLogisticsProductionGoal(
                owned,
                facility,
                configuration);

        if (critical.IsSpecified)
        {
            return critical;
        }

        return SelectUnitProductionGoal(
            context,
            owned,
            facility,
            configuration, out _);
    }

    private void ApplyUnitCostMinimum(
        UnitId unitId,
        ResourceId resource,
        ref double minimum)
    {
        if (!_units.TryGet(
                unitId,
                out UnitDefinition? unit))
        {
            return;
        }

        for (int index = 0;
             index < unit.Costs.Count;
             index++)
        {
            UnitResourceCost cost =
                unit.Costs[index];

            if (cost.ResourceId ==
                resource)
            {
                minimum =
                    Math.Max(
                        minimum,
                        cost.Quantity);
                return;
            }
        }
    }

    private void ApplyLogisticsReplacementReserve(
        in UnitProductionFacility facility,
        UnitId plannedUnit,
        ResourceId resource,
        ref double minimum)
    {
        if (!facility.Supports(
                UnitProductionCapability.Logistics) ||
            !_units.TryGet(
                UnitIds.CargoTruck,
                out UnitDefinition? cargoTruck))
        {
            return;
        }

        for (int index = 0;
             index < cargoTruck.Costs.Count;
             index++)
        {
            UnitResourceCost cost =
                cargoTruck.Costs[index];

            if (cost.ResourceId ==
                resource)
            {
                minimum += cost.Quantity;
                return;
            }
        }
    }

    /// <summary>How many trucks the opponent wants before it fills its stores and supplies its barracks.</summary>
    private const int TrucksBeforeStocks = 4;
    /// <summary>Research and every attack wait for the first supply truck, but that one waits for material itself.</summary>
    private const int TrucksBeforeSupplyTruck = 3;
    /// <summary>More trucks cost more fuel than the refinery makes.</summary>
    private const int OpeningCargoTrucks = 7;
    /// <summary>A full truck load. A plant that still has as much of its product gets its material last.</summary>
    private const double PlentyInStore = 120;
    /// <summary>Whoever loses its trucks again and again must arm at some point.</summary>
    private const ulong LongestOpeningTicks = 15 * 60 * FixedTickClock.DefaultTicksPerSecond;

    private static int ResolveCargoFleetTarget(OwnedState owned, SkirmishOpponentConfiguration configuration,
        bool reserveForExpansion = false)
    {
        int industry = owned.CombatUnits.Count > configuration.MinimumAttackUnits &&
            GetUnitCount(owned, UnitIds.MainBattleTank) >= configuration.MinimumObjectivePressureUnits
            ? Math.Min(owned.ProductionFacilities.Count, reserveForExpansion ? 4 : 3) : Math.Min(owned.ProductionFacilities.Count, 3);
        int demand = Math.Max(owned.SupplyDepots.Count + (reserveForExpansion ? 1 : 0), industry);
        int maximum = 4;
        bool assaultFleetEstablished =
            GetUnitCount(owned, UnitIds.ScoutVehicle) >= 1 &&
            GetUnitCount(owned, UnitIds.MainBattleTank) >= configuration.MinimumObjectivePressureUnits &&
            GetUnitCount(owned, UnitIds.MobileArtillery) >= 1 &&
            GetUnitCount(owned, UnitIds.SupplyTruck) >=
                configuration.ResolveMatureSupplyTruckTarget(owned.SupplyDepots.Count);
        if (assaultFleetEstablished && owned.SupplyDepots.Count >= 2 &&
            GetBuildingCount(owned, BuildingIds.Smelter) > 0 &&
            GetBuildingCount(owned, BuildingIds.Refinery) > 0 &&
            GetBuildingCount(owned, BuildingIds.ElectronicsPlant) > 0 &&
            GetBuildingCount(owned, BuildingIds.AmmunitionPlant) > 0)
        {
            // The completed processing chain and forward depots have independent
            // delivery routes. Their demand adds up; sharing the larger count
            // leaves the mature fleet at its bootstrap limit indefinitely.
            demand = Math.Min(owned.ProductionFacilities.Count, 4) +
                owned.SupplyDepots.Count + (reserveForExpansion ? 1 : 0);
            maximum = 8;
        }
        if (owned.Opening && GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks)
            return Math.Max(OpeningCargoTrucks, configuration.MinimumCargoTrucks);
        if (IsMostlyAirborne(owned) && owned.ProductionFacilities.Count >= 3)
        {
            demand += TrucksAgainstAircraft;
            maximum = Math.Max(maximum, 4 + TrucksAgainstAircraft);
        }
        // Helipads and airfields need fuel and ammunition all the time, so each of them gets a truck of its own.
        int airBases = GetBuildingCount(owned, BuildingIds.Helipad) + GetBuildingCount(owned, BuildingIds.Airfield);
        // Aircraft wait for a full fleet of trucks, so the opponent builds it as soon as it has the troops to spare.
        int air = WantsAircraft(owned, configuration) ? TrucksForAircraft : 0;
        return Math.Max(Math.Max(configuration.MinimumCargoTrucks, air), Math.Clamp(demand, 2, maximum) + airBases);
    }
    // Factories without material build nothing at all, so one more truck for waiting ore comes before other units. The first supply
    // truck comes before it, because research and every attack wait for that one, and a second one would only delay the first tank.
    // With the full force, ResolveCargoFleetTarget decides, and waiting ore must not hold up the expansion.
    private static int ResolveEssentialCargoFleetTarget(OwnedState owned, SkirmishOpponentConfiguration configuration)
    {
        bool oreWaits = owned.FullExtractors > 0 && !HasLiveCoreAssaultForce(owned, configuration) &&
            GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks;
        if (owned.Opening && GetUnitCount(owned, UnitIds.SupplyTruck) < configuration.MinimumSupplyTrucks)
            return Math.Max(TrucksBeforeSupplyTruck, configuration.MinimumCargoTrucks);
        return Math.Max(configuration.MinimumCargoTrucks, Math.Clamp(owned.SupplyDepots.Count, oreWaits ? 3 : 2, 4));
    }

    private static bool RequiresCargoReplacementReserve(
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        int cargoTarget = ResolveEssentialCargoFleetTarget(owned, configuration);

        // Queued vehicles cannot haul their own missing production inputs.
        return GetUnitCount(
                   owned,
                   UnitIds.CargoTruck) <
               cargoTarget;
    }

    private bool HasLogisticsReplacementReserve(
        in UnitProductionFacility facility,
        UnitId candidate)
    {
        if (!facility.Supports(
                UnitProductionCapability.Logistics) ||
            UnitRoles.Is(candidate, UnitRole.CargoTruck) ||
            !_units.TryGet(
                candidate,
                out UnitDefinition? candidateDefinition) ||
            !_units.TryGet(
                UnitIds.CargoTruck,
                out UnitDefinition? cargoTruck))
        {
            return true;
        }

        for (int index = 0;
             index < candidateDefinition.Costs.Count;
             index++)
        {
            UnitResourceCost candidateCost =
                candidateDefinition.Costs[index];
            double required =
                candidateCost.Quantity;

            for (int cargoIndex = 0;
                 cargoIndex < cargoTruck.Costs.Count;
                 cargoIndex++)
            {
                UnitResourceCost cargoCost =
                    cargoTruck.Costs[cargoIndex];

                if (cargoCost.ResourceId ==
                    candidateCost.ResourceId)
                {
                    required +=
                        cargoCost.Quantity;
                    break;
                }
            }

            if (_inventories.GetAvailableQuantity(
                    facility.InputInventory,
                    candidateCost.ResourceId) +
                1e-9 <
                required)
            {
                return false;
            }
        }

        for (int cargoIndex = 0;
             cargoIndex < cargoTruck.Costs.Count;
             cargoIndex++)
        {
            UnitResourceCost cargoCost =
                cargoTruck.Costs[cargoIndex];
            bool candidateUsesResource =
                false;

            for (int index = 0;
                 index < candidateDefinition.Costs.Count;
                 index++)
            {
                if (candidateDefinition.Costs[index].ResourceId ==
                    cargoCost.ResourceId)
                {
                    candidateUsesResource =
                        true;
                    break;
                }
            }

            if (!candidateUsesResource &&
                _inventories.GetAvailableQuantity(
                    facility.InputInventory,
                    cargoCost.ResourceId) +
                1e-9 <
                cargoCost.Quantity)
            {
                return false;
            }
        }

        return true;
    }

    private static void SetStockPolicy(
        SimulationContext context,
        PlayerId issuer,
        EntityId entity,
        ResourceId resource,
        double minimum,
        double target,
        double maximum,
        LogisticsStockPriority priority,
        bool enabled = true)
    {
        var command =
            PlayerLogisticsActionCommand.SetStockPolicy(
                issuer,
                entity,
                resource,
                minimum,
                target,
                maximum,
                priority,
                enabled: enabled,
                submittedAtTick: context.Tick);
        command.Execute(context);
    }

    private void EnsureProductionPrograms(
        SimulationContext context,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        for (int index = 0;
             index < owned.ProductionFacilities.Count;
             index++)
        {
            EntityId entity =
                owned.ProductionFacilities[index];

            if (HasProductionRequest(
                    context,
                    entity))
            {
                continue;
            }

            ProductionFacility facility =
                context.Entities.GetComponent<ProductionFacility>(
                    entity);

            if (facility.Supports(
                    ProductionCapability.SteelProcessing))
            {
                QueueDesiredStock(
                    context,
                    owned.Player,
                    entity,
                    RecipeIds.Steel,
                    ResourceIds.Steel,
                    600.0);
            }
            else if (facility.Supports(
                         ProductionCapability.FuelProcessing))
            {
                QueueDesiredStock(
                    context,
                    owned.Player,
                    entity,
                    RecipeIds.Fuel,
                    ResourceIds.Fuel,
                    500.0);
            }
            else if (facility.Supports(
                         ProductionCapability.ElectronicsProcessing))
            {
                QueueDesiredStock(
                    context,
                    owned.Player,
                    entity,
                    RecipeIds.Electronics,
                    ResourceIds.Electronics,
                    400.0);
            }
            else if (facility.Supports(
                         ProductionCapability.AmmunitionProcessing))
            {
                QueueDesiredStock(
                    context,
                    owned.Player,
                    entity,
                    RecipeIds.Ammunition,
                    ResourceIds.Ammunition,
                    900.0);
            }
        }

        EnsureUnitProduction(
            context,
            owned,
            configuration);
    }

    private static bool HasProductionRequest(
        SimulationContext context,
        EntityId facility)
    {
        foreach (EntityId entity in
                 context.Entities.Query<ProductionRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            ProductionRequest request =
                context.Entities.GetComponent<ProductionRequest>(
                    entity);

            if (request.Facility ==
                facility)
            {
                return true;
            }
        }

        return false;
    }

    private static void QueueDesiredStock(
        SimulationContext context,
        PlayerId owner,
        EntityId facility,
        RecipeId recipe,
        ResourceId output,
        double desiredStock)
    {
        var command =
            PlayerProductionActionCommand.Queue(
                owner,
                facility,
                recipe,
                context.Tick,
                ProductionPriority.Normal,
                ProductionRequestMode.DesiredStock,
                output,
                desiredStock);
        command.Execute(context);
    }

    private void EnsureCriticalLogisticsRecovery(
        SimulationContext context,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        for (int index = 0;
             index < owned.UnitProductionFacilities.Count;
             index++)
        {
            EntityId facilityEntity =
                owned.UnitProductionFacilities[index];

            if (!context.Entities.TryGetComponent(
                    facilityEntity,
                    out UnitProductionFacility facility))
            {
                continue;
            }

            EnsureCriticalLogisticsProduction(
                context,
                owned,
                facilityEntity,
                facility,
                configuration);
        }
    }

    private void EnsureUnitProduction(
        SimulationContext context,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        for (int index = 0;
             index < owned.UnitProductionFacilities.Count;
             index++)
        {
            EntityId facilityEntity =
                owned.UnitProductionFacilities[index];
            UnitProductionFacility facility =
                context.Entities.GetComponent<UnitProductionFacility>(
                    facilityEntity);

            if (EnsureCriticalLogisticsProduction(
                    context,
                    owned,
                    facilityEntity,
                    facility,
                    configuration))
            {
                continue;
            }

            if (TryOrderAirDefence(context, owned, facilityEntity, facility, configuration) || TryOrderTankDefence(context, owned, facilityEntity, facility, configuration)) continue;
            if (IsAirBase(facility))
            {
                OrderAircraft(context, owned, facilityEntity, facility, configuration);
                continue;
            }

            if (EnsureCoreForceRecoveryProduction(
                    context,
                    owned,
                    facilityEntity,
                    facility,
                    configuration))
            {
                continue;
            }

            int queued =
                owned.PendingRequestsPerFacility.TryGetValue(
                    facilityEntity,
                    out int pending)
                    ? pending
                    : 0;

            if (queued >=
                configuration.MaximumQueuedUnitsPerFacility)
            {
                continue;
            }

            UnitId candidate =
                SelectUnitProductionGoal(
                    context,
                    owned,
                    facility,
                    configuration, out OpponentUnitReason reason);

            if (!candidate.IsSpecified)
            {
                continue;
            }

            if (RequiresCargoReplacementReserve(
                    owned,
                    configuration) &&
                !HasLogisticsReplacementReserve(
                    facility,
                    candidate))
            {
                continue;
            }

            QueueUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                candidate,
                ProductionPriority.Normal,
                queued);
            RecordChoice(context, facility.Owner, candidate, reason);
        }
    }

    private bool EnsureCriticalLogisticsProduction(
        SimulationContext context,
        OwnedState owned,
        EntityId facilityEntity,
        in UnitProductionFacility facility,
        SkirmishOpponentConfiguration configuration)
    {
        // Only canonical power-connected production facilities may take over
        // the queue for critical fleet recovery. An unregistered/offline
        // synthetic facility cannot restore logistics and must not perturb
        // unrelated production policy decisions.
        if (!context.Entities.HasComponent<PowerNetworkMembership>(
                facilityEntity) ||
            !context.Entities.HasComponent<PowerConsumer>(
                facilityEntity))
        {
            return false;
        }

        UnitId candidate =
            SelectCriticalLogisticsProductionGoal(
                owned,
                facility,
                configuration);

        if (!candidate.IsSpecified)
        {
            return false;
        }

        EntityId activeRequest =
            facility.ActiveRequest;
        bool candidateQueued = false;
        int liveRequests = 0;
        EntityId replaceablePending =
            EntityId.Invalid;
        UnitProductionRequest replaceableRequest =
            default;

        foreach (EntityId requestEntity in
                 context.Entities.Query<UnitProductionRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            UnitProductionRequest request =
                context.Entities.GetComponent<UnitProductionRequest>(
                    requestEntity);

            if (request.Facility !=
                    facilityEntity ||
                context.Entities.HasComponent<
                    UnitProductionCancellationRequest>(
                        requestEntity))
            {
                continue;
            }

            liveRequests++;

            if (request.UnitId ==
                candidate)
            {
                candidateQueued = true;

                if (request.Priority.CompareTo(
                        ProductionPriority.High) > 0)
                {
                    var priorityCommand =
                        PlayerUnitProductionActionCommand.SetPriority(
                            facility.Owner,
                            requestEntity,
                            ProductionPriority.High,
                            context.Tick);
                    priorityCommand.Execute(context);
                }

                continue;
            }

            if (requestEntity ==
                    activeRequest ||
                request.Priority.CompareTo(
                    ProductionPriority.High) <= 0)
            {
                continue;
            }

            if (!replaceablePending.IsValid ||
                request.SubmittedAtTick.CompareTo(
                    replaceableRequest.SubmittedAtTick) > 0 ||
                (request.SubmittedAtTick.CompareTo(
                     replaceableRequest.SubmittedAtTick) == 0 &&
                 requestEntity >
                    replaceablePending))
            {
                replaceablePending =
                    requestEntity;
                replaceableRequest =
                    request;
            }
        }

        UnitProductionRequest active =
            default;
        bool activeBlocksRecovery =
            activeRequest.IsValid &&
            facility.ActiveUnit !=
                candidate &&
            facility.Status ==
                UnitProductionStatus.NoInput &&
            context.Entities.TryGetComponent(
                activeRequest,
                out active) &&
            (active.Priority.CompareTo(ProductionPriority.High) > 0 ||
             (active.Priority == ProductionPriority.High &&
              (UnitRoles.Is(candidate, UnitRole.CargoTruck) ||
               UnitRoles.Is(candidate, UnitRole.SupplyTruck) && UnitRoles.Is(active.UnitId, UnitRole.CargoTruck)))) &&
            !context.Entities.HasComponent<
                UnitProductionCancellationRequest>(
                    activeRequest);

        bool interruptedBreacher = false;
        if (activeBlocksRecovery &&
            CancelUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                activeRequest,
                active))
        {
            liveRequests =
                Math.Max(
                    0,
                    liveRequests - 1);
            interruptedBreacher = UnitRoles.Is(active.UnitId, UnitRole.Breacher);
            if (interruptedBreacher && CancelPendingBattleTank(context, owned, facilityEntity, facility.Owner))
                liveRequests = Math.Max(0, liveRequests - 1);
        }

        if (!candidateQueued &&
            liveRequests >=
                configuration.MaximumQueuedUnitsPerFacility &&
            replaceablePending.IsValid &&
            CancelUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                replaceablePending,
                replaceableRequest))
        {
            liveRequests =
                Math.Max(
                    0,
                    liveRequests - 1);
        }

        bool firstSupplyWithHealthyHauling = UnitRoles.Is(candidate, UnitRole.SupplyTruck) &&
            GetUnitCount(owned, UnitIds.SupplyTruck) < configuration.MinimumSupplyTrucks &&
            GetUnitCount(owned, UnitIds.CargoTruck) >= ResolveEssentialCargoFleetTarget(owned, configuration);
        if (!candidateQueued &&
            liveRequests <
                configuration.MaximumQueuedUnitsPerFacility &&
            (firstSupplyWithHealthyHauling || !RequiresCargoReplacementReserve(owned, configuration) ||
             HasLogisticsReplacementReserve(facility, candidate)))
        {
            QueueUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                candidate,
                ProductionPriority.High,
                liveRequests);
            liveRequests++;
        }

        // The truck goes first, but the material that already lies in the factory is not wasted.
        if (interruptedBreacher && liveRequests < configuration.MaximumQueuedUnitsPerFacility)
            QueueUnitProduction(context, owned, facilityEntity, facility.Owner, active.UnitId, active.Priority, liveRequests);

        // A missing core logistics vehicle owns this facility's next available
        // production slot. Normal combat expansion resumes after the target is
        // restored; no resources are granted or consumed by this decision.
        return true;
    }

    private bool EnsureCoreForceRecoveryProduction(
        SimulationContext context,
        OwnedState owned,
        EntityId facilityEntity,
        in UnitProductionFacility facility,
        SkirmishOpponentConfiguration configuration)
    {
        if (!context.Entities.HasComponent<PowerNetworkMembership>(
                facilityEntity) ||
            !context.Entities.HasComponent<PowerConsumer>(
                facilityEntity) ||
            !facility.Supports(
                UnitProductionCapability.Vehicle))
        {
            return false;
        }

        // Restore live core roles before optional force or fleet growth. A
        // queued but unpaid request cannot make a lost role available.
        UnitId candidate;
        if (GetUnitCount(owned, UnitIds.ScoutVehicle) < 1)
        {
            if (facility.Supports(UnitProductionCapability.Logistics) &&
                GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks &&
                GetUnitCount(owned, UnitIds.CargoTruck) < ResolveCargoFleetTarget(owned, configuration))
                return false;
            // Preserve the first combined mobilization pipeline.
            if (GetPendingUnitCount(owned, UnitIds.ScoutVehicle) >= 1 &&
                GetUnitCount(owned, UnitIds.MainBattleTank) < configuration.MinimumObjectivePressureUnits)
                return false;
            candidate = UnitIds.ScoutVehicle;
        }
        else if (GetUnitCount(owned, UnitIds.MainBattleTank) < configuration.MinimumObjectivePressureUnits)
        {
            if (facility.Supports(UnitProductionCapability.Logistics) &&
                GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks &&
                GetUnitCount(owned, UnitIds.CargoTruck) <
                    ResolveCargoFleetTarget(owned, configuration))
                return false;
            candidate = UnitIds.MainBattleTank;
        }
        else if (GetUnitCount(owned, UnitIds.MobileArtillery) < 1 &&
            TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, facility.Owner,
                TechnologyCapabilityIds.MechanizedSystems))
            candidate = UnitIds.MobileArtillery;
        else return false;

        EntityId activeRequest =
            facility.ActiveRequest;
        bool candidateQueued = false;
        int liveRequests = 0;
        EntityId replaceablePending =
            EntityId.Invalid;
        UnitProductionRequest replaceableRequest =
            default;

        foreach (EntityId requestEntity in
                 context.Entities.Query<UnitProductionRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            UnitProductionRequest request =
                context.Entities.GetComponent<UnitProductionRequest>(
                    requestEntity);

            if (request.Facility !=
                    facilityEntity ||
                context.Entities.HasComponent<
                    UnitProductionCancellationRequest>(
                        requestEntity))
            {
                continue;
            }

            liveRequests++;

            if (request.UnitId ==
                candidate)
            {
                candidateQueued = true;

                if (request.Priority.CompareTo(
                        ProductionPriority.High) > 0)
                {
                    var priorityCommand =
                        PlayerUnitProductionActionCommand.SetPriority(
                            facility.Owner,
                            requestEntity,
                            ProductionPriority.High,
                            context.Tick);
                    priorityCommand.Execute(context);
                }

                continue;
            }

            if (requestEntity ==
                    activeRequest ||
                request.Priority.CompareTo(
                    ProductionPriority.High) <= 0)
            {
                continue;
            }

            if (!replaceablePending.IsValid ||
                request.SubmittedAtTick.CompareTo(
                    replaceableRequest.SubmittedAtTick) > 0 ||
                (request.SubmittedAtTick.CompareTo(
                     replaceableRequest.SubmittedAtTick) == 0 &&
                 requestEntity >
                    replaceablePending))
            {
                replaceablePending =
                    requestEntity;
                replaceableRequest =
                    request;
            }
        }

        UnitProductionRequest active =
            default;
        bool activeBlocksCore =
            activeRequest.IsValid &&
            facility.ActiveUnit !=
                candidate &&
            !ReplacesBattleTank(candidate, facility.ActiveUnit) &&
            facility.Status ==
                UnitProductionStatus.NoInput &&
            context.Entities.TryGetComponent(
                activeRequest,
                out active) &&
            (active.Priority.CompareTo(ProductionPriority.High) > 0 ||
             active.Priority == ProductionPriority.High &&
             (UnitRoles.Is(active.UnitId, UnitRole.Scout) && GetUnitCount(owned, UnitIds.ScoutVehicle) >= 1 ||
              UnitRoles.Is(active.UnitId, UnitRole.BattleTank) &&
                  GetUnitCount(owned, UnitIds.MainBattleTank) >= configuration.MinimumObjectivePressureUnits ||
              UnitRoles.Is(active.UnitId, UnitRole.Artillery) && GetUnitCount(owned, UnitIds.MobileArtillery) >= 1)) &&
            !context.Entities.HasComponent<
                UnitProductionCancellationRequest>(
                    activeRequest);

        if (activeBlocksCore &&
            CancelUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                activeRequest,
                active))
        {
            liveRequests =
                Math.Max(
                    0,
                    liveRequests - 1);
        }

        if (!candidateQueued &&
            liveRequests >=
                configuration.MaximumQueuedUnitsPerFacility &&
            replaceablePending.IsValid &&
            CancelUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                replaceablePending,
                replaceableRequest))
        {
            liveRequests =
                Math.Max(
                    0,
                    liveRequests - 1);
        }

        if (!candidateQueued &&
            liveRequests <
                configuration.MaximumQueuedUnitsPerFacility &&
            (!RequiresCargoReplacementReserve(owned, configuration) ||
             HasLogisticsReplacementReserve(facility, candidate)))
        {
            QueueUnitProduction(
                context,
                owned,
                facilityEntity,
                facility.Owner,
                candidate,
                ProductionPriority.High,
                liveRequests);
        }

        return true;
    }

    private static UnitId SelectCriticalLogisticsProductionGoal(
        OwnedState owned,
        in UnitProductionFacility facility,
        SkirmishOpponentConfiguration configuration)
    {
        if (!facility.Supports(
                UnitProductionCapability.Logistics))
        {
            return UnitId.None;
        }

        int cargoTarget = ResolveEssentialCargoFleetTarget(owned, configuration);
        int cargoCount =
            GetUnitCount(
                owned,
                UnitIds.CargoTruck);
        // Establish missing mobile supply once the live depot-hauling minimum
        // is healthy, before optional processing-industry fleet growth. An
        // expanded depot network still requires its live Cargo replacement first.
        if (cargoCount >= ResolveEssentialCargoFleetTarget(owned, configuration) &&
            GetUnitCount(owned, UnitIds.SupplyTruck) < configuration.MinimumSupplyTrucks)
            return UnitIds.SupplyTruck;

        // A blocked queued replacement cannot make the live fleet healthy.
        if (cargoCount < cargoTarget)
        {
            return UnitIds.CargoTruck;
        }

        int supplyTarget =
            configuration.MinimumSupplyTrucks;
        int supplyCount =
            GetUnitCount(
                owned,
                UnitIds.SupplyTruck);
        owned.PendingUnitCounts.TryGetValue(
            UnitIds.SupplyTruck,
            out int pendingSupply);

        if (supplyCount + pendingSupply <
            supplyTarget)
        {
            return UnitIds.SupplyTruck;
        }

        int matureSupplyTarget =
            configuration.ResolveMatureSupplyTruckTarget(owned.SupplyDepots.Count);
        // Queued attackers cannot yet use a mature support fleet. Grow that
        // fleet after the paid core force exists, while the live minimum above
        // continues to take priority over combat production.
        bool coreAssaultEstablished = HasLiveCoreAssaultForce(owned, configuration);

        if (coreAssaultEstablished &&
            supplyCount + pendingSupply <
                matureSupplyTarget)
        {
            return UnitIds.SupplyTruck;
        }

        return UnitId.None;
    }

    // An assault tank does the work of the battle tank that is missing. Its material takes long to arrive,
    // so giving it up halfway would mean that it is never finished at all.
    private static bool ReplacesBattleTank(UnitId wanted, UnitId active) =>
        UnitRoles.Is(wanted, UnitRole.BattleTank) && UnitRoles.Is(active, UnitRole.BattleTank);

    private static bool CancelPendingBattleTank(SimulationContext context, OwnedState owned, EntityId facility, PlayerId owner)
    {
        foreach (EntityId entity in context.Entities.Query<UnitProductionRequest>(QueryIterationOrder.StableByEntityIndex))
        {
            var request = context.Entities.GetComponent<UnitProductionRequest>(entity);
            if (request.Facility == facility && UnitRoles.Is(request.UnitId, UnitRole.BattleTank) &&
                !context.Entities.HasComponent<UnitProductionCancellationRequest>(entity))
                return CancelUnitProduction(context, owned, facility, owner, entity, request);
        }
        return false;
    }

    private static bool CancelUnitProduction(
        SimulationContext context,
        OwnedState owned,
        EntityId facilityEntity,
        PlayerId owner,
        EntityId requestEntity,
        in UnitProductionRequest request)
    {
        var command =
            PlayerUnitProductionActionCommand.Cancel(
                owner,
                requestEntity,
                context.Tick);
        command.Execute(context);

        if (!command.Accepted)
        {
            return false;
        }

        if (owned.PendingUnitCounts.TryGetValue(
                request.UnitId,
                out int unitCount))
        {
            owned.PendingUnitCounts[
                request.UnitId] =
                Math.Max(
                    0,
                    unitCount - 1);
        }

        if (owned.PendingRequestsPerFacility.TryGetValue(
                facilityEntity,
                out int facilityCount))
        {
            owned.PendingRequestsPerFacility[
                facilityEntity] =
                Math.Max(
                    0,
                    facilityCount - 1);
        }

        return true;
    }

    private static void QueueUnitProduction(
        SimulationContext context,
        OwnedState owned,
        EntityId facilityEntity,
        PlayerId owner,
        UnitId candidate,
        ProductionPriority priority,
        int queued)
    {
        var command =
            PlayerUnitProductionActionCommand.Queue(
                owner,
                facilityEntity,
                candidate,
                context.Tick,
                priority);
        command.Execute(context);

        if (!command.Accepted)
        {
            return;
        }

        owned.PendingUnitCounts.TryGetValue(
            candidate,
            out int candidatePending);
        owned.PendingUnitCounts[candidate] =
            candidatePending + 1;
        owned.PendingRequestsPerFacility[
            facilityEntity] =
            queued + 1;
    }

    private static int ResolveInitialInfantryTarget(SkirmishOpponentConfiguration configuration)
    {
        long required = Math.Max(1L, (long)configuration.MinimumAttackUnits - configuration.MinimumObjectivePressureUnits);
        // A raid must retain every configured home defender while its force is away.
        if (configuration.Raids.Enabled)
            required = Math.Max(required, (long)configuration.Raids.MinimumUnits + configuration.Raids.HomeDefenders);
        return (int)Math.Min(int.MaxValue, required);
    }

    // Tanks need several refills on the way to the enemy. A force waiting in the
    // field for fuel therefore needs more trucks than the depot network alone suggests.
    private static int ResolveSupplyFleetTarget(
        SimulationContext context,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        int target = configuration.ResolveMatureSupplyTruckTarget(owned.SupplyDepots.Count);
        int waiting = 0;

        foreach (EntityId unit in owned.CombatUnits)
        {
            if (context.Entities.TryGetComponent(unit, out UnitCombatReadiness readiness) &&
                readiness.Fuel < configuration.OffensiveFuelThreshold &&
                !context.Entities.HasComponent<ResupplyOrder>(unit))
            {
                waiting++;
            }
        }

        return Math.Max(target, Math.Min(MaximumSupplyFleet, target + waiting / WaitingUnitsPerSupplyTruck));
    }

    private static bool HasLiveCoreGroundForce(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        GetUnitCount(owned, UnitIds.ScoutVehicle) >= 1 &&
        GetUnitCount(owned, UnitIds.MainBattleTank) >= configuration.MinimumObjectivePressureUnits;

    private static bool HasLiveCoreAssaultForce(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        HasLiveCoreGroundForce(owned, configuration) && GetUnitCount(owned, UnitIds.MobileArtillery) >= 1;

    private UnitId SelectUnitProductionGoal(
        SimulationContext context,
        OwnedState owned,
        in UnitProductionFacility facility,
        SkirmishOpponentConfiguration configuration, out OpponentUnitReason reason)
    {
        reason = OpponentUnitReason.None;
        if (facility.Supports(
                UnitProductionCapability.Vehicle))
        {
            // Existing industry needs hauling before its first scout and
            // expensive tank, while the live mobile-supply minimum remains ahead.
            if (facility.Supports(UnitProductionCapability.Logistics) &&
                GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks &&
                GetUnitCount(owned, UnitIds.CargoTruck) + GetPendingUnitCount(owned, UnitIds.CargoTruck) <
                    ResolveCargoFleetTarget(owned, configuration))
                return UnitIds.CargoTruck;

            if (GetUnitCount(
                    owned,
                    UnitIds.ScoutVehicle) +
                GetPendingUnitCount(
                    owned,
                    UnitIds.ScoutVehicle) <
                1)
            {
                return UnitIds.ScoutVehicle;
            }

            if (GetUnitCount(
                    owned,
                    UnitIds.MainBattleTank) +
                GetPendingUnitCount(
                    owned,
                    UnitIds.MainBattleTank) <
                configuration.MinimumObjectivePressureUnits)
            {
                return UnitIds.MainBattleTank;
            }

            if (TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, facility.Owner, TechnologyCapabilityIds.MechanizedSystems) && GetUnitCount(
                    owned,
                    UnitIds.MobileArtillery) +
                GetPendingUnitCount(
                    owned,
                    UnitIds.MobileArtillery) <
                1)
            {
                return UnitIds.MobileArtillery;
            }

            if (facility.Supports(
                    UnitProductionCapability.Logistics))
            {
                int matureSupplyTarget =
                    ResolveSupplyFleetTarget(context, owned, configuration);
                int matureSupplyCount =
                    GetUnitCount(
                        owned,
                        UnitIds.SupplyTruck) +
                    GetPendingUnitCount(
                        owned,
                        UnitIds.SupplyTruck);

                if (HasLiveCoreAssaultForce(owned, configuration) &&
                    matureSupplyCount < matureSupplyTarget)
                {
                    return UnitIds.SupplyTruck;
                }
            }
        }

        if (SelectSpecialUnit(context, owned, facility, configuration, out reason) is { IsSpecified: true } special) return special;

        UnitId carrier = configuration.Tools.HasFlag(OpponentTools.SpecialUnits) ? SelectCarrier(context, owned, facility) : UnitIds.InfantryFightingVehicle;
        UnitId[] priority =
        [
            UnitIds.RifleSquad,
            UnitIds.CargoTruck,
            UnitIds.SupplyTruck,
            UnitIds.ScoutVehicle,
            UnitIds.MainBattleTank,
            UnitIds.MobileArtillery,
            carrier,
            UnitIds.AntiTankTeam,
            UnitIds.MachineGunTeam,
            UnitIds.MortarTeam,
            UnitIds.FieldMedic,
            UnitIds.CombatEngineer
        ];

        var targets =
            new Dictionary<UnitId, int>
            {
                [UnitIds.RifleSquad] = HasLiveCoreAssaultForce(owned, configuration)
                    ? Math.Max(6, ResolveOffensiveInfantryTarget(owned, configuration)) + configuration.Commander.ExtraInfantry
                    : ResolveOffensiveInfantryTarget(owned, configuration),
                [UnitIds.MachineGunTeam] = Grown(OpponentTools.SupportTeams, MachineGunTarget(owned.KnownEnemies) + configuration.Commander.ExtraSupportTeams),
                [UnitIds.AntiTankTeam] = Grown(OpponentTools.SupportTeams, AntiTankTarget(owned.KnownEnemies)),
                [UnitIds.MortarTeam] = Grown(OpponentTools.Mortars, MortarTarget(owned.KnownEnemies)),
                [UnitIds.FieldMedic] = Grown(OpponentTools.Care, 1),
                [carrier] = Grown(OpponentTools.Transports, TroopCarriers),
                [UnitIds.CombatEngineer] = 1,
                [UnitIds.ScoutVehicle] = HasLiveCoreAssaultForce(owned, configuration) ? 2 : 1,
                [UnitIds.CargoTruck] = HasLiveCoreAssaultForce(owned, configuration)
                    ? ResolveCargoFleetTarget(owned, configuration, reserveForExpansion: true)
                    // The industrial hauling needed to fund Mechanized Systems
                    // cannot depend on already owning its paid artillery unit.
                    : HasLiveCoreGroundForce(owned, configuration) &&
                      GetUnitCount(owned, UnitIds.SupplyTruck) >= configuration.MinimumSupplyTrucks
                        ? ResolveCargoFleetTarget(owned, configuration)
                        : ResolveEssentialCargoFleetTarget(owned, configuration),
                [UnitIds.SupplyTruck] = HasLiveCoreAssaultForce(owned, configuration)
                    ? ResolveSupplyFleetTarget(context, owned, configuration)
                    : configuration.MinimumSupplyTrucks,
                [UnitIds.MainBattleTank] = HasLiveCoreAssaultForce(owned, configuration)
                    ? Math.Max(4, configuration.MinimumObjectivePressureUnits) + configuration.Commander.ExtraTanks
                    : configuration.MinimumObjectivePressureUnits,
                [UnitIds.MobileArtillery] = HasLiveCoreAssaultForce(owned, configuration) ? 2 + configuration.Commander.ExtraArtillery : 1
            };

        for (int index = 0;
             index < priority.Length;
             index++)
        {
            UnitId unitId =
                priority[index];
            // Nobody carries squads until a factory can build such a vehicle.
            if (!unitId.IsSpecified || unitId == carrier && configuration.Tools.HasFlag(OpponentTools.SpecialUnits) &&
                CountOf(owned, IsAssaultCarrier) >= targets[unitId]) continue;
            UnitDefinition definition =
                _units[unitId];

            if (UnitRoles.Is(unitId, UnitRole.Engineer) && !HasLiveCoreAssaultForce(owned, configuration))
                continue;

            if (!TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, facility.Owner, definition.RequiredTechnologyCapability) || !facility.Supports(
                    definition.RequiredProductionCapability))
            {
                continue;
            }

            int current =
                GetUnitCount(
                    owned,
                    unitId);
            int pending =
                owned.PendingUnitCounts.TryGetValue(
                    unitId,
                    out int value)
                    ? value
                    : 0;

            if (current + pending <
                targets[unitId])
            {
                return unitId;
            }
        }

        return UnitId.None;

        // Specialists come once the force that they support exists.
        int Grown(OpponentTools tool, int count) =>
            configuration.Tools.HasFlag(tool) && HasLiveCoreAssaultForce(owned, configuration) && HasFullBattery(owned) ? count : 0;
    }

    private bool TryIssueBuilding(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        BuildingId buildingId,
        Vector3? requestedPosition,
        bool rawMaterialFirst = false)
    {
        int powerPlants = GetBuildingCount(owned, BuildingIds.PowerPlant);
        if (buildingId != BuildingIds.PowerPlant && !rawMaterialFirst && powerPlants < MaximumRecoveryPowerPlants &&
            (powerPlants == 0 || RequiresPowerConstruction(owned)))
        {
            // Preserve partial deliveries for the required power plant while
            // tactical recovery and field support continue independently.
            return false;
        }
        if (owned.ConstructionSites.Count > 0 ||
            HasPendingBuildRequest(
                context,
                controller.Player,
                fieldDefences: false))
        {
            return false;
        }

        BuildingDefinition definition =
            _buildings[buildingId];

        if (!TrySelectConstructionSource(
                context,
                controller,
                owned,
                definition,
                out EntityId source))
        {
            return false;
        }

        if (!TryFindPlacement(
                context,
                controller,
                buildingId,
                requestedPosition,
                out Vector3 position, out BuildingOrientation orientation))
        {
            return false;
        }

        var command =
            new BuildCommand(
                controller.Player,
                buildingId,
                position,
                orientation,
                source,
                context.Tick);
        command.Execute(context);

        return command.RequestEntity.IsValid;
    }

    private Vector3 ResolveExtractorServiceSite(in BattlefieldResourceDepositDefinition deposit)
    {
        float depth = _buildings[BuildingIds.Extractor].Footprint.Depth;
        return deposit.Center + new Vector3(0, 0, deposit.HalfExtents.Z - depth * 0.5f);
    }
    private const double ExhaustedDepositFraction = 0.25;
    private const double OutpostStoreLevel = 500;

    private bool TryIssueExtractor(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        ResourceId resource)
    {
        foreach (BattlefieldResourceDepositDefinition deposit in FindWorkableDeposits(context, controller, owned, resource))
        {
            if (TryIssueBuilding(context, controller, owned, BuildingIds.Extractor, ResolveExtractorServiceSite(deposit),
                    PowerPlantWaitsFor(context, controller, owned, resource)))
                return true;
            // What stands in the way at home goes away again. Further out the next deposit may be free.
            if (!deposit.Contested) return false;
        }

        return false;
    }

    /// <summary>Whether nothing delivers the resource for much longer although a deposit is left that the player could work.</summary>
    private bool NeedsExtractor(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        in SkirmishEconomyAssessment economy, ResourceId resource)
    {
        if (HasOperationalExtractor(context, owned, resource) || HasPendingExtractor(context, owned, resource)) return false;
        var deposits = FindWorkableDeposits(context, controller, owned, resource);
        // An outpost costs steel and ties up trucks on a long way. It can wait while the store is still full.
        return deposits.Count > 0 && (!deposits[0].Contested || StoredQuantity(economy, resource) < OutpostStoreLevel);
    }

    private static double StoredQuantity(in SkirmishEconomyAssessment economy, ResourceId resource) =>
        resource == ResourceIds.FerrousOre ? economy.FerrousOre : resource == ResourceIds.Volatiles ? economy.Volatiles : economy.Silicates;

    private static bool IsExhausted(SimulationContext context, in BattlefieldResourceDepositDefinition definition)
    {
        foreach (EntityId entity in context.Entities.Query<ResourceDeposit>(QueryIterationOrder.StableByEntityIndex))
        {
            ResourceDeposit deposit = context.Entities.GetComponent<ResourceDeposit>(entity);
            if (deposit.IsDepleted && Contains(deposit.Bounds, definition.Center)) return true;
        }

        return false;
    }

    private static bool Contains(in AxisAlignedBounds area, Vector3 position) =>
        position.X >= area.Minimum.X && position.X <= area.Maximum.X && position.Z >= area.Minimum.Z && position.Z <= area.Maximum.Z;

    /// <summary>The deposit at home, then the contested ones by distance, without those the player has exhausted or already works.</summary>
    private List<BattlefieldResourceDepositDefinition> FindWorkableDeposits(
        SimulationContext context, SkirmishOpponentController controller, OwnedState owned, ResourceId resource)
    {
        var deposits = new List<BattlefieldResourceDepositDefinition>();
        BattlefieldResourceDepositDefinition? home = null;
        float homeDistance = float.PositiveInfinity;
        foreach (BattlefieldResourceDepositDefinition candidate in _battlefield.Resources)
        {
            if (candidate.ResourceId != resource) continue;
            if (candidate.Contested)
            {
                deposits.Add(candidate);
                continue;
            }

            float distance = HorizontalDistanceSquared(controller.HomePosition, candidate.Center);
            if (distance >= homeDistance) continue;
            home = candidate;
            homeDistance = distance;
        }

        deposits = deposits.OrderBy(candidate => HorizontalDistanceSquared(controller.HomePosition, candidate.Center)).ToList();
        if (home is { } own && !IsExhausted(context, own)) deposits.Insert(0, own);
        foreach (EntityId building in owned.Buildings)
            if (context.Entities.TryGetComponent(building, out ResourceExtractor extractor) && extractor.ResourceId == resource &&
                context.Entities.TryGetComponent(extractor.Deposit, out ResourceDeposit worked))
                deposits.RemoveAll(candidate => Contains(worked.Bounds, candidate.Center));
        return deposits;
    }

    private bool TryIssueNearestContestedExtractor(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        Vector3 origin)
    {
        BattlefieldResourceDepositDefinition? deposit =
            _battlefield.Resources
                .Where(
                    static candidate =>
                        candidate.Contested)
                .OrderBy(
                    candidate =>
                        HorizontalDistanceSquared(
                            origin,
                            candidate.Center))
                .Cast<BattlefieldResourceDepositDefinition?>()
                .FirstOrDefault();

        return deposit.HasValue &&
               TryIssueBuilding(
                   context,
                   controller,
                   owned,
                   BuildingIds.Extractor,
                   ResolveExtractorServiceSite(deposit.Value));
    }

    private bool TrySelectConstructionSource(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        BuildingDefinition definition,
        out EntityId source)
    {
        source = EntityId.Invalid;

        var candidates =
            new List<(EntityId Entity, double Stock)>();

        for (int index = 0;
             index < owned.Buildings.Count;
             index++)
        {
            EntityId entity =
                owned.Buildings[index];

            if (!context.Entities.TryGetComponent(
                    entity,
                    out InventoryStorage storage) ||
                !_inventories.Contains(
                    storage.InventoryId) ||
                !SkirmishConstructionFunding.CanPay(context.Entities, _inventories, _units, entity,
                    storage.InventoryId,
                    definition))
            {
                continue;
            }

            candidates.Add(
                (
                    entity,
                    _inventories.GetTotalQuantity(
                        storage.InventoryId)));
        }

        if (context.Entities.IsAlive(
                controller.PreferredConstructionSource) &&
            context.Entities.TryGetComponent(
                controller.PreferredConstructionSource,
                out InventoryStorage preferredStorage) &&
            _inventories.Contains(
                preferredStorage.InventoryId) &&
            SkirmishConstructionFunding.CanPay(context.Entities, _inventories, _units, controller.PreferredConstructionSource,
                preferredStorage.InventoryId,
                definition))
        {
            source =
                controller.PreferredConstructionSource;
            return true;
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        source =
            candidates
                .OrderByDescending(
                    static candidate =>
                        candidate.Stock)
                .ThenBy(
                    static candidate =>
                        candidate.Entity)
                .First()
                .Entity;
        return true;
    }

    private bool TryFindPlacement(
        SimulationContext context,
        SkirmishOpponentController controller,
        BuildingId buildingId,
        Vector3? requestedPosition,
        out Vector3 placement, out BuildingOrientation orientation)
    {
        if (buildingId == BuildingIds.Airfield) return TryPlaceAirfield(context, controller.Player, out placement, out orientation);
        orientation = BuildingOrientation.North;
        BuildingPlacementResult? obstructing = null;
        if (requestedPosition.HasValue)
        {
            BuildingPlacementResult direct =
                EvaluateLoadingPlacement(context, controller, buildingId, requestedPosition.Value, out bool directObstructs);

            // An extractor has to stand on its deposit.
            if (directObstructs && buildingId != BuildingIds.Extractor) obstructing = direct;
            else if (direct.IsValid)
            {
                placement =
                    direct.GroundPosition;
                orientation = direct.Orientation;
                return true;
            }

            if (buildingId ==
                BuildingIds.Extractor)
            {
                placement = default;
                return false;
            }

            Vector2[] localOffsets =
            [
                new(60.0f, 0.0f),
                new(-60.0f, 0.0f),
                new(0.0f, 60.0f),
                new(0.0f, -60.0f),
                new(90.0f, 90.0f),
                new(90.0f, -90.0f),
                new(-90.0f, 90.0f),
                new(-90.0f, -90.0f),
                new(140.0f, 0.0f),
                new(-140.0f, 0.0f),
                new(0.0f, 140.0f),
                new(0.0f, -140.0f)
            ];

            for (int index = 0;
                 index < localOffsets.Length;
                 index++)
            {
                Vector2 offset =
                    localOffsets[index];
                Vector3 candidate =
                    requestedPosition.Value +
                    new Vector3(
                        offset.X,
                        0.0f,
                        offset.Y);

                BuildingPlacementResult nearby =
                    EvaluateLoadingPlacement(context, controller, buildingId, candidate, out bool nearbyObstructs);

                if (nearbyObstructs) obstructing ??= nearby;
                else if (nearby.IsValid)
                {
                    placement =
                        nearby.GroundPosition;
                    orientation = nearby.Orientation;
                    return true;
                }
            }
        }

        float direction =
            controller.HomePosition.X <
            _battlefield.Metadata.WidthMeters *
            0.5f
                ? 1.0f
                : -1.0f;
        Vector2[] offsets =
        [
            new(70.0f, -90.0f),
            new(70.0f, 90.0f),
            new(130.0f, -140.0f),
            new(130.0f, 140.0f),
            new(190.0f, -80.0f),
            new(190.0f, 80.0f),
            new(240.0f, -150.0f),
            new(240.0f, 150.0f),
            new(290.0f, -40.0f),
            new(290.0f, 40.0f),
            new(-70.0f, -90.0f),
            new(-70.0f, 90.0f),
            new(-130.0f, -150.0f),
            new(-130.0f, 150.0f),
            new(-180.0f, -60.0f),
            new(-180.0f, 60.0f),
            new(110.0f, -210.0f),
            new(110.0f, 210.0f),
            new(210.0f, -210.0f),
            new(210.0f, 210.0f),
            new(-110.0f, -210.0f),
            new(-110.0f, 210.0f),
            new(-190.0f, -210.0f),
            new(-190.0f, 210.0f),
            new(300.0f, -300.0f),
            new(300.0f, 300.0f),
            new(-300.0f, -300.0f),
            new(-300.0f, 300.0f),
            new(330.0f, -120.0f),
            new(330.0f, 120.0f),
            new(-330.0f, -120.0f),
            new(-330.0f, 120.0f),
            new(380.0f, -220.0f),
            new(380.0f, 220.0f),
            new(-380.0f, -220.0f),
            new(-380.0f, 220.0f),
            new(440.0f, -60.0f),
            new(440.0f, 60.0f),
            new(-440.0f, -60.0f),
            new(-440.0f, 60.0f)
        ];

        bool loadingBuilding = _buildings[buildingId].LoadingDock.HasValue;
        if (loadingBuilding)
        {
            Vector2[] nearbyAccess =
            [
                new(0, 96), new(96, 0), new(-96, 0), new(0, -96),
                new(96, 96), new(-96, 96), new(96, -96), new(-96, -96),
                new(0, 192), new(192, 0), new(-192, 0), new(0, -192),
                new(96, 192), new(-96, 192), new(192, 96), new(-192, 96),
                new(96, -192), new(-96, -192), new(192, -96), new(-192, -96)
            ];
            offsets = nearbyAccess.Concat(offsets).ToArray();
        }

        for (int index = 0;
             index < offsets.Length;
             index++)
        {
            Vector2 offset =
                offsets[
                    loadingBuilding ? index : (index +
                     (int)buildingId.Value) %
                    offsets.Length];

            Vector3 candidate =
                controller.HomePosition +
                new Vector3(
                    offset.X * direction,
                    0.0f,
                    offset.Y);

            BuildingPlacementResult result =
                EvaluateLoadingPlacement(context, controller, buildingId, candidate, out bool obstructs);

            if (obstructs)
            {
                obstructing ??= result;
                continue;
            }

            if (result.IsValid)
            {
                placement =
                    result.GroundPosition;
                orientation = result.Orientation;
                return true;
            }
        }

        // A building at a bad place is still better than none.
        placement = obstructing?.GroundPosition ?? default;
        orientation = obstructing?.Orientation ?? orientation;
        return obstructing is not null;
    }

    /// <summary>Whether the building takes the place of an extractor, or trucks would get stuck because it stands in front of one of the player's own docks or its own dock has no room.</summary>
    private bool TakesNeededRoom(SimulationContext context, PlayerId owner, BuildingId buildingId, in BuildingPlacementResult place)
    {
        var entities = context.Entities;
        var definition = _buildings[buildingId];
        bool turned = place.Orientation is BuildingOrientation.East or BuildingOrientation.West;
        var half = new Vector3(turned ? definition.Footprint.Depth : definition.Footprint.Width, 0,
            turned ? definition.Footprint.Width : definition.Footprint.Depth) * .5f;
        var body = new AxisAlignedBounds(place.GroundPosition - half, place.GroundPosition + half);
        if (buildingId != BuildingIds.Extractor)
        {
            var mine = _buildings[BuildingIds.Extractor];
            var room = new Vector3(mine.Footprint.Width, 0, mine.Footprint.Depth) * .5f;
            foreach (var deposit in _battlefield.Resources)
            {
                Vector3 site = ResolveExtractorServiceSite(deposit);
                if (Overlap(body, new(site - room, site + room)) ||
                    mine.LoadingDock is { } ramp && Overlap(body, DockRoom(ramp, site, Quaternion.Identity))) return true;
            }
        }
        AxisAlignedBounds? ownDock = definition.LoadingDock is { } dock
            ? DockRoom(dock, place.GroundPosition, BuildingFootprint.GetRotation(place.Orientation)) : null;
        foreach (EntityId building in entities.Query<WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.HasComponent<CompletedBuilding>(building) && !entities.HasComponent<ConstructionSite>(building)) continue;
            var other = entities.GetComponent<WorldTransform>(building);
            if (ownDock is { } bay && Overlap(bay, BuildingBounds(other))) return true;
            if (entities.TryGetComponent(building, out BuildingLoadingDock theirs) &&
                entities.TryGetComponent(building, out CompletedBuilding completed) && completed.Owner == owner &&
                Overlap(DockRoom(theirs, other.Position, other.Rotation), body)) return true;
        }
        if (ownDock is { } lane)
            foreach (var obstacle in _battlefield.StandingObstacles)
                if (Overlap(lane, obstacle)) return true;
        return CutsOffQueue(context, owner, body);
    }

    /// <summary>Whether the building would block the navigation cell in which trucks queue for one of the player's own docks.</summary>
    private bool CutsOffQueue(SimulationContext context, PlayerId owner, in AxisAlignedBounds body)
    {
        if (_navigation is null) return false;
        var grid = _navigation.World.Grid;
        var clearance = new Vector3(grid.Settings.StaticObstacleClearanceMeters, 0, grid.Settings.StaticObstacleClearanceMeters);
        var blocked = new AxisAlignedBounds(body.Minimum - clearance, body.Maximum + clearance);
        foreach (EntityId building in context.Entities.Query<VehicleQueueLane, CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
            if (context.Entities.GetComponent<CompletedBuilding>(building).Owner == owner &&
                grid.TryWorldToCell(context.Entities.GetComponent<VehicleQueueLane>(building).Front, out var cell) &&
                Overlap(blocked, grid.GetCellBounds(cell))) return true;
        return false;
    }

    /// <summary>The lane beside a loading dock, with room at both ends for a waiting truck and for turning away.</summary>
    private static AxisAlignedBounds DockRoom(in BuildingLoadingDock dock, Vector3 position, Quaternion rotation)
    {
        const float turningRoom = 20, halfWidth = 5;
        Vector3 forward = Vector3.Transform(dock.Forward, rotation);
        Vector3 service = position + Vector3.Transform(dock.ServicePosition, rotation);
        var half = Vector3.Abs(forward) * (dock.ApproachLength + turningRoom) +
            new Vector3(MathF.Abs(forward.Z), 0, MathF.Abs(forward.X)) * halfWidth;
        return new(service - half, service + half);
    }

    private static AxisAlignedBounds BuildingBounds(in WorldTransform building)
    {
        Vector3 right = Vector3.Abs(Vector3.Transform(Vector3.UnitX, building.Rotation)) * building.Scale.X * .5f;
        Vector3 forward = Vector3.Abs(Vector3.Transform(Vector3.UnitZ, building.Rotation)) * building.Scale.Z * .5f;
        return new(building.Position - right - forward, building.Position + right + forward);
    }

    private static bool Overlap(in AxisAlignedBounds first, in AxisAlignedBounds second) =>
        first.Minimum.X < second.Maximum.X && first.Maximum.X > second.Minimum.X &&
        first.Minimum.Z < second.Maximum.Z && first.Maximum.Z > second.Minimum.Z;

    private BuildingPlacementResult EvaluateLoadingPlacement(SimulationContext context,
        SkirmishOpponentController controller, BuildingId buildingId, Vector3 position, out bool obstructs)
    {
        var definition = _buildings[buildingId];
        bool turns = buildingId != BuildingIds.Extractor && definition.LoadingDock.HasValue;
        BuildingOrientation preferred = turns
            ? definition.LoadingDock!.Value.OrientationToward(controller.HomePosition - position) : BuildingOrientation.North;
        BuildingPlacementResult? valid = null, first = null;
        for (int index = 0; index < (turns ? 4 : 1); index++)
        {
            var candidate = _placement.Evaluate(context.Entities, controller.Player, buildingId, position,
                (BuildingOrientation)(((int)preferred + index) % 4));
            first ??= candidate;
            if (!candidate.IsValid) continue;
            obstructs = TakesNeededRoom(context, controller.Player, buildingId, candidate);
            if (!obstructs) return candidate;
            valid ??= candidate;
        }
        obstructs = valid is not null;
        return valid ?? first!.Value;
    }

    private bool HasPendingBuildRequest(
        SimulationContext context,
        PlayerId owner,
        bool fieldDefences)
    {
        foreach (EntityId entity in
                 context.Entities.Query<BuildingBuildRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            BuildingBuildRequest request =
                context.Entities.GetComponent<BuildingBuildRequest>(
                    entity);

            // Field defences are built by troops and must not hold up the base.
            if (request.Issuer ==
                owner &&
                (fieldDefences || _buildings[request.BuildingId].Fortification == FortificationKind.None))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPendingBuilding(
        OwnedState owned,
        BuildingId building) =>
        owned.PendingBuildings.Contains(
            building);

    private static bool HasOperationalExtractor(
        SimulationContext context,
        OwnedState owned,
        ResourceId resource)
    {
        for (int index = 0;
             index < owned.Buildings.Count;
             index++)
        {
            EntityId entity =
                owned.Buildings[index];

            if (context.Entities.TryGetComponent(
                    entity,
                    out ResourceExtractor extractor) &&
                extractor.ResourceId ==
                resource &&
                extractor.Enabled &&
                // The next deposit is further away, so its extractor has to stand before this one runs dry.
                (!context.Entities.TryGetComponent(extractor.Deposit, out ResourceDeposit deposit) ||
                 deposit.RemainingFraction > ExhaustedDepositFraction))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPendingExtractor(
        SimulationContext context,
        OwnedState owned,
        ResourceId resource)
    {
        for (int index = 0;
             index < owned.ConstructionSites.Count;
             index++)
        {
            ConstructionSite site =
                context.Entities.GetComponent<ConstructionSite>(
                    owned.ConstructionSites[index]);

            if (site.BuildingId ==
                    BuildingIds.Extractor &&
                site.ExtractedResourceId ==
                    resource)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBootstrapComplete(
        OwnedState owned)
    {
        BuildingId[] required =
        [
            BuildingIds.PowerPlant,
            BuildingIds.StorageDepot,
            BuildingIds.Smelter,
            BuildingIds.Refinery,
            BuildingIds.ElectronicsPlant,
            BuildingIds.LogisticsHub,
            BuildingIds.Barracks,
            BuildingIds.VehicleFactory,
            BuildingIds.AmmunitionPlant,
            BuildingIds.SupplyDepot
        ];

        for (int index = 0;
             index < required.Length;
             index++)
        {
            if (GetBuildingCount(
                    owned,
                    required[index]) == 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The hub of the base and two more. On a small place all of them can stand close to the base.</summary>
    private const int MaximumLogisticsHubs = 3;

    private static bool HasEveryHub(SimulationContext context, SkirmishOpponentController controller, OwnedState owned) =>
        GetBuildingCount(owned, BuildingIds.LogisticsHub) >= MaximumLogisticsHubs ||
        CountRemoteBuildings(context, owned, BuildingIds.LogisticsHub, controller.HomePosition, 500) >= MaximumLogisticsHubs - 1;

    /// <summary>Where the next forward depot belongs. Among houses it can end up further away from its hub than intended,
    /// so a side never builds more depots than hubs.</summary>
    private static Vector3? FindHubWithoutDepot(SimulationContext context, SkirmishOpponentController controller, OwnedState owned) =>
        owned.SupplyDepots.Count >= GetBuildingCount(owned, BuildingIds.LogisticsHub) ? null :
            SelectUnsupportedRemoteHub(context, owned, controller.HomePosition, minimumDistanceMeters: 500, supportRadiusMeters: 260);

    private static int CountRemoteBuildings(
        SimulationContext context,
        OwnedState owned,
        BuildingId building,
        Vector3 home,
        float minimumDistanceMeters)
    {
        float minimumSquared =
            minimumDistanceMeters *
            minimumDistanceMeters;
        int count = 0;

        for (int index = 0;
             index < owned.Buildings.Count;
             index++)
        {
            EntityId entity =
                owned.Buildings[index];

            if (!context.Entities.TryGetComponent(
                    entity,
                    out CompletedBuilding completed) ||
                completed.BuildingId !=
                building ||
                !context.Entities.TryGetComponent(
                    entity,
                    out WorldTransform transform) ||
                HorizontalDistanceSquared(
                    home,
                    transform.Position) <
                minimumSquared)
            {
                continue;
            }

            count++;
        }

        return count;
    }

    private static Vector3? SelectUnsupportedRemoteHub(
        SimulationContext context,
        OwnedState owned,
        Vector3 home,
        float minimumDistanceMeters,
        float supportRadiusMeters)
    {
        float minimumSquared =
            minimumDistanceMeters *
            minimumDistanceMeters;
        float supportSquared =
            supportRadiusMeters *
            supportRadiusMeters;

        return owned.Buildings
            .Where(
                entity =>
                    context.Entities.TryGetComponent(
                        entity,
                        out CompletedBuilding completed) &&
                    completed.BuildingId ==
                        BuildingIds.LogisticsHub &&
                    context.Entities.TryGetComponent(
                        entity,
                        out WorldTransform transform) &&
                    HorizontalDistanceSquared(
                        home,
                        transform.Position) >=
                        minimumSquared &&
                    !owned.SupplyDepots.Any(
                        depot =>
                            HorizontalDistanceSquared(
                                transform.Position,
                                depot.Position) <=
                            supportSquared))
            .Select(
                entity =>
                    context.Entities.GetComponent<WorldTransform>(
                        entity).Position)
            .OrderBy(
                position =>
                    HorizontalDistanceSquared(
                        home,
                        position))
            .Cast<Vector3?>()
            .FirstOrDefault();
    }

    private BattlefieldSiteDefinition? SelectExpansionSite(
        SkirmishOpponentController controller,
        int cursor)
    {
        BattlefieldSiteDefinition[] candidates =
            _battlefield.Sites
                .Where(
                    site =>
                        site.Kind ==
                            BattlefieldSiteKind.Expansion &&
                        IsOnHomeSideOrCentral(
                            controller,
                            site.Position))
                .OrderBy(
                    site =>
                        HorizontalDistanceSquared(
                            controller.HomePosition,
                            site.Position))
                .ToArray();

        if (candidates.Length == 0)
        {
            candidates =
                _battlefield.Sites
                    .Where(
                        static site =>
                            site.Kind ==
                            BattlefieldSiteKind.Expansion)
                    .OrderBy(
                        site =>
                            HorizontalDistanceSquared(
                                controller.HomePosition,
                                site.Position))
                    .ToArray();
        }

        if (candidates.Length == 0)
        {
            return null;
        }

        return candidates[
            Math.Abs(cursor) %
            candidates.Length];
    }

    private BattlefieldSiteDefinition[] GetOpponentFacingSites(
        SkirmishOpponentController controller)
    {
        float center =
            _battlefield.Metadata.WidthMeters *
            0.5f;
        bool homeWest =
            controller.HomePosition.X <
            center;

        return _battlefield.Sites
            .Where(
                site =>
                    (site.Kind is
                        BattlefieldSiteKind.ForwardOperatingBase or
                        BattlefieldSiteKind.Expansion or
                        BattlefieldSiteKind.MiningOutpost) &&
                    (homeWest
                        ? site.Position.X >= center
                        : site.Position.X <= center))
            .OrderBy(
                site =>
                    HorizontalDistanceSquared(
                        controller.HomePosition,
                        site.Position))
            .ThenBy(
                site =>
                    homeWest
                        ? site.Position.X
                        : -site.Position.X)
            .ThenBy(
                static site =>
                    site.Key,
                StringComparer.Ordinal)
            .ToArray();
    }

    private bool IsOnHomeSideOrCentral(
        SkirmishOpponentController controller,
        Vector3 position)
    {
        float center =
            _battlefield.Metadata.WidthMeters *
            0.5f;

        return controller.HomePosition.X <
               center
            ? position.X <= center
            : position.X >= center;
    }

    private static bool HasVanguardReachedWaypoint(
        SimulationContext context, OwnedState owned, Vector3 waypoint)
    {
        const float reachedRadiusMeters = 180.0f;
        foreach (EntityId unit in owned.CombatUnits)
        {
            if (owned.UnitByEntity.TryGetValue(unit, out UnitId id) && UnitRoles.Is(id, UnitRole.BattleTank) &&
                context.Entities.TryGetComponent(unit, out WorldTransform transform) &&
                HorizontalDistanceSquared(transform.Position, waypoint) <= reachedRadiusMeters * reachedRadiusMeters &&
                context.Entities.TryGetComponent(unit, out CombatOrderState order) &&
                order.Kind is CombatOrderKind.Attack or CombatOrderKind.AttackMove)
                return true;
        }
        return false;
    }

    private static bool HasAttackForceReachedWaypoint(
        SimulationContext context,
        EntityId[] attackers,
        Vector3 waypoint)
    {
        const float reachedRadiusMeters = 180.0f;

        Vector3 centroid =
            ResolveAttackForceCentroid(
                context,
                attackers);

        return HorizontalDistanceSquared(
                   centroid,
                   waypoint) <=
               reachedRadiusMeters *
               reachedRadiusMeters;
    }

    private Vector3 SelectOffensiveWaypoint(
        SkirmishOpponentController controller,
        double aggression)
    {
        if (aggression >= 0.70)
        {
            return SelectDeepOffensiveWaypoint(
                controller);
        }

        BattlefieldSiteDefinition[] sites =
            GetOpponentFacingSites(
                controller);

        if (sites.Length > 0)
        {
            int index =
                sites.Length == 1
                    ? 0
                    : Math.Min(
                        1,
                        sites.Length - 1);

            return sites[index].Position;
        }

        return new Vector3(
            _battlefield.Metadata.WidthMeters * 0.5f,
            controller.HomePosition.Y,
            _battlefield.Metadata.HeightMeters * 0.5f);
    }

    private Vector3 SelectDeepOffensiveWaypoint(
        SkirmishOpponentController controller)
    {
        BattlefieldStartPosition? opposingStart =
            _battlefield.Starts
                .Where(
                    start =>
                        start.Player !=
                        controller.Player)
                .OrderBy(
                    start =>
                        HorizontalDistanceSquared(
                            controller.HomePosition,
                            start.Position))
                .ThenBy(
                    static start =>
                        start.Player.Value)
                .Cast<BattlefieldStartPosition?>()
                .FirstOrDefault();

        if (opposingStart.HasValue)
        {
            return opposingStart.Value.Position;
        }

        float center =
            _battlefield.Metadata.WidthMeters *
            0.5f;
        bool homeWest =
            controller.HomePosition.X <
            center;
        float stagingX =
            _battlefield.Metadata.WidthMeters *
            (homeWest
                ? 0.90f
                : 0.10f);

        return new Vector3(
            stagingX,
            controller.HomePosition.Y,
            _battlefield.Metadata.HeightMeters * 0.5f);
    }

    private static IntelligenceContact? FindClosestCurrentContact(
        FactionIntelligenceSnapshot intelligence,
        Vector3 origin,
        float maximumDistanceMeters)
    {
        float maximumSquared =
            maximumDistanceMeters *
            maximumDistanceMeters;

        IntelligenceContact? best = null;
        float bestDistance =
            float.PositiveInfinity;

        for (int index = 0;
             index < intelligence.Contacts.Count;
             index++)
        {
            IntelligenceContact contact =
                intelligence.Contacts[index];

            // Most units cannot do anything about an aircraft. Those that can choose their targets themselves.
            if (!contact.IsCurrent || contact.IsAir)
            {
                continue;
            }

            float distance =
                HorizontalDistanceSquared(
                    origin,
                    contact.LastKnownPosition);

            if (distance >
                    maximumSquared ||
                distance >=
                    bestDistance)
            {
                continue;
            }

            best =
                contact;
            bestDistance =
                distance;
        }

        return best;
    }

    private static EntityId ResolveReconReserveScout(
        SimulationContext context,
        OwnedState owned) =>
        owned.UnitByEntity
            .Where(
                pair =>
                    UnitRoles.Is(pair.Value, UnitRole.Scout) &&
                    owned.CombatUnits.Contains(
                        pair.Key))
            .Select(
                static pair =>
                    pair.Key)
            .OrderBy(entity => ReconnaissanceAssignmentRank(context, entity))
            .ThenBy(static entity => entity)
            .FirstOrDefault();

    private static int ReconnaissanceAssignmentRank(SimulationContext context, EntityId entity)
    {
        if (!context.Entities.TryGetComponent(entity, out CombatOrderState order)) return 2;
        if (order.Kind == CombatOrderKind.AttackMove &&
            order.PursuitLeashMeters == ReconnaissancePursuitLeashMeters) return 0;
        return order.Kind == CombatOrderKind.Retreat ? 1 : 2;
    }

    private static EntityId FindIdleUnit(
        SimulationContext context,
        OwnedState owned,
        UnitId unitId,
        SkirmishOpponentConfiguration configuration)
    {
        EntityId reconnaissance = UnitRoles.Is(unitId, UnitRole.Scout)
            ? ResolveReconReserveScout(context, owned) : EntityId.Invalid;
        foreach (var pair in
                 owned.UnitByEntity
                     .Where(
                         pair =>
                             pair.Value ==
                             unitId)
                     .OrderBy(
                         static pair =>
                             pair.Key))
        {
            EntityId entity =
                pair.Key;

            // One assigned scout owns reconnaissance and its escort. A fresh
            // lower-index replacement must not start a second competing mission.
            if (UnitRoles.Is(unitId, UnitRole.Scout) && entity != reconnaissance ||
                !context.Entities.IsAlive(entity))
            {
                continue;
            }

            bool hasMovementIntent =
                TacticalCommandUtilities.TryGetMovementIntent(
                    context,
                    entity,
                    out _) ||
                context.Entities.HasComponent<MovementGroupMember>(entity);
            bool hasResupplyOrder =
                context.Entities.HasComponent<ResupplyOrder>(
                    entity);
            bool hasCombatOrder =
                context.Entities.TryGetComponent(
                    entity,
                    out CombatOrderState order);

            if (hasCombatOrder &&
                order.Kind == CombatOrderKind.Retreat &&
                (hasMovementIntent || hasResupplyOrder))
            {
                bool recovered = !hasResupplyOrder &&
                    context.Entities.TryGetComponent(entity, out UnitCombatReadiness readiness) &&
                    readiness.OverallReadiness >= configuration.OffensiveReadinessThreshold &&
                    readiness.Fuel >= configuration.OffensiveFuelThreshold &&
                    readiness.Ammunition >= configuration.ResupplyThreshold;
                if (!recovered)
                {
                    continue;
                }
            }

            if (hasCombatOrder &&
                order.Kind == CombatOrderKind.AttackMove &&
                hasMovementIntent &&
                (!context.Entities.TryGetComponent(entity, out TacticalCombatState tacticalState) ||
                 tacticalState.Status != CombatOrderStatus.Complete))
            {
                continue;
            }

            if (hasResupplyOrder)
            {
                continue;
            }

            if (context.Entities.TryGetComponent(entity, out UnitCombatReadiness availableReadiness) &&
                (availableReadiness.OverallReadiness < configuration.OffensiveReadinessThreshold ||
                 availableReadiness.Fuel < configuration.OffensiveFuelThreshold ||
                 availableReadiness.Ammunition < configuration.ResupplyThreshold))
            {
                continue;
            }

            return entity;
        }

        return EntityId.Invalid;
    }

    private static Vector3 ResolveRecoveryPoint(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        List<EntityId> recoveringUnits,
        bool preferForwardSupport)
    {
        if (preferForwardSupport &&
            RetreatRecoveryPlanner.TryResolve(
                context.Entities,
                controller.Player,
                recoveringUnits,
                out _,
                out Vector3 destination,
                out _))
        {
            return destination;
        }

        if (owned.SupplyDepots.Count == 0)
        {
            return controller.HomePosition;
        }

        if (!preferForwardSupport)
        {
            return owned.SupplyDepots
                .OrderBy(
                    depot =>
                        HorizontalDistanceSquared(
                            controller.HomePosition,
                            depot.Position))
                .ThenBy(
                    static depot =>
                        depot.Entity)
                .Select(depot => ResolveDepotRecoveryPosition(context, depot.Entity, depot.Position))
                .First();
        }

        Vector3 centroid = Vector3.Zero;
        int positioned = 0;

        for (int index = 0;
             index < recoveringUnits.Count;
             index++)
        {
            if (!context.Entities.TryGetComponent(
                    recoveringUnits[index],
                    out WorldTransform transform))
            {
                continue;
            }

            centroid += transform.Position;
            positioned++;
        }

        if (positioned == 0)
        {
            return controller.HomePosition;
        }

        centroid /= positioned;

        return owned.SupplyDepots
            .OrderBy(
                depot =>
                    HorizontalDistanceSquared(
                        centroid,
                        depot.Position))
            .ThenBy(
                static depot =>
                    depot.Entity)
            .Select(depot => ResolveDepotRecoveryPosition(context, depot.Entity, depot.Position))
            .First();
    }

    private static Vector3 ResolveDepotRecoveryPosition(SimulationContext context, EntityId depot, Vector3 position)
    {
        if (!context.Entities.TryGetComponent(depot, out BuildingLoadingDock dock) ||
            !context.Entities.TryGetComponent(depot, out WorldTransform transform) ||
            !context.Entities.TryGetComponent(depot, out SupplyProvider provider)) return position;
        Vector3 away = -Vector3.Transform(dock.ServicePosition, transform.Rotation);
        away.Y = 0;
        if (away.LengthSquared() < 0.001f) return position;
        // Recovery uses the provider's real range on the side opposite cargo service.
        // Routing and formation clearance remain responsible for physical movement.
        return RetreatRecoveryPlanner.ClearOfLoadingLanes(context.Entities, position, position + Vector3.Normalize(away) * (provider.ResupplyRangeMeters * 0.65f));
    }

    private void CaptureDebug(
        SimulationContext context,
        EntityId controllerEntity,
        SkirmishOpponentController controller,
        in SkirmishOpponentState state,
        in SkirmishEconomyAssessment economy,
        in SkirmishForceAssessment force,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration,
        bool hasObjective,
        Vector3 objective)
    {
        if (!DebugCaptureEnabled)
        {
            return;
        }

        _debug.Add(
            new SkirmishOpponentDebugReadModel(
                controllerEntity,
                controller.Player,
                state.StrategicState,
                state.ActiveGoal,
                economy,
                force,
                controller.HomePosition,
                objective,
                hasObjective,
                state.LastDecisionTick,
                state.DecisionsTaken,
                ResolveOperationalObjective(
                    state.ActiveGoal),
                ResolveGroupObjective(
                    context,
                    controller.Player),
                ResolveSupplyRequirement(
                    context,
                    owned,
                    configuration),
                ResolveRetreatReason(
                    context,
                    owned,
                    configuration),
                ResolveOffensiveAdmission(
                    context,
                    owned,
                    force,
                    configuration),
                _raids?.Capture(controllerEntity) ?? default,
                _research?.Capture(controllerEntity) ?? default));
    }

    private static SkirmishOperationalObjective
        ResolveOperationalObjective(
            SkirmishStrategicGoal goal) =>
        goal switch
        {
            SkirmishStrategicGoal.EstablishPower or
            SkirmishStrategicGoal.SecureResources or
            SkirmishStrategicGoal.RecoverEconomy =>
                SkirmishOperationalObjective.StabilizeEconomy,

            SkirmishStrategicGoal.EstablishStorage or
            SkirmishStrategicGoal.EstablishIndustry or
            SkirmishStrategicGoal.EstablishProduction =>
                SkirmishOperationalObjective.EstablishInfrastructure,

            SkirmishStrategicGoal.Expand =>
                SkirmishOperationalObjective.Expand,

            SkirmishStrategicGoal.Defend =>
                SkirmishOperationalObjective.Defend,

            SkirmishStrategicGoal.RecoverSupply =>
                SkirmishOperationalObjective.RecoverForce,

            SkirmishStrategicGoal.Scout =>
                SkirmishOperationalObjective.Reconnoiter,

            SkirmishStrategicGoal.PrepareOffensive =>
                SkirmishOperationalObjective.PrepareOffensive,

            SkirmishStrategicGoal.AttackObjective =>
                SkirmishOperationalObjective.PressureObjective,

            _ =>
                SkirmishOperationalObjective.None
        };

    private static SkirmishGroupObjectiveReadModel
        ResolveGroupObjective(
            SimulationContext context,
            PlayerId player)
    {
        EntityId selectedGroup =
            EntityId.Invalid;
        CombatGroupIntent selectedIntent =
            default;

        foreach (EntityId group in
                 context.Entities.Query<CombatGroupIntent>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            CombatGroupIntent intent =
                context.Entities.GetComponent<CombatGroupIntent>(
                    group);

            if (intent.Issuer != player)
            {
                continue;
            }

            if (!selectedGroup.IsValid ||
                intent.AcceptedAtTick.CompareTo(
                    selectedIntent.AcceptedAtTick) > 0 ||
                (intent.AcceptedAtTick.CompareTo(
                     selectedIntent.AcceptedAtTick) == 0 &&
                 group < selectedGroup))
            {
                selectedGroup = group;
                selectedIntent = intent;
            }
        }

        if (!selectedGroup.IsValid)
        {
            return default;
        }

        int survivingMembers = 0;

        foreach (EntityId entity in
                 context.Entities.Query<CombatGroupMember>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            CombatGroupMember member =
                context.Entities.GetComponent<CombatGroupMember>(
                    entity);

            if (member.Group ==
                selectedGroup)
            {
                survivingMembers++;
            }
        }

        return new SkirmishGroupObjectiveReadModel(
            selectedGroup,
            selectedIntent.Kind,
            selectedIntent.Destination,
            selectedIntent.HasDestination,
            selectedIntent.ExplicitTarget,
            selectedIntent.Formation,
            selectedIntent.InitialMemberCount,
            survivingMembers);
    }

    private static SkirmishSupplyRequirement
        ResolveSupplyRequirement(
            SimulationContext context,
            OwnedState owned,
            SkirmishOpponentConfiguration configuration)
    {
        SkirmishSupplyRequirement requirement =
            SkirmishSupplyRequirement.None;

        for (int index = 0;
             index < owned.CombatUnits.Count;
             index++)
        {
            EntityId unit =
                owned.CombatUnits[index];

            if (context.Entities.TryGetComponent(
                    unit,
                    out UnitCombatReadiness readiness))
            {
                if (readiness.Fuel <
                    configuration.ResupplyThreshold)
                {
                    requirement |=
                        SkirmishSupplyRequirement.Fuel;
                }

                if (readiness.Ammunition <
                    configuration.ResupplyThreshold)
                {
                    requirement |=
                        SkirmishSupplyRequirement.Ammunition;
                }

                if (readiness.Health <
                    configuration.RetreatThreshold)
                {
                    requirement |=
                        SkirmishSupplyRequirement.Repair;
                }
            }

            if (context.Entities.TryGetComponent(
                    unit,
                    out RepairRecoveryState recovery) &&
                recovery.Status !=
                    RepairRecoveryStatus.FullyRecovered)
            {
                requirement |=
                    SkirmishSupplyRequirement.Repair;
            }
        }

        return requirement;
    }

    private SkirmishOffensiveAdmissionReadModel
        ResolveOffensiveAdmission(
            SimulationContext context,
            OwnedState owned,
            in SkirmishForceAssessment force,
            SkirmishOpponentConfiguration configuration)
    {
        if (owned.CombatUnits.Count <
            configuration.MinimumAttackUnits)
        {
            return new SkirmishOffensiveAdmissionReadModel(
                SkirmishOffensiveAdmissionReason.InsufficientCombatUnits,
                owned.CombatUnits.Count,
                0,
                0,
                ForwardSupplyReady: false);
        }

        EntityId reconReserve =
            ResolveReconReserveScout(
                context, owned);
        EntityId protectedReconScout =
            reconReserve;

        int eligibleAttackers = 0;
        int objectivePressureUnits = 0;

        for (int index = 0;
             index < owned.CombatUnits.Count;
             index++)
        {
            EntityId unit =
                owned.CombatUnits[index];

            if (unit == reconReserve)
            {
                continue;
            }

            bool eligible = true;

            if (context.Entities.TryGetComponent(
                    unit,
                    out UnitCombatReadiness readiness))
            {
                eligible =
                    readiness.OverallReadiness >=
                        configuration.OffensiveReadinessThreshold &&
                    readiness.Fuel >=
                        ResolveAttackFuelThreshold(
                            context,
                            unit,
                            configuration) &&
                    readiness.Ammunition >=
                        configuration.ResupplyThreshold;
            }

            if (!eligible)
            {
                continue;
            }

            eligibleAttackers++;

            if (owned.UnitByEntity.TryGetValue(
                    unit,
                    out UnitId unitId) &&
                UnitRoles.Is(unitId, UnitRole.BattleTank))
            {
                objectivePressureUnits++;
            }
        }

        bool supplyReady =
            HasOperationalAttackSupplySupport(
                context,
                owned,
                protectedReconScout);

        SkirmishOffensiveAdmissionReason reason =
            owned.FinishingUnits.Count > 0
                ? SkirmishOffensiveAdmissionReason.Ready
                : eligibleAttackers <
                configuration.MinimumAttackUnits
                ? SkirmishOffensiveAdmissionReason.InsufficientReadyUnits
                : objectivePressureUnits <
                    configuration.MinimumObjectivePressureUnits &&
                    eligibleAttackers < AssaultGroupSize
                    ? SkirmishOffensiveAdmissionReason.InsufficientObjectivePressure
                    : !supplyReady
                        ? SkirmishOffensiveAdmissionReason.MissingForwardSupply
                        : SkirmishOffensiveAdmissionReason.Ready;

        return new SkirmishOffensiveAdmissionReadModel(
            reason,
            owned.CombatUnits.Count,
            eligibleAttackers,
            objectivePressureUnits,
            supplyReady);
    }

    private static double ResolveAttackFuelThreshold(
        SimulationContext context,
        EntityId unit,
        SkirmishOpponentConfiguration configuration)
    {
        bool continuingOffensiveOrder =
            context.Entities.TryGetComponent(
                unit,
                out CombatOrderState order) &&
            order.Kind is
                CombatOrderKind.Attack or
                CombatOrderKind.AttackMove;

        if (!continuingOffensiveOrder)
        {
            return configuration.OffensiveFuelThreshold;
        }

        return Math.Max(
            configuration.ResupplyThreshold,
            configuration.OffensiveFuelThreshold -
                OffensiveFuelContinuationMargin);
    }

    private static double ResolveForceRecoveryFuelThreshold(
        SimulationContext context,
        EntityId unit,
        bool reconnaissanceUnit,
        bool offensiveForceEstablished,
        SkirmishOpponentConfiguration configuration)
    {
        if (reconnaissanceUnit)
        {
            // A paused mission needs the same fuel reserve as FindIdleUnit
            // requires to depart. Continuing reconnaissance keeps its budget.
            bool awaitingDeparture =
                !context.Entities.TryGetComponent(unit, out CombatOrderState reconnaissanceOrder) ||
                reconnaissanceOrder.Kind is CombatOrderKind.HoldPosition or CombatOrderKind.Retreat ||
                (reconnaissanceOrder.Kind == CombatOrderKind.AttackMove && reconnaissanceOrder.HasDestination &&
                 HorizontalDistanceSquared(reconnaissanceOrder.AnchorPosition, reconnaissanceOrder.Destination) <= 16.0f);
            return awaitingDeparture
                ? configuration.OffensiveFuelThreshold
                : configuration.ResupplyThreshold;
        }

        if (context.Entities.TryGetComponent(
                unit,
                out CombatOrderState order) &&
            order.Kind is
                CombatOrderKind.Attack or
                CombatOrderKind.AttackMove)
        {
            return ResolveAttackFuelThreshold(
                context,
                unit,
                configuration);
        }

        return offensiveForceEstablished
            ? configuration.OffensiveFuelThreshold
            : configuration.ResupplyThreshold;
    }

    private static SkirmishRetreatReason ResolveRetreatReason(
        SimulationContext context,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        bool lowReadiness = false;
        bool lowFuel = false;
        bool lowAmmunition = false;
        bool repair = false;

        for (int index = 0;
             index < owned.CombatUnits.Count;
             index++)
        {
            EntityId unit =
                owned.CombatUnits[index];

            if (context.Entities.TryGetComponent(
                    unit,
                    out RetreatRecoveryState recovery))
            {
                switch (recovery.Reason)
                {
                    case RetreatRecoveryReason.RepairAndSupply:
                        repair = true;
                        lowFuel = true;
                        lowAmmunition = true;
                        break;

                    case RetreatRecoveryReason.Repair:
                    case RetreatRecoveryReason.Care:
                        repair = true;
                        break;

                    case RetreatRecoveryReason.Supply:
                        lowFuel = true;
                        lowAmmunition = true;
                        break;
                }
            }

            if (!context.Entities.TryGetComponent(
                    unit,
                    out UnitCombatReadiness readiness))
            {
                continue;
            }

            lowReadiness |=
                readiness.OverallReadiness <
                configuration.RetreatThreshold;
            lowFuel |=
                readiness.Fuel <
                configuration.ResupplyThreshold;
            lowAmmunition |=
                readiness.Ammunition <
                configuration.ResupplyThreshold;
            repair |=
                readiness.Health <
                configuration.RetreatThreshold;
        }

        if (repair &&
            (lowFuel || lowAmmunition))
        {
            return SkirmishRetreatReason.RepairAndSupply;
        }

        if (repair)
        {
            return SkirmishRetreatReason.RepairRequired;
        }

        if (lowFuel &&
            lowAmmunition)
        {
            return SkirmishRetreatReason.LowFuelAndAmmunition;
        }

        if (lowFuel)
        {
            return SkirmishRetreatReason.LowFuel;
        }

        if (lowAmmunition)
        {
            return SkirmishRetreatReason.LowAmmunition;
        }

        return lowReadiness
            ? SkirmishRetreatReason.LowReadiness
            : SkirmishRetreatReason.None;
    }

    private static int GetBuildingCount(
        OwnedState owned,
        BuildingId building) =>
        owned.BuildingCounts.TryGetValue(
            building,
            out int count)
            ? count
            : 0;

    private static int GetUnitCount(
        OwnedState owned,
        UnitId unit) =>
        owned.UnitCounts.TryGetValue(
            unit,
            out int count)
            ? count
            : 0;

    private static int GetPendingUnitCount(
        OwnedState owned,
        UnitId unit) =>
        owned.PendingUnitCounts.TryGetValue(
            unit,
            out int count)
            ? count
            : 0;

    private static float HorizontalDistanceSquared(
        Vector3 left,
        Vector3 right)
    {
        float x =
            left.X - right.X;
        float z =
            left.Z - right.Z;
        return x * x +
               z * z;
    }

    private sealed class OwnedState
    {
        public OwnedState(
            PlayerId player,
            FactionId faction)
        {
            Player = player;
            Faction = faction;
        }

        public PlayerId Player { get; private set; }

        public FactionId Faction { get; private set; }

        public List<EntityId> Buildings { get; } = new();

        public bool DeepOffensiveCommitted { get; set; }

        public Dictionary<BuildingId, int> BuildingCounts { get; } = new();

        public HashSet<BuildingId> PendingBuildings { get; } = new();

        public List<EntityId> ConstructionSites { get; } = new();

        /// <summary>Unfinished field defences.</summary>
        public List<EntityId> FieldSites { get; } = new();

        public KnownEnemies KnownEnemies { get; set; }
        public AirThreat AirThreat { get; set; }
        public Vector3? ThreatenedPlace { get; set; }
        public int TanksNearHome { get; set; }

        public HashSet<InventoryId> InventoryIds { get; } = new();

        public List<EntityId> ProductionFacilities { get; } = new();

        public List<EntityId> UnitProductionFacilities { get; } = new();

        public List<(EntityId Entity, Vector3 Position)> SupplyDepots { get; } =
            new();

        public List<EntityId> Units { get; } = new();

        public List<EntityId> CombatUnits { get; } = new();

        public HashSet<EntityId> FinishingUnits { get; } = new();

        public Dictionary<EntityId, UnitId> UnitByEntity { get; } = new();

        public Dictionary<UnitId, int> UnitCounts { get; } = new();

        public Dictionary<UnitId, int> PendingUnitCounts { get; } = new();

        public Dictionary<EntityId, int> PendingRequestsPerFacility { get; } =
            new();

        /// <summary>Extractors that stand still because nobody fetches what they dug up.</summary>
        public int FullExtractors { get; set; }

        /// <summary>The industry stands, but no vehicle that fights. More trucks are worth more than anything else now.</summary>
        public bool Opening { get; set; }

        public double PowerGeneration { get; set; }

        public double PowerDemand { get; set; }

        public int OfflineConsumers { get; set; }

        public void Reset(
            PlayerId player,
            FactionId faction)
        {
            Player = player;
            Faction = faction;

            DeepOffensiveCommitted = false;
            Clear(Buildings);
            Clear(BuildingCounts);
            Clear(PendingBuildings);
            Clear(ConstructionSites);
            Clear(FieldSites);
            KnownEnemies = default;
            AirThreat = default;
            ThreatenedPlace = null;
            TanksNearHome = 0;
            Clear(InventoryIds);
            Clear(ProductionFacilities);
            Clear(UnitProductionFacilities);
            Clear(SupplyDepots);
            Clear(Units);
            Clear(CombatUnits);
            Clear(FinishingUnits);
            Clear(UnitByEntity);
            Clear(UnitCounts);
            Clear(PendingUnitCounts);
            Clear(PendingRequestsPerFacility);

            FullExtractors = 0;
            PowerGeneration = 0.0;
            PowerDemand = 0.0;
            OfflineConsumers = 0;
        }

        private static void Clear<T>(List<T> values)
        {
            values.Clear();

            if (values.Capacity >
                MaximumRetainedScratchCapacity)
            {
                values.Capacity =
                    MaximumRetainedScratchCapacity;
            }
        }

        private static void Clear<TKey, TValue>(
            Dictionary<TKey, TValue> values)
            where TKey : notnull
        {
            values.Clear();

            if (values.EnsureCapacity(0) >
                MaximumRetainedScratchCapacity)
            {
                values.TrimExcess(
                    MaximumRetainedScratchCapacity);
            }
        }

        private static void Clear<T>(
            HashSet<T> values)
        {
            values.Clear();

            if (values.EnsureCapacity(0) >
                MaximumRetainedScratchCapacity)
            {
                values.TrimExcess(
                    MaximumRetainedScratchCapacity);
            }
        }
    }
}
