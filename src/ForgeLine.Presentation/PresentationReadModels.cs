using System.Collections.ObjectModel;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum PlacementPreviewFreshness : byte
{
    Unavailable = 0,
    Current = 1,
    Stale = 2
}

public readonly record struct BuildingPlacementPreviewRequest(
    ulong RequestId,
    PlayerId Issuer,
    BuildingId BuildingId,
    Vector3 RequestedPosition,
    BuildingOrientation Orientation,
    Vector3? LineEnd = null);

public readonly record struct BuildingPlacementPreviewReadModel(
    ulong RequestId,
    SimulationTick CompletedTick,
    BuildingPlacementPreview Preview,
    IReadOnlyList<BuildingPlacementPreview>? Line = null,
    FortificationRouteImpact RouteImpact = default,
    AirCover? AirCover = null)
{
    /// <summary>Only while the player looks for a place for an airfield.</summary>
    public AirfieldPlacementHelp? Airfield { get; init; }
}

internal readonly record struct PresentationInteractionRequestSnapshot(
    IReadOnlyList<EntityId> SelectedEntities,
    BuildingPlacementPreviewRequest? PlacementRequest,
    bool DebugEnabled,
    DebugOverlayCategory DebugCategories,
    float DebugPlaneHeight,
    StrategicOverlayMode StrategicOverlay,
    EntityId HoveredEntity,
    SimulationSessionId HoverSessionId,
    bool OperationsOpen = false, bool NavigationDiagnosticsOpen = false, NotificationPreferences? Notifications = null,
    ulong Revision = 0, bool MapOpen = false, LiftPreviewRequest? Lift = null, FlightPreviewRequest? Flight = null);

public sealed class PresentationInteractionState
{
    private readonly object _gate = new();
    private ulong _revision;

    /// <summary>Rises only when a request changed, so a paused match is extracted again only when needed.</summary>
    public ulong Revision { get { lock (_gate) return _revision; } }

