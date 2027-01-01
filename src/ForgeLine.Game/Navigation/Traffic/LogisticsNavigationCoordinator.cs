using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

internal readonly record struct LogisticsNavigationActorState(
    EntityId Entity, MovementOrder OriginalOrder, ulong Generation, ulong RequestId, bool Active,
    ulong LastTick, ulong LastProgressTick, ulong LastReplanTick, ulong ReplanCount,
    NavigationTrafficAction LastAction, NavigationBlockReason LastReason);
internal sealed record LogisticsNavigationCheckpoint(
    int Revision, ulong Tick, LogisticsNavigationActorState[] Actors, PredictiveTrafficCheckpoint Traffic);
internal readonly record struct NavigationApprovedMotion(
    NavigationMotionInput Input, NavigationMotionProposal Proposal, int CurrentWaypoint, int UsedWaypoint, NavigationCheckedHorizon? Horizon = null);
internal sealed record LogisticsNavigationPlan(
    IReadOnlyList<NavigationApprovedMotion> Motions, bool Complete, int WorkConsumed, NavigationBlockReason Reason);

/// <summary>Simulation-thread coordinator. GroundMovement retains every transform/order commit.</summary>
internal sealed partial class LogisticsNavigationCoordinator
{
    // Four times the houses of a small map, which is what an 8 km map may have, and the units and buildings of a match.
    internal const int MaximumVehicles = 128, MaximumBodies = 4 * SettlementPlan.MaximumObstacles + 4096, MaximumLocalBodies = 128;
    // Streets of a real city have far more walls beside them than those of any compiled map.
    private const int CityObstacles = SettlementPlan.MaximumObstacles, MaximumLocalCityBodies = 1024;
    private const float CoarseCellMeters = 16, UnevenGroundMeters = 1;
    private const int MaximumHistory = 512, MaximumWaypoints = 4096;
    private readonly HierarchicalNavigationSystem _navigation;
    private readonly TerrainWorld _terrain;
    private readonly GroundMovementSystemOptions _movementOptions;
    private AxisAlignedBounds[] _authored;
    private bool _inCity;
    private NearbyObstacles? _nearbyAuthored;
    private readonly IReadOnlyList<AxisAlignedBounds> _authoredSource;
    private readonly SettlementBuildingState? _settlementBuildings;
    private readonly PredictiveTrafficPlanner _traffic = new();
    private readonly ContinuousNavigationMotionPlanner _motion;
    private readonly NavigationMotionArbitrator _arbitrator = new(MaximumVehicles, MaximumBodies);
    private readonly Dictionary<EntityId, LogisticsNavigationActorState> _actors = new();
    private readonly List<EntityId> _active = new(MaximumVehicles);
    private readonly Dictionary<EntityId, RouteCache> _routes = new();
    private readonly Dictionary<EntityId, NavigationMotionProposal> _diagnosticMotions = new();
    private readonly Dictionary<EntityId, NavigationDiagnosticReplan> _diagnosticReplans = new();
    private readonly Dictionary<EntityId, NavigationCheckedHorizon> _diagnosticHorizons = new();
    private bool DiagnosticObservationsEnabled { get; set; }
    internal void SetDiagnosticObservations(bool enabled)
    {
        DiagnosticObservationsEnabled = enabled;
        if (!enabled) { _diagnosticMotions.Clear(); _diagnosticReplans.Clear(); _diagnosticHorizons.Clear(); }
    }
    private NavigationWorld? _sourceWorld;
    private NavigationWorldSnapshot? _snapshot;
    private NavigationVehicleGeometry? _geometry;
    private readonly List<NavigationCollisionBody> _legacyEnvelopes = new(128);
    private bool _legacyComplete = true;
    private readonly List<NavigationCollisionBody> _protectedLogistics = new(MaximumVehicles);
    private readonly List<(Vector3 Projected, float Radius)> _protectedReach = new(MaximumVehicles);
    private bool _protectedComplete;
    private readonly List<NavigationCollisionBody> _physicalBodies = new(256);
    private readonly List<NavigationCollisionBody> _localBodies = new(MaximumLocalBodies);
    // Every unit of a tick that comes near a vehicle meets the same bodies, so they are put together once.
    private NavigationCollisionFrame? _protectedFrame;
    private int _legacyWork;
    private bool _overflow;
    private ulong _tick;

