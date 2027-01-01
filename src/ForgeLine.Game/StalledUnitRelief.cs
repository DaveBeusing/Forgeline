using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Core;
using ForgeLine.Combat;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

internal readonly record struct StalledUnit(Vector3 Anchor, SimulationTick Since, int Attempts);
/// <param name="Roll">1 while the unit rolls straight ahead to gain room for a turn, -1 while it backs off.</param>
internal readonly record struct StalledUnitDetour(MovementOrder Detour, MovementOrder Resume, SimulationTick Until,
    int Roll = 0, SimulationTick RollUntil = default);

public sealed partial class VehicleDockingService
{
    // Regular waits for a crossing, queue or dock end well before this. A unit that has not
    // moved for this long is part of a circular wait the local traffic rules cannot see.
    // Haulage stops for everybody behind a jammed truck. Troops that share a place get along with less hurry, and
    // asking them aside sooner would only keep them from settling down. A truck that leaves a dock
    // also waits longer: its way out is straight, and whoever stands there is usually about to go.
    internal const int StallTicks = 20 * FixedTickClock.DefaultTicksPerSecond;
    private const int TroopStallTicks = 60 * FixedTickClock.DefaultTicksPerSecond;
    // Two vehicles that push against each other rock back and forth by a metre or two without getting anywhere.
    private const float StallRadiusMeters = 3;
    private const int DetourTicks = 10 * FixedTickClock.DefaultTicksPerSecond;
    private const int DetourDirections = 8;
    private const int DetourCandidates = DetourDirections * 2;
    private static readonly int[] TightDirections = [0, 1, -1, 4, 3, -3, 2, -2];
    private const float ParkingRingMeters = 12;
    private const float DockQueueMeters = 40, DockSideMeters = 9;
    private const float LaneAheadMeters = 200;
    private readonly List<EntityId> _relieved = new();
    private readonly List<(VehicleDockSlot Slot, EntityId Building, AxisAlignedBounds Reach)> _blockedLanes = new();
    private readonly List<(EntityId Unit, Vector3 Position, float HalfDiagonal)> _standing = new();