    // The caller holds the gate.
    private void Assign<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        _revision++;
    }

    private NotificationPreferences _notifications = NotificationPreferences.Default;
    public void SetNotificationPreferences(NotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences); preferences.Validate();
        lock (_gate) Assign(ref _notifications, preferences);
    }
    private EntityId[] _selectedEntities = [];
    private BuildingPlacementPreviewRequest? _placementRequest;
    private bool _debugEnabled;
    private DebugOverlayCategory _debugCategories =
        DebugOverlayCategory.All;
    private float _debugPlaneHeight;
    private StrategicOverlayMode _strategicOverlay;
    private ulong _nextPlacementRequestId = 1;
    private EntityId _hoveredEntity;
    private SimulationSessionId _hoverSessionId;
    private bool _operationsOpen;
    private bool _mapOpen;
    public void SetMapOpen(bool open)
    { lock (_gate) Assign(ref _mapOpen, open); }
    private LiftPreviewRequest? _lift;
    /// <summary>The place under the pointer while the player chooses where helicopters land.</summary>
    public void SetLiftPreview(LiftPreviewRequest? request)
    { lock (_gate) Assign(ref _lift, request); }
    private FlightPreviewRequest? _flight;
    /// <summary>The task and the place while the player plans what aircraft do.</summary>
    public void SetFlightPreview(FlightPreviewRequest? request)
    { lock (_gate) Assign(ref _flight, request); }
    private bool _navigationDiagnosticsOpen;
    public void SetNavigationDiagnosticsOpen(bool open)
    { lock (_gate) Assign(ref _navigationDiagnosticsOpen, open); }
    private ConstructionTemplatePreviewRequest? _templateRequest;
    public void SetTemplateRequest(ConstructionTemplatePreviewRequest? request)
    { lock (_gate) Assign(ref _templateRequest, request); }
    public ConstructionTemplatePreviewRequest? CaptureTemplateRequest()
    { lock (_gate) return _templateRequest; }
    private ConveyorPreviewRequest? _conveyorRequest;
    public void SetConveyorRequest(ConveyorPreviewRequest? request)
    { lock (_gate) Assign(ref _conveyorRequest, request); }
    public ConveyorPreviewRequest? CaptureConveyorRequest()
    { lock (_gate) return _conveyorRequest; }

    public void SetOperationsOpen(bool open)
    {
        lock (_gate) Assign(ref _operationsOpen, open);
    }

    public void SetHover(EntityId entity, SimulationSessionId sessionId)
    {
        lock (_gate)
        {
            Assign(ref _hoveredEntity, entity);
            Assign(ref _hoverSessionId, sessionId);
        }
    }

    public void SetSelection(
        IReadOnlyCollection<EntityId> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);

        lock (_gate)
        {
            if (_selectedEntities.SequenceEqual(entities)) return;
            _selectedEntities =
                entities.ToArray();
            _revision++;
        }
    }

    public ulong RequestPlacementPreview(
        PlayerId issuer,
        BuildingId buildingId,
        Vector3 requestedPosition,
        BuildingOrientation orientation,
        Vector3? lineEnd = null)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        if (!buildingId.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(buildingId));
        }

        if (!float.IsFinite(requestedPosition.X) ||
            !float.IsFinite(requestedPosition.Y) ||
            !float.IsFinite(requestedPosition.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(requestedPosition));
        }

        if (lineEnd is { } end && !(float.IsFinite(end.X) && float.IsFinite(end.Y) && float.IsFinite(end.Z)))
        {
            throw new ArgumentOutOfRangeException(nameof(lineEnd));
        }

        if (!Enum.IsDefined(orientation))
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }

        lock (_gate)
        {
            ulong requestId = _nextPlacementRequestId++;

            if (requestId == 0)
            {
                throw new OverflowException(
                    "Placement preview request identifier space has been exhausted.");
            }

            _placementRequest =
                new BuildingPlacementPreviewRequest(
                    requestId,
                    issuer,
                    buildingId,
                    requestedPosition,
                    orientation,
                    lineEnd);
            _revision++;

            return requestId;
        }
    }

    public void ClearPlacementPreview()
    {
        lock (_gate)
        {
            Assign(ref _placementRequest, null);
        }
    }

    public void SetDebugState(
        bool enabled,
        float planeHeight) =>
        SetDebugState(
            new DebugOverlayView(
                enabled,
                DebugOverlayCategory.All),
            planeHeight);

    public void SetDebugState(
        in DebugOverlayView view,
        float planeHeight)
    {
        if (!float.IsFinite(planeHeight))
        {
            throw new ArgumentOutOfRangeException(nameof(planeHeight));
        }

        if ((view.Categories &
             ~DebugOverlayCategory.All) !=
            0)
        {
            throw new ArgumentOutOfRangeException(nameof(view));
        }

        lock (_gate)
        {
            Assign(ref _debugEnabled, view.Enabled);
            Assign(ref _debugCategories, view.EffectiveCategories);
            // The plane follows the camera and matters only to the debug overlay.
            if (view.Enabled) Assign(ref _debugPlaneHeight, planeHeight);
            else _debugPlaneHeight = planeHeight;
        }
    }

    public void SetStrategicOverlay(
        StrategicOverlayMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        lock (_gate)
        {
            Assign(ref _strategicOverlay, mode);
        }
    }

    internal PresentationInteractionRequestSnapshot Capture()
    {
        lock (_gate)
        {
            return new PresentationInteractionRequestSnapshot(
                Array.AsReadOnly(
                    _selectedEntities.ToArray()),
                _placementRequest,
                _debugEnabled,
                _debugEnabled
                    ? _debugCategories
                    : DebugOverlayCategory.None,
                _debugPlaneHeight,
                _strategicOverlay,
                _hoveredEntity,
                _hoverSessionId,
                _operationsOpen, _navigationDiagnosticsOpen, _notifications, _revision, _mapOpen, _lift, _flight);
        }
    }
}

public sealed class PresentationDebugSnapshot
{
    private readonly IReadOnlyList<TacticalCombatDebugEntry> _tacticalEntries;
    private readonly IReadOnlyList<IntelligenceSensorDebugEntry> _intelligenceSensors;
    private readonly IReadOnlyList<SkirmishOpponentDebugReadModel> _opponents;
    private readonly IReadOnlyDictionary<
        string,
        StrategicInfrastructureOperationalState> _crossingStates;

