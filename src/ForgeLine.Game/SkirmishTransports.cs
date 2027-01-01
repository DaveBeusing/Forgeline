using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const int TroopCarriers = 2;
    /// <summary>Squads with a shorter way walk.</summary>
    private const float RideDistanceMeters = 500;
    /// <summary>The squads get out so far in front of the goal, before the enemy there can reach the vehicle.</summary>
    private const float DropDistanceMeters = 180;
    /// <summary>A troop truck has no armour, so its squads walk farther.</summary>
    private const float TruckDropDistanceMeters = 320;
    private const float StoppingMeters = 15;
    private const double CarrierFuelShare = .4, DropHealthShare = .6;

    /// <summary>
    /// Passengers, squads on the way to their vehicle and loaded vehicles get no other orders until the squads are outside again.
    /// The same goes for squads that wait for new soldiers, and medics find their squads themselves.
    /// </summary>
    internal static bool HasOwnTask(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<Passenger>(unit) || entities.HasComponent<BoardOrder>(unit) || entities.HasComponent<AwaitsPassengers>(unit) ||
        entities.HasComponent<ReinforceOrder>(unit) || entities.HasComponent<ClearObstacleOrder>(unit) || entities.HasComponent<RecoverWreckOrder>(unit) || entities.HasComponent<FieldWorkOrder>(unit) || entities.HasComponent<MedicState>(unit) ||
        entities.TryGetComponent(unit, out TroopCarrier carrier) && TransportRules.FreePlaces(entities, unit) < carrier.Capacity;

    // Squads that set out for a distant goal ride there.
    private void CarrySquads(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<TroopCarrier>() == 0) return;
        EntityId[] carriers = [.. owned.Units.Where(unit => entities.TryGetComponent(unit, out TroopCarrier carrier) && !AirLiftRules.Applies(entities, unit) &&
            // Raiders keep their places empty.
            (!UnitRoles.Is(owned.UnitByEntity.GetValueOrDefault(unit), UnitRole.Raider) || TransportRules.FreePlaces(entities, unit) < carrier.Capacity)).Order()];
        foreach (EntityId carrier in carriers)
        {
            if (!entities.HasComponent<AwaitsPassengers>(carrier))
            {
                Vector3 position = entities.GetComponent<WorldTransform>(carrier).Position;
                if (TransportRules.FreePlaces(entities, carrier) < entities.GetComponent<TroopCarrier>(carrier).Capacity) DriveToTheFront(carrier, position);
                // It would be alone at the front without its squads, so it waits for them at home.
                else if (!Collect(carrier, position) && !IsNearHome(controller, position)) continue;
            }

            owned.CombatUnits.Remove(carrier);
        }

        bool Collect(EntityId carrier, Vector3 position)
        {
            if (entities.HasComponent<ResupplyOrder>(carrier) ||
                entities.TryGetComponent(carrier, out UnitCombatReadiness readiness) && readiness.Fuel < CarrierFuelShare) return false;
            EntityId[] squads = [.. owned.CombatUnits
                .Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Is(type, UnitRole.LineInfantry) && HasFarToGo(unit) &&
                    HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(unit).Position, position) <= TransportRules.SearchMeters * TransportRules.SearchMeters)
                .OrderBy(unit => HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(unit).Position, position)).ThenBy(static unit => unit)
                .Take(entities.GetComponent<TroopCarrier>(carrier).Capacity)];
            if (squads.Length == 0) return false;
            new MoveEntitiesCommand(controller.Player, squads, position, context.Tick, shape: new() { Transport = TransportOrder.Board, Vehicle = carrier }).Execute(context);
            Record(context, controller.Player, OpponentTools.Transports, OpponentToolReason.LongWay);
            owned.CombatUnits.RemoveAll(squads.Contains);
            return true;
        }

        bool HasFarToGo(EntityId squad) =>
            !entities.HasComponent<ResupplyOrder>(squad) &&
            (!entities.TryGetComponent(squad, out WeaponState weapon) || !weapon.Target.IsValid) &&
            entities.TryGetComponent(squad, out CombatOrderState order) && order.Kind == CombatOrderKind.AttackMove && order.HasDestination &&
            HorizontalDistanceSquared(entities.GetComponent<WorldTransform>(squad).Position, order.Destination) > RideDistanceMeters * RideDistanceMeters;

        // The goal itself can be reached for sure. Shortly before it, or as soon as the vehicle takes heavy damage, everybody gets out.
        void DriveToTheFront(EntityId carrier, Vector3 position)
        {
            Vector3 goal = SelectOffensiveWaypoint(controller, configuration.Aggression);
            float drop = UnitRoles.Is(owned.UnitByEntity.GetValueOrDefault(carrier), UnitRole.TroopTruck) ? TruckDropDistanceMeters : DropDistanceMeters;
            bool arrives = HorizontalDistanceSquared(position, goal) <= drop * drop ||
                entities.TryGetComponent(carrier, out HealthState health) && health.Current < health.Maximum * DropHealthShare;
            Vector3 place = arrives ? position : goal;
            if (entities.TryGetComponent(carrier, out UnloadOrder order) &&
                (order.Goal == goal && !arrives || arrives && order.Goal != goal && HorizontalDistanceSquared(order.Goal, position) < StoppingMeters * StoppingMeters)) return;
            new MoveEntitiesCommand(controller.Player, [carrier], place, context.Tick, shape: new() { Transport = TransportOrder.Unload }).Execute(context);
        }
    }
}
