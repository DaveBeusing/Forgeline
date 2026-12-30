using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const double ReplacementHealthShare = .6;
    /// <summary>A squad farther away fights on and only comes back with the next retreat.</summary>
    private const float ReplacementRadiusMeters = 350;

    // Decimated squads near a barracks, an aid station or a fighting vehicle fill up again while the others go on.
    private void SendForReplacements(SimulationContext context, SkirmishOpponentController controller, OwnedState owned)
    {
        EntityRegistry entities = context.Entities;
        List<EntityId>? sent = null;
        foreach (EntityId unit in owned.CombatUnits)
        {
            if (entities.HasComponent<ReinforceOrder>(unit))
            {
                // Without material the squad is more useful in the fight.
                if (!entities.TryGetComponent(unit, out RepairRecoveryState state) || state.Status != RepairRecoveryStatus.NoMaterial) continue;
                TacticalCommandUtilities.ClearMovementIntent(context, unit);
                entities.RemoveComponent<ReinforceOrder>(unit);
                continue;
            }
            if (!FieldMedicineRules.IsHurtInfantry(entities, unit, out HealthState health) || health.Current >= health.Maximum * ReplacementHealthShare ||
                entities.HasComponent<BoardOrder>(unit) || !FieldMedicineRules.IsCalm(entities, unit)) continue;
            System.Numerics.Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            if (!FieldMedicineRules.TryFindReinforcement(entities, _inventories, controller.Player, position, free: false, out EntityId provider) ||
                HorizontalDistanceSquared(position, entities.GetComponent<WorldTransform>(provider).Position) > ReplacementRadiusMeters * ReplacementRadiusMeters ||
                !FieldMedicineRules.HasMaterial(_inventories, entities.GetComponent<ReinforcementProvider>(provider))) continue;
            (sent ??= []).Add(unit);
        }
        if (sent is null) return;
        new MoveEntitiesCommand(controller.Player, sent.ToArray(), entities.GetComponent<WorldTransform>(sent[0]).Position, context.Tick, shape: new() { Reinforce = true }).Execute(context);
        Record(context, controller.Player, OpponentTools.Care, OpponentToolReason.DecimatedSquad);
    }
}
