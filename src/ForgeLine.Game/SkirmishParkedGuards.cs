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
            if (!context.Entities.TryGetComponent(vehicle, out StalledUnit stalled) ||
                stalled.Attempts == 0 ||
                context.Tick.Value < stalled.Since.Value + ParkedGuardStallTicks ||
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

    private bool IsParkedGuard(SimulationContext context, EntityId unit) =>
        context.Entities.HasComponent<WorldTransform>(unit) &&
        context.Entities.TryGetComponent(unit, out UnitIdentity identity) && identity.UnitId != UnitIds.CombatEngineer &&
        !context.Entities.HasComponent<StalledUnitDetour>(unit) &&
        !context.Entities.HasComponent<ResupplyOrder>(unit) &&
        !TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _) &&
        // A unit fresh from the factory has had no order at all and is just as much in the way.
        (!context.Entities.TryGetComponent(unit, out CombatOrderState order) ||
         order.Kind is CombatOrderKind.HoldPosition or CombatOrderKind.Retreat) &&
        (!context.Entities.TryGetComponent(unit, out UnitFuelState fuel) ||
         _inventories.Contains(fuel.InventoryId) &&
         _inventories.GetAvailableQuantity(fuel.InventoryId, ResourceIds.Fuel) >= fuel.Capacity * 0.15);
}
