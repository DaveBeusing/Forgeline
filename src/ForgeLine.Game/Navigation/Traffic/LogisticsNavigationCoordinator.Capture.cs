using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

internal sealed partial class LogisticsNavigationCoordinator
{
    private readonly record struct Candidate(NavigationVehicleObservation Vehicle, NavigationOrderBinding Binding,
        NavigationRouteProposal Route, float MaximumSpeed, bool CanMove);
    /// <summary>Bodies of the whole world in <see cref="_physicalBodies"/>, valid until the next capture.</summary>
    private readonly record struct PhysicalCapture(AxisAlignedBounds Coverage, bool IsComplete, float MaximumSpeed, int Work);

    private LogisticsNavigationPlan PrepareCaptured(SimulationContext context)
    {
        var snapshot = _snapshot!;
        var physical = CapturePhysical(context, snapshot, Limits.WorkPerTick - _legacyWork);
        int consumed = _legacyWork + physical.Work;
        if (!physical.IsComplete) return Unavailable(NavigationBlockReason.MissingGeometry, consumed);
        var world = new NavigationCollisionFrame(snapshot, context.Tick.Value, physical.Coverage, true,
            CollectionsMarshal.AsSpan(_physicalBodies), MaximumBodies);
        var candidates = new Candidate[_active.Count];
        var observations = new NavigationVehicleObservation[_active.Count];
        var intents = new NavigationTrafficIntent[_active.Count];
        var probes = new List<NavigationPassageProbe>(_active.Count * 4);
        var neighborhoods = new Dictionary<EntityId, NavigationCollisionFrame>();
        for (int i = 0; i < _active.Count; i++)
        {
            if (!NavigationMotionCapture.Spend(Limits.WorkPerTick, ref consumed)) return Unavailable(NavigationBlockReason.SearchWork, consumed);
            var entity = _active[i];
            if (!NavigationMotionCapture.TryCaptureVehicle(context.Entities, entity, _movementOptions, out var vehicle) ||
                !context.Entities.TryGetComponent(entity, out NavigationRouteState route) ||
                route.SourceRequest is not { } source || source.Requester != entity || source.RequestId == 0 ||
                source.Destination != route.OriginalOrder.WorldTarget || source.NavigationVersion != snapshot.Revision.Geometry ||
                route.Path.Version != snapshot.Revision.Geometry || source.Capabilities != snapshot.Capabilities ||
                !new NavigationPose(source.Start, route.StartRotation).IsValid)
                return Unavailable(NavigationBlockReason.StaleSnapshot, consumed);
            if (!snapshot.Grid.TryWorldToCell(vehicle.Pose.Position, out _)) return Unavailable(NavigationBlockReason.OutsideWorld, consumed);
            var actor = _actors[entity];
            var binding = new NavigationOrderBinding(entity, route.OriginalOrder, source.RequestId, actor.Generation,
                vehicle.DockVisit?.Generation ?? 0, vehicle.QueueEntry?.Generation ?? 0);
            if (!NavigationPrecisionOwnership.Matches(vehicle, binding) || !TryAdaptRoute(entity, route, vehicle.Profile,
                snapshot, context.Entities.GetComponent<GroundMovement>(entity).StopRadius, ref consumed, out var adapted)) return Unavailable(NavigationBlockReason.StaleSnapshot, consumed);
            var (maximum, canMove) = CaptureConstraints(context, entity, vehicle.Profile.MaximumSpeed);
            if (!float.IsFinite(maximum) || maximum < 0) return Unavailable(NavigationBlockReason.Unknown, consumed);
            candidates[i] = new(vehicle, binding, adapted, maximum, canMove);
            observations[i] = vehicle;
            int waypoint = route.NextWaypointIndex - 1;
            intents[i] = new(binding, vehicle.DirectOrder!.Value.WorldTarget, maximum, canMove, adapted, waypoint);
            Vector3 probeStart = vehicle.Pose.Position;
            float probeRemaining = MathF.Max(snapshot.Grid.Settings.CellSizeMeters, maximum * Limits.PlanningHorizonSeconds);
            for (int probeIndex = waypoint, segment = 0; probeRemaining > 0 && probeIndex < adapted.Waypoints.Count; probeIndex++, segment++)
            {
                if (segment == 16) return Unavailable(NavigationBlockReason.SearchWork, consumed);
                Vector3 target = adapted.Waypoints[probeIndex];
                float distance = new Vector2(target.X - probeStart.X, target.Z - probeStart.Z).Length();
                if (!float.IsFinite(distance)) return Unavailable(NavigationBlockReason.Unknown, consumed);
                probes.Add(new(probeStart, target, probeRemaining,
                    2 * (vehicle.Profile.HalfExtents.X + vehicle.Profile.ClearanceMeters)));
                probeRemaining -= distance;
                probeStart = target;
            }
            // Current-pose occupancy is the planning model; active participants have
            // separate copied kinematic predictions. Every actual move is later
            // checked against held source poses and all prior accepted swept bodies.
            var local = CaptureNeighborhood(physical, vehicle, context.Tick, ref consumed);
            if (local is null) return Unavailable(NavigationBlockReason.SearchWork, consumed);
            neighborhoods.Add(entity, local);
        }
        var passageCapture = NavigationPassageDiscovery.Capture(snapshot, CollectionsMarshal.AsSpan(probes), Limits.WorkPerTick - consumed);
        consumed += passageCapture.WorkConsumed;
        if (!passageCapture.Complete) return Unavailable(NavigationBlockReason.SearchWork, consumed);
        var reservations = CaptureServiceReservations(context, ref consumed, out bool reservationsComplete);
        if (!reservationsComplete) return Unavailable(NavigationBlockReason.MissingGeometry, consumed);
        var frame = new NavigationTrafficFrame(context.Tick, world, true, observations,
            reservations, Limits, passageCapture.Passages.ToArray(), neighborhoods);
        var physicalWaits = new List<NavigationPhysicalWait>(_physicalWaits.Count);
        foreach (var observation in _physicalWaits.Values)
        {
            if (Limits.WorkPerTick - consumed < 2) return Unavailable(NavigationBlockReason.SearchWork, consumed);
            consumed += 2;
            if (observation.Tick != context.Tick || observation.Revision != snapshot.Revision ||
                !NavigationMotionCapture.TryCaptureVehicle(context.Entities, observation.Owner.Entity, _movementOptions, out var owner) ||
                !NavigationMotionCapture.TryCaptureVehicle(context.Entities, observation.Blocker.Entity, _movementOptions, out var blocker) ||
                !SamePhysicalWaitOwner(owner, observation.Owner) || blocker != observation.Blocker) continue;
            physicalWaits.Add(observation with { Owner = owner });
        }
        CaptureBlockedServiceWaits(context, frame, candidates, physicalWaits, ref consumed);
        var directives = _traffic.PlanBatch(frame, intents, _geometry!, Limits.PlanningHorizonSeconds,
            Limits.WorkPerTick - consumed, out int trafficWork, CollectionsMarshal.AsSpan(physicalWaits));
        consumed += trafficWork;
        return PlanMotion(context, frame, candidates, directives, consumed);
    }

