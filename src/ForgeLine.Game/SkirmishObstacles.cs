using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const float ObstacleRadiusMeters = 150, EngineerReachMeters = 400;

    // Engineers clear the wire and mines that the opponent has found near its troops.
    private void SendEngineers(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Fortification>() == 0) return;
        List<EntityId> engineers = [.. owned.Units.Where(unit => ObstacleClearing.IsEngineer(entities, unit) && !HasOwnTask(entities, unit) &&
            FieldMedicineRules.IsCalm(entities, unit)).Order()];
        if (engineers.Count == 0) return;
        var claimed = new List<Vector3>();
        foreach (EntityId unit in owned.Units)
            if (entities.TryGetComponent(unit, out ClearObstacleOrder order)) claimed.Add(order.Origin);
        var known = new List<EntityId>();
        foreach (EntityId segment in entities.Query<Fortification, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            if (ObstacleClearing.CanClear(entities, segment, controller.Player) &&
                (entities.HasComponent<Minefield>(segment) || _intelligence.TryGetLastIdentifiedPosition(controller.Faction, segment, out _))) known.Add(segment);
        foreach (EntityId segment in known)
        {
            Vector3 place = PositionOf(segment);
            if (engineers.Count == 0) return;
            if (claimed.Exists(other => HorizontalDistanceSquared(other, place) < ObstacleClearing.LineMeters * ObstacleClearing.LineMeters) ||
                !owned.CombatUnits.Exists(unit => HorizontalDistanceSquared(PositionOf(unit), place) < ObstacleRadiusMeters * ObstacleRadiusMeters)) continue;
            EntityId engineer = engineers.MinBy(unit => HorizontalDistanceSquared(PositionOf(unit), place));
            if (HorizontalDistanceSquared(PositionOf(engineer), place) > EngineerReachMeters * EngineerReachMeters) continue;
            engineers.Remove(engineer);
            claimed.Add(place);
            new MoveEntitiesCommand(controller.Player, [engineer], place, context.Tick, shape: new() { Clear = segment }).Execute(context);
        }

        Vector3 PositionOf(EntityId entity) => entities.GetComponent<WorldTransform>(entity).Position;
    }
}
