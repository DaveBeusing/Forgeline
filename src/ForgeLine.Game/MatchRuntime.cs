using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Jobs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed class MatchRuntime : IDisposable
{
    private readonly JobScheduler? _ownedScheduler;
    private bool _disposed;

    private MatchRuntime(
        MatchRuntimeSettings runtimeSettings,
        MatchConfiguration matchConfiguration,
        JobScheduler? scheduler,
        bool ownsScheduler,
        MatchRuntimeServices services,
        SimulationCoordinator simulation,
        BattlefieldDefinition battlefield,
        TerrainWorld terrain,
        BattlefieldRuntime battlefieldRuntime,
        InventoryStore inventories,
        LogisticsNetwork logistics,
        CargoTransportSystem cargoTransport,
        CargoConvoySystem cargoConvoys,
        AutomatedDistributionSystem automatedDistribution,
        OperationsRuleSystem operationsRules,
        PowerNetworkSystem power,
        ProductionSystem production,
        UnitProductionSystem unitProduction,
        ResourceExtractionSystem extraction,
        BattlefieldSupplySystem battlefieldSupply,
        ArtilleryFireMissionSystem artillery,
        CombatReadinessSystem readiness,
        FactionIntelligenceStore intelligence,
        SkirmishOpponentSystem opponents,
        UnitFactory unitFactory,
        SkirmishMatchInitialization initialization, GameplayProgressJournal progress, MatchHistoryRecorder history)
    {
        RuntimeSettings = runtimeSettings;
        PersistenceBaseSettings = runtimeSettings;
        MatchConfiguration = matchConfiguration;
        Scheduler = scheduler;
        _ownedScheduler =
            ownsScheduler
                ? scheduler
                : null;
        Services = services;
        Simulation = simulation;
        Battlefield = battlefield;
        Terrain = terrain;
        BattlefieldRuntime = battlefieldRuntime;
        Inventories = inventories;
        Logistics = logistics;
        CargoTransport = cargoTransport;
        CargoConvoys = cargoConvoys;
        AutomatedDistribution = automatedDistribution;
        OperationsRules = operationsRules;
        Power = power;
        Production = production;
        UnitProduction = unitProduction;
        Extraction = extraction;
        BattlefieldSupply = battlefieldSupply;
        Artillery = artillery;
        Readiness = readiness;
        Intelligence = intelligence;
        Opponents = opponents;
        UnitFactory = unitFactory;
        Replay = new MatchReplayRecorder(simulation);
        Initialization = initialization;
        Progress = progress;
        History = history;
    }

    public GameplayProgressJournal Progress { get; }

    /// <summary>The course of the match for the report at its end.</summary>
    public MatchHistoryRecorder History { get; }
    public PracticeSession? Practice { get; private set; }

    public MatchRuntimeSettings RuntimeSettings { get; }
    internal MatchRuntimeSettings PersistenceBaseSettings { get; private set; }
    public DeveloperInitialProfile? InitialDeveloperProfile { get; private set; }

    public MatchConfiguration MatchConfiguration { get; }

    public JobScheduler? Scheduler { get; }

    public bool OwnsScheduler => _ownedScheduler is not null;

    public MatchRuntimeServices Services { get; }

    public SimulationCoordinator Simulation { get; }

    public BattlefieldDefinition Battlefield { get; }

    public TerrainWorld Terrain { get; }

    public BattlefieldRuntime BattlefieldRuntime { get; }

    public InventoryStore Inventories { get; }

    public LogisticsNetwork Logistics { get; }

    public CargoTransportSystem CargoTransport { get; }

    public CargoConvoySystem CargoConvoys { get; }

    public AutomatedDistributionSystem AutomatedDistribution { get; }

    public PowerNetworkSystem Power { get; }

    public ProductionSystem Production { get; }

    public UnitProductionSystem UnitProduction { get; }

    public ResourceExtractionSystem Extraction { get; }

    public BattlefieldSupplySystem BattlefieldSupply { get; }

    public ArtilleryFireMissionSystem Artillery { get; }

    public CombatReadinessSystem Readiness { get; }

    public FactionIntelligenceStore Intelligence { get; }

    public SkirmishOpponentSystem Opponents { get; }

    public UnitFactory UnitFactory { get; }

    public MatchReplayRecorder Replay { get; }

    public OperationsRuleSystem OperationsRules { get; }

    /// <summary>Sectors and points of a Front Line match, otherwise nothing.</summary>
    public FrontLineSystem? FrontLine { get; private init; }

    /// <summary>Town and attacks of a match in which a town is held, otherwise nothing.</summary>
    public HoldTheLineSystem? HoldTheLine { get; private init; }

    public SkirmishMatchInitialization Initialization { get; }

    public SkirmishStartingBase GetBase(PlayerId player) => Initialization.GetBase(player);

    public static MatchRuntime Create(MatchRuntimeSettings runtimeSettings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtimeSettings);
        if (runtimeSettings.InitialDeveloperProfile is { } initial)
        {
#if FORGELINE_DEVELOPER_TOOLS
            return CreateDeveloper(runtimeSettings, initial, DeveloperToolsCapability.Current, cancellationToken);
#else
            throw new InvalidOperationException("Developer preset profiles are unavailable in Public builds.");
#endif
        }
        return CreateInternal(runtimeSettings, null, cancellationToken);
    }

    public static MatchRuntime CreateDeveloper(MatchRuntimeSettings basis, DeveloperInitialProfile profile,
        DeveloperToolsCapability capability, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capability); ArgumentNullException.ThrowIfNull(profile);
        if (!capability.IsCompiled || !ReferenceEquals(capability, DeveloperToolsCapability.Current))
            throw new InvalidOperationException("An approved compiled host is required for initial developer overrides.");
        return CreateInternal(basis with { InitialDeveloperProfile = null }, profile, cancellationToken);
    }
    private static MatchRuntime CreateInternal(MatchRuntimeSettings runtimeSettings, DeveloperInitialProfile? initial,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtimeSettings);
        runtimeSettings = PracticeLessons.Configure(runtimeSettings);
        runtimeSettings.Validate();
