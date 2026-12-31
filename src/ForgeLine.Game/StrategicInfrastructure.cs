using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum StrategicInfrastructureOperationalState : byte
{
    Operational = 1,
    Disabled = 2,
    Restoring = 3
}

public readonly record struct StrategicInfrastructure
{
    public StrategicInfrastructure(
        string key,
        LogisticsEdgeId logisticsEdge,
        AxisAlignedBounds navigationBlocker,
        bool restorable,
        uint restorationTicks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!logisticsEdge.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(logisticsEdge));
        }

        if (restorable && restorationTicks == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(restorationTicks));
        }

        Key = key;
        LogisticsEdge = logisticsEdge;
        NavigationBlocker = navigationBlocker;
        Restorable = restorable;
        RestorationTicks = restorationTicks;
    }

    public string Key { get; }

    public LogisticsEdgeId LogisticsEdge { get; }

    public AxisAlignedBounds NavigationBlocker { get; }

    public bool Restorable { get; }

    public uint RestorationTicks { get; }
}

public readonly record struct StrategicInfrastructureState(
    StrategicInfrastructureOperationalState State,
    uint RestorationProgressTicks)
{
    public bool IsOperational =>
        State == StrategicInfrastructureOperationalState.Operational;

    public static StrategicInfrastructureState Operational =>
        new(
            StrategicInfrastructureOperationalState.Operational,
            0);

    public static StrategicInfrastructureState Disabled =>
        new(
            StrategicInfrastructureOperationalState.Disabled,
            0);
}

internal enum StrategicInfrastructureRequestKind : byte
{
    Disable = 1,
    Restore = 2
}

internal readonly record struct StrategicInfrastructureRequest(
    EntityId Infrastructure,
    StrategicInfrastructureRequestKind Kind,
    SimulationTick SubmittedAtTick);

public readonly record struct StrategicInfrastructureMetrics(
    long DisableCount,
    long RestoreStartedCount,
    long RestoreCompletedCount,
    long RejectedRequestCount,
    int OperationalCount,
    int DisabledCount,
    int RestoringCount,
    NavigationVersion NavigationVersion,
    LogisticsNetworkVersion LogisticsVersion);

public sealed class DisableStrategicInfrastructureCommand
    : ISimulationCommand
{
    public DisableStrategicInfrastructureCommand(
        EntityId infrastructure,
        SimulationTick submittedAtTick)
    {
        if (!infrastructure.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(infrastructure));
        }

        Infrastructure = infrastructure;
        SubmittedAtTick = submittedAtTick;
    }

    public EntityId Infrastructure { get; }

    public SimulationTick SubmittedAtTick { get; }

    public bool Accepted { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.Entities.IsAlive(Infrastructure) ||
            !context.Entities.HasComponent<StrategicInfrastructure>(
                Infrastructure))
        {
            Accepted = false;
            return;
        }

        EntityId request =
            context.Entities.CreateEntity();
        context.Entities.AddComponent(
            request,
            new StrategicInfrastructureRequest(
                Infrastructure,
                StrategicInfrastructureRequestKind.Disable,
                SubmittedAtTick));
        Accepted = true;
    }
}

public sealed class RestoreStrategicInfrastructureCommand
    : ISimulationCommand
{
    public RestoreStrategicInfrastructureCommand(
        EntityId infrastructure,
        SimulationTick submittedAtTick)
    {
        if (!infrastructure.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(infrastructure));
        }

        Infrastructure = infrastructure;
        SubmittedAtTick = submittedAtTick;
    }

    public EntityId Infrastructure { get; }

    public SimulationTick SubmittedAtTick { get; }

    public bool Accepted { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.Entities.IsAlive(Infrastructure) ||
            !context.Entities.TryGetComponent(
                Infrastructure,
                out StrategicInfrastructure infrastructure) ||
            !infrastructure.Restorable ||
            context.Entities.HasComponent<BridgeCombat>(Infrastructure))
        {
            Accepted = false;
            return;
        }

        EntityId request =
            context.Entities.CreateEntity();
        context.Entities.AddComponent(
            request,
            new StrategicInfrastructureRequest(
                Infrastructure,
                StrategicInfrastructureRequestKind.Restore,
                SubmittedAtTick));
        Accepted = true;
    }
}

