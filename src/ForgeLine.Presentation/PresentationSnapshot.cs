using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

public sealed class PresentationSnapshot
{
    private readonly RenderInstance[] _instances;

    [System.Text.Json.Serialization.JsonIgnore]
    public ChunkDecorationSnapshot? ChunkDecorations { get; init; }

    public NavigationDiagnosticSnapshot? NavigationDiagnosis { get; init; }
    public MatchDebriefSummary? MatchDebrief { get; init; }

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
        : this(instances.ToArray(), tick, tickDuration, simulationEntityCount, intelligence, sessionId, playerExperience, placementPreview, debug, construction, simulationDiagnostics, playerActions, vfxMetrics, strategicOverlay, combatGroups, hover, guidance, operations, alerts)
    {
    }

    // Only extraction transfers a fresh, unaliased array; readers can retain it indefinitely.
    internal PresentationSnapshot(
        RenderInstance[] ownedInstances,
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
        _instances = ownedInstances;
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

    public SelectedSightSnapshot? SelectedSight { get; init; }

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

    public int InstanceCount => _instances.Length;

    public ReadOnlySpan<RenderInstance> Instances => _instances;

    internal ref readonly RenderInstance GetInstance(int index) => ref _instances[index];
}
