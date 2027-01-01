using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed partial class GroundMovementSystem : ISimulationSystem
{
    private const float MinimumDirectionLengthSquared = 0.000001f;
    private const float RadiansToDegrees = 180.0f / MathF.PI;

    private readonly ITerrainQuery? _terrainQuery;
    private readonly SpatialGridIndex? _spatialIndex;
    private readonly GroundMovementSystemOptions _options;
    private const float CarrierGapMeters = .5f, CarrierOutlineMeters = 2;
    private const int CarrierPatienceTicks = 20;

    private const ulong StalledRollTicks = 3 * FixedTickClock.DefaultTicksPerSecond;
    private readonly SpatialQueryBuffer _neighborBuffer = new(128);
    private readonly SpatialQueryBuffer _obstacleBuffer = new(64);
    private readonly List<EntityId> _completedOrders = new();
    private readonly List<EntityId> _finishedFacings = new();
    private readonly List<EntityId> _finishedReverses = new();
    private readonly List<(EntityId Entity, MovementOrder Order)> _queueApproachHandoffs = new(128);
    private readonly List<GroundMovementDebugAgent> _debugAgents = new();
    private GroundMovementDebugSnapshot _lastDebugSnapshot =
        GroundMovementDebugSnapshot.Empty;

    public GroundMovementSystem(
        ITerrainQuery? terrainQuery = null,
        SpatialGridIndex? spatialIndex = null,
        GroundMovementSystemOptions? options = null)
    {
        _terrainQuery = terrainQuery;
        _spatialIndex = spatialIndex;
        _options = options ?? new GroundMovementSystemOptions();
        _options.Validate();
    }

    internal float NavigationClearanceMeters => _options.ObstacleClearanceMeters;

    public SimulationPhase Phase => SimulationPhase.Movement;

    public GroundMovementDiagnosticsSnapshot LastDiagnostics { get; private set; }

    public bool DebugCaptureEnabled { get; set; }
    public SettlementBuildingState? SettlementBuildings { get; set; }

    /// <summary>The wire that slows down whoever walks through it.</summary>
    public FieldObstacleMap? Wire { get; set; }

    /// <summary>Trucks are only fast here.</summary>
    public RoadMap? Roads { get; set; }

    public GroundMovementDebugSnapshot CaptureDebugSnapshot()
    {
        return _lastDebugSnapshot;
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        float deltaSeconds = (float)context.TickDuration.TotalSeconds;
        if (deltaSeconds <= 0.0f)
        {
            return;
        }

        _completedOrders.Clear();
        _finishedFacings.Clear();
        _finishedReverses.Clear();
        _debugAgents.Clear();
        BeginOwnedQueueApproaches(context);
        _navigationControl?.BeginTick(context);

        int groundUnits = 0;
        int orderedUnits = 0;
        int movingUnits = 0;
        int stuckUnits = 0;
        int arrivedUnits = 0;
        int terrainBlockedUnits = 0;
        int neighborAdjustments = 0;
        int obstacleAdjustments = 0;

        for (int movementPass = 0; movementPass < (_navigationControl is null ? 1 : 2); movementPass++)
        foreach (EntityId entity in context.Entities.Query<
                     WorldTransform,
                     GroundMovementState>(
                         QueryIterationOrder.StableByEntityIndex))
        {
            if (_navigationControl is not null &&
                LogisticsNavigationCoordinator.IsLogisticsVehicle(context.Entities, entity) != (movementPass == 1)) continue;
            if (!context.Entities.TryGetComponent(
                    entity,
                    out GroundMovement movement))
            {
                continue;
            }

            groundUnits++;
            _navigationControl?.ObserveChange(entity);

            WorldTransform transform =
                context.Entities.GetComponent<WorldTransform>(entity);
            GroundMovementState state =
                context.Entities.GetComponent<GroundMovementState>(entity);

            if (!context.Entities.TryGetComponent(
                    entity,
                    out MovementOrder order))
            {
                GroundMovementState idleState = state with
                {
                    Velocity = Vector3.Zero,
                    Status = GroundMovementStatus.Idle,
                    ObservedOrderTick = SimulationTick.Zero,
                    PreviousDistanceToTarget = float.PositiveInfinity,
                    StalledTicks = 0
                };

                if (context.Entities.TryGetComponent(entity, out ArrivalFacing facing))
                {
                    idleState = TurnToFacing(context, entity, transform, movement, idleState, facing, deltaSeconds);
                }

                context.Entities.SetComponent(entity, idleState);
                AddDebugAgent(
                    entity,
                    transform.Position,
                    idleState,
                    movement,
                    default,
                    hasTarget: false);
                continue;
            }

            orderedUnits++;
            if (_navigationControl is not null && LogisticsNavigationCoordinator.Controls(context.Entities, entity)) continue;

            ProcessOrderedMovement(
                context,
                entity,
                movement,
                order,
                transform,
                state,
                deltaSeconds,
                ref movingUnits,
                ref stuckUnits,
                ref arrivedUnits,
                ref terrainBlockedUnits,
                ref neighborAdjustments,
                ref obstacleAdjustments);
            if (_navigationControl is not null)
                _navigationControl.RecordLegacyMotion(context, entity, transform, context.Entities.GetComponent<WorldTransform>(entity));
        }

        ExecuteNavigationMovement(context, deltaSeconds, ref movingUnits, ref stuckUnits, ref arrivedUnits, ref terrainBlockedUnits);

        for (int index = 0; index < _completedOrders.Count; index++)
        {
            EntityId entity = _completedOrders[index];

            if (context.Entities.IsAlive(entity) &&
                context.Entities.HasComponent<MovementOrder>(entity))
            {
                context.Entities.RemoveComponent<MovementOrder>(entity);
            }
        }

        foreach (EntityId entity in _finishedFacings) TacticalCommandUtilities.RemoveIfPresent<ArrivalFacing>(context, entity);
        foreach (EntityId entity in _finishedReverses) MoveShapeState.EndReverse(context, entity);

        LastDiagnostics = new GroundMovementDiagnosticsSnapshot(
            groundUnits,
            orderedUnits,
            movingUnits,
            stuckUnits,
            arrivedUnits,
            terrainBlockedUnits,
            neighborAdjustments,
            obstacleAdjustments);

        _lastDebugSnapshot =
            DebugCaptureEnabled && _debugAgents.Count > 0
                ? new GroundMovementDebugSnapshot(
                    System.Runtime.InteropServices.CollectionsMarshal.AsSpan(
                        _debugAgents))
                : GroundMovementDebugSnapshot.Empty;
    }

    private void BeginOwnedQueueApproaches(SimulationContext context)
    {
        if (_navigationControl is null) return;
        _queueApproachHandoffs.Clear();
        int inspected = 0;
        foreach (EntityId entity in context.Entities.Query<VehicleQueueEntry>(QueryIterationOrder.StableByEntityIndex))
        {
            if (inspected++ == 128) break;
            if (LogisticsNavigationCoordinator.IsLogisticsVehicle(context.Entities, entity) &&
                NavigationReadAdapter.TryCaptureVehicle(context.Entities, entity, _options.ObstacleClearanceMeters, out var vehicle) &&
                NavigationPrecisionOwnership.TryBeginOwnedQueueApproach(vehicle, out var local))
                _queueApproachHandoffs.Add((entity, local with { AcceptedAtTick = context.Tick }));
        }
        // Apply structural changes only after finishing the stable query.
        foreach (var handoff in _queueApproachHandoffs)
        {
            context.Entities.SetComponent(handoff.Entity, handoff.Order);
            context.Entities.RemoveComponent<NavigationRouteState>(handoff.Entity);
            context.Entities.RemoveComponent<NavigationPendingPath>(handoff.Entity);
        }
    }

    private void ProcessOrderedMovement(
        SimulationContext context,
        EntityId entity,
        in GroundMovement movement,
        in MovementOrder order,
        in WorldTransform transform,
        in GroundMovementState state,
        float deltaSeconds,
        ref int movingUnits,
        ref int stuckUnits,
        ref int arrivedUnits,
        ref int terrainBlockedUnits,
        ref int neighborAdjustments,
        ref int obstacleAdjustments)
    {
        var entities = context.Entities;
        float stopRadius = order.TargetHeadingRadians.HasValue ? 0.1f : movement.StopRadius;
        float arrivalRadius = stopRadius + 0.01f;
        Vector3 position = transform.Position;
        Vector3 targetDelta = Horizontal(order.WorldTarget - position);
        float distanceToTarget = targetDelta.Length();

        if (entities.TryGetComponent(
                entity,
                out SupplyMovementConstraint supplyConstraint) &&
            !supplyConstraint.CanMove)
        {
            GroundMovementState outOfFuelState = state with
            {
                Velocity = Vector3.Zero,
                Status = GroundMovementStatus.OutOfFuel,
                ObservedOrderTick = order.AcceptedAtTick,
                PreviousDistanceToTarget = distanceToTarget,
                StalledTicks = 0
            };

            entities.SetComponent(entity, outOfFuelState);
            AddDebugAgent(
                entity,
                position,
                outOfFuelState,
                movement,
                order.WorldTarget,
                hasTarget: true);
            return;
        }

        if (entities.TryGetComponent(
                entity,
                out TacticalMovementConstraint tacticalConstraint) &&
            !tacticalConstraint.CanMove)
        {
            GroundMovementState pausedState = state with
            {
                Velocity = Vector3.Zero,
                Status = GroundMovementStatus.TacticallyPaused,
                ObservedOrderTick = order.AcceptedAtTick,
                PreviousDistanceToTarget = distanceToTarget,
                StalledTicks = 0
            };

            entities.SetComponent(
                entity,
                pausedState);
            AddDebugAgent(
                entity,
                position,
                pausedState,
                movement,
                order.WorldTarget,
                hasTarget: true);
            return;
        }

        if ((entities.TryGetComponent(entity, out CargoConvoyMotionConstraint convoyHold) && convoyHold.Hold ||
                entities.TryGetComponent(entity, out ProtectOrder waitsForColumn) && waitsForColumn.MaximumSpeed <= 0.0f) && !entities.HasComponent<StalledUnitDetour>(entity))
        {
            var waiting = state with
            {
                Velocity = Vector3.Zero,
                Status = GroundMovementStatus.TacticallyPaused,
                ObservedOrderTick = order.AcceptedAtTick,
                PreviousDistanceToTarget = distanceToTarget,
                StalledTicks = 0
            };
            entities.SetComponent(entity, waiting);
            AddDebugAgent(entity, position, waiting, movement, order.WorldTarget,
                hasTarget: true);
            return;
        }

        if (entities.TryGetComponent(
                entity,
                out SuppressionMovementConstraint suppressionConstraint) &&
            !suppressionConstraint.CanMove)
        {
            GroundMovementState pinnedState = state with
            {
                Velocity = Vector3.Zero,
                Status = GroundMovementStatus.TacticallyPaused,
                ObservedOrderTick = order.AcceptedAtTick,
                PreviousDistanceToTarget = distanceToTarget,
                StalledTicks = 0
            };

            entities.SetComponent(
                entity,
                pinnedState);
            AddDebugAgent(
                entity,
                position,
                pinnedState,
                movement,
                order.WorldTarget,
                hasTarget: true);
            return;
        }

        bool newOrder =
            state.ObservedOrderTick.Value != order.AcceptedAtTick.Value;

        if (distanceToTarget <= arrivalRadius && order.TargetHeadingRadians is float targetHeading &&
            MathF.Abs(GroundMovementState.NormalizeAngle(state.HeadingRadians - targetHeading)) > MathF.PI / 90)
        {
            float aligned = MoveTowardsAngle(state.HeadingRadians, targetHeading, movement.TurnRateRadiansPerSecond * deltaSeconds);
            var alignedTransform = transform with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, aligned) };
            if (!ApproveLegacyPose(context, entity, transform, alignedTransform, state, movement, order)) return;
            entities.SetComponent(entity, alignedTransform);
            entities.SetComponent(entity, state with { HeadingRadians = aligned, Velocity = Vector3.Zero });
            return;
        }
        if (distanceToTarget <= arrivalRadius)
        {
            WorldTransform arrivedTransform = SnapToTerrain(
                transform,
                movement);
            if (!ApproveLegacyPose(context, entity, transform, arrivedTransform, state, movement, order)) return;
            GroundMovementState arrivedState = state with
            {
                Velocity = Vector3.Zero,
                Status = GroundMovementStatus.Arrived,
                ObservedOrderTick = order.AcceptedAtTick,
                PreviousDistanceToTarget = distanceToTarget,
                StalledTicks = 0
            };

            entities.SetComponent(entity, arrivedTransform);
            entities.SetComponent(entity, arrivedState);
            _completedOrders.Add(entity);
            arrivedUnits++;

            AddDebugAgent(
                entity,
                arrivedTransform.Position,
                arrivedState,
                movement,
                order.WorldTarget,
                hasTarget: true);
            return;
        }

        QueryMovementNeighborhood(
            position,
            MathF.Max(Horizontal(state.Velocity).Length(), movement.MaximumSpeed) * deltaSeconds,
            movement);

        Vector3 targetDirection = NormalizeHorizontal(targetDelta);
        Vector3 steering = targetDirection;
        float vehicleTop = position.Y + MathF.Abs(transform.Scale.Y) * 0.5f;

        steering += CalculateSeparationSteering(
            entities,
            entity,
            position,
            targetDirection,
            movement,
            ref neighborAdjustments);

        steering += CalculateObstacleSteering(
            entities,
            entity,
            position,
            targetDirection,
            movement,
            vehicleTop,
            ref obstacleAdjustments);

        // A queue target fixes the final alignment, not the entire remote approach.
        // Before lane admission, retain ordinary obstacle/separation steering so the
        // FIFO head can pass a follower already parked in its own tail bay.
        bool freeQueueApproach = distanceToTarget > 2 &&
            entities.TryGetComponent(entity, out VehicleQueueEntry approachQueue) && approachQueue.Generation > 0 &&
            (!entities.TryGetComponent(entity, out VehicleDockVisit approachDock) ||
                !approachDock.LaneEntered);
        if (order.TargetHeadingRadians.HasValue && !freeQueueApproach) steering = targetDirection;

        Vector3 desiredDirection =
            steering.LengthSquared() > MinimumDirectionLengthSquared
                ? NormalizeHorizontal(steering)
                : targetDirection;

        ReverseMovement backing = default;
        bool reversing = !order.TargetHeadingRadians.HasValue &&
            entities.TryGetComponent(entity, out backing) &&
            ContinuesReverse(context, entity, position, distanceToTarget, order.WorldTarget, backing);
        float desiredHeading = reversing
            ? ReverseHeading(desiredDirection, backing)
            : MathF.Atan2(
                desiredDirection.X,
                desiredDirection.Z);
        float heading = MoveTowardsAngle(
            state.HeadingRadians,
            desiredHeading,
            movement.TurnRateRadiansPerSecond * deltaSeconds);

        Vector3 forward = new(
            MathF.Sin(heading),
            0.0f,
            MathF.Cos(heading));

        float currentSpeed = Horizontal(state.Velocity).Length();
        // A new order always starts from a stop, because the unit waits for its route.
        Vector3 travel = reversing ? -forward : forward;
        float remainingDistance = MathF.Max(
            0.0f,
            distanceToTarget - stopRadius);
        float brakingSpeed = MathF.Sqrt(
            MathF.Max(
                0.0f,
                2.0f * movement.Deceleration * remainingDistance));
        // Straight dock travel uses the vehicle's authored limits and normal
        // braking distance; precision approach and turns stay slow.
        float maximumSpeed = order.TargetHeadingRadians.HasValue && distanceToTarget <= 1
            ? MathF.Min(2, movement.MaximumSpeed) : movement.MaximumSpeed;
        if (SettlementBuildings is { } civil && entities.TryGetComponent(entity, out NavigationAgent navigationAgent))
            maximumSpeed *= civil.MaximumSpeedScale(transform.Position, navigationAgent.MovementClass);
        if (Roads is { } roads && entities.TryGetComponent(entity, out RoadVehicle wheels) && !roads.IsOnRoad(position)) maximumSpeed *= wheels.OffRoadSpeed;
        if (Wire is { IsEmpty: false } wire && wire.Contains(position) && !FieldObstacleMap.Flattens(entities, entity))
        {
            // Whoever runs into the wire is caught at once.
            maximumSpeed *= FieldObstacleMap.WireSpeedScale;
            currentSpeed = MathF.Min(currentSpeed, maximumSpeed);
        }
        if (entities.TryGetComponent(entity, out VehicleQueueMotion queueMotion) &&
            entities.TryGetComponent(entity, out VehicleQueueEntry queueEntry) && queueEntry.Generation == queueMotion.Generation &&
            queueEntry.Position > 1)
        {
            Vector3 queueSide = new(MathF.Cos(queueMotion.Heading), 0, -MathF.Sin(queueMotion.Heading));
            float localRange = transform.Scale.Z * 2 + movement.SeparationRadius;
            if (MathF.Abs(Vector3.Dot(position - queueMotion.Front, queueSide)) <= movement.Radius + 2 &&
                VehicleDockPose.HorizontalDistanceSquared(position, queueEntry.Target) <= localRange * localRange)
                maximumSpeed = MathF.Min(maximumSpeed, 2);
        }
        if (order.TargetHeadingRadians.HasValue && MathF.Abs(GroundMovementState.NormalizeAngle(desiredHeading - state.HeadingRadians)) > MathF.PI / 30)
        {
            // A fixed crawl speed still has a finite turning radius and can
            // orbit a precise target forever. Shrink that radius with the
            // remaining approach distance while keeping normal braking/turn limits.
            float turningSpeed = remainingDistance * movement.TurnRateRadiansPerSecond * 0.5f;
            maximumSpeed = MathF.Min(maximumSpeed, MathF.Min(freeQueueApproach ? 2 : 1, turningSpeed));
        }

        if (entities.TryGetComponent(
                entity,
                out SupplyMovementConstraint movementSupplyConstraint))
        {
            maximumSpeed *= movementSupplyConstraint.MaximumSpeedScale;
        }

        if (entities.TryGetComponent(
                entity,
                out SuppressionMovementConstraint movementSuppressionConstraint))
        {
            maximumSpeed *=
                movementSuppressionConstraint.MaximumSpeedScale;
        }

        if (entities.TryGetComponent(
                entity,
                out FormationMovementConstraint formationConstraint))
        {
            maximumSpeed = MathF.Min(
                maximumSpeed,
                formationConstraint.MaximumSpeed);
        }

        if (entities.TryGetComponent(entity, out CargoConvoyMotionConstraint convoyPacing))
            maximumSpeed = MathF.Min(maximumSpeed, convoyPacing.MaximumSpeed);
        if (entities.TryGetComponent(entity, out ProtectOrder protect))
            maximumSpeed = MathF.Min(maximumSpeed, protect.MaximumSpeed);
        if (reversing)
            maximumSpeed = MathF.Min(maximumSpeed, movement.MaximumSpeed * ReverseMovement.SpeedFactor);

        float desiredSpeed = MathF.Min(
            maximumSpeed,
            brakingSpeed);

        float speedChange = desiredSpeed >= currentSpeed
            ? movement.Acceleration * deltaSeconds
            : movement.Deceleration * deltaSeconds;
        float speed = MoveTowards(
            currentSpeed,
            desiredSpeed,
            speedChange);

        // Squads and tanks can turn on the spot. An arc could lead them into the vehicle they make way for.
        if (entities.HasComponent<StalledUnitDetour>(entity) &&
            !entities.HasComponent<CargoTransport>(entity) && !entities.HasComponent<SupplyTruck>(entity) &&
            MathF.Abs(GroundMovementState.NormalizeAngle(desiredHeading - heading)) > MathF.PI / 6)
            speed = 0;

        Vector3 candidate = GroundMovementStep.ClampArrival(
            position,
            position + travel * (speed * deltaSeconds),
            order.WorldTarget,
            stopRadius + 0.01f);

        ResolveMobilePenetration(
            entities, entity, position,
            ref candidate,
            movement);
        ResolveStaticPenetration(
            entities,
            entity,
            ref candidate,
            movement,
            vehicleTop);
        ConstrainStaticStep(entities, entity, position, ref candidate, movement, vehicleTop);

        bool terrainBlocked = !TryApplyTerrain(
            ref candidate,
            movement);

        if (terrainBlocked)
        {
            candidate = position;
            speed = MoveTowards(
                speed,
                0.0f,
                movement.Deceleration * deltaSeconds);
            terrainBlockedUnits++;
        }

        var candidateTransform = transform with { Position = candidate, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) };
        bool motionBlocked = VehicleDockingService.BlocksStagingStep(entities, entity, transform, candidateTransform) ||
            _navigationControl is not null && !_navigationControl.TryApproveLegacyPose(context, entity, transform, candidateTransform);
        // A close neighbor can prevent turning without blocking straight departure.
        // Keep the owned target and try only the current heading at the same bounded
        // speed; final heading alignment and entered service lanes retain their owner.
        if (motionBlocked && _navigationControl is not null && speed > 0 &&
            (order.TargetHeadingRadians is null || freeQueueApproach) &&
            !entities.HasComponent<StalledUnitDetour>(entity) &&
            (!entities.TryGetComponent(entity, out VehicleDockVisit turnVisit) || !turnVisit.LaneEntered) &&
            (!entities.TryGetComponent(entity, out VehicleQueueEntry turnQueue) || !turnQueue.ArrivedAtService))
        {
            Vector3 straight = position + new Vector3(MathF.Sin(state.HeadingRadians), 0, MathF.Cos(state.HeadingRadians)) *
                (speed * deltaSeconds * (reversing ? -1 : 1));
            if (TryApplyTerrain(ref straight, movement))
            {
                var departure = transform with { Position = straight };
                if (!VehicleDockingService.BlocksStagingStep(entities, entity, transform, departure) &&
                    _navigationControl.TryApproveLegacyPose(context, entity, transform, departure))
                {
                    candidate = straight; candidateTransform = departure; heading = state.HeadingRadians;
                    motionBlocked = false;
                }
            }
        }
        bool physicalEscape = false;
        if (_navigationControl is not null &&
            _navigationControl.TryProposeLegacyLogisticsEscape(context, entity, transform, maximumSpeed, motionBlocked, out var safeEscape, out float escapeHeading) &&
            !VehicleDockingService.BlocksStagingStep(entities, entity, transform, safeEscape) &&
            _navigationControl.TryApproveLegacyPose(context, entity, transform, safeEscape))
        {
            candidate = safeEscape.Position; candidateTransform = safeEscape; heading = escapeHeading;
            motionBlocked = false; physicalEscape = true;
        }
        if (!physicalEscape && _navigationControl is not null &&
            _navigationControl.TryProposeLegacyQueueReverse(context, entity, transform, maximumSpeed, motionBlocked, out var queueDeparture, out float queueHeading))
        {
            Vector3 reverse = queueDeparture.Position;
            if (TryApplyTerrain(ref reverse, movement))
            {
                var checkedDeparture = queueDeparture with { Position = reverse };
                if (!VehicleDockingService.BlocksStagingStep(entities, entity, transform, checkedDeparture) &&
                    _navigationControl.TryApproveLegacyPose(context, entity, transform, checkedDeparture))
                {
                    candidate = reverse; candidateTransform = checkedDeparture; heading = queueHeading;
                    motionBlocked = false;
                }
            }
        }
        // A stalled truck next to an obstacle cannot turn on the spot. It rolls straight ahead or backs off for a
        // few metres before it tries again. After a single step it would only return to where it was blocked.
        if (_navigationControl is not null && entities.TryGetComponent(entity, out StalledUnitDetour detour) &&
            (motionBlocked || detour.RollUntil.Value > context.Tick.Value))
        {
            Vector3 ahead = new(MathF.Sin(state.HeadingRadians), 0, MathF.Cos(state.HeadingRadians));
            int direction = detour.Roll != 0 ? detour.Roll : Vector3.Dot(order.WorldTarget - position, ahead) < 0 ? -1 : 1;
            for (int attempt = 0; attempt < 2; attempt++, direction = -direction)
            {
                Vector3 roll = position + ahead * (direction * MathF.Min(1, maximumSpeed) * deltaSeconds);
                if (!TryApplyTerrain(ref roll, movement)) continue;
                var departure = transform with { Position = roll };
                if (VehicleDockingService.BlocksStagingStep(entities, entity, transform, departure) ||
                    !_navigationControl.TryApproveLegacyPose(context, entity, transform, departure)) continue;
                candidate = roll; candidateTransform = departure; heading = state.HeadingRadians;
                motionBlocked = false;
                if (detour.Roll != direction || detour.RollUntil.Value <= context.Tick.Value)
                    entities.SetComponent(entity, detour with { Roll = direction, RollUntil = new(context.Tick.Value + StalledRollTicks) });
                break;
            }
        }
        if (motionBlocked)
        {
            var waiting = state with { Velocity = Vector3.Zero, Status = GroundMovementStatus.TacticallyPaused,
                ObservedOrderTick = order.AcceptedAtTick, StalledTicks = 0 };
            entities.SetComponent(entity, waiting);
            AddDebugAgent(entity, position, waiting, movement, order.WorldTarget, hasTarget: true);
            return;
        }

        Vector3 newDelta = Horizontal(order.WorldTarget - candidate);
        float newDistance = newDelta.Length();

        bool arrived = newDistance <= arrivalRadius &&
            (!order.TargetHeadingRadians.HasValue ||
             MathF.Abs(GroundMovementState.NormalizeAngle(heading - order.TargetHeadingRadians.Value)) <= MathF.PI / 90);

        if (arrived)
        {
            GroundMovementState arrivedState = state with
            {
                Velocity = Vector3.Zero,
                HeadingRadians = heading,
                Status = GroundMovementStatus.Arrived,
                ObservedOrderTick = order.AcceptedAtTick,
                PreviousDistanceToTarget = newDistance,
                StalledTicks = 0
            };

            WorldTransform arrivedTransform = transform with
            {
                Position = candidate,
                Rotation = Quaternion.CreateFromAxisAngle(
                    Vector3.UnitY,
                    heading)
            };

            entities.SetComponent(entity, arrivedTransform);
            entities.SetComponent(entity, arrivedState);
            _completedOrders.Add(entity);
            arrivedUnits++;

            AddDebugAgent(
                entity,
                candidate,
                arrivedState,
                movement,
                order.WorldTarget,
                hasTarget: true);
            return;
        }

        float previousDistance = newOrder
            ? distanceToTarget
            : state.PreviousDistanceToTarget;
        float progress = previousDistance - newDistance;
        int previousStalledTicks =
            newOrder ? 0 : state.StalledTicks;
        int stalledTicks =
            progress >= _options.ProgressEpsilonMeters
                ? 0
                : checked(previousStalledTicks + 1);

        GroundMovementStatus status =
            stalledTicks >= _options.StuckTickThreshold
                ? GroundMovementStatus.Stuck
                : GroundMovementStatus.Moving;

        Vector3 actualVelocity =
            (candidate - position) / deltaSeconds;

        var updatedState = new GroundMovementState(
            actualVelocity,
            heading,
            status,
            order.AcceptedAtTick,
            // Back-and-forth collision motion is not forward progress.
            // Retain the best distance until movement advances meaningfully.
            progress >= _options.ProgressEpsilonMeters ? newDistance : previousDistance,
            stalledTicks);

        var updatedTransform = transform with
        {
            Position = candidate,
            Rotation = Quaternion.CreateFromAxisAngle(
                Vector3.UnitY,
                heading)
        };

        entities.SetComponent(entity, updatedTransform);
        entities.SetComponent(entity, updatedState);

        if (status == GroundMovementStatus.Stuck)
        {
            stuckUnits++;
        }
        else
        {
            movingUnits++;
        }

        AddDebugAgent(
            entity,
            candidate,
            updatedState,
            movement,
            order.WorldTarget,
            hasTarget: true);
    }

    /// <summary>
    /// A target that is no longer behind the vehicle ends the reverse move. Close to the target the angle says little.
    /// A vehicle that something blocks from behind also has to turn to get around it.
    /// </summary>
    private bool ContinuesReverse(SimulationContext context, EntityId entity, Vector3 position, float distance, Vector3 target, in ReverseMovement reverse)
    {
        bool blocked = context.Entities.TryGetComponent(entity, out StalledUnit stalled) &&
            context.Tick.Value - stalled.Since.Value >= ReverseMovement.MaximumBlockedTicks;
        if (!blocked && (distance <= ReverseMovement.PrecisionRangeMeters ||
            ReverseMovement.RearAngle(position, reverse.HeadingRadians, target) <= ReverseMovement.AbandonAngleRadians)) return true;
        _finishedReverses.Add(entity);
        return false;
    }

    private static float ReverseHeading(Vector3 travelDirection, in ReverseMovement reverse) =>
        reverse.HeadingRadians + Math.Clamp(
            GroundMovementState.NormalizeAngle(MoveShape.Heading(-travelDirection) - reverse.HeadingRadians),
            -ReverseMovement.MaximumHullTurnRadians, ReverseMovement.MaximumHullTurnRadians);

    private GroundMovementState TurnToFacing(SimulationContext context, EntityId entity, in WorldTransform transform,
        in GroundMovement movement, in GroundMovementState idle, in ArrivalFacing facing, float deltaSeconds)
    {
        var entities = context.Entities;
        // Between two route legs a unit has no direct order either.
        if (entities.HasComponent<MovementGroupMember>(entity) || entities.HasComponent<NavigationPendingPath>(entity) ||
            entities.HasComponent<NavigationRouteState>(entity) || entities.HasComponent<NavigationFailureState>(entity) ||
            entities.TryGetComponent(entity, out SuppressionMovementConstraint suppression) && !suppression.CanMove) return idle;
        if (entities.HasComponent<ReverseMovement>(entity)) _finishedReverses.Add(entity);
        float heading = MoveTowardsAngle(idle.HeadingRadians, facing.HeadingRadians, movement.TurnRateRadiansPerSecond * deltaSeconds);
        var turned = transform with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) };
        if (_navigationControl is not null && !_navigationControl.TryApproveLegacyPose(context, entity, transform, turned))
        {
            if (facing.BlockedTicks >= ArrivalFacing.MaximumBlockedTicks) _finishedFacings.Add(entity);
            else entities.SetComponent(entity, facing with { BlockedTicks = facing.BlockedTicks + 1 });
            return idle;
        }
        entities.SetComponent(entity, turned);
        if (MathF.Abs(GroundMovementState.NormalizeAngle(heading - facing.HeadingRadians)) <= ArrivalFacing.ToleranceRadians)
            _finishedFacings.Add(entity);
        return idle with { HeadingRadians = heading };
    }

    private Vector3 CalculateSeparationSteering(
        EntityRegistry entities,
        EntityId entity,
        Vector3 position,
        Vector3 targetDirection,
        in GroundMovement movement,
        ref int adjustmentCount)
    {
        if (_spatialIndex is null || _options.SeparationWeight <= 0.0f)
        {
            return Vector3.Zero;
        }

        Vector3 steering = Vector3.Zero;
        ReadOnlySpan<EntityId> neighbors = _neighborBuffer.Results;
        bool withdraws = entities.HasComponent<WithdrawOrder>(entity);

        for (int index = 0; index < neighbors.Length; index++)
        {
            EntityId neighbor = neighbors[index];
            if (neighbor == entity ||
                !_spatialIndex.TryGetEntry(
                    neighbor,
                    out SpatialEntry entry))
            {
                continue;
            }

            if (AwayFromCarrier(entities, entity, neighbor, position, out Vector3 aside, out float gap))
            {
                // Squads come and go right beside these vehicles. They follow the outline on the shorter side.
                float against = -Vector3.Dot(aside, targetDirection);
                if (gap > CarrierOutlineMeters || against <= 0 || SqueezesPast(entities, entity, gap)) continue;
                var along = new Vector3(-aside.Z, 0, aside.X);
                float turn = Vector3.Dot(along, targetDirection);
                steering += aside * against + (MathF.Abs(turn) < .05f ? PerpendicularAvoidanceAxis(targetDirection, entity) : along * MathF.Sign(turn)) * against;
                adjustmentCount++;
                continue;
            }

            // It drives straight past the squads it has let out. Turning away from them would swing the rear against them.
            if (withdraws && GarrisonRules.IsInfantry(entities, neighbor)) continue;

            float neighborRadius = HorizontalRadius(entry.Bounds);
            float influenceRadius = MathF.Max(
                movement.SeparationRadius,
                movement.Radius + neighborRadius);

            Vector3 away = Horizontal(position - entry.Position);
            float distanceSquared = away.LengthSquared();
            if (distanceSquared >= influenceRadius * influenceRadius)
            {
                continue;
            }

            float distance = MathF.Sqrt(
                MathF.Max(distanceSquared, 0.0f));

            if (distanceSquared <= MinimumDirectionLengthSquared)
            {
                away = DeterministicSeparationAxis(entity, neighbor);
                distance = 0.0f;
            }
            else
            {
                away /= distance;
            }

            float strength =
                1.0f - Math.Clamp(
                    distance / influenceRadius,
                    0.0f,
                    1.0f);

            steering +=
                away * (strength * _options.SeparationWeight);
            if (Vector3.Dot(away, targetDirection) < -0.5f)
            {
                // Repulsion alone cancels forward movement behind a stopped
                // vehicle. Pick a stable side so traffic can pass around it.
                steering += PerpendicularAvoidanceAxis(targetDirection, entity) *
                    (strength * _options.SeparationWeight);
            }
            adjustmentCount++;
        }

        return steering;
    }

    private Vector3 CalculateObstacleSteering(
        EntityRegistry entities,
        EntityId entity,
        Vector3 position,
        Vector3 targetDirection,
        in GroundMovement movement,
        float vehicleTop,
        ref int adjustmentCount)
    {
        if (_spatialIndex is null ||
            movement.ObstacleLookAhead <= 0.0f ||
            _options.ObstacleSteeringWeight <= 0.0f)
        {
            return Vector3.Zero;
        }

        Vector3 probe =
            position + targetDirection * movement.ObstacleLookAhead;
        Vector3 steering = Vector3.Zero;
        ReadOnlySpan<EntityId> obstacles = _obstacleBuffer.Results;

        for (int index = 0; index < obstacles.Length; index++)
        {
            EntityId obstacle = obstacles[index];
            if (obstacle == entity ||
                !_spatialIndex.TryGetEntry(
                    obstacle,
                    out SpatialEntry entry) ||
                LetsPass(entities, entity, obstacle, entry.Bounds, vehicleTop))
            {
                continue;
            }

            Vector3 closest = ClosestHorizontalPoint(
                probe,
                entry.Bounds);
            Vector3 away = Horizontal(probe - closest);
            float distanceSquared = away.LengthSquared();
            float clearance =
                movement.Radius +
                _options.ObstacleClearanceMeters;

            if (distanceSquared > clearance * clearance)
            {
                continue;
            }

            float distance = MathF.Sqrt(
                MathF.Max(distanceSquared, 0.0f));

            if (distanceSquared <= MinimumDirectionLengthSquared)
            {
                away = Horizontal(position - entry.Bounds.Center);
                if (away.LengthSquared() <= MinimumDirectionLengthSquared)
                {
                    away = PerpendicularAvoidanceAxis(
                        targetDirection,
                        entity);
                }
                else
                {
                    away = Vector3.Normalize(away);
                }
            }
            else
            {
                away /= distance;
            }

            if (Vector3.Dot(away, targetDirection) < -0.5f)
            {
                Vector3 lateral = PerpendicularAvoidanceAxis(
                    targetDirection,
                    entity);
                away = NormalizeHorizontal(away + lateral * 1.5f);
            }

            float strength =
                1.0f - Math.Clamp(
                    distance / MathF.Max(clearance, 0.0001f),
                    0.0f,
                    1.0f);

            steering +=
                away * (strength * _options.ObstacleSteeringWeight);
            adjustmentCount++;
        }

        return steering;
    }

    // Vehicles are circles for each other. For a squad that would close the gaps between vehicles that stand side by side, so it
    // keeps to the hull of a vehicle that carries squads.
    private static bool AwayFromCarrier(EntityRegistry entities, EntityId entity, EntityId neighbor, Vector3 position, out Vector3 away, out float gap)
    {
        (away, gap) = (default, 0);
        if (!entities.HasComponent<TroopCarrier>(neighbor) || !GarrisonRules.IsInfantry(entities, entity)) return false;
        WorldTransform hull = entities.GetComponent<WorldTransform>(neighbor);
        Vector3 forward = NormalizeHorizontal(Vector3.Transform(Vector3.UnitZ, hull.Rotation)), right = new(forward.Z, 0, -forward.X);
        Vector3 offset = Horizontal(position - hull.Position);
        float x = Vector3.Dot(offset, right), z = Vector3.Dot(offset, forward);
        float outX = MathF.Abs(x) - hull.Scale.X * .5f, outZ = MathF.Abs(z) - hull.Scale.Z * .5f;
        Vector3 sideways = right * (x < 0 ? -1 : 1), lengthways = forward * (z < 0 ? -1 : 1);
        if (outX <= 0 || outZ <= 0)
        {
            // In front of one side, or inside the hull and next to that side.
            bool side = outX > outZ;
            (away, gap) = side ? (sideways, outX) : (lengthways, outZ);
            return true;
        }
        gap = MathF.Sqrt(outX * outX + outZ * outZ);
        away = (sideways * outX + lengthways * outZ) / gap;
        return true;
    }

    // Several vehicles close together can form a pocket. A squad that got stuck there climbs over them, and goes on once it has begun.
    private static bool SqueezesPast(EntityRegistry entities, EntityId entity, float gap) =>
        gap < CarrierGapMeters - .05f || entities.TryGetComponent(entity, out GroundMovementState state) && state.StalledTicks > CarrierPatienceTicks;

    private void ResolveMobilePenetration(
        EntityRegistry entities,
        EntityId entity,
        Vector3 position,
        ref Vector3 candidate,
        in GroundMovement movement)
    {
        if (_spatialIndex is null)
        {
            return;
        }

        ReadOnlySpan<EntityId> neighbors = _neighborBuffer.Results;

        for (int index = 0; index < neighbors.Length; index++)
        {
            EntityId neighbor = neighbors[index];
            if (neighbor == entity ||
                !_spatialIndex.TryGetEntry(
                    neighbor,
                    out SpatialEntry entry) ||
                entry.Metadata.Mobility != SpatialMobility.Mobile)
            {
                continue;
            }

            if (AwayFromCarrier(entities, entity, neighbor, candidate, out Vector3 aside, out float gap))
            {
                if (gap < CarrierGapMeters &&
                    !(AwayFromCarrier(entities, entity, neighbor, position, out _, out float before) && SqueezesPast(entities, entity, before))) candidate += aside * (CarrierGapMeters - gap);
                continue;
            }

            float combinedRadius =
                movement.Radius + HorizontalRadius(entry.Bounds);
            Vector3 away = Horizontal(candidate - entry.Position);
            float distanceSquared = away.LengthSquared();

            if (distanceSquared >= combinedRadius * combinedRadius)
            {
                continue;
            }

            float distance = MathF.Sqrt(
                MathF.Max(distanceSquared, 0.0f));

            if (distanceSquared <= MinimumDirectionLengthSquared)
            {
                away = DeterministicSeparationAxis(entity, neighbor);
                distance = 0.0f;
            }
            else
            {
                away /= distance;
            }

            candidate += away * (combinedRadius - distance);
        }
    }

    private void ResolveStaticPenetration(
        EntityRegistry entities,
        EntityId entity,
        ref Vector3 candidate,
        in GroundMovement movement,
        float vehicleTop)
    {
        if (_spatialIndex is null)
        {
            return;
        }

        ReadOnlySpan<EntityId> obstacles = _obstacleBuffer.Results;
        float clearance =
            movement.Radius +
            _options.ObstacleClearanceMeters;

        for (int index = 0; index < obstacles.Length; index++)
        {
            EntityId obstacle = obstacles[index];
            if (obstacle == entity ||
                !_spatialIndex.TryGetEntry(
                    obstacle,
                    out SpatialEntry entry) ||
                entry.Metadata.Mobility != SpatialMobility.Static ||
                LetsPass(entities, entity, obstacle, entry.Bounds, vehicleTop))
            {
                continue;
            }

            AxisAlignedBounds bounds = entry.Bounds;
            bool insideX =
                candidate.X >= bounds.Minimum.X &&
                candidate.X <= bounds.Maximum.X;
            bool insideZ =
                candidate.Z >= bounds.Minimum.Z &&
                candidate.Z <= bounds.Maximum.Z;

            if (insideX && insideZ)
            {
                PushOutsideBounds(
                    ref candidate,
                    bounds,
                    clearance);
                continue;
            }

            Vector3 closest = ClosestHorizontalPoint(
                candidate,
                bounds);
            Vector3 away = Horizontal(candidate - closest);
            float distanceSquared = away.LengthSquared();

            if (distanceSquared >= clearance * clearance)
            {
                continue;
            }

            float distance = MathF.Sqrt(
                MathF.Max(distanceSquared, 0.0f));
            if (distanceSquared <= MinimumDirectionLengthSquared)
            {
                away = DeterministicSeparationAxis(entity, obstacle);
                distance = 0.0f;
            }
            else
            {
                away /= distance;
            }

            candidate += away * (clearance - distance);
        }
    }

    private static bool LetsPass(EntityRegistry entities, EntityId mover, EntityId obstacle,
        in AxisAlignedBounds bounds, float vehicleTop) =>
        // Soldiers walk between tank traps.
        Fortification.KindOf(entities, obstacle) == FortificationKind.TankTrap &&
        entities.TryGetComponent(mover, out NavigationAgent agent) && agent.MovementClass == NavigationMovementClass.Infantry ||
        // Elevated carriers only clear vehicles that fit below their physical bounds.
        // Their real supports remain ordinary ground obstacles.
        float.IsFinite(vehicleTop) && vehicleTop < bounds.Minimum.Y &&
        entities.TryGetComponent(obstacle, out ConveyorPiece piece) && !piece.Placement.IsSupport;

    private bool TryApplyTerrain(
        ref Vector3 candidate,
        in GroundMovement movement)
    {
        if (_terrainQuery is null)
        {
            return true;
        }

        if (!_terrainQuery.TrySampleHeight(
                candidate.X,
                candidate.Z,
                out float height) ||
            !_terrainQuery.TrySampleNormal(
                candidate.X,
                candidate.Z,
                out Vector3 normal))
        {
            return false;
        }

        float slopeDegrees =
            MathF.Acos(Math.Clamp(normal.Y, -1.0f, 1.0f)) *
            RadiansToDegrees;

        if (slopeDegrees > movement.MaximumSlopeDegrees)
        {
            return false;
        }

        candidate.Y = height + movement.HeightOffset;
        return true;
    }

    private WorldTransform SnapToTerrain(
        in WorldTransform transform,
        in GroundMovement movement)
    {
        if (_terrainQuery is null ||
            !_terrainQuery.TrySampleHeight(
                transform.Position.X,
                transform.Position.Z,
                out float height))
        {
            return transform;
        }

        return transform with
        {
            Position = new Vector3(
                transform.Position.X,
                height + movement.HeightOffset,
                transform.Position.Z)
        };
    }

    private void AddDebugAgent(
        EntityId entity,
        Vector3 position,
        in GroundMovementState state,
        in GroundMovement movement,
        Vector3 target,
        bool hasTarget)
    {
        if (!DebugCaptureEnabled)
        {
            return;
        }

        _debugAgents.Add(
            new GroundMovementDebugAgent(
                entity,
                position,
                state.Velocity,
                target,
                movement.Radius,
                movement.SeparationRadius,
                state.Status,
                hasTarget));
    }

    private static Vector3 ClosestHorizontalPoint(
        Vector3 point,
        in AxisAlignedBounds bounds)
    {
        return new Vector3(
            Math.Clamp(point.X, bounds.Minimum.X, bounds.Maximum.X),
            point.Y,
            Math.Clamp(point.Z, bounds.Minimum.Z, bounds.Maximum.Z));
    }

    private static void PushOutsideBounds(
        ref Vector3 point,
        in AxisAlignedBounds bounds,
        float clearance)
    {
        float toMinimumX = point.X - bounds.Minimum.X;
        float toMaximumX = bounds.Maximum.X - point.X;
        float toMinimumZ = point.Z - bounds.Minimum.Z;
        float toMaximumZ = bounds.Maximum.Z - point.Z;

        float nearest = MathF.Min(
            MathF.Min(toMinimumX, toMaximumX),
            MathF.Min(toMinimumZ, toMaximumZ));

        if (nearest == toMinimumX)
        {
            point.X = bounds.Minimum.X - clearance;
        }
        else if (nearest == toMaximumX)
        {
            point.X = bounds.Maximum.X + clearance;
        }
        else if (nearest == toMinimumZ)
        {
            point.Z = bounds.Minimum.Z - clearance;
        }
        else
        {
            point.Z = bounds.Maximum.Z + clearance;
        }
    }

    private static float HorizontalRadius(
        in AxisAlignedBounds bounds)
    {
        return MathF.Max(
            bounds.Extents.X,
            bounds.Extents.Z);
    }

    private static Vector3 DeterministicSeparationAxis(
        EntityId left,
        EntityId right)
    {
        return left < right
            ? -Vector3.UnitX
            : Vector3.UnitX;
    }

    private static Vector3 PerpendicularAvoidanceAxis(
        Vector3 direction,
        EntityId entity)
    {
        Vector3 lateral = new(
            direction.Z,
            0.0f,
            -direction.X);

        if ((entity.Index & 1U) != 0)
        {
            lateral = -lateral;
        }

        return NormalizeHorizontal(lateral);
    }

    private static Vector3 NormalizeHorizontal(Vector3 value)
    {
        Vector3 horizontal = Horizontal(value);
        float lengthSquared = horizontal.LengthSquared();

        return lengthSquared <= MinimumDirectionLengthSquared
            ? Vector3.Zero
            : horizontal / MathF.Sqrt(lengthSquared);
    }

    private static Vector3 Horizontal(Vector3 value)
    {
        return new Vector3(value.X, 0.0f, value.Z);
    }

    private static float MoveTowards(
        float current,
        float target,
        float maximumDelta)
    {
        if (MathF.Abs(target - current) <= maximumDelta)
        {
            return target;
        }

        return current +
               MathF.CopySign(maximumDelta, target - current);
    }

    private static float MoveTowardsAngle(
        float current,
        float target,
        float maximumDelta)
    {
        float delta = MathF.IEEERemainder(
            target - current,
            MathF.Tau);
        float next = MathF.Abs(delta) <= maximumDelta
            ? target
            : current + MathF.CopySign(maximumDelta, delta);

        return GroundMovementState.NormalizeAngle(next);
    }
}


