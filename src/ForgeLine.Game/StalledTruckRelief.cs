using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

internal readonly record struct StalledTruck(Vector3 Anchor, SimulationTick Since, int Attempts);
internal readonly record struct StalledTruckDetour(MovementOrder Detour, MovementOrder Resume, SimulationTick Until);

public sealed partial class VehicleDockingService
{
    // Regular waits for a crossing, queue or dock end well before this. A truck that has not
    // moved for this long is part of a circular wait the local traffic rules cannot see.
    private const int StallTicks = 60 * FixedTickClock.DefaultTicksPerSecond;
    private const int DetourTicks = 10 * FixedTickClock.DefaultTicksPerSecond;
    private const int DetourDirections = 8;
    private const int DetourCandidates = DetourDirections * 2;
    private readonly List<EntityId> _relieved = new();

    // Moves a stalled truck to free ground nearby for a moment, then continues its journey.
    // Every movement still passes the ordinary collision sweeps.
    internal void RelieveStalledTrucks(SimulationContext context)
    {
        var entities = context.Entities;
        _relieved.Clear();
        foreach (EntityId truck in entities.Query<GroundMovement, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            if (entities.HasComponent<CargoTransport>(truck) || entities.HasComponent<SupplyTruck>(truck)) _relieved.Add(truck);
        foreach (EntityId truck in _relieved)
        {
            if (entities.TryGetComponent(truck, out StalledTruckDetour detour))
            {
                ContinueDetour(context, truck, detour);
                continue;
            }
            if (entities.HasComponent<VehicleQueueMotion>(truck) ||
                entities.TryGetComponent(truck, out VehicleDockVisit visit) && visit.Generation > 0 ||
                !TacticalCommandUtilities.TryGetMovementIntent(context, truck, out MovementOrder order) || order.Kind != MovementOrderKind.Strategic ||
                !entities.TryGetComponent(truck, out GroundMovementState motion) || motion.Status == GroundMovementStatus.OutOfFuel)
            {
                if (entities.HasComponent<StalledTruck>(truck)) entities.RemoveComponent<StalledTruck>(truck);
                continue;
            }
            Vector3 position = entities.GetComponent<WorldTransform>(truck).Position;
            bool known = entities.TryGetComponent(truck, out StalledTruck stalled);
            if (!known || VehicleDockPose.HorizontalDistanceSquared(position, stalled.Anchor) > 1)
                Put(entities, truck, new StalledTruck(position, context.Tick, known &&
                    VehicleDockPose.HorizontalDistanceSquared(position, stalled.Anchor) < 32 * 32 ? stalled.Attempts : 0));
            else if (context.Tick.Value - stalled.Since.Value >= StallTicks)
                BeginDetour(context, truck, order, stalled);
        }
    }

    private void BeginDetour(SimulationContext context, EntityId truck, in MovementOrder order, in StalledTruck stalled)
    {
        var entities = context.Entities;
        var transform = entities.GetComponent<WorldTransform>(truck);
        var movement = entities.GetComponent<GroundMovement>(truck);
        float gap = transform.Scale.Z + movement.SeparationRadius + 1;
        for (int step = 0; step < DetourCandidates; step++)
        {
            int index = (stalled.Attempts + step) % DetourCandidates;
            float heading = index % DetourDirections * MathF.Tau / DetourDirections;
            Vector3 target = transform.Position +
                new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading)) * (gap * (1.5f + index / DetourDirections));
            if (!QueuePlaceClear(entities, EntityId.Invalid, truck, target, transform, heading) ||
                !StaticQueueConnectionClear(entities, EntityId.Invalid, truck, transform.Position, target, transform, preserveRoad: false) ||
                !DetourClearOfVehicles(entities, truck, transform, target, gap)) continue;
            if (_terrain is not null && _terrain.TrySampleHeight(target.X, target.Z, out float height)) target.Y = height + movement.HeightOffset;
            var detour = new MovementOrder(order.Issuer, target, context.Tick, context.Tick, MovementOrderKind.LocalApproach, heading);
            StopDockMotion(entities, truck);
            Put(entities, truck, detour);
            Put(entities, truck, new StalledTruckDetour(detour, order, new(context.Tick.Value + DetourTicks)));
            Put(entities, truck, stalled with { Since = context.Tick, Attempts = index + 1 });
            return;
        }
        Put(entities, truck, stalled with { Since = context.Tick });
    }

    private void ContinueDetour(SimulationContext context, EntityId truck, in StalledTruckDetour detour)
    {
        var entities = context.Entities;
        bool moving = TacticalCommandUtilities.TryGetMovementIntent(context, truck, out MovementOrder current);
        if (moving && current != detour.Detour)
        {
            // Escort duties repeat their order regularly. Only a different destination ends the detour.
            if (current.Kind != MovementOrderKind.Strategic || current.Issuer != detour.Resume.Issuer ||
                VehicleDockPose.HorizontalDistanceSquared(current.WorldTarget, detour.Resume.WorldTarget) > 16 * 16)
            {
                entities.RemoveComponent<StalledTruckDetour>(truck);
                return;
            }
            StopDockMotion(entities, truck);
            Put(entities, truck, detour.Detour);
            Put(entities, truck, detour with { Resume = current });
        }
        if (context.Tick.Value < detour.Until.Value) return;
        var resume = entities.GetComponent<StalledTruckDetour>(truck).Resume;
        entities.RemoveComponent<StalledTruckDetour>(truck);
        StopDockMotion(entities, truck);
        // A neighbour may prevent turning towards this direction. Try the remaining ones at once.
        if (entities.TryGetComponent(truck, out StalledTruck stalled) && stalled.Attempts < DetourCandidates &&
            VehicleDockPose.HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(truck).Position, stalled.Anchor) <= 1)
        {
            BeginDetour(context, truck, resume, stalled);
            if (entities.HasComponent<StalledTruckDetour>(truck)) return;
        }
        // Cargo and loading duties plan their own next leg.
        if (!entities.HasComponent<CargoTransportOrder>(truck) && !entities.HasComponent<SupplyLoadingOrder>(truck))
            Put(entities, truck, resume with { SubmittedAtTick = context.Tick, AcceptedAtTick = context.Tick });
    }

    private static bool DetourClearOfVehicles(EntityRegistry entities, EntityId truck, in WorldTransform vehicle, Vector3 target, float gap)
    {
        Vector3 travel = target - vehicle.Position; travel.Y = 0;
        float length = travel.Length();
        Vector3 forward = travel / length;
        foreach (EntityId other in entities.Query<GroundMovement, WorldTransform>())
        {
            if (other == truck) continue;
            var obstacle = entities.GetComponent<WorldTransform>(other);
            if (VehicleDockPose.HorizontalDistanceSquared(target, obstacle.Position) < gap * gap) return false;
            Vector3 offset = obstacle.Position - vehicle.Position; offset.Y = 0;
            float along = Vector3.Dot(offset, forward);
            if (along <= 0 || along >= length) continue;
            float across = (offset - forward * along).Length();
            float clearance = vehicle.Scale.X * .5f + MathF.Sqrt(obstacle.Scale.X * obstacle.Scale.X + obstacle.Scale.Z * obstacle.Scale.Z) * .5f;
            if (across < clearance) return false;
        }
        return true;
    }
}