    private static bool SamePhysicalWaitOwner(in NavigationVehicleObservation current, in NavigationVehicleObservation observed) =>
        current with { Movement = observed.Movement } == observed;

    private PhysicalCapture CapturePhysical(SimulationContext context, NavigationWorldSnapshot snapshot, int allowance)
    {
        var bodies = _physicalBodies;
        bool complete = _legacyComplete;
        int consumed = 0;
        float maximumSpeed = 0;
        var bounds = snapshot.WorldBounds;
        var coverage = new AxisAlignedBounds(new(bounds.Minimum.X, bounds.Minimum.Y - 1024, bounds.Minimum.Z),
            new(bounds.Maximum.X, bounds.Maximum.Y + 1024, bounds.Maximum.Z));
        if (!TryRefreshEntities(context, allowance, ref consumed, ref maximumSpeed))
            complete &= CaptureEntities(context, allowance, ref consumed, ref maximumSpeed);
        var nearby = _nearbyAuthored?.Collect();
        for (int n = 0; n < (nearby?.Count ?? _authored.Length); n++)
        {
            if (!NavigationMotionCapture.Spend(allowance, ref consumed) || bodies.Count == MaximumBodies)
            { complete = false; break; }
            int i = nearby?[n] ?? n;
            NavigationCollisionBody body = AuthoredBody(snapshot, coverage, i);
            if (!NavigationMotionCapture.IsValid(body)) { complete = false; continue; }
            bodies.Add(body);
        }
        foreach (var envelope in _legacyEnvelopes)
        {
            if (!NavigationMotionCapture.Spend(allowance, ref consumed) || bodies.Count == MaximumBodies)
            { complete = false; break; }
            bodies.Add(envelope);
        }
        if (!float.IsFinite(maximumSpeed)) complete = false;
        return new(coverage, complete, maximumSpeed, consumed);
    }