    // Moves a stalled unit to free ground nearby for a moment, then continues its journey.
    // Every movement still passes the ordinary collision sweeps.
    internal void RelieveStalledUnits(SimulationContext context)
    {
        var entities = context.Entities;
        _relieved.Clear();
        _standing.Clear();
        foreach (EntityId unit in entities.Query<GroundMovement, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            // Engineers follow their construction jobs. Pulling them aside would delay the build order.
            // One without a job makes way like everybody else.
            if (!entities.TryGetComponent(unit, out UnitIdentity identity) || !identity.Roles.Has(UnitRole.Engineer) ||
                entities.HasComponent<StalledUnitDetour>(unit) ||
                !entities.HasComponent<FieldWorkOrder>(unit) && !entities.HasComponent<RecoverWreckOrder>(unit) && HasArrived(context, unit))
                _relieved.Add(unit);
        _blockedLanes.Clear();
        foreach (EntityId truck in entities.Query<VehicleDockVisit>(QueryIterationOrder.StableByEntityIndex))
        {
            var waiting = entities.GetComponent<VehicleDockVisit>(truck);
            if (waiting.Status == VehicleDockStatus.Blocked && waiting.Reason == VehicleDockBlockReason.Obstructed &&
                entities.TryGetComponent(truck, out ControllableEntity controlled))
                _blockedLanes.Add((new(truck, waiting.Generation, waiting.Pose, controlled.Owner), waiting.Building, waiting.Pose.LaneReach));
        }
        foreach (EntityId unit in _relieved)
        {
            if (entities.TryGetComponent(unit, out StalledUnitDetour detour))
            {
                ContinueDetour(context, unit, detour);
                continue;
            }
            bool docking = entities.TryGetComponent(unit, out VehicleDockVisit visit);
            // Trucks leaving a dock bumper to bumper can also hold each other in place.
            bool departing = docking && visit.Generation == 0 && visit.Status == VehicleDockStatus.Exiting;
            bool intends = TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder order);
            bool blocksLane = StandsInBlockedLane(entities, unit, out var lane);
            bool idle = blocksLane && HasArrived(context, unit);
            if (blocksLane && !intends)
            {
                order = new MovementOrder(lane.Slot.Owner, entities.GetComponent<WorldTransform>(unit).Position, context.Tick, context.Tick);
                intends = true;
            }
            // A place in the queue is a good reason to stand still, being stopped on the way there is none. Two trucks that stop
            // each other in front of a bay would keep it blocked for good. A truck that finds no way to its dock also loses its
            // order for a moment and gets the same one again. It still stands in the same spot, so its time goes on.
            bool queueing = IsTruck(entities, unit) && (docking ? visit.Generation == 0 && !departing : entities.HasComponent<VehicleQueueMotion>(unit));
            if (queueing && !intends && entities.HasComponent<StalledUnit>(unit)) continue;
            bool circling = entities.HasComponent<VehicleQueueMotion>(unit) && CirclesInPlace(entities, unit);
            bool stoppedInQueue = circling || queueing && intends && !StandsInItsPlace(entities, unit, order);
            if (docking && visit.Generation > 0 || !intends ||
                !blocksLane && !stoppedInQueue && (entities.HasComponent<VehicleQueueMotion>(unit) ||
                    order.Kind != MovementOrderKind.Strategic && !departing && !IsLaggingInFormation(entities, unit, order)) ||
                !entities.TryGetComponent(unit, out GroundMovementState motion) || motion.Status == GroundMovementStatus.OutOfFuel ||
                IsHeldByCombat(entities, unit))
            {
                if (entities.HasComponent<StalledUnit>(unit)) entities.RemoveComponent<StalledUnit>(unit);
                continue;
            }
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            bool known = entities.TryGetComponent(unit, out StalledUnit stalled);
            if (circling && known && context.Tick.Value - stalled.Since.Value >= (ulong)StallTicks) BeginDetour(context, unit, order, stalled);
            else if (!known || !circling && VehicleDockPose.HorizontalDistanceSquared(position, stalled.Anchor) > StallRadiusMeters * StallRadiusMeters)
                Put(entities, unit, new StalledUnit(position, context.Tick, known &&
                    VehicleDockPose.HorizontalDistanceSquared(position, stalled.Anchor) < 32 * 32 ? stalled.Attempts : 0));
            else if (context.Tick.Value - stalled.Since.Value >= (blocksLane || IsTruck(entities, unit) && !departing ? (ulong)StallTicks : TroopStallTicks))
            {
                // Whatever stands across the way out of a dock, such as a new building, is still there after the first detour.
                // The dock itself is free already, so the truck looks for another way like any other.
                if (departing && stalled.Attempts > 0)
                {
                    StopDockMotion(entities, unit);
                    entities.RemoveComponent<VehicleDockVisit>(unit);
                    continue;
                }
                BeginDetour(context, unit, order, stalled);
                // Whoever has nothing to do stays where it went. On its way back it would only stand in the lane again.
                if (idle && entities.TryGetComponent(unit, out StalledUnitDetour away))
                {
                    Put(entities, unit, away with { Resume = order with { WorldTarget = away.Detour.WorldTarget } });
                    if (entities.TryGetComponent(unit, out CombatOrderState combat) && combat.HasDestination && combat.Kind == CombatOrderKind.AttackMove)
                        entities.SetComponent(unit, new CombatOrderState(combat.Kind, combat.Issuer, combat.ExplicitTarget, away.Detour.WorldTarget, true,
                            away.Detour.WorldTarget, combat.PursuitLeashMeters, combat.Formation, combat.SubmittedAtTick, combat.AcceptedAtTick));
                }
                // Right beside the building there is no room to turn. A truck that lost its job in the bay leaves like all others.
                if (blocksLane && !entities.HasComponent<StalledUnitDetour>(unit)) LeaveLaneAhead(context, unit, lane.Slot, lane.Building);
            }
        }
    }

    // Keeps turning in front of its place without getting closer to it.
    private static bool CirclesInPlace(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out GroundMovementState motion) && motion.Status == GroundMovementStatus.Stuck &&
        motion.StalledTicks >= StallTicks;

