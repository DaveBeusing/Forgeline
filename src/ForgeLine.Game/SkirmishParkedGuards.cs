using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const float ParkedGuardReachMeters = 8.0f;
    private const ulong ParkedGuardStallTicks = 10 * FixedTickClock.DefaultTicksPerSecond;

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

    // A truck that owns its bay never counts as stalled, although a squad beside the lane can keep it from turning away.
    private static bool IsHeldBehindDock(SimulationContext context, EntityId truck) =>
        context.Entities.TryGetComponent(truck, out VehicleDockVisit visit) && visit.Generation > 0 && visit.Status == VehicleDockStatus.Exiting &&
        context.Entities.TryGetComponent(truck, out GroundMovementState motion) && motion.Status == GroundMovementStatus.TacticallyPaused &&
        context.Entities.TryGetComponent(truck, out CargoTransportRuntimeState cargo) &&
        context.Tick.Value >= cargo.StateChangedAtTick.Value + 6 * ParkedGuardStallTicks;

    private bool IsParkedGuard(SimulationContext context, EntityId unit) =>
        context.Entities.HasComponent<WorldTransform>(unit) &&
        context.Entities.TryGetComponent(unit, out UnitIdentity identity) && identity.UnitId != UnitIds.CombatEngineer &&
        !context.Entities.HasComponent<StalledUnitDetour>(unit) &&
        !context.Entities.HasComponent<ResupplyOrder>(unit) &&
        !TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _) &&
        context.Entities.TryGetComponent(unit, out CombatOrderState order) &&
        order.Kind is CombatOrderKind.HoldPosition or CombatOrderKind.Retreat &&
        (!context.Entities.TryGetComponent(unit, out UnitFuelState fuel) ||
         _inventories.Contains(fuel.InventoryId) &&
         _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) >= fuel.Capacity * 0.15);
}