    internal NavigationIntegrationLimits Limits { get; } = new(
        262144, 32768, MaximumVehicles, 16 * 1024 * 1024, 16 * 1024 * 1024,
        25, 60, 3, MaximumVehicles, 128, 128);

    internal LogisticsNavigationCoordinator(HierarchicalNavigationSystem navigation, TerrainWorld terrain,
        GroundMovementSystemOptions movementOptions, IReadOnlyList<AxisAlignedBounds> authoredObstacles,
        SettlementBuildingState? settlementBuildings = null)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(movementOptions);
        ArgumentNullException.ThrowIfNull(authoredObstacles);
        _authoredSource = authoredObstacles;
        _settlementBuildings = settlementBuildings;
        TakeAuthored();
        // The measured ground of a real place is never flat over a braking distance. Without a tolerance a truck there
        // sees no farther than a few metres and crawls. Other maps keep the exact check that their balance rests on.
        bool fine = navigation.World.Grid.Settings.CellSizeMeters < CoarseCellMeters;
        _motion = new(new(MaximumWaypoints, 16, 24, 2, 12, fine ? UnevenGroundMeters : 0));
        _navigation = navigation; _terrain = terrain; _movementOptions = movementOptions;
        Limits.Validate();
    }

    internal static bool Controls(EntityRegistry entities, EntityId entity)
    {
        return entities.TryGetComponent(entity, out UnitIdentity identity) &&
            identity.Roles.Has(UnitRole.Truck) &&
            entities.TryGetComponent(entity, out NavigationRouteState route) &&
            route.OriginalOrder.Kind == MovementOrderKind.Strategic &&
            entities.TryGetComponent(entity, out MovementOrder direct) &&
            HierarchicalNavigationSystem.IsManagedWaypoint(direct, route) &&
            (!NavigationReadAdapter.TryCaptureVehicle(entities, entity, 0, out var observation) ||
                !NavigationPrecisionOwnership.IsPrecise(observation));
    }

    // Called before legacy movement; identification does not move or replace an order.
    internal void BeginTick(SimulationContext context)
    {
        var previouslyActive = _actors.Values.Where(static a => a.Active).Select(static a => a.Entity).ToHashSet();
        _tick = context.Tick.Value; _active.Clear(); _overflow = false;
        _diagnosticMotions.Clear(); _diagnosticHorizons.Clear();
        _legacyEnvelopes.Clear(); _legacyVetoes.Clear(); _physicalWaits.Clear(); _legacyComplete = true; _legacyWork = 0;
        _canRefresh = false; _mover = default;
        _protectedLogistics.Clear(); _protectedReach.Clear(); _protectedComplete = true; _protectedFrame = null;
        foreach (var key in _actors.Keys.ToArray())
        {
            if (!context.Entities.IsAlive(key)) { _actors.Remove(key); _routes.Remove(key); _diagnosticReplans.Remove(key); }
            else _actors[key] = _actors[key] with { Active = false, LastTick = _tick };
        }
        foreach (var entity in context.Entities.Query<WorldTransform, GroundMovementState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (IsLogisticsVehicle(context.Entities, entity))
            {
                if (_protectedLogistics.Count == MaximumVehicles ||
                    !context.Entities.TryGetComponent(entity, out SpatialPresence presence) ||
                    !NavigationMotionCapture.TryCaptureBody(context.Entities,
                        presence.CreateEntry(entity, context.Entities.GetComponent<WorldTransform>(entity)), out var body))
                    _protectedComplete = false;
                else
                {
                    _protectedLogistics.Add(body);
                    _protectedReach.Add((Vector3.Abs(Vector3.Transform(Vector3.UnitX, body.Pose.Rotation)) * body.HalfExtents.X +
                        Vector3.Abs(Vector3.Transform(Vector3.UnitY, body.Pose.Rotation)) * body.HalfExtents.Y +
                        Vector3.Abs(Vector3.Transform(Vector3.UnitZ, body.Pose.Rotation)) * body.HalfExtents.Z, body.HalfExtents.Length()));
                }
            }
            if (!Controls(context.Entities, entity)) continue;
            if (_active.Count == MaximumVehicles) { _overflow = true; continue; }
            var route = context.Entities.GetComponent<NavigationRouteState>(entity);
            ulong request = route.SourceRequest?.RequestId ?? 0;
            if (!_actors.TryGetValue(entity, out var actor))
            {
                if (_actors.Count == MaximumHistory) { _overflow = true; continue; }
                actor = new(entity, route.OriginalOrder, route.BoundSearch?.Binding.CommandGeneration ?? 1, request, true, _tick, _tick, 0, 0,
                    NavigationTrafficAction.Hold, NavigationBlockReason.Unknown);
            }
            else if (!previouslyActive.Contains(entity) || actor.OriginalOrder != route.OriginalOrder || actor.RequestId != request)
            {
                actor = actor with { OriginalOrder = route.OriginalOrder, Generation = route.BoundSearch?.Binding.CommandGeneration ?? checked(actor.Generation + 1),
                    RequestId = request, LastProgressTick = _tick, LastAction = NavigationTrafficAction.Hold };
                _routes.Remove(entity);
            }
            _actors[entity] = actor with { Active = true, LastTick = _tick };
            _active.Add(entity);
        }
        var live = _active.ToHashSet();
        foreach (var entity in _routes.Keys.Where(e => !live.Contains(e)).ToArray()) _routes.Remove(entity);
    }

    internal LogisticsNavigationPlan Prepare(SimulationContext context)
    {
        if (_overflow) return Unavailable(NavigationBlockReason.SearchWork);
        if (_active.Count == 0 && !_traffic.HasReservations)
            return new(Array.Empty<NavigationApprovedMotion>(), true, _legacyWork, NavigationBlockReason.None);
        EnsureWorld();
        return PrepareCaptured(context);
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_authored))]
    private void TakeAuthored()
    {
        _authored = _authoredSource.ToArray();
        _canRefresh = false;
        _nearbyAuthored = _authored.Length > NearbyObstacles.Threshold ? new(_authored) : null;
        _inCity = _authored.Length > CityObstacles;
    }

    private void EnsureWorld()
    {
        var world = _navigation.World;
        if (ReferenceEquals(world, _sourceWorld)) return;
        // A collapsed civil building must leave the collision snapshot as well as the route grid.
        TakeAuthored();
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        _snapshot = new(world, world.GetSectorGraph(capabilities), capabilities, _terrain,
            0, 1, NavigationModuleAvailability.NotConnected, [], []);
        _geometry = new(_snapshot, _terrain, 256, 1);
        _sourceWorld = world; _routes.Clear();
    }

    internal LogisticsNavigationCheckpoint CaptureState() => new(1, _tick,
        _actors.Values.OrderBy(static a => a.Entity).ToArray(), _traffic.CaptureState());

    internal void RestoreState(LogisticsNavigationCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (checkpoint.Revision != 1 || checkpoint.Actors is null || checkpoint.Actors.Length > MaximumHistory)
            throw new InvalidOperationException("Invalid logistics navigation checkpoint.");
        var actors = new Dictionary<EntityId, LogisticsNavigationActorState>();
        foreach (var actor in checkpoint.Actors)
            if (!actor.Entity.IsValid || actor.Generation == 0 || !actor.OriginalOrder.Issuer.IsSpecified ||
                !NavigationMotionCapture.Finite(actor.OriginalOrder.WorldTarget) || actor.LastTick > checkpoint.Tick ||
                actor.LastProgressTick > actor.LastTick || actor.LastReplanTick > actor.LastTick ||
                !Enum.IsDefined(actor.LastAction) || !Enum.IsDefined(actor.LastReason) || !actors.TryAdd(actor.Entity, actor))
                throw new InvalidOperationException("Invalid logistics navigation participant.");
        // Validate both domains before replacing either one.
        var validated = new PredictiveTrafficPlanner();
        validated.RestoreState(checkpoint.Traffic);
        _traffic.RestoreState(validated.CaptureState());
        _actors.Clear();
        foreach (var pair in actors) _actors.Add(pair.Key, pair.Value);
        _tick = checkpoint.Tick; _active.Clear(); _routes.Clear(); _diagnosticMotions.Clear(); _diagnosticReplans.Clear(); _diagnosticHorizons.Clear(); _overflow = false;
    }

    internal void ObserveCommit(SimulationContext context, in NavigationApprovedMotion accepted, bool progressed)
    {
        var binding = accepted.Input.Binding;
        if (!_actors.TryGetValue(binding.Requester, out var actor) || actor.Generation != binding.CommandGeneration ||
            actor.OriginalOrder != binding.OriginalOrder || actor.RequestId != binding.RequestId) return;
        if (DiagnosticObservationsEnabled && (_diagnosticMotions.Count < MaximumVehicles || _diagnosticMotions.ContainsKey(binding.Requester)))
        {
            _diagnosticMotions[binding.Requester] = accepted.Proposal;
            if (accepted.Horizon is { } horizon) _diagnosticHorizons[binding.Requester] = horizon;
        }
        actor = actor with { LastTick = context.Tick.Value, LastAction = accepted.Input.Traffic.Action,
            LastReason = accepted.Proposal.Reason, LastProgressTick = progressed ? context.Tick.Value : actor.LastProgressTick };
        // Expected FIFO/passage waits are not failed searches. An active escape keeps its route.
        if (context.Tick.Value - actor.LastProgressTick >= (ulong)Limits.RetryIntervalTicks &&
            context.Tick.Value - actor.LastReplanTick >= (ulong)Limits.RetryIntervalTicks &&
            accepted.Input.Traffic.Availability == NavigationModuleAvailability.Available &&
            accepted.Input.Traffic.Action != NavigationTrafficAction.Recovery &&
            accepted.Proposal.End == accepted.Proposal.Start &&
            accepted.Proposal.Reason is NavigationBlockReason.MovingVehicle or NavigationBlockReason.StaticObstacle or NavigationBlockReason.Terrain &&
            _navigation.TryRequestTrafficReplan(context, binding))
        {
            actor = actor with { LastReplanTick = context.Tick.Value, ReplanCount = checked(actor.ReplanCount + 1) };
            if (DiagnosticObservationsEnabled && (_diagnosticReplans.Count < MaximumHistory || _diagnosticReplans.ContainsKey(binding.Requester)) &&
                context.Entities.TryGetComponent(binding.Requester, out NavigationPendingPath pending))
                _diagnosticReplans[binding.Requester] = new(
                    new(NavigationModuleAvailability.Available, context.Tick, new(pending.Request.NavigationVersion, _snapshot?.Revision.Costs ?? 0)),
                    binding.Requester, binding.RequestId, pending.Request.RequestId, pending.OriginalOrder,
                    accepted.Proposal.Reason, actor.ReplanCount);
        }
        _actors[binding.Requester] = actor;
    }

    private static LogisticsNavigationPlan Unavailable(NavigationBlockReason reason, int work = 0) =>
        new(Array.Empty<NavigationApprovedMotion>(), false, work, reason);
    private sealed record RouteCache(NavigationPath Path, NavigationWorldSnapshot Snapshot,
        NavigationVehicleProfile Profile, ulong RequestId, NavigationRouteProposal Proposal);
}