    // An attack move that has reached its end renews its last step for as long as the unit stands there.
    internal static bool HasArrived(SimulationContext context, EntityId unit) =>
        !TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder order) || order.Kind == MovementOrderKind.Strategic &&
        VehicleDockPose.HorizontalDistanceSquared(order.WorldTarget, context.Entities.GetComponent<WorldTransform>(unit).Position) <= 2 * 2;

    private static bool StandsInItsPlace(EntityRegistry entities, EntityId truck, in MovementOrder order) =>
        VehicleDockPose.HorizontalDistanceSquared(order.WorldTarget, entities.GetComponent<WorldTransform>(truck).Position) <= 2 * 2 ||
        order.Kind == MovementOrderKind.LocalApproach && entities.TryGetComponent(truck, out GroundMovementState motion) &&
        motion.Status == GroundMovementStatus.Arrived;

    private static bool IsTruck(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<CargoTransport>(unit) || entities.HasComponent<SupplyTruck>(unit);

    // The next truck for a bay waits until its lane is free. Whoever stands there must leave, even if it waits
    // for that same bay behind the truck or has nothing to do. Otherwise both wait for good.
    private bool StandsInBlockedLane(EntityRegistry entities, EntityId unit, out (VehicleDockSlot Slot, EntityId Building, AxisAlignedBounds Reach) lane)
    {
        lane = default;
        if (_blockedLanes.Count == 0 || !entities.TryGetComponent(unit, out ControllableEntity controlled)) return false;
        var bounds = VehicleBounds(entities.GetComponent<WorldTransform>(unit));
        foreach (ref readonly var blocked in CollectionsMarshal.AsSpan(_blockedLanes))
        {
            if (bounds.Maximum.X < blocked.Reach.Minimum.X || bounds.Minimum.X > blocked.Reach.Maximum.X ||
                bounds.Maximum.Z < blocked.Reach.Minimum.Z || bounds.Minimum.Z > blocked.Reach.Maximum.Z) continue;
            ref readonly VehicleDockSlot slot = ref blocked.Slot;
            if (slot.Truck == unit || slot.Owner != controlled.Owner || !slot.Pose.IntersectsLane(bounds)) continue;
            lane = blocked;
            return true;
        }
        return false;
    }

    private void LeaveLaneAhead(SimulationContext context, EntityId unit, in VehicleDockSlot slot, EntityId building)
    {
        var entities = context.Entities;
        var transform = entities.GetComponent<WorldTransform>(unit);
        var movement = entities.GetComponent<GroundMovement>(unit);
        Vector3 forward = new(MathF.Sin(slot.Pose.Heading), 0, MathF.Cos(slot.Pose.Heading));
        float gap = transform.Scale.Z + movement.SeparationRadius + 1;
        // A truck may wait far from the building, and its way there counts as its lane. Out there is room to turn,
        // and the way through the bay would lead across half of the map.
        if (VehicleDockPose.HorizontalDistanceSquared(slot.Pose.Service, transform.Position) > LaneAheadMeters * LaneAheadMeters) return;
        for (int step = 1; step <= 3; step++)
        {
            // Only straight ahead, from where the unit stands. The lane is as wide as one truck.
            Vector3 target = transform.Position + forward * (MathF.Max(0, Vector3.Dot(slot.Pose.Exit - transform.Position, forward)) + gap * step);
            if (!QueuePlaceClear(entities, building, unit, target, transform, slot.Pose.Heading) ||
                !StaticQueueConnectionClear(entities, building, unit, transform.Position, target, transform, preserveRoad: false) ||
                !DetourClearOfVehicles(entities, unit, transform, target, gap)) continue;
            if (_terrain is not null && _terrain.TrySampleHeight(target.X, target.Z, out float height)) target.Y = height + movement.HeightOffset;
            var detour = new MovementOrder(slot.Owner, target, context.Tick, context.Tick, MovementOrderKind.LocalApproach, slot.Pose.Heading);
            StopDockMotion(entities, unit);
            Put(entities, unit, detour);
            Put(entities, unit, new StalledUnitDetour(detour, new MovementOrder(slot.Owner, target, context.Tick, context.Tick),
                new(context.Tick.Value + DetourTicks)));
            return;
        }
    }

    private void BeginDetour(SimulationContext context, EntityId unit, in MovementOrder order, in StalledUnit stalled)
    {
        var entities = context.Entities;
        if (order.Kind == MovementOrderKind.FormationLocal)
        {
            // A comrade may be parked in front of its slot. Let the unit reach the shared destination on its own.
            var journey = entities.GetComponent<MovementGroupOrder>(entities.GetComponent<MovementGroupMember>(unit).Group);
            Vector3 destination = entities.TryGetComponent(unit, out FormationPlace place) ? place.Position : journey.Destination;
            ClearFormationMembership(entities, unit);
            StopDockMotion(entities, unit);
            Put(entities, unit, new MovementOrder(journey.Issuer, destination, journey.SubmittedAtTick, context.Tick));
            Put(entities, unit, stalled with { Since = context.Tick });
            return;
        }
        var transform = entities.GetComponent<WorldTransform>(unit);
        var movement = entities.GetComponent<GroundMovement>(unit);
        float gap = transform.Scale.Z + movement.SeparationRadius + 1;
        // The second round only looks for a way out between buildings, because nowhere nearby is enough room to wait.
        int ahead = (int)MathF.Round(MathF.Atan2(Vector3.Transform(Vector3.UnitZ, transform.Rotation).X,
            Vector3.Transform(Vector3.UnitZ, transform.Rotation).Z) / (MathF.Tau / DetourDirections));
        // A unit in the lane of a bay has the way through the bay instead.
        int candidates = StandsInBlockedLane(entities, unit, out _) ? DetourCandidates : DetourCandidates * 2;
        for (int step = 0; step < candidates; step++)
        {
            bool tight = step >= DetourCandidates;
            int index = (stalled.Attempts + step) % DetourCandidates;
            // Beside a wall a truck cannot turn, so straight ahead and straight back come first.
            int side = tight ? ahead + DetourDirections * 2 + TightDirections[index % DetourDirections] : index;
            float heading = side % DetourDirections * MathF.Tau / DetourDirections;
            Vector3 direction = new(MathF.Sin(heading), 0, MathF.Cos(heading));
            Vector3 target = transform.Position + direction * (gap * (tight ? .75f + index / DetourDirections * .5f : 1.5f + index / DetourDirections));
            if (tight)
            {
                if (!GapBetweenBuildings(entities, unit, target, transform, direction) || !DetourClearOfVehicles(entities, unit, transform, target, gap)) continue;
            }
            else if (!QueuePlaceClear(entities, EntityId.Invalid, unit, target, transform, heading) ||
                // Whoever stands right at a building can only leave it, so the way counts from two metres away.
                !StaticQueueConnectionClear(entities, EntityId.Invalid, unit, transform.Position + direction * 2, target, transform, preserveRoad: false) ||
                !DetourClearOfVehicles(entities, unit, transform, target, gap)) continue;
            if (_terrain is not null && _terrain.TrySampleHeight(target.X, target.Z, out float height)) target.Y = height + movement.HeightOffset;
            var detour = new MovementOrder(order.Issuer, target, context.Tick, context.Tick, MovementOrderKind.LocalApproach, heading);
            StopDockMotion(entities, unit);
            Put(entities, unit, detour);
            Put(entities, unit, new StalledUnitDetour(detour, order, new(context.Tick.Value + DetourTicks)));
            Put(entities, unit, stalled with { Since = context.Tick, Attempts = index + 1 + (tight ? DetourCandidates : 0) });
            return;
        }
        // Boxed in: only a parked neighbour stepping aside can help now.
        Put(entities, unit, stalled with { Since = context.Tick, Attempts = DetourCandidates });
    }

    // Measures the distance to the buildings themselves. A truck in the corner between an extractor and a barracks is
    // closer to both than any place in a queue may be, and the area where the barracks releases its squads is empty now.
    private bool GapBetweenBuildings(EntityRegistry entities, EntityId unit, Vector3 target, in WorldTransform vehicle, Vector3 direction)
    {
        if (_navigation is not null && entities.TryGetComponent(unit, out NavigationAgent agent) &&
            (!_navigation.World.Grid.TryWorldToCell(target, out var cell) || !_navigation.World.Grid.IsTraversable(cell, agent.Capabilities)) ||
            _terrain is not null && !_terrain.TrySampleHeight(target.X, target.Z, out _)) return false;
        if (_spatial is null) return true;
        float half = MathF.Sqrt(vehicle.Scale.X * vehicle.Scale.X + vehicle.Scale.Z * vehicle.Scale.Z) * .5f;
        float beside = vehicle.Scale.X * .5f + .5f;
        var margin = new Vector3(half, 12, half);
        _spatial.QueryAabb(new AxisAlignedBounds(Vector3.Min(vehicle.Position, target) - margin, Vector3.Max(vehicle.Position, target) + margin), _queueNeighbors);
        float length = Vector3.Dot(target - vehicle.Position, direction);
        foreach (EntityId neighbor in _queueNeighbors.Results)
        {
            if (neighbor == unit || !entities.IsAlive(neighbor) || Fortification.IsPassable(entities, neighbor) ||
                entities.HasComponent<GroundMovement>(neighbor) || !entities.TryGetComponent(neighbor, out SpatialPresence presence)) continue;
            var box = presence.CreateEntry(neighbor, entities.GetComponent<WorldTransform>(neighbor)).Bounds;
            for (float along = 1; along <= length; along++)
            {
                Vector3 point = vehicle.Position + direction * along;
                float room = along > length - 1 ? half : beside;
                if (VehicleDockPose.HorizontalDistanceSquared(point, Vector3.Clamp(point, box.Minimum, box.Maximum)) < room * room) return false;
            }
        }
        return true;
    }

    // Finds open ground nearby where a parked unit is in nobody's way.
    internal bool TryFindParkingPlace(EntityRegistry entities, EntityId unit, Vector3 avoid, out Vector3 place)
    {
        var transform = entities.GetComponent<WorldTransform>(unit);
        for (int ring = 1; ring <= 4; ring++)
        for (int direction = 0; direction < DetourDirections; direction++)
        {
            float heading = direction * MathF.Tau / DetourDirections;
            place = transform.Position + new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading)) * (ring * ParkingRingMeters);
            // Clearly away from the vehicle, so that the unit can also back out before it turns.
            if (Vector3.Dot(place - transform.Position, avoid - transform.Position) <=
                    -.5f * Vector3.Distance(place, transform.Position) * Vector3.Distance(avoid, transform.Position) &&
                VehicleDockPose.HorizontalDistanceSquared(place, avoid) >= ParkingRingMeters * ParkingRingMeters &&
                QueuePlaceClear(entities, EntityId.Invalid, unit, place, transform, heading) &&
                ParkingPlaceFree(entities, unit, transform with { Position = place })) return true;
        }
        place = default;
        return false;
    }

    // Finds the open ground closest to the wanted place where a unit can stand for long: outside buildings and every loading dock.
    internal bool TryFindGuardPlace(EntityRegistry entities, EntityId unit, Vector3 wanted, out Vector3 place)
    {
        var transform = entities.GetComponent<WorldTransform>(unit);
        for (int ring = 0; ring <= 6; ring++)
        for (int direction = 0; direction < (ring == 0 ? 1 : DetourDirections); direction++)
        {
            float heading = direction * MathF.Tau / DetourDirections;
            place = wanted + new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading)) * (ring * ParkingRingMeters);
            if (QueuePlaceClear(entities, EntityId.Invalid, unit, place, transform, heading) && OutsideDocks(entities, place, transform)) return true;
        }
        place = default;
        return false;
    }

    private static bool OutsideDocks(EntityRegistry entities, Vector3 place, in WorldTransform unit)
    {
        foreach (EntityId building in entities.Query<BuildingLoadingDock, WorldTransform>())
        {
            if (!VehicleDockPose.TryCreate(entities.GetComponent<BuildingLoadingDock>(building), entities.GetComponent<WorldTransform>(building), unit, out var pose)) continue;
            Vector3 lane = (pose.Exit - pose.Entry) with { Y = 0 };
            float length = lane.Length();
            if (length < .01f) continue;
            lane /= length;
            Vector3 offset = (place - pose.Entry) with { Y = 0 };
            float along = Vector3.Dot(offset, lane);
            // Trucks queue in front of the lane and need room to drive off behind it.
            if (along > -DockQueueMeters && along < length + ParkingRingMeters && (offset - lane * along).Length() < DockSideMeters) return false;
        }
        return true;
    }

    // Makes a unit leave at once, even from inside the safety margin of the vehicle beside it.
    internal static void StepAside(SimulationContext context, PlayerId owner, EntityId unit, Vector3 place)
    {
        var entities = context.Entities;
        Vector3 travel = place - entities.GetComponent<WorldTransform>(unit).Position;
        var detour = new MovementOrder(owner, place, context.Tick, context.Tick, MovementOrderKind.LocalApproach,
            MathF.Atan2(travel.X, travel.Z));
        var journey = new MovementOrder(owner, place, context.Tick, context.Tick);
        StopDockMotion(entities, unit);
        Put(entities, unit, detour);
        Put(entities, unit, new StalledUnitDetour(detour, journey, new(context.Tick.Value + DetourTicks)));
    }

    private static bool ParkingPlaceFree(EntityRegistry entities, EntityId unit, in WorldTransform parked)
    {
        var bounds = VehicleBounds(parked);
        foreach (EntityId visitor in entities.Query<VehicleDockVisit>())
            if (entities.GetComponent<VehicleDockVisit>(visitor).Pose.IntersectsLane(bounds)) return false;
        foreach (EntityId other in entities.Query<GroundMovement, WorldTransform>())
            if (other != unit && VehicleDockPose.HorizontalDistanceSquared(parked.Position,
                entities.GetComponent<WorldTransform>(other).Position) < ParkingRingMeters * ParkingRingMeters * .5f) return false;
        return true;
    }

    private void ContinueDetour(SimulationContext context, EntityId unit, in StalledUnitDetour detour)
    {
        var entities = context.Entities;
        bool moving = TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder current);
        if (moving && current != detour.Detour)
        {
            // Escort duties repeat their order regularly. Only a different destination ends the detour.
            if (current.Kind != MovementOrderKind.Strategic || current.Issuer != detour.Resume.Issuer ||
                VehicleDockPose.HorizontalDistanceSquared(current.WorldTarget, detour.Resume.WorldTarget) > 16 * 16)
            {
                entities.RemoveComponent<StalledUnitDetour>(unit);
                return;
            }
            StopDockMotion(entities, unit);
            Put(entities, unit, detour.Detour);
            Put(entities, unit, detour with { Resume = current });
        }
        if (context.Tick.Value < detour.Until.Value) return;
        var resume = entities.GetComponent<StalledUnitDetour>(unit).Resume;
        entities.RemoveComponent<StalledUnitDetour>(unit);
        StopDockMotion(entities, unit);
        // A neighbour may prevent turning towards this direction. Try the remaining ones at once.
        if (entities.TryGetComponent(unit, out StalledUnit stalled) && stalled.Attempts < DetourCandidates &&
            VehicleDockPose.HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(unit).Position, stalled.Anchor) <= 1)
        {
            BeginDetour(context, unit, resume, stalled);
            if (entities.HasComponent<StalledUnitDetour>(unit)) return;
        }
        // Dock departures, cargo and loading duties plan their own next leg.
        if (resume.Kind == MovementOrderKind.Strategic && !entities.HasComponent<CargoTransportOrder>(unit) && !entities.HasComponent<SupplyLoadingOrder>(unit))
        {
            var renewed = resume with { SubmittedAtTick = context.Tick, AcceptedAtTick = context.Tick };
            Put(entities, unit, renewed);
            SupplyRescueTravel.RedirectOwnedOrder(context, unit, resume, renewed);
        }
    }

    private static bool IsHeldByCombat(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out TacticalMovementConstraint tactical) && !tactical.CanMove ||
        entities.TryGetComponent(unit, out SuppressionMovementConstraint suppression) && !suppression.CanMove;

    private static bool IsLaggingInFormation(EntityRegistry entities, EntityId unit, in MovementOrder order) =>
        order.Kind == MovementOrderKind.FormationLocal &&
        entities.TryGetComponent(unit, out MovementGroupMember member) && entities.IsAlive(member.Group) &&
        entities.HasComponent<MovementGroupOrder>(member.Group) &&
        VehicleDockPose.HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(unit).Position, order.WorldTarget) > 4 * 4;

    private bool DetourClearOfVehicles(EntityRegistry entities, EntityId unit, in WorldTransform vehicle, Vector3 target, float gap)
    {
        // Nobody moves while units are relieved, and after a shared order hundreds of them may ask in the same step.
        if (_standing.Count == 0)
            foreach (EntityId other in entities.Query<GroundMovement, WorldTransform>())
            {
                var place = entities.GetComponent<WorldTransform>(other);
                _standing.Add((other, place.Position, MathF.Sqrt(place.Scale.X * place.Scale.X + place.Scale.Z * place.Scale.Z) * .5f));
            }
        Vector3 travel = target - vehicle.Position; travel.Y = 0;
        float length = travel.Length();
        Vector3 forward = travel / length;
        foreach (ref readonly var obstacle in CollectionsMarshal.AsSpan(_standing))
        {
            if (obstacle.Unit == unit) continue;
            if (VehicleDockPose.HorizontalDistanceSquared(target, obstacle.Position) < gap * gap) return false;
            Vector3 offset = obstacle.Position - vehicle.Position; offset.Y = 0;
            float along = Vector3.Dot(offset, forward);
            if (along <= 0 || along >= length) continue;
            float across = (offset - forward * along).Length();
            float clearance = vehicle.Scale.X * .5f + obstacle.HalfDiagonal;
            if (across < clearance) return false;
        }
        return true;
    }
}
