using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed class PresentationSnapshot
{

    [System.Text.Json.Serialization.JsonIgnore]
    public ChunkDecorationSnapshot? ChunkDecorations { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public SettlementBuildingKnowledgeSnapshot? SettlementDamage { get; init; }
    /// <summary>Where vehicles and shells have broken plants and small objects, as far as the player has seen it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SceneryBreakSnapshot? SceneryBreaks { get; init; }

    public NavigationDiagnosticSnapshot? NavigationDiagnosis { get; init; }
    public MatchDebriefSummary? MatchDebrief { get; init; }
    public MatchGoalReadModel Goal { get; init; }
    /// <summary>Every deposit of the map as far as the player knows it.</summary>
    public IReadOnlyList<DepositView> Deposits { get; init; } = [];

    public PresentationSnapshot(
        SimulationTick tick,
        TimeSpan tickDuration,
        int simulationEntityCount,
        ReadOnlySpan<RenderInstance> instances,
        FactionIntelligenceSnapshot? intelligence = null,
        SimulationSessionId sessionId = default,
        PlayerExperienceSnapshot? playerExperience = null,
        BuildingPlacementPreviewReadModel? placementPreview = null,
        PresentationDebugSnapshot? debug = null,
        BuildingConstructionDebugSnapshot? construction = null,
        SimulationDiagnosticsSnapshot? simulationDiagnostics = null,
        PlayerActionSnapshot? playerActions = null,
        VfxPresentationMetrics vfxMetrics = default,
        StrategicOverlaySnapshot? strategicOverlay = null,
        CombatGroupOperationalSnapshot? combatGroups = null,
        PlayerHoverSummary? hover = null,
        PlayerGuidanceSummary? guidance = null,
        OperationsSnapshot? operations = null,
        ActionableAlertSnapshot? alerts = null)
        : this(RenderInstanceList.From(instances), tick, tickDuration, simulationEntityCount, intelligence, sessionId, playerExperience, placementPreview, debug, construction, simulationDiagnostics, playerActions, vfxMetrics, strategicOverlay, combatGroups, hover, guidance, operations, alerts)
    {
    }

    /// <summary>Shares the instances of another snapshot instead of copying them.</summary>
    public PresentationSnapshot(
        SimulationTick tick,
        TimeSpan tickDuration,
        int simulationEntityCount,
        RenderInstanceList instances,
        FactionIntelligenceSnapshot? intelligence = null,
        SimulationSessionId sessionId = default,
        PlayerExperienceSnapshot? playerExperience = null,
        BuildingPlacementPreviewReadModel? placementPreview = null,
        PresentationDebugSnapshot? debug = null,
        BuildingConstructionDebugSnapshot? construction = null,
        SimulationDiagnosticsSnapshot? simulationDiagnostics = null,
        PlayerActionSnapshot? playerActions = null,
        VfxPresentationMetrics vfxMetrics = default,
        StrategicOverlaySnapshot? strategicOverlay = null,
        CombatGroupOperationalSnapshot? combatGroups = null,
        PlayerHoverSummary? hover = null,
        PlayerGuidanceSummary? guidance = null,
        OperationsSnapshot? operations = null,
        ActionableAlertSnapshot? alerts = null)
        : this(instances, tick, tickDuration, simulationEntityCount, intelligence, sessionId, playerExperience, placementPreview, debug, construction, simulationDiagnostics, playerActions, vfxMetrics, strategicOverlay, combatGroups, hover, guidance, operations, alerts)
    {
    }

    internal PresentationSnapshot(
        RenderInstanceList instances,
        SimulationTick tick,
        TimeSpan tickDuration,
        int simulationEntityCount,
        FactionIntelligenceSnapshot? intelligence = null,
        SimulationSessionId sessionId = default,
        PlayerExperienceSnapshot? playerExperience = null,
        BuildingPlacementPreviewReadModel? placementPreview = null,
        PresentationDebugSnapshot? debug = null,
        BuildingConstructionDebugSnapshot? construction = null,
        SimulationDiagnosticsSnapshot? simulationDiagnostics = null,
        PlayerActionSnapshot? playerActions = null,
        VfxPresentationMetrics vfxMetrics = default,
        StrategicOverlaySnapshot? strategicOverlay = null,
        CombatGroupOperationalSnapshot? combatGroups = null,
        PlayerHoverSummary? hover = null,
        PlayerGuidanceSummary? guidance = null,
        OperationsSnapshot? operations = null,
        ActionableAlertSnapshot? alerts = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            tickDuration,
            TimeSpan.Zero);

        ArgumentOutOfRangeException.ThrowIfNegative(simulationEntityCount);

        SessionId = sessionId;
        Tick = tick;
        TickDuration = tickDuration;
        SimulationEntityCount = simulationEntityCount;
        Intelligence = intelligence;
        PlayerExperience = playerExperience;
        PlacementPreview = placementPreview;
        Debug = debug;
        Construction = construction;
        SimulationDiagnostics = simulationDiagnostics;
        PlayerActions = playerActions;
        VfxMetrics = vfxMetrics;
        StrategicOverlay = strategicOverlay;
        CombatGroups = combatGroups;
        Hover = hover;
        Guidance = guidance;
        Operations = operations;
        Alerts = alerts;
        Diagnosis = OperationsDiagnosisSnapshot.Capture(this);
        Instances = instances ?? throw new ArgumentNullException(nameof(instances));
    }

    public ConstructionTemplatePreview? ConstructionTemplate { get; init; }
    public ConveyorConstructionReadModel? Conveyors { get; init; }

    public SimulationSessionId SessionId { get; }

    public SimulationTick Tick { get; }

    public TimeSpan TickDuration { get; }

    public int SimulationEntityCount { get; }

    public FactionIntelligenceSnapshot? Intelligence { get; }

    public PlayerExperienceSnapshot? PlayerExperience { get; }

    public BuildingPlacementPreviewReadModel? PlacementPreview { get; }

    public PresentationDebugSnapshot? Debug { get; }

    public BuildingConstructionDebugSnapshot? Construction { get; }

    public SimulationDiagnosticsSnapshot? SimulationDiagnostics { get; }

    public PlayerActionSnapshot? PlayerActions { get; }

    public WorldAudioSnapshot? WorldAudio { get; init; }

    public LogisticsZoneSnapshot? DockingZones { get; init; }

    public SelectedUnitOrderSnapshot? SelectedOrders { get; init; }

    /// <summary>Orders and fire of the whole own side, while the situation map is open.</summary>
    public SituationSnapshot? Situation { get; init; }
    /// <summary>Why the selected units do not fire.</summary>
    public FireStatusSnapshot? FireStatus { get; init; }

    public SelectedSightSnapshot? SelectedSight { get; init; }

    /// <summary>Houses and rocks of the map that stop sight and shots. The same list until one of them changes.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<SolidBox> MapObstacles { get; init; } = [];
    /// <summary>Buildings that infantry can enter and the squads that are known to be inside.</summary>
    public StrongholdSnapshot Strongholds { get; init; } = StrongholdSnapshot.Empty;

    /// <summary>Where transport helicopters would land for the order that the player is choosing.</summary>
    public LiftPreview? Lift { get; init; }

    /// <summary>The ways of the selected aircraft for the task that the player is planning.</summary>
    public FlightPreview? Flight { get; init; }

    /// <summary>Own supply crates in the field.</summary>
    public SupplyCrateSnapshot Crates { get; init; } = SupplyCrateSnapshot.Empty;
    public TransportSnapshot Transports { get; init; } = TransportSnapshot.Empty;

    public MissileRackSnapshot Racks { get; init; } = MissileRackSnapshot.Empty;
    public SeekerSnapshot Seekers { get; init; } = SeekerSnapshot.Empty;
    public CareSnapshot Care { get; init; } = CareSnapshot.Empty;

    /// <summary>Enemies at which own observers point.</summary>
    public TargetMarkSnapshot Marks { get; init; } = TargetMarkSnapshot.Empty;

    /// <summary>Own attack drones and those that come for own units.</summary>
    public StrikeSnapshot Strikes { get; init; } = StrikeSnapshot.Empty;

    /// <summary>Own helipads and what happens on them.</summary>
    public IReadOnlyList<HelipadView> Helipads { get; init; } = [];

    /// <summary>Own airfields and what happens on them.</summary>
    public IReadOnlyList<AirfieldView> Airfields { get; init; } = [];

    /// <summary>Own jammers and the links that are broken.</summary>
    public JammingSnapshot Jamming { get; init; } = JammingSnapshot.Empty;

    /// <summary>The selected own units that have a rank.</summary>
    public RankSnapshot Ranks { get; init; } = RankSnapshot.Empty;

    /// <summary>The single selected own unit or building, as its crew sees it.</summary>
    public CrewDetail? Crew { get; init; }

    /// <summary>Targets, hits and the expected effect of the selection. Nothing without a selection.</summary>
    public AimSnapshot? Aim { get; init; }

    /// <summary>Wire and mines that the player knows, and the engineers that clear them.</summary>
    public ObstacleSnapshot Obstacles { get; init; } = ObstacleSnapshot.Empty;

    /// <summary>Own field defences that are built, repaired or camouflaged.</summary>
    public FieldWorkSnapshot FieldWork { get; init; } = FieldWorkSnapshot.Empty;

    /// <summary>Wrecks with steel that the player sees.</summary>
    public WreckSnapshot Wrecks { get; init; } = WreckSnapshot.Empty;

    public VfxPresentationMetrics VfxMetrics { get; }

    public DecalPresentationMetrics DecalMetrics { get; init; }
    public GroundMarkSnapshot GroundMarks { get; init; } = GroundMarkSnapshot.Empty;

    public StrategicOverlaySnapshot? StrategicOverlay { get; }

    public CombatGroupOperationalSnapshot? CombatGroups { get; }

    public PlayerHoverSummary? Hover { get; }

    public PlayerGuidanceSummary? Guidance { get; }
    public OperationsSnapshot? Operations { get; }
    public ActionableAlertSnapshot? Alerts { get; }

    public OperationsDiagnosisSnapshot? Diagnosis { get; init; }
    public OperationsCauseSnapshot? OperationsCauses { get; init; }

    public int InstanceCount => Instances.Length;

    public RenderInstanceList Instances { get; }

    /// <summary>What became different since the snapshot before. Null for snapshots that were put together by hand.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public InstanceChanges? Changes { get; init; }

    internal RenderInstance GetInstance(int index) => Instances[index];

    internal ref readonly InstanceCore GetCore(int index) => ref Instances.Core(index);
}
