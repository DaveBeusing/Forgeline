using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const float FinishingRadiusMeters = 600.0f;
    private const float FinishingRouteAllowance = 1.1f;

    // Units already close to a barely defended enemy base finish the attack while their fuel lasts.
    // Waiting there for a tank or a supply truck only gives the enemy time to rebuild.
    private void SelectFinishingUnits(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence,
        SkirmishOpponentConfiguration configuration)
    {
        if (!owned.DeepOffensiveCommitted ||
            owned.CombatUnits.Count < configuration.MinimumAttackUnits)
        {
            return;
        }

        Vector3 enemyBase = SelectDeepOffensiveWaypoint(controller);
        EntityId reconReserve = ResolveReconReserveScout(context, owned);

        foreach (EntityId unit in owned.CombatUnits)
        {
            if (unit != reconReserve &&
                CanFinishAttack(context, unit, enemyBase, configuration))
            {
                owned.FinishingUnits.Add(unit);
            }
        }

        if (owned.FinishingUnits.Count < configuration.MinimumAttackUnits ||
            CountVisibleDefenders(context, controller.Faction, intelligence, enemyBase) >= owned.FinishingUnits.Count)
        {
            owned.FinishingUnits.Clear();
        }

        foreach (EntityId unit in owned.CombatUnits)
        {
            if (CanReachFiringPosition(context, owned, unit, enemyBase, configuration) ||
                ContinuesSiegeAdvance(context, controller, owned, unit, configuration))
            {
                owned.FinishingUnits.Add(unit);
            }
        }

        foreach (EntityId unit in owned.FinishingUnits)
        {
            // Holding cancels the wait for a supply truck. The attack below then moves the unit.
            if (context.Entities.HasComponent<ResupplyOrder>(unit))
            {
                new HoldPositionCommand(controller.Player, [unit], context.Tick).Execute(context);
            }
        }
    }

    private bool CanFinishAttack(
        SimulationContext context,
        EntityId unit,
        Vector3 enemyBase,
        SkirmishOpponentConfiguration configuration)
    {
        if (!context.Entities.TryGetComponent(unit, out WorldTransform transform) ||
            !context.Entities.TryGetComponent(unit, out UnitCombatReadiness readiness) ||
            readiness.OverallReadiness < configuration.RetreatThreshold ||
            readiness.Ammunition < configuration.ResupplyThreshold)
        {
            return false;
        }

        float distance = MathF.Sqrt(HorizontalDistanceSquared(transform.Position, enemyBase));
        if (distance > FinishingRadiusMeters)
        {
            return false;
        }

        if (!context.Entities.TryGetComponent(unit, out UnitFuelState fuel))
        {
            return true;
        }

        if (!_inventories.Contains(fuel.InventoryId))
        {
            return false;
        }

        double availableFuel = _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel);
        bool advancing = context.Entities.TryGetComponent(unit, out CombatOrderState order) &&
            order.Kind is CombatOrderKind.Attack or CombatOrderKind.AttackMove;
        if (advancing)
        {
            return availableFuel > 0.0;
        }

        double requiredFuel = Math.Max(0.0f, distance - configuration.ObjectivePressureLeashMeters) *
            FinishingRouteAllowance * fuel.ConsumptionPerMeter;
        return availableFuel >= requiredFuel;
    }

    private int CountVisibleDefenders(
        SimulationContext context,
        FactionId faction,
        FactionIntelligenceSnapshot intelligence,
        Vector3 enemyBase)
    {
        int defenders = 0;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (contact.IsCurrent &&
                HorizontalDistanceSquared(contact.LastKnownPosition, enemyBase) <=
                    FinishingRadiusMeters * FinishingRadiusMeters &&
                _intelligence.TryResolveCurrentlyIdentifiedEntity(faction, contact.ContactKey, out EntityId hostile) &&
                context.Entities.IsAlive(hostile) &&
                context.Entities.HasComponent<Combatant>(hostile) &&
                context.Entities.HasComponent<GroundMovement>(hostile))
            {
                defenders++;
            }
        }

        return defenders;
    }
}