public sealed partial class StrategicInfrastructureSystem
    : ISimulationSystem
{
    private readonly LogisticsNetwork _logistics;
    private readonly TerrainWorld _terrain;
    private readonly HierarchicalNavigationSystem _navigation;
    private readonly AxisAlignedBounds[] _persistentObstacles;
    private readonly NavigationGridSettings _gridSettings;
    private readonly NavigationSectorSettings _sectorSettings;
    private readonly NavigationVersionTracker _navigationVersions = new();
    private readonly List<EntityId> _requests = new();
    private readonly List<EntityId> _infrastructure = new();
    private List<AxisAlignedBounds> _liveObstacles = new();
    private List<AxisAlignedBounds> _observedObstacles = new();
    private List<AxisAlignedBounds> _liveWalls = new();
    private List<AxisAlignedBounds> _observedWalls = new();
    private List<AxisAlignedBounds> _liveTraps = new(), _observedTraps = new(), _liveWire = new(), _observedWire = new();
    private List<AxisAlignedBounds> _livePosts = new();
    private List<AxisAlignedBounds> _observedPosts = new();
    private bool _initialized;
    private long _disableCount;
    private long _restoreStartedCount;
    private long _restoreCompletedCount;
    private long _rejectedRequestCount;
    private ulong _settlementGeometry;

    public SettlementBuildingState? SettlementBuildings { get; init; }
    public ulong SettlementNavigationPublications { get; private set; }

    public StrategicInfrastructureSystem(
        LogisticsNetwork logistics,
        TerrainWorld terrain,
        HierarchicalNavigationSystem navigation,
        IEnumerable<AxisAlignedBounds> persistentObstacles,
        NavigationGridSettings? gridSettings = null,
        NavigationSectorSettings? sectorSettings = null)
    {
        _logistics = logistics ??
            throw new ArgumentNullException(nameof(logistics));
        _terrain = terrain ??
            throw new ArgumentNullException(nameof(terrain));
        _navigation = navigation ??
            throw new ArgumentNullException(nameof(navigation));
        ArgumentNullException.ThrowIfNull(persistentObstacles);

        _persistentObstacles =
            persistentObstacles.ToArray();
        _gridSettings =
            gridSettings ?? new NavigationGridSettings();
        _sectorSettings =
            sectorSettings ?? new NavigationSectorSettings();
    }

    public SimulationPhase Phase =>
        SimulationPhase.OrderProcessing;

    public StrategicInfrastructureMetrics Metrics { get; private set; }

    /// <summary>Passages that do not carry heavy vehicles.</summary>
    public IReadOnlyCollection<AxisAlignedBounds> WeakBridges { get; init; } = [];

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        bool topologyChanged =
            ProcessRequests(context);

        topologyChanged |=
            AdvanceRestoration(context);

        topologyChanged |=
            RefreshStaticObstacles(context.Entities);
        topologyChanged |= SettlementBuildings is { } civil && civil.GeometryVersion != _settlementGeometry;

        if (!_initialized ||
            topologyChanged)
        {
            SynchronizeAuthoritativeTopology(context);
            _initialized = true;
        }

        UpdateMetrics(context);
    }

    private bool ProcessRequests(
        SimulationContext context)
    {
        _requests.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<StrategicInfrastructureRequest>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            _requests.Add(entity);
        }

        bool changed = false;

        for (int index = 0; index < _requests.Count; index++)
        {
            EntityId requestEntity =
                _requests[index];

            if (!context.Entities.TryGetComponent(
                    requestEntity,
                    out StrategicInfrastructureRequest request) ||
                !context.Entities.IsAlive(
                    request.Infrastructure) ||
                !context.Entities.TryGetComponent(
                    request.Infrastructure,
                    out StrategicInfrastructure infrastructure) ||
                !context.Entities.TryGetComponent(
                    request.Infrastructure,
                    out StrategicInfrastructureState state))
            {
                _rejectedRequestCount++;
                context.Entities.DestroyEntity(requestEntity);
                continue;
            }

            switch (request.Kind)
            {
                case StrategicInfrastructureRequestKind.Disable:
                    if (context.Entities.HasComponent<BridgeCombat>(request.Infrastructure))
                    { changed |= DisableCombatBridge(context, request.Infrastructure); break; }
                    if (state.State !=
                        StrategicInfrastructureOperationalState.Disabled)
                    {
                        context.Entities.SetComponent(
                            request.Infrastructure,
                            StrategicInfrastructureState.Disabled);
                        _disableCount++;
                        changed = true;
                    }

                    break;

                case StrategicInfrastructureRequestKind.Restore:
                    if (context.Entities.HasComponent<BridgeCombat>(request.Infrastructure) || !infrastructure.Restorable ||
                        state.State ==
                        StrategicInfrastructureOperationalState.Operational)
                    {
                        _rejectedRequestCount++;
                        break;
                    }

                    if (state.State !=
                        StrategicInfrastructureOperationalState.Restoring)
                    {
                        context.Entities.SetComponent(
                            request.Infrastructure,
                            new StrategicInfrastructureState(
                                StrategicInfrastructureOperationalState.Restoring,
                                0));
                        _restoreStartedCount++;
                    }

                    break;

                default:
                    _rejectedRequestCount++;
                    break;
            }

            context.Entities.DestroyEntity(requestEntity);
        }

        return changed;
    }

    private bool AdvanceRestoration(
        SimulationContext context)
    {
        _infrastructure.Clear();

        foreach (EntityId entity in
                 context.Entities.Query<
                     StrategicInfrastructure,
                     StrategicInfrastructureState>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            _infrastructure.Add(entity);
        }

        bool changed = false;

        for (int index = 0; index < _infrastructure.Count; index++)
        {
            EntityId entity =
                _infrastructure[index];
            StrategicInfrastructure infrastructure =
                context.Entities.GetComponent<StrategicInfrastructure>(
                    entity);
            StrategicInfrastructureState state =
                context.Entities.GetComponent<StrategicInfrastructureState>(
                    entity);

            if (state.State !=
                StrategicInfrastructureOperationalState.Restoring)
            {
                continue;
            }

            if (context.Entities.HasComponent<BridgeCombat>(entity))
            { changed |= AdvanceBridgeRestoration(context, entity, infrastructure, state); continue; }

            uint progress =
                checked(
                    state.RestorationProgressTicks + 1);

            if (progress >= infrastructure.RestorationTicks)
            {
                context.Entities.SetComponent(
                    entity,
                    StrategicInfrastructureState.Operational);
                _restoreCompletedCount++;
                changed = true;
            }
            else
            {
                context.Entities.SetComponent(
                    entity,
                    new StrategicInfrastructureState(
                        StrategicInfrastructureOperationalState.Restoring,
                        progress));
            }
        }

        return changed;
    }

    private bool RefreshStaticObstacles(EntityRegistry entities)
    {
        _observedObstacles.Clear();
        _observedWalls.Clear();
        _observedTraps.Clear();
        _observedWire.Clear();
        _observedPosts.Clear();
        foreach (EntityId entity in entities.Query<WorldTransform, SpatialPresence>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            SpatialPresence presence = entities.GetComponent<SpatialPresence>(entity);
            bool isPost = entities.TryGetComponent(entity, out ConveyorPiece conveyor);
            if (isPost && !conveyor.Placement.IsSupport)
                continue;
            FortificationKind fortification = Fortification.KindOf(entities, entity);
            if (presence.Metadata.Mobility != SpatialMobility.Static && fortification != FortificationKind.Wire)
            {
                continue;
            }

            WorldTransform transform = entities.GetComponent<WorldTransform>(entity);
            (fortification == FortificationKind.Wall ? _observedWalls : fortification == FortificationKind.TankTrap ? _observedTraps :
                fortification == FortificationKind.Wire ? _observedWire : isPost ? _observedPosts : _observedObstacles).Add(presence.CreateEntry(entity, transform).Bounds);
        }

        if (_liveObstacles.SequenceEqual(_observedObstacles) && _liveWalls.SequenceEqual(_observedWalls) &&
            _liveTraps.SequenceEqual(_observedTraps) && _liveWire.SequenceEqual(_observedWire) &&
            _livePosts.SequenceEqual(_observedPosts))
        {
            return false;
        }

        (_liveObstacles, _observedObstacles) = (_observedObstacles, _liveObstacles);
        (_liveWalls, _observedWalls) = (_observedWalls, _liveWalls);
        (_liveTraps, _observedTraps) = (_observedTraps, _liveTraps);
        (_liveWire, _observedWire) = (_observedWire, _liveWire);
        (_livePosts, _observedPosts) = (_observedPosts, _livePosts);
        return true;
    }

    public void RefreshConveyorNavigation(SimulationContext context)
    {
        RefreshStaticObstacles(context.Entities);
        SynchronizeAuthoritativeTopology(context);
    }

    public void RefreshRemovedStaticEntities(SimulationContext context)
    {
        bool changed = RefreshStaticObstacles(context.Entities);
        if (!_initialized || changed || SettlementBuildings is { } civil && civil.GeometryVersion != _settlementGeometry)
        {
            SynchronizeAuthoritativeTopology(context);
            _initialized = true;
        }
        UpdateMetrics(context);
    }

    public void RefreshSettlementNavigation(SimulationContext context)
    {
        if (SettlementBuildings is not { } civil || civil.GeometryVersion == _settlementGeometry) return;
        RefreshStaticObstacles(context.Entities);
        SynchronizeAuthoritativeTopology(context);
        _initialized = true;
        UpdateMetrics(context);
    }

    private void SynchronizeAuthoritativeTopology(
        SimulationContext context)
    {
        var blockers =
            new List<AxisAlignedBounds>(
                _persistentObstacles.Length +
                context.Entities.GetComponentCount<
                    StrategicInfrastructure>());
        if (SettlementBuildings is { } civil)
        {
            civil.FlushGeometry();
            blockers.EnsureCapacity(civil.StaticNavigationObstacles.Count + _liveObstacles.Count + 64);
            blockers.AddRange(civil.StaticNavigationObstacles);
            if (_settlementGeometry != civil.GeometryVersion) SettlementNavigationPublications++;
            _settlementGeometry = civil.GeometryVersion;
        }
        else blockers.AddRange(_persistentObstacles);
        blockers.AddRange(_liveObstacles);

        foreach (EntityId entity in
                 context.Entities.Query<
                     StrategicInfrastructure,
                     StrategicInfrastructureState>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            StrategicInfrastructure infrastructure =
                context.Entities.GetComponent<StrategicInfrastructure>(
                    entity);
            StrategicInfrastructureState state =
                context.Entities.GetComponent<StrategicInfrastructureState>(
                    entity);

            bool operational =
                state.State ==
                StrategicInfrastructureOperationalState.Operational;

            if (_logistics.TryGetEdge(
                    infrastructure.LogisticsEdge,
                    out LogisticsEdge edge) &&
                edge.Enabled != operational)
            {
                _logistics.SetEdgeEnabled(
                    infrastructure.LogisticsEdge,
                    operational);
            }

            if (!operational)
            {
                blockers.Add(
                    infrastructure.NavigationBlocker);
            }
        }

        NavigationVersion version =
            _navigationVersions.Invalidate();
        NavigationWorld world =
            NavigationWorld.Build(
                _terrain,
                blockers,
                _gridSettings,
                _sectorSettings,
                version,
                _liveWalls,
                _livePosts,
                _liveTraps,
                _liveWire,
                WeakBridges);
        _navigation.UpdateWorld(world);
    }

    private void UpdateMetrics(
        SimulationContext context)
    {
        int operational = 0;
        int disabled = 0;
        int restoring = 0;

        foreach (EntityId entity in
                 context.Entities.Query<StrategicInfrastructureState>())
        {
            StrategicInfrastructureState state =
                context.Entities.GetComponent<StrategicInfrastructureState>(
                    entity);

            switch (state.State)
            {
                case StrategicInfrastructureOperationalState.Operational:
                    operational++;
                    break;
                case StrategicInfrastructureOperationalState.Disabled:
                    disabled++;
                    break;
                case StrategicInfrastructureOperationalState.Restoring:
                    restoring++;
                    break;
            }
        }

        Metrics =
            new StrategicInfrastructureMetrics(
                _disableCount,
                _restoreStartedCount,
                _restoreCompletedCount,
                _rejectedRequestCount,
                operational,
                disabled,
                restoring,
                _navigation.World.Version,
                _logistics.Version);
    }
}