    public PresentationDebugSnapshot(
        GroundMovementDebugSnapshot movement,
        FormationMovementDebugSnapshot formation,
        NavigationWorld navigationWorld,
        NavigationPath? navigationPath,
        SpatialIndexDebugSnapshot spatial,
        BuildingConstructionDebugSnapshot? construction,
        ResourceExtractionDebugSnapshot? resources,
        LogisticsNetworkDebugSnapshot? logistics,
        CargoTransportDebugSnapshot? cargoTransport,
        AutomatedDistributionDebugSnapshot? distribution,
        LogisticsCapacityDebugSnapshot? logisticsCapacity,
        BattlefieldSupplyDebugSnapshot? battlefieldSupply,
        CombatDebugSnapshot? combat,
        ArtilleryDebugSnapshot? artillery,
        CombatReadinessDebugSnapshot? readiness,
        IReadOnlyList<TacticalCombatDebugEntry> tacticalEntries,
        TacticalCombatMetrics tacticalMetrics,
        AutomaticResupplyDecisionMetrics resupplyDecisionMetrics,
        IReadOnlyList<IntelligenceSensorDebugEntry> intelligenceSensors,
        BattlefieldIntelligenceMetrics intelligenceMetrics,
        IReadOnlyList<SkirmishOpponentDebugReadModel> opponents,
        IReadOnlyDictionary<
            string,
            StrategicInfrastructureOperationalState> crossingStates)
    {
        Movement = movement;
        Formation = formation;
        NavigationWorld =
            navigationWorld ??
            throw new ArgumentNullException(nameof(navigationWorld));
        NavigationPath = navigationPath;
        Spatial = spatial;
        Construction = construction;
        Resources = resources;
        Logistics = logistics;
        CargoTransport = cargoTransport;
        Distribution = distribution;
        LogisticsCapacity = logisticsCapacity;
        BattlefieldSupply = battlefieldSupply;
        Combat = combat;
        Artillery = artillery;
        Readiness = readiness;
        TacticalMetrics = tacticalMetrics;
        ResupplyDecisionMetrics = resupplyDecisionMetrics;
        IntelligenceMetrics = intelligenceMetrics;

        _tacticalEntries =
            Array.AsReadOnly(
                tacticalEntries.ToArray());
        _intelligenceSensors =
            Array.AsReadOnly(
                intelligenceSensors.ToArray());
        _opponents =
            Array.AsReadOnly(
                opponents.ToArray());
        _crossingStates =
            new ReadOnlyDictionary<
                string,
                StrategicInfrastructureOperationalState>(
                    crossingStates.ToDictionary(
                        static pair => pair.Key,
                        static pair => pair.Value,
                        StringComparer.Ordinal));
    }

    public GroundMovementDebugSnapshot Movement { get; }

    public FormationMovementDebugSnapshot Formation { get; }

    public NavigationWorld NavigationWorld { get; }

    public NavigationPath? NavigationPath { get; }

    public SpatialIndexDebugSnapshot Spatial { get; }

    public BuildingConstructionDebugSnapshot? Construction { get; }

    public ResourceExtractionDebugSnapshot? Resources { get; }

    public LogisticsNetworkDebugSnapshot? Logistics { get; }

    public CargoTransportDebugSnapshot? CargoTransport { get; }

    public AutomatedDistributionDebugSnapshot? Distribution { get; }

    public LogisticsCapacityDebugSnapshot? LogisticsCapacity { get; }

    public BattlefieldSupplyDebugSnapshot? BattlefieldSupply { get; }

    public CombatDebugSnapshot? Combat { get; }

    public ArtilleryDebugSnapshot? Artillery { get; }

    public CombatReadinessDebugSnapshot? Readiness { get; }

    public IReadOnlyList<TacticalCombatDebugEntry> TacticalEntries =>
        _tacticalEntries;

    public TacticalCombatMetrics TacticalMetrics { get; }

    public AutomaticResupplyDecisionMetrics ResupplyDecisionMetrics { get; }

    public IReadOnlyList<IntelligenceSensorDebugEntry> IntelligenceSensors =>
        _intelligenceSensors;

    public BattlefieldIntelligenceMetrics IntelligenceMetrics { get; }

    public IReadOnlyList<SkirmishOpponentDebugReadModel> Opponents =>
        _opponents;

    public IReadOnlyDictionary<
        string,
        StrategicInfrastructureOperationalState> CrossingStates =>
        _crossingStates;
}

public sealed class PresentationExtractionContext
{
    public PresentationExtractionContext(
        MatchRuntime scenario,
        PlayerId player,
        PresentationInteractionState interaction,
        PlayerCommandGateway commands)
    {
        Scenario =
            scenario ??
            throw new ArgumentNullException(nameof(scenario));

        if (!player.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(player));
        }

        Player = player;
        Interaction =
            interaction ??
            throw new ArgumentNullException(nameof(interaction));
        Commands =
            commands ??
            throw new ArgumentNullException(nameof(commands));

        if (commands.SessionId !=
            scenario.Simulation.SessionId)
        {
            throw new ArgumentException(
                "Presentation extraction and command delivery must use the same simulation session.",
                nameof(commands));
        }

        Side = scenario.Initialization.Bases.TryGetValue(player, out SkirmishStartingBase startingBase)
            ? startingBase
            : throw new ArgumentOutOfRangeException(nameof(player), "Player is not part of the match.");
    }

    public MatchRuntime Scenario { get; }

    public PlayerId Player { get; }

    public SkirmishStartingBase Side { get; }

    public PresentationInteractionState Interaction { get; }

    // What can be built changes only with the stock of the command core. Used only inside the tick.
    internal PlayerConstructionActionReadModel[]? ConstructionActions { get; set; }

    internal (ulong Stock, bool Free, int Locked) ConstructionActionsFor { get; set; }

    public PlayerCommandGateway Commands { get; }
}
