using ForgeLine.Combat;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed class MatchRuntimeServices
{
    internal MatchRuntimeServices(
        ResourceCatalog resources,
        BuildingDefinitionCatalog buildingDefinitions,
        UnitDefinitionCatalog unitDefinitions,
        TechnologyDefinitionCatalog technologyDefinitions,
        ProductionRecipeCatalog productionRecipes,
        WeaponCatalog weapons,
        ArtilleryWeaponCatalog artilleryWeapons,
        CombatRuntime combatRuntime,
        SpatialGridIndex spatialIndex,
        BuildingPlacementService buildingPlacement,
        BuildingCommandProcessingSystem buildingCommands,
        BuildingConstructionSystem buildingConstruction,
        BuildingDemolitionSystem demolition,
        UnitProductionSystem unitProduction,
        TechnologyResearchSystem technologyResearch,
        GroundMovementSystem groundMovement,
        FormationMovementSystem formationMovement,
        HierarchicalNavigationSystem navigation,
        BattlefieldIntelligenceSystem battlefieldIntelligence,
        TargetAcquisitionSystem targetAcquisition,
        TacticalCombatSystem tacticalCombat,
        SuppressionSystem suppression,
        AutomaticResupplyDecisionSystem automaticResupply,
        RepairRecoverySystem repairRecovery,
        CombatDebugSnapshotSystem combatDebugSnapshots,
        IReadOnlyList<Type> registeredSystemTypes)
    {
        Resources = resources;
        BuildingDefinitions = buildingDefinitions;
        UnitDefinitions = unitDefinitions;
        TechnologyDefinitions =
            technologyDefinitions ??
            throw new ArgumentNullException(nameof(technologyDefinitions));
        ProductionRecipes = productionRecipes;
        Weapons = weapons;
        ArtilleryWeapons = artilleryWeapons;
        CombatRuntime =
            combatRuntime ??
            throw new ArgumentNullException(nameof(combatRuntime));
        SpatialIndex = spatialIndex;
        BuildingPlacement = buildingPlacement;
        BuildingCommands = buildingCommands;
        BuildingConstruction = buildingConstruction;
        Demolition = demolition;
        UnitProduction = unitProduction;
        TechnologyResearch =
            technologyResearch ??
            throw new ArgumentNullException(nameof(technologyResearch));
        GroundMovement = groundMovement;
        FormationMovement = formationMovement;
        Navigation = navigation;
        BattlefieldIntelligence = battlefieldIntelligence;
        TargetAcquisition = targetAcquisition;
        TacticalCombat = tacticalCombat;
        Suppression =
            suppression ??
            throw new ArgumentNullException(nameof(suppression));
        AutomaticResupply = automaticResupply;
        RepairRecovery =
            repairRecovery ??
            throw new ArgumentNullException(nameof(repairRecovery));
        CombatDebugSnapshots = combatDebugSnapshots;
        RegisteredSystemTypes = registeredSystemTypes;
    }

    public IDeveloperActionDispatcher DeveloperActions { get; internal set; } = MissingDeveloperProvider.Instance;
    public IDeveloperParameterProvider DeveloperParameters { get; internal set; } = MissingDeveloperProvider.Instance;
    public IDeveloperMenuCatalog DeveloperCatalog { get; internal set; } = MissingDeveloperProvider.Instance;

    public PlayerCostPolicy CostPolicy { get; internal set; } = PlayerCostPolicy.Normal;

    public ResourceCatalog Resources { get; }

    public BuildingDefinitionCatalog BuildingDefinitions { get; }

    public UnitDefinitionCatalog UnitDefinitions { get; }

    public TechnologyDefinitionCatalog TechnologyDefinitions { get; }

    public ProductionRecipeCatalog ProductionRecipes { get; }

    public WeaponCatalog Weapons { get; }

    public ArtilleryWeaponCatalog ArtilleryWeapons { get; }

    public ArmorCatalog Armor { get; internal set; } = null!;

    public CombatRuntime CombatRuntime { get; }

    public SpatialGridIndex SpatialIndex { get; }

    public StrategicInfrastructureSystem StrategicInfrastructure { get; internal set; } = null!;

    public SettlementBuildingState SettlementBuildings { get; internal set; } = null!;
    public SettlementBuildingKnowledge SettlementKnowledge { get; internal set; } = null!;
    /// <summary>Where vehicles and explosions have broken plants and small objects.</summary>
    public SceneryDamage Scenery { get; internal set; } = null!;
    public SceneryKnowledge SceneryKnowledge { get; internal set; } = null!;
    public BattleTraces BattleTraces { get; internal set; } = null!;

    public ConveyorSimulationSystem ConveyorFlow { get; internal set; } = null!;

    public CoverAdvanceSystem CoverAdvance { get; internal set; } = null!;
    /// <summary>Tells why a unit does not fire. Reads only and changes nothing.</summary>
    public FireObstacleFinder FireObstacles { get; internal set; } = null!;

    /// <summary>Tells what a shot would do. Reads only and changes nothing.</summary>
    public ShotForecaster Shots { get; internal set; } = null!;

    public InfantryCoverSystem InfantryCover { get; internal set; } = null!;

    public CoverMap Cover { get; internal set; } = null!;

    public SolidObstacleSet Obstacles { get; internal set; } = null!;

    public LiftPlaces LiftPlaces { get; internal set; } = null!;
    public WreckRecoverySystem WreckRecovery { get; internal set; } = null!;
    public AirLiftSystem AirLift { get; internal set; } = null!;
    public AirFlightSystem AirFlights { get; internal set; } = null!;
    public DerivedCoverSystem DerivedCover { get; internal set; } = null!;

    public GarrisonSystem Garrisons { get; internal set; } = null!;

    public ConveyorConstructionService Conveyors { get; internal set; } = null!;

    public BuildingPlacementService BuildingPlacement { get; }

    public BuildingCommandProcessingSystem BuildingCommands { get; }

    public BuildingConstructionSystem BuildingConstruction { get; }

    public BuildingDemolitionSystem Demolition { get; }

    public UnitProductionSystem UnitProduction { get; }

    public TechnologyResearchSystem TechnologyResearch { get; }

    public GroundMovementSystem GroundMovement { get; }

    public FormationMovementSystem FormationMovement { get; }

    public HierarchicalNavigationSystem Navigation { get; }

    public BattlefieldIntelligenceSystem BattlefieldIntelligence { get; }

    public TargetAcquisitionSystem TargetAcquisition { get; }

    public TacticalCombatSystem TacticalCombat { get; }

    public SuppressionSystem Suppression { get; }

    public AutomaticResupplyDecisionSystem AutomaticResupply { get; }

    public RepairRecoverySystem RepairRecovery { get; }

    public CombatDebugSnapshotSystem CombatDebugSnapshots { get; }

    public IReadOnlyList<Type> RegisteredSystemTypes { get; internal set; }
}