#if FORGELINE_DEVELOPER_TOOLS
        DeveloperRestartPlan? developerPlan = null;
        if (initial is not null)
        {
            var overrides = initial.Parameters.Select(p => new DeveloperTuningOverride(p.Id, p.Target, p.Value)).ToArray();
            if (!DeveloperRestartBuilder.TryBuild(runtimeSettings, initial.Metadata, overrides, out developerPlan, out var failure))
                throw new ArgumentException("Invalid initial developer overrides: " + failure, nameof(initial));
            runtimeSettings = developerPlan!.Settings;
        }
        else if (runtimeSettings.Composition.Identity is not null &&
            (runtimeSettings.Composition.Key is CentralDivideScenario.CompositionKey or SplitBasinBattlefield.CompositionKey ||
                SettledBattlefields.IsSettled(runtimeSettings.Composition.Key)) &&
            ScenarioRegistry.Default.Descriptors.Any(d => d.Key == runtimeSettings.Composition.Key))
            developerPlan = DeveloperRestartBuilder.ForExisting(runtimeSettings);
#else
        if (initial is not null) throw new InvalidOperationException("Developer initial overrides are unavailable publicly.");
#endif
        cancellationToken.ThrowIfCancellationRequested();

        JobScheduler? scheduler =
            runtimeSettings.SchedulerOwnership switch
            {
                MatchSchedulerOwnership.None =>
                    null,
                MatchSchedulerOwnership.Host =>
                    runtimeSettings.Scheduler,
                MatchSchedulerOwnership.Runtime =>
                    new JobScheduler(),
                _ =>
                    throw new InvalidOperationException(
                        "Match scheduler ownership is invalid.")
            };
        bool ownsScheduler =
            runtimeSettings.SchedulerOwnership ==
            MatchSchedulerOwnership.Runtime;

        try
        {
            var runtime = CreateCore(runtimeSettings, scheduler, ownsScheduler, cancellationToken);
#if FORGELINE_DEVELOPER_TOOLS
            try
            {
                runtime.PersistenceBaseSettings = developerPlan?.BaseSettings ?? runtimeSettings;
                runtime.InitialDeveloperProfile = developerPlan?.InitialOverrides.Parameters.Count > 0 ? developerPlan.InitialOverrides : null;
                var gateway = new DeveloperCommandGateway(runtime, developerPlan);
                runtime.Services.DeveloperActions = gateway; runtime.Services.DeveloperParameters = gateway.Parameters;
                runtime.Services.DeveloperCatalog = gateway;
            }
            catch { runtime.Dispose(); throw; }
#endif
            return runtime;
        }
        catch
        {
            if (ownsScheduler)
            {
                scheduler?.Dispose();
            }

            throw;
        }
    }

    private static MatchRuntime CreateCore(
        MatchRuntimeSettings runtimeSettings,
        JobScheduler? scheduler,
        bool ownsScheduler,
        CancellationToken cancellationToken)
    {
        MatchScenarioSettings settings =
            runtimeSettings.Scenario;

        BattlefieldDefinition battlefield =
            runtimeSettings.Composition.Battlefield;
        MatchConfiguration matchConfiguration =
            runtimeSettings.CreateMatchConfiguration(
                battlefield);
        TerrainWorld terrain =
            runtimeSettings.Composition.CreateTerrain(battlefield);

        cancellationToken.ThrowIfCancellationRequested();

        var simulation =
            new SimulationCoordinator(
                ticksPerSecond: 20,
                seed: runtimeSettings.Seed,
                initialEntityCapacity:
                    runtimeSettings.InitialEntityCapacity,
                jobScheduler: scheduler,
                diagnosticsOptions:
                    new SimulationDiagnosticsOptions
                    {
                        Enabled =
                            runtimeSettings.EnableDiagnostics,
                        TrackPhaseTiming = runtimeSettings.EnablePhaseTiming,
                        SystemObserver = runtimeSettings.SystemObserver
                    });

        var spatialIndex =
            new SpatialGridIndex(
                new SpatialGridSettings
                {
                    World = terrain.Settings,
                    CellSizeMeters =
                        SpatialGridSettings.DefaultCellSizeMeters,
                    EnableQueryTiming =
                        runtimeSettings.EnableSpatialQueryTiming
                });
        var spatialSynchronizer =
            new SpatialIndexSynchronizer(
                spatialIndex);

        MatchContent content = runtimeSettings.Composition.Content;
        BuildingDefinitionCatalog buildingDefinitions = content.Buildings;
        UnitDefinitionCatalog unitDefinitions = content.Units;
        TechnologyDefinitionCatalog technologyDefinitions = content.Technologies;
        ResourceCatalog resources = content.Resources;
        ProductionRecipeCatalog recipes = content.Recipes;
        WeaponCatalog weapons = content.Weapons;
        ArmorCatalog armor = content.Armor;
        ArtilleryWeaponCatalog artilleryWeapons = content.Artillery;

        var inventories =
            new InventoryStore();
        var settlementBuildings = new SettlementBuildingState(battlefield);
        var sceneryDamage = new SceneryDamage();
        var buildingPlacement =
            new BuildingPlacementService(
                buildingDefinitions,
                terrain,
                spatialIndex,
                new BattlefieldBuildableAreaQuery(
                    battlefield)) { Scenery = settlementBuildings.SceneryObstacles, Blockers = settlementBuildings.StaticNavigationObstacles };
        var costPolicy =
            new PlayerCostPolicy(
                runtimeSettings.Participants
                    .Where(participant => !participant.IsComputerControlled)
                    .Select(participant => participant.Player));
        var camouflage = new CamouflageMap();
        var buildingCommands =
            new BuildingCommandProcessingSystem(
                buildingDefinitions,
                buildingPlacement,
                inventories,
                spatialIndex) { CostPolicy = costPolicy };
        var buildingConstruction =
            new BuildingConstructionSystem(
                buildingDefinitions,
                inventories,
                spatialIndex) { CostPolicy = costPolicy, MapBounds = terrain.WorldBounds };
        var power =
            new PowerNetworkSystem();
        var production =
            new ProductionSystem(
                recipes,
                inventories,
                automaticProcessing: true) { SpeedPercent = ResearchEffects.ProcessingPercent };
        var progress = new GameplayProgressJournal(simulation.Entities, simulation.SessionId);
        var history = new MatchHistoryRecorder(simulation.Entities, matchConfiguration.Participants.Select(static participant => participant.Player));
        progress.History = history;
        simulation.RegisterTickObserver(progress);
        simulation.RegisterTickObserver(history);
        var extraction =
            new ResourceExtractionSystem(
                sink: progress, inventories: inventories) { RateFactor = ResearchEffects.ExtractionFactor };

        var logistics =
            new LogisticsNetwork();
        BattlefieldRuntime battlefieldRuntime =
            BattlefieldRuntime.Load(
                simulation.Entities,
                battlefield,
                terrain,
                logistics);

        var logisticsDisruption =
            new LogisticsDisruptionSystem(
                logistics);
        var gridSettings =
            new NavigationGridSettings
            {
                CellSizeMeters =
                    settings.NavigationCellSizeMeters,
                StaticObstacleClearanceMeters = 0.5f,
                SteepestSpotCounts = settings.NavigationCellSizeMeters < 16
            };
        var sectorSettings =
            new NavigationSectorSettings
            {
                SectorSizeCells =
                    settings.NavigationSectorSizeCells,
                SplitSectors = battlefield.HasSplitSectors
            };
        NavigationWorld navigationWorld =
            NavigationWorld.Build(
                terrain,
                battlefield.StandingObstacles,
                gridSettings,
                sectorSettings, weakBridges: battlefield.WeakCrossings);
        var pathfinder =
            new HierarchicalPathfinder(
                navigationWorld);
        var navigation =
            new HierarchicalNavigationSystem(
                pathfinder);
        var docking = new VehicleDockingService(terrain, spatialIndex, navigation);
        var cargoTransport =
            new CargoTransportSystem(
                logistics,
                inventories,
                navigation, docking) { Progress = progress };
        var operationsRules = new OperationsRuleSystem(simulation, inventories, recipes, battlefieldRuntime.MatchStateEntity);
        var cargoConvoys = new CargoConvoySystem(logistics);
        var automatedDistribution =
            new AutomatedDistributionSystem(
                logistics,
                inventories,
                cargoTransport,
                retryDelayTicks:
                    settings.DistributionRetryDelayTicks,
                maximumTransportAttempts:
                    settings.DistributionMaximumTransportAttempts,
                fairnessAgingTicks:
                    settings.DistributionFairnessAgingTicks);
        var battlefieldSupply =
            new BattlefieldSupplySystem(
                inventories, docking)
            {
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture,
                Progress = progress,
                CostPolicy = costPolicy
            };

        var intelligence =
            new FactionIntelligenceStore(
                new IntelligenceGridSettings
                {
                    CellSizeMeters = 32.0f
                });
        var settlementKnowledge = new SettlementBuildingKnowledge(settlementBuildings, battlefield.Settlement,
            intelligence, matchConfiguration.Participants.Select(participant => participant.Faction));
        var sceneryKnowledge = new SceneryKnowledge(sceneryDamage, intelligence, matchConfiguration.Participants.Select(participant => participant.Faction));
        var tacticalAreas = battlefield.TacticalAreas;
        var cover = new CoverMap(tacticalAreas);
        var smokeScreens = new SmokeScreenSet();
        var obstacles = new SolidObstacleSet();
        var solidObstacles = new SolidObstacleSystem(obstacles, battlefield, terrain, settlementBuildings);
        var visualOcclusion = new VisualOcclusionPolicy(terrain, tacticalAreas, smokeScreens, obstacles);
        var battlefieldIntelligence =
            new BattlefieldIntelligenceSystem(
                intelligence,
                spatialIndex, technologyDefinitions, visualOcclusion)
            {
                Camouflage = camouflage,
                TimingEnabled =
                    runtimeSettings.EnableDebugCapture,
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var intelligenceAvailability =
            new IntelligenceTargetAvailabilityPolicy(
                simulation.Entities,
                intelligence);

        var unitFactory =
            new UnitFactory(
                simulation.Entities,
                inventories,
                cargoTransport, terrain);
        unitFactory.SettlementBuildings = settlementBuildings;
        var unitProduction =
            new UnitProductionSystem(
                unitDefinitions,
                inventories,
                unitFactory) { Progress = progress, CostPolicy = costPolicy };
        progress.Work = (entities, entity) => PlayerExperienceSnapshotFactory.CaptureWork(entities, entity, production, unitProduction, unitDefinitions, buildingDefinitions);
        var technologyResearch =
            new TechnologyResearchSystem(
                technologyDefinitions,
                inventories) { Progress = progress, CostPolicy = costPolicy, Units = unitDefinitions };

        SkirmishMatchInitialization initialization =
            SkirmishMatchInitializer.Initialize(
                runtimeSettings.Composition,
                simulation.Entities,
                inventories,
                unitFactory,
                terrain,
                battlefield,
                battlefieldRuntime,
                matchConfiguration,
                settings.StartingStock);
        MatchParticipantConfiguration? defender = null, attacker = null;
        System.Numerics.Vector3 town = default;
        if (settings.MatchType == SkirmishMatchType.HoldTheLine)
        {
            defender = matchConfiguration.Participants[0];
            attacker = matchConfiguration.Participants[1];
            town = HoldTheLineSystem.FindTown(battlefield, battlefield.Starts[defender.StartIndex].CommandCorePosition, pathfinder);
            HoldTheLineSetup.RemoveBase(simulation.Entities, attacker.Player, initialization.GetBase(attacker.Player).Controller);
        }
        BridgeCombatInitialization.Initialize(simulation.Entities, logistics,
            battlefieldRuntime.CrossingEntities.Values, matchConfiguration.Participants.Select(participant => participant.Faction));
        AxisAlignedBounds[] entityObstacles =
            CollectStaticNavigationObstacles(
                simulation);
        var navigationObstacles =
            new List<AxisAlignedBounds>(
                battlefield.StandingObstacles.Count +
                entityObstacles.Length);
        navigationObstacles.AddRange(
            battlefield.StandingObstacles);
        navigationObstacles.AddRange(
            entityObstacles);

        navigation.UpdateWorld(
            NavigationWorld.Build(
                terrain,
                navigationObstacles,
                gridSettings,
                sectorSettings, weakBridges: battlefield.WeakCrossings));

        cancellationToken.ThrowIfCancellationRequested();

        var formationMovement =
            new FormationMovementSystem(
                pathfinder)
            {
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var groundMovement =
            new GroundMovementSystem(
                terrain,
                spatialIndex)
            {
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        navigation.ConnectVehicleRouting(terrain, simulation, groundMovement.NavigationClearanceMeters, scheduler,
            runtimeSettings.Composition.Key + "|" + runtimeSettings.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            "|" + System.Text.Json.JsonSerializer.Serialize(runtimeSettings.Composition.Identity));
        groundMovement.SettlementBuildings = settlementBuildings;
        var fieldObstacles = new FieldObstacleMap();
        groundMovement.Wire = fieldObstacles;
        var roads = new RoadMap(battlefield);
        groundMovement.Roads = roads;
        groundMovement.ConnectNavigation(navigation, terrain, settlementBuildings.StaticNavigationObstacles);
        var strategicInfrastructure =
            new StrategicInfrastructureSystem(
                logistics,
                terrain,
                navigation,
                battlefield.StandingObstacles,
                gridSettings,
                sectorSettings) { CostPolicy = costPolicy, SettlementBuildings = settlementBuildings, WeakBridges = battlefield.WeakCrossings };
        strategicInfrastructure.BindBridgeRepairs(simulation, inventories, intelligence);

        var conveyors = new ConveyorConstructionService(simulation, terrain, spatialIndex, inventories, battlefield)
        { NavigationChanged = strategicInfrastructure.RefreshConveyorNavigation, CostPolicy = costPolicy };
        var demolition = new BuildingDemolitionSystem(
            inventories,
            spatialIndex,
            matchConfiguration.Participants.ToDictionary(
                participant => participant.Player,
                participant => initialization.GetBase(participant.Player).CommandCore),
            conveyors);

        var combatRuntime =
            new CombatRuntime { History = history };
        var terrainLineOfFire =
            new TerrainLineOfFirePolicy(
                terrain,
                solid: obstacles,
                entities: simulation.Entities)
            {
                Smoke = smokeScreens
            };
        var targetAcquisition =
            new TargetAcquisitionSystem(
                weapons,
                spatialIndex,
                intelligenceAvailability,
                terrainLineOfFire)
            {
                Terrain = terrain,
                Inventories = inventories,
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var combatExecution =
            new CombatExecutionSystem(
                weapons,
                inventories,
                combatRuntime,
                spatialIndex,
                intelligenceAvailability,
                terrainLineOfFire,
                terrain)
            {
                Obstacles = obstacles,
                Smoke = smokeScreens
            };
        var artillery =
            new ArtilleryFireMissionSystem(
                artilleryWeapons,
                inventories,
                combatRuntime,
                intelligence,
                terrain,
                spatialIndex)
            {
                Obstacles = obstacles,
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var damage =
            new CombatDamageResolutionSystem(
                combatRuntime,
                weapons,
                armor,
                artilleryWeapons, cover, spatialIndex);
        var buildingDestruction = new BuildingCombatDestruction(
            inventories, buildingConstruction, production, unitProduction,
            technologyResearch, cargoTransport, automatedDistribution);
        var lifecycle =
            new CombatEntityLifecycleSystem(
                combatRuntime,
                spatialIndex,
                buildingDestruction,
                strategicInfrastructure.RefreshRemovedStaticEntities,
                inventories,
                strategicInfrastructure.DisableBridgeFromCombat);
        var suppression =
            new SuppressionSystem
            {
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var battleTraces = new BattleTraces(combatRuntime, intelligence, terrain, matchConfiguration.Participants.Select(participant => participant.Faction));
        var derivedCover = new DerivedCoverSystem(cover, battlefield, terrain, settlementBuildings, combatRuntime, artilleryWeapons, unitDefinitions) { Scenery = sceneryDamage };
        var garrisons = new GarrisonSystem(battlefield, settlementBuildings, navigation, terrain, combatRuntime);
        var transport = new TroopTransportSystem(navigation, terrain, combatRuntime, unitDefinitions, intelligence);
        var shuttles = new TroopShuttleSystem(battlefield, battlefieldRuntime, roads, navigation, terrain, intelligence, unitDefinitions, weapons);
        var missileCarriers = new MissileCarrierSystem(inventories, weapons, unitDefinitions, intelligence, navigation, terrain, terrainLineOfFire);
        var hunts = new HuntSystem(weapons, armor, unitDefinitions, intelligence, navigation, terrain, terrainLineOfFire);
        var medicine = new FieldMedicineSystem(inventories, unitDefinitions, navigation, terrain, cover) { CostPolicy = costPolicy };
        var coverAdvance = new CoverAdvanceSystem(cover, navigation, terrain, weapons);
        var infantryCover = new InfantryCoverSystem(terrain, cover, navigation, spatialIndex) { Intelligence = intelligence };
        var combatDebugSnapshots =
            new CombatDebugSnapshotSystem(
                weapons,
                combatRuntime,
                targetAcquisition,
                damage,
                suppression)
            {
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var tacticalPreparation =
            new TacticalOrderPreparationSystem();
        var tacticalOpponent =
            new TacticalTestOpponentSystem(
                intelligence,
                weapons);
        var automaticResupply =
            new AutomaticResupplyDecisionSystem(
                inventories);
        var repairRecovery =
            new RepairRecoverySystem(
                inventories)
            {
                CostPolicy = costPolicy,
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var tacticalCombat =
            new TacticalCombatSystem(
                weapons,
                intelligence,
                intelligenceAvailability,
                terrainLineOfFire)
            {
                Obstacles = obstacles,
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var readiness =
            new CombatReadinessSystem(
                inventories,
                weapons,
                artilleryWeapons)
            {
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };
        var logisticsRegistration =
            new BuildingLogisticsRegistrationSystem(
                logistics);
        var roadAccess =
            new RoadAccessSystem(
                logistics,
                battlefieldRuntime.RoadNodes,
                streets: battlefield.IsRealPlace ? navigationWorld : null);

        var configurations =
            new Dictionary<
                PlayerId,
                SkirmishOpponentConfiguration>();

        for (int index = 0;
             index < matchConfiguration.Participants.Count;
             index++)
        {
            MatchParticipantConfiguration participant =
                matchConfiguration.Participants[index];

            if (!participant.IsComputerControlled)
            {
                continue;
            }

            configurations.Add(
                participant.Player,
                settings.OpponentConfigurations.TryGetValue(participant.Player.Value, out var policy)
                    ? policy
                    : throw new InvalidOperationException($"No opponent policy for player {participant.Player}."));
        }

        var opponents =
            new SkirmishOpponentSystem(
                buildingDefinitions,
                unitDefinitions,
                inventories,
                buildingPlacement,
                intelligence,
                battlefield,
                configurations, navigation, weapons, technologyDefinitions, artilleryWeapons, docking)
            {
                Garrisons = garrisons,
                Roads = logistics,
                DebugCaptureEnabled =
                    runtimeSettings.EnableDebugCapture
            };

        var matchObjectives =
            new MatchObjectiveSystem(
                battlefieldRuntime.MatchStateEntity);

        FrontLineSystem? frontLine = settings.MatchType == SkirmishMatchType.FrontLine
            ? new FrontLineSystem(battlefieldRuntime.MatchStateEntity, BattlefieldSectors.Create(battlefield, terrain.WorldBounds), battlefield, inventories, settings.PointGoal)
            : null;
        opponents.FrontLine = frontLine;
        HoldTheLineSystem? holdTheLine = null;
        if (defender is not null && attacker is not null)
        {
            System.Numerics.Vector3 home = battlefield.Starts[defender.StartIndex].CommandCorePosition;
            holdTheLine = new HoldTheLineSystem(battlefieldRuntime.MatchStateEntity, initialization.GetBase(defender.Player).CommandCore,
                defender.Player, attacker.Player, town, settings.AttackDifficulty, unitFactory, unitDefinitions, pathfinder, terrain.WorldBounds, home, runtimeSettings.Seed);
            HoldTheLineSetup.PlaceGarrison(unitFactory, unitDefinitions, pathfinder, defender.Player, town, home);
            opponents.HoldTheLine = holdTheLine;
        }

        var conveyorFlow = new ConveyorSimulationSystem(inventories, automatedDistribution, recipes, unitDefinitions) { Progress = progress };

        var landingGround = new LandingGround(terrain, spatialIndex, () => navigation.World.Grid);
        var liftPlaces = new LiftPlaces(landingGround, terrain, () => navigation.World.Grid, obstacles);
        var airLift = new AirLiftSystem(liftPlaces, terrain, inventories, intelligence, unitDefinitions, weapons);
        var wreckRecovery = new WreckRecoverySystem(inventories, unitDefinitions, intelligence, logistics, battlefieldRuntime.RoadNodes, combatRuntime, navigation, terrain, cargoTransport, automatedDistribution);
        opponents.AirLift = airLift;
        var airFlights = new AirFlightSystem(inventories, intelligence, airLift, terrain);
        ISimulationSystem[] systems =
        [
            buildingCommands,
            demolition,
            logisticsDisruption,
            strategicInfrastructure,
            operationsRules,
            opponents,
            tacticalOpponent,
            new QueuedOrderSystem(intelligence, weapons, artilleryWeapons),
            new ProtectSystem(),
            new JammingSystem(inventories),
            new HelipadSystem(inventories, combatRuntime, landingGround) { CostPolicy = costPolicy },
            airFlights,
            new AirCombatSystem(intelligence, weapons),
            new AirfieldSystem(inventories, combatRuntime, terrain, unitDefinitions) { CostPolicy = costPolicy, HeadquartersOf = player => initialization.GetBase(player).CommandCore },
            new DroneSystem(unitFactory, unitDefinitions, intelligence, inventories, combatRuntime) { CostPolicy = costPolicy },
            tacticalPreparation,
            suppression,
            automaticResupply,
            new FieldCoverSystem(cover),
            solidObstacles,
            derivedCover,
            garrisons,
            airLift,
            transport,
            shuttles,
            missileCarriers,
            hunts,
            infantryCover,
            coverAdvance,
            new MissileWarningSystem(intelligence),
            new SmokeSystem(smokeScreens),
            formationMovement,
            cargoConvoys,
            navigation,
            groundMovement,
            new WeaponSetupSystem(),
            new ReconnaissanceSystem(),
            new AirMovementSystem(terrain, inventories, [.. settlementBuildings.Buildings.Select(static building => building.Standing)]),
            new ShipMovementSystem(WaterMap.Create(battlefield, terrain)),
            new SpatialIndexSystem(
                spatialSynchronizer),
            new FieldObstacleSystem(fieldObstacles, spatialIndex, combatRuntime, navigation, terrain, inventories),
            battlefieldIntelligence,
            targetAcquisition,
            tacticalCombat,
            new GunshipSystem(inventories, weapons, intelligence, airLift, terrain, spatialIndex, intelligenceAvailability, terrainLineOfFire),
            new GrenadeSystem(artilleryWeapons, artillery, inventories, intelligence, spatialIndex, cover, obstacles),
            new GroundAttackSystem(inventories, weapons, artilleryWeapons, artillery, intelligenceAvailability, spatialIndex, terrain),
            new FighterWeaponSystem(inventories, weapons),
            artillery,
            combatExecution,
            new SecondGunSystem(weapons, inventories, combatRuntime, spatialIndex, intelligenceAvailability, terrainLineOfFire),
            new StrikeDroneSystem(unitFactory, unitDefinitions, weapons, intelligence, inventories, combatRuntime, terrain)
            {
                Obstacles = obstacles,
                Smoke = smokeScreens,
                Areas = tacticalAreas
            },
            new FallingWreckSystem(combatRuntime, terrain, spatialIndex),
            damage,
            new SettlementBuildingDamageSystem(settlementBuildings, combatRuntime, weapons, artilleryWeapons),
            new SceneryDamageSystem(sceneryDamage, combatRuntime, weapons, artilleryWeapons, terrain),
            new RunwayDamageSystem(inventories, combatRuntime, artilleryWeapons) { CostPolicy = costPolicy },
            battlefieldSupply,
            new SupplyCrateSystem(inventories, combatRuntime),
            repairRecovery,
            medicine,
            wreckRecovery,
            automatedDistribution,
            cargoTransport,
            power,
            production,
            unitProduction,
            technologyResearch,
            new FieldWorkSystem(inventories, buildingDefinitions, camouflage, navigation, terrain) { CostPolicy = costPolicy },
            buildingConstruction,
            extraction,
            conveyorFlow,
            lifecycle,
            logisticsRegistration,
            roadAccess,
            new SpatialIndexCleanupSystem(
                spatialSynchronizer),
            readiness,
            matchObjectives,
            combatDebugSnapshots,
            new SettlementNavigationCommitSystem(strategicInfrastructure),
            settlementKnowledge,
            sceneryKnowledge,
            battleTraces
        ];

        systems = runtimeSettings.Composition.ConfigureSystems(systems).ToArray();
        // Points count after a lost Command Core, which always decides first.
        if (frontLine is not null) systems = [.. systems, frontLine];
        if (holdTheLine is not null) systems = [.. systems, holdTheLine];

        var registeredSystemTypes =
            new Type[systems.Length];

        for (int index = 0;
             index < systems.Length;
             index++)
        {
            ISimulationSystem system =
                systems[index];
            simulation.RegisterSystem(system);
            registeredSystemTypes[index] =
                system.GetType();
        }

        cancellationToken.ThrowIfCancellationRequested();

        MatchObjectiveSystem.ActivateMatch(
            simulation.Entities,
            battlefieldRuntime.MatchStateEntity);

        var services =
            new MatchRuntimeServices(
                resources,
                buildingDefinitions,
                unitDefinitions,
                technologyDefinitions,
                recipes,
                weapons,
                artilleryWeapons,
                combatRuntime,
                spatialIndex,
                buildingPlacement,
                buildingCommands,
                buildingConstruction,
                demolition,
                unitProduction,
                technologyResearch,
                groundMovement,
                formationMovement,
                navigation,
                battlefieldIntelligence,
                targetAcquisition,
                tacticalCombat,
                suppression,
                automaticResupply,
                repairRecovery,
                combatDebugSnapshots,
                registeredSystemTypes);

        services.StrategicInfrastructure = strategicInfrastructure;
        services.SettlementBuildings = settlementBuildings;
        services.Armor = armor;
        services.SettlementKnowledge = settlementKnowledge;
        services.Scenery = sceneryDamage;
        services.SceneryKnowledge = sceneryKnowledge;
        services.BattleTraces = battleTraces;
        services.Conveyors = conveyors;
        services.CostPolicy = costPolicy;
        services.ConveyorFlow = conveyorFlow;
        services.CoverAdvance = coverAdvance;
        services.FireObstacles = new FireObstacleFinder(weapons, inventories, intelligence, intelligenceAvailability, terrainLineOfFire) { Terrain = terrain };
        services.Shots = new ShotForecaster(weapons, new(weapons, armor, artilleryWeapons, cover), intelligence);
        services.InfantryCover = infantryCover;
        services.Cover = cover;
        services.Obstacles = obstacles;
        services.LiftPlaces = liftPlaces;
        services.WreckRecovery = wreckRecovery;
        services.AirLift = airLift;
        services.AirFlights = airFlights;
        services.DerivedCover = derivedCover;
        services.Garrisons = garrisons;

        var runtime = new MatchRuntime(
            runtimeSettings,
            matchConfiguration,
            scheduler,
            ownsScheduler,
            services,
            simulation,
            battlefield,
            terrain,
            battlefieldRuntime,
            inventories,
            logistics,
            cargoTransport,
            cargoConvoys,
            automatedDistribution,
            operationsRules,
            power,
            production,
            unitProduction,
            extraction,
            battlefieldSupply,
            artillery,
            readiness,
            intelligence,
            opponents,
            unitFactory,
            initialization, progress, history) { FrontLine = frontLine, HoldTheLine = holdTheLine };
        if(PracticeLessons.TryGet(runtimeSettings.Composition.Key,out var practice))
        {
            runtime.Practice=new PracticeSession(runtime,practice!);
            simulation.RegisterSystem(runtime.Practice);
            services.RegisteredSystemTypes=services.RegisteredSystemTypes.Append(typeof(PracticeSession)).ToArray();
            simulation.RegisterTickObserver(runtime.Practice);
        }
        return runtime;
    }

    private static AxisAlignedBounds[] CollectStaticNavigationObstacles(
        SimulationCoordinator simulation)
    {
        var obstacles =
            new List<AxisAlignedBounds>();

        foreach (EntityId entity in
                 simulation.Entities.Query<
                     WorldTransform,
                     SpatialPresence>())
        {
            SpatialPresence presence =
                simulation.Entities.GetComponent<
                    SpatialPresence>(
                        entity);

            if (presence.Metadata.Mobility !=
                SpatialMobility.Static)
            {
                continue;
            }

            WorldTransform transform =
                simulation.Entities.GetComponent<
                    WorldTransform>(
                        entity);
            obstacles.Add(
                presence.CreateEntry(
                    entity,
                    transform).Bounds);
        }

        return obstacles.ToArray();
    }

    public MatchState GetMatchState() =>
        Simulation.Entities.GetComponent<MatchState>(
            BattlefieldRuntime.MatchStateEntity);

    public SkirmishOpponentState GetOpponentState(
        PlayerId player)
    {
        EntityId controller = GetBase(player).Controller;

        if (!Simulation.Entities.IsAlive(controller))
        {
            return SkirmishOpponentState.Initial;
        }

        if (!controller.IsValid)
        {
            throw new ArgumentOutOfRangeException(
                nameof(player));
        }

        return Simulation.Entities.GetComponent<SkirmishOpponentState>(
            controller);
    }

    public int CountBuildings(
        PlayerId owner,
        BuildingId buildingId)
    {
        int count = 0;

        foreach (EntityId entity in
                 Simulation.Entities.Query<CompletedBuilding>())
        {
            CompletedBuilding building =
                Simulation.Entities.GetComponent<CompletedBuilding>(
                    entity);

            if (building.Owner == owner &&
                building.BuildingId == buildingId)
            {
                count++;
            }
        }

        return count;
    }

    public int CountUnits(
        PlayerId owner,
        UnitId unitId)
    {
        int count = 0;

        foreach (EntityId entity in
                 Simulation.Entities.Query<UnitIdentity>())
        {
            if (!Simulation.Entities.TryGetComponent(
                    entity,
                    out ControllableEntity controllable) ||
                controllable.Owner != owner)
            {
                continue;
            }

            UnitIdentity identity =
                Simulation.Entities.GetComponent<UnitIdentity>(
                    entity);

            if (identity.UnitId == unitId)
            {
                count++;
            }
        }

        return count;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
#if FORGELINE_DEVELOPER_TOOLS
        (Services.DeveloperActions as DeveloperCommandGateway)?.Dispose();
#endif
        Services.Navigation.Dispose();
        Replay.Dispose();
        OperationsRules.Dispose();
        _ownedScheduler?.Dispose();
    }

    public bool RunUntil(
        Func<MatchRuntime, bool> condition,
        ulong maximumTicks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);

        for (ulong tick = 0;
             tick < maximumTicks &&
             !cancellationToken.IsCancellationRequested;
             tick++)
        {
            Simulation.AdvanceOneTick();

            if (condition(this))
            {
                return true;
            }
        }

        return condition(this);
    }
}