    /// <summary>Units move one after another, so between two captures of a tick only few bodies change.</summary>
    private readonly record struct MovingBody(float Speed, Vector3 Position, bool NeedsAuthored);

    private readonly List<MovingBody> _moving = [];
    private readonly List<EntityId> _changed = [];
    private int _entityBodies, _entityWork;
    private bool _canRefresh;
    private EntityId _mover;

    /// <summary>Whoever moves an entity during the step says so before it does.</summary>
    internal void ObserveChange(EntityId entity)
    {
        _mover = entity;
        if (_canRefresh) _changed.Add(entity);
    }

    private bool CaptureEntities(SimulationContext context, int allowance, ref int consumed, ref float maximumSpeed)
    {
        var bodies = _physicalBodies;
        bool complete = true;
        bodies.Clear(); _moving.Clear();
        _nearbyAuthored?.Clear();
        foreach (var entity in context.Entities.Query<WorldTransform, SpatialPresence>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!NavigationMotionCapture.Spend(allowance, ref consumed) || bodies.Count == MaximumBodies)
            { complete = false; break; }
            var transform = context.Entities.GetComponent<WorldTransform>(entity);
            var presence = context.Entities.GetComponent<SpatialPresence>(entity);
            if (presence.Metadata.Mobility is SpatialMobility.Passable or SpatialMobility.Airborne) continue;
            // Recapture from current components after legacy movement, never certify an old spatial entry.
            if (!NavigationMotionCapture.TryCaptureBody(context.Entities, presence.CreateEntry(entity, transform), out var body))
            { complete = false; continue; }
            bodies.Add(body);
            var moving = Observe(context.Entities, entity, transform.Position, body);
            _moving.Add(moving);
            maximumSpeed = MathF.Max(maximumSpeed, moving.Speed);
            if (moving.NeedsAuthored) _nearbyAuthored?.Add(moving.Position);
        }
        _entityBodies = bodies.Count;
        _entityWork = consumed;
        // Whoever is being moved right now may still change without another word.
        _changed.Clear();
        if (_mover.IsValid) _changed.Add(_mover);
        _canRefresh = complete;
        return complete;
    }

    private MovingBody Observe(EntityRegistry entities, EntityId entity, Vector3 position, in NavigationCollisionBody body)
    {
        float speed = body.Velocity.Length();
        if (!entities.TryGetComponent(entity, out GroundMovement movement)) return new(speed, position, false);
        // In a city the walls around all other units would use up the work of the step. Only trucks look at them.
        return new(MathF.Max(movement.MaximumSpeed, speed), position, !_inCity || IsLogisticsVehicle(entities, entity));
    }

    /// <summary>Brings the last capture of this tick up to date. It costs the same work as a new one, so the limits stay the same.</summary>
    private bool TryRefreshEntities(SimulationContext context, int allowance, ref int consumed, ref float maximumSpeed)
    {
        if (!_canRefresh || _entityWork > allowance) return false;
        var bodies = _physicalBodies;
        foreach (EntityId entity in _changed)
        {
            if (!context.Entities.TryGetComponent(entity, out WorldTransform transform) ||
                !context.Entities.TryGetComponent(entity, out SpatialPresence presence)) return _canRefresh = false;
            int place = PlaceOf(NavigationReadAdapter.GetObstacleIdentity(entity));
            bool left = presence.Metadata.Mobility is SpatialMobility.Passable or SpatialMobility.Airborne;
            if (left && place < 0) continue;
            if (left || place < 0 || !NavigationMotionCapture.TryCaptureBody(context.Entities, presence.CreateEntry(entity, transform), out var body))
                return _canRefresh = false;
            bodies[place] = body;
            _moving[place] = Observe(context.Entities, entity, transform.Position, body);
        }
        if (_changed.Count > 1) _changed.RemoveRange(0, _changed.Count - 1);
        bodies.RemoveRange(_entityBodies, bodies.Count - _entityBodies);
        consumed = _entityWork;
        _nearbyAuthored?.Clear();
        foreach (ref readonly MovingBody moving in CollectionsMarshal.AsSpan(_moving))
        {
            maximumSpeed = MathF.Max(maximumSpeed, moving.Speed);
            if (moving.NeedsAuthored) _nearbyAuthored?.Add(moving.Position);
        }
        return true;
    }

    // The bodies of entities lie in the order of their identities.
    private int PlaceOf(in NavigationObstacleIdentity identity)
    {
        int first = 0, last = _entityBodies - 1;
        while (first <= last)
        {
            int middle = (first + last) / 2;
            NavigationObstacleIdentity found = _physicalBodies[middle].Identity;
            if (found.Value == identity.Value) return found.Generation == identity.Generation ? middle : -1;
            if (found.Value < identity.Value) first = middle + 1; else last = middle - 1;
        }
        return -1;
    }

    private NavigationCollisionBody AuthoredBody(NavigationWorldSnapshot snapshot, in AxisAlignedBounds coverage, int index)
    {
        AxisAlignedBounds authored = _authored[index];
        float clearance = snapshot.Grid.Settings.StaticObstacleClearanceMeters;
        return new(new(NavigationObstacleSource.AuthoredGeometry, (ulong)index + 1, snapshot.Revision.Geometry.Value),
            NavigationObstacleKind.Structure, new(new Vector3(authored.Center.X, coverage.Center.Y, authored.Center.Z), Quaternion.Identity),
            new Vector3(MathF.Max(0.001f, authored.Extents.X + clearance), coverage.Extents.Y,
                MathF.Max(0.001f, authored.Extents.Z + clearance)), Vector3.Zero);
    }

    /// <summary>The bodies around a vehicle, standing where they are now. Null when the work of the step is used up.</summary>
    private NavigationCollisionFrame? CaptureNeighborhood(PhysicalCapture physical,
        in NavigationVehicleObservation vehicle, SimulationTick tick, ref int consumed, bool onlyComplete = false)
    {
        float radius = MathF.Max(24, vehicle.Profile.MaximumSpeed * Limits.PlanningHorizonSeconds) + vehicle.Profile.HalfExtents.Length() + 2;
        var whole = physical.Coverage;
        var center = vehicle.Pose.Position;
        var coverage = new AxisAlignedBounds(new(MathF.Max(whole.Minimum.X, center.X - radius), whole.Minimum.Y,
                MathF.Max(whole.Minimum.Z, center.Z - radius)),
            new(MathF.Min(whole.Maximum.X, center.X + radius), whole.Maximum.Y, MathF.Min(whole.Maximum.Z, center.Z + radius)));
        var bodies = _localBodies;
        bodies.Clear();
        float incoming = physical.MaximumSpeed * Limits.PlanningHorizonSeconds;
        bool complete = physical.IsComplete;
        int most = _inCity ? MaximumLocalCityBodies : MaximumLocalBodies;
        foreach (ref readonly var body in CollectionsMarshal.AsSpan(_physicalBodies))
        {
            if (_inCity && body.Identity.Source == NavigationObstacleSource.AuthoredGeometry) continue;
            if (!NavigationMotionCapture.Spend(Limits.WorkPerTick, ref consumed)) return null;
            // Most bodies are far away. A body never reaches further than this, however it is turned.
            float farthest = (body.HalfExtents.X + body.HalfExtents.Y + body.HalfExtents.Z) * 1.5f + incoming + .1f;
            if (body.Pose.Position.X + farthest < coverage.Minimum.X || body.Pose.Position.X - farthest > coverage.Maximum.X ||
                body.Pose.Position.Z + farthest < coverage.Minimum.Z || body.Pose.Position.Z - farthest > coverage.Maximum.Z) continue;
            Vector3 projected = Vector3.Abs(Vector3.Transform(Vector3.UnitX, body.Pose.Rotation)) * body.HalfExtents.X +
                Vector3.Abs(Vector3.Transform(Vector3.UnitY, body.Pose.Rotation)) * body.HalfExtents.Y +
                Vector3.Abs(Vector3.Transform(Vector3.UnitZ, body.Pose.Rotation)) * body.HalfExtents.Z;
            // A building never drives toward the vehicle. Counting it as incoming would fill the frame inside a town.
            bool standing = _nearbyAuthored is not null && body.Identity.Source == NavigationObstacleSource.AuthoredGeometry;
            float reach = new Vector2(projected.X, projected.Z).Length() + (standing ? 0 : incoming);
            if (body.Pose.Position.X + reach < coverage.Minimum.X || body.Pose.Position.X - reach > coverage.Maximum.X ||
                body.Pose.Position.Z + reach < coverage.Minimum.Z || body.Pose.Position.Z - reach > coverage.Maximum.Z) continue;
            if (bodies.Count == most) { complete = false; break; }
            bodies.Add(body);
        }
        if (_inCity)
            foreach (int index in _nearbyAuthored!.Within(coverage))
            {
                if (!NavigationMotionCapture.Spend(Limits.WorkPerTick, ref consumed)) return null;
                if (bodies.Count == most) { complete = false; break; }
                bodies.Add(AuthoredBody(_snapshot!, whole, index));
            }
        if (onlyComplete && !complete) return null;
        if (bodies.Count > Limits.WorkPerTick - consumed) { consumed = Limits.WorkPerTick; return null; }
        consumed += bodies.Count;
        var local = CollectionsMarshal.AsSpan(bodies);
        foreach (ref var body in local) body = body with { Velocity = Vector3.Zero };
        return new(_snapshot!, tick.Value, coverage, complete, local, MaximumBodies, bodyPosesAreFixed: true);
    }

    private bool TryAdaptRoute(EntityId entity, in NavigationRouteState source, in NavigationVehicleProfile profile,
        NavigationWorldSnapshot snapshot, float positionTolerance, ref int consumed, out NavigationRouteProposal proposal)
    {
        proposal = null!;
        if (source.SourceRequest is not { } request || source.Path.Waypoints.Count > MaximumWaypoints || source.Path.Waypoints.Count == 0) return false;
        if (_routes.TryGetValue(entity, out var cached) && ReferenceEquals(cached.Path, source.Path) &&
            ReferenceEquals(cached.Snapshot, snapshot) && cached.Profile == profile && cached.RequestId == request.RequestId &&
            cached.Proposal.Request.Goal.PositionTolerance == positionTolerance)
        { proposal = cached.Proposal; return true; }
        int copyWork = checked(source.Path.Waypoints.Count * 2);
        if (copyWork > Limits.WorkPerTick - consumed) { consumed = Limits.WorkPerTick; return false; }
        consumed += copyWork;
        if (source.Path.Proposal is { } connected)
        {
            if (connected.Request.Capabilities != snapshot.Capabilities || connected.Request.Vehicle != profile ||
                connected.Request.Revision.Geometry != snapshot.Revision.Geometry) return false;
            // This is a motion-only view of the physical frame, whose costs are
            // NotConnected. It is not a cost reassessment or a new route choice.
            // Path.Proposal retains the original search scope, costs and corridor.
            var physical = connected.Request with { Revision = snapshot.Revision,
                KnowledgeScope = snapshot.KnowledgeScope, TargetSemantics = NavigationTargetSemantics.Transit };
            proposal = new(physical, connected.ResolvedDestination, connected.Waypoints.ToArray(),
                connected.Regions.ToArray(), connected.Diagnostics, MaximumWaypoints);
            _routes[entity] = new(source.Path, snapshot, profile, request.RequestId, proposal);
            return true;
        }
        // The legacy endpoint kernel visits a five-by-five cell square. This adapter does not
        // claim that the old search evaluated a vehicle footprint; current sweeps supply that veto.
        var goal = new NavigationGoalConstraints(snapshot.Grid.Settings.CellSizeMeters * 2.5f * MathF.Sqrt(2),
            positionTolerance, null, 0);
        if (!goal.IsValid) return false;
        var specification = new NavigationSearchSpecification(request.RequestId,
            new NavigationPose(request.Start, source.StartRotation), request.Destination, NavigationTargetSemantics.Transit,
            goal, request.Capabilities, profile, snapshot.Revision, snapshot.KnowledgeScope,
            Limits.WorkPerSearch, Limits.MaximumSearchBytes, Limits.MaximumEndpointCandidates);
        proposal = new(specification, source.Path.Waypoints[^1], source.Path.Waypoints.ToArray(), [], source.Path.Diagnostics, MaximumWaypoints);
        _routes[entity] = new(source.Path, snapshot, profile, request.RequestId, proposal);
        return true;
    }

    private (float Maximum, bool CanMove) CaptureConstraints(SimulationContext context, EntityId entity, float authoredMaximum)
    {
        var entities = context.Entities;
        float maximum = authoredMaximum;
        if (_settlementBuildings is { } civil && entities.TryGetComponent(entity, out WorldTransform transform) &&
            entities.TryGetComponent(entity, out NavigationAgent agent))
            maximum *= civil.MaximumSpeedScale(transform.Position, agent.MovementClass);
        bool canMove = true;
        if (entities.TryGetComponent(entity, out SupplyMovementConstraint supply)) { maximum *= supply.MaximumSpeedScale; canMove &= supply.CanMove; }
        if (entities.TryGetComponent(entity, out SuppressionMovementConstraint suppression)) { maximum *= suppression.MaximumSpeedScale; canMove &= suppression.CanMove; }
        if (entities.TryGetComponent(entity, out TacticalMovementConstraint tactical)) canMove &= tactical.CanMove;
        if (entities.TryGetComponent(entity, out FormationMovementConstraint formation)) maximum = MathF.Min(maximum, formation.MaximumSpeed);
        if (entities.TryGetComponent(entity, out CargoConvoyMotionConstraint convoy)) { maximum = MathF.Min(maximum, convoy.MaximumSpeed); canMove &= !convoy.Hold; }
        return (maximum, canMove && float.IsFinite(maximum) && maximum >= 0);
    }

    private NavigationTrafficReservation[] CaptureServiceReservations(SimulationContext context, ref int consumed, out bool complete)
    {
        var reservations = new List<NavigationTrafficReservation>();
        complete = true;
        foreach (var building in context.Entities.Query<VehicleDockSlot>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!NavigationMotionCapture.Spend(Limits.WorkPerTick, ref consumed)) { complete = false; break; }
            var slot = context.Entities.GetComponent<VehicleDockSlot>(building);
            if (!slot.Truck.IsValid || slot.Generation == 0) continue;
            var bounds = slot.Pose.CorridorBounds;
            if (!NavigationMotionCapture.Finite(bounds.Extents) || bounds.Extents.X <= 0 || bounds.Extents.Z <= 0 ||
                reservations.Count == Limits.MaximumReservations) { complete = false; break; }
            reservations.Add(new(0xD000000000000000UL | ((ulong)building.Index + 1), slot.Truck, slot.Generation, 0,
                NavigationReservationKind.Dock, new(bounds.Center, Quaternion.Identity),
                new Vector3(bounds.Extents.X, MathF.Max(1, bounds.Extents.Y), bounds.Extents.Z), SimulationTick.Zero, SimulationTick.Zero, true, false, false));
        }
        foreach (var entity in context.Entities.Query<VehicleQueueEntry>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!NavigationMotionCapture.Spend(Limits.WorkPerTick, ref consumed)) { complete = false; break; }
            var queue = context.Entities.GetComponent<VehicleQueueEntry>(entity);
            if (queue.Generation == 0 || queue.Position <= 0) continue;
            if (!NavigationMotionCapture.TryCaptureVehicle(context.Entities, entity, _movementOptions, out var vehicle) ||
                !NavigationMotionCapture.Finite(queue.Target) || !float.IsFinite(queue.Heading) ||
                reservations.Count == Limits.MaximumReservations) { complete = false; break; }
            reservations.Add(new(0xA000000000000000UL | ((ulong)entity.Index + 1), entity, queue.Generation, 0,
                NavigationReservationKind.Queue, new(queue.Target, Quaternion.CreateFromAxisAngle(Vector3.UnitY, queue.Heading)),
                vehicle.Profile.HalfExtents, queue.RegisteredAtTick, SimulationTick.Zero, queue.ArrivedAtService, true, false, queue.Building, queue.Position));
        }
        return reservations.ToArray();
    }
}
