using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const float ParkedGuardReachMeters = 8.0f;
    private const ulong ParkedGuardStallTicks = 10 * FixedTickClock.DefaultTicksPerSecond;

    private const float EscortReachMeters = 24.0f;

    private readonly VehicleDockingService? _docking;

    // Squads wait where their barracks released them. When a vehicle has failed to get past one,
    // the closest squad moves to open ground nearby. One order per evaluation is enough.
    private void ClearParkedGuard(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned)
    {
        if (_docking is null) return;

        foreach (EntityId vehicle in owned.Units)
        {
            bool stuck = context.Entities.TryGetComponent(vehicle, out StalledUnit stalled) && stalled.Attempts > 0 &&
                context.Tick.Value >= stalled.Since.Value + ParkedGuardStallTicks;
            if (!stuck && !IsHeldBehindDock(context, vehicle) ||
                !context.Entities.TryGetComponent(vehicle, out WorldTransform transform))
            {
                continue;
            }

            EntityId guard = owned.CombatUnits
                .Where(unit => unit != vehicle && IsParkedGuard(context, unit) &&
                    HorizontalDistanceSquared(context.Entities.GetComponent<WorldTransform>(unit).Position, transform.Position) <=
                        ParkedGuardReachMeters * ParkedGuardReachMeters)
                .OrderBy(unit => HorizontalDistanceSquared(
                    context.Entities.GetComponent<WorldTransform>(unit).Position, transform.Position))
                .ThenBy(static unit => unit)
                .FirstOrDefault(EntityId.Invalid);
            if (!guard.IsValid ||
                !_docking.TryFindParkingPlace(context.Entities, guard, transform.Position, out var place)) continue;

            new AttackMoveCommand(controller.Player, [guard], place, context.Tick).Execute(context);
            VehicleDockingService.StepAside(context, controller.Player, guard, place);
            return;
        }
    }

    // The supply truck drives to the scout, and the scout wants to get past the truck. On open ground they go
    // around each other. In a street they would face each other for good, so the truck moves out of the way.
    private void ClearEscortAhead(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, EntityId scout)
    {
        if (_docking is null ||
            !context.Entities.TryGetComponent(scout, out StalledUnit stalled) || context.Tick.Value < stalled.Since.Value + ParkedGuardStallTicks ||
            !context.Entities.TryGetComponent(scout, out GroundMovementState motion) || motion.Status != GroundMovementStatus.TacticallyPaused ||
            context.Entities.HasComponent<StalledUnitDetour>(scout) ||
            !context.Entities.TryGetComponent(scout, out WorldTransform transform)) return;

        var forward = new Vector3(MathF.Sin(motion.HeadingRadians), 0, MathF.Cos(motion.HeadingRadians));
        foreach (EntityId truck in owned.Units)
        {
            if (!context.Entities.HasComponent<SupplyTruck>(truck) || IsMakingWay(context, truck) ||
                context.Entities.HasComponent<VehicleDockVisit>(truck) || context.Entities.HasComponent<VehicleQueueEntry>(truck) ||
                !context.Entities.TryGetComponent(truck, out WorldTransform ahead) ||
                HorizontalDistanceSquared(ahead.Position, transform.Position) > EscortReachMeters * EscortReachMeters ||
                Vector3.Dot(ahead.Position - transform.Position, forward) <= 0 ||
                !_docking.TryFindParkingPlace(context.Entities, truck, transform.Position, out var place)) continue;

            VehicleDockingService.StepAside(context, controller.Player, truck, place);
            return;
        }
    }

    // The scout gets its supplies from this distance. Any closer, the truck would only stand in its way.
    private static float ScoutSupplyDistance(in SupplyTruck truck) => truck.ResupplyRangeMeters * 0.9f;

    private static void HoldBesideScout(SimulationContext context, SkirmishOpponentController controller, EntityId escort, EntityId scout)
    {
        if (IsMakingWay(context, escort) || context.Entities.HasComponent<MovementGroupMember>(escort) ||
            !context.Entities.TryGetComponent(escort, out SupplyTruck truck) ||
            HorizontalDistanceSquared(context.Entities.GetComponent<WorldTransform>(escort).Position,
                context.Entities.GetComponent<WorldTransform>(scout).Position) > ScoutSupplyDistance(truck) * ScoutSupplyDistance(truck)) return;
        new StopMovementCommand(controller.Player, [escort], context.Tick).Execute(context);
    }

    private static bool IsMakingWay(SimulationContext context, EntityId truck) => context.Entities.HasComponent<StalledUnitDetour>(truck);

    // A truck that owns its bay never counts as stalled, although a squad beside the lane can keep it from turning away.
    private static bool IsHeldBehindDock(SimulationContext context, EntityId truck) =>
        context.Entities.TryGetComponent(truck, out VehicleDockVisit visit) && visit.Generation > 0 && visit.Status == VehicleDockStatus.Exiting &&
        context.Entities.TryGetComponent(truck, out GroundMovementState motion) && motion.Status == GroundMovementStatus.TacticallyPaused &&
        context.Entities.TryGetComponent(truck, out CargoTransportRuntimeState cargo) &&
        context.Tick.Value >= cargo.StateChangedAtTick.Value + 6 * ParkedGuardStallTicks;

    private bool IsParkedGuard(SimulationContext context, EntityId unit) =>
        context.Entities.HasComponent<WorldTransform>(unit) &&
        context.Entities.TryGetComponent(unit, out UnitIdentity identity) && !identity.Roles.Has(UnitRole.Engineer) &&
        !context.Entities.HasComponent<StalledUnitDetour>(unit) &&
        !context.Entities.HasComponent<ResupplyOrder>(unit) &&
        // A scout that waits for its supply truck keeps the order to go to where it already stands.
        VehicleDockingService.HasArrived(context, unit) &&
        // A unit fresh from the factory has had no order at all and is just as much in the way.
        (!context.Entities.TryGetComponent(unit, out CombatOrderState order) ||
         order.Kind is CombatOrderKind.HoldPosition or CombatOrderKind.Retreat ||
         !context.Entities.TryGetComponent(unit, out TacticalCombatState combat) ||
         combat.Status is not (CombatOrderStatus.Engaging or CombatOrderStatus.Pursuing)) &&
        (!context.Entities.TryGetComponent(unit, out UnitFuelState fuel) ||
         _inventories.Contains(fuel.InventoryId) &&
         _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) >= fuel.Capacity * 0.15);
}
