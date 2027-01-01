using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Leads the attackers of a match in which a town is held. They have no base, so only the fight is left of the usual decisions.</summary>
public sealed partial class SkirmishOpponentSystem
{
    /// <summary>The town and its attackers, otherwise nothing.</summary>
    internal HoldTheLineSystem? HoldTheLine { get; set; }

    private bool TryLeadTownAttack(SimulationContext context, EntityId controllerEntity, SkirmishOpponentController controller,
        SkirmishOpponentState state, SkirmishOpponentConfiguration configuration)
    {
        if (HoldTheLine is not { } match || match.Attacker != controller.Player) return false;
        EntityRegistry entities = context.Entities;
        if (!IsDecisionDue(context.Tick, state.LastDecisionTick, configuration.ReactionCadenceTicks)) return true;
        // Everything that depends on the way from home uses the place where the attack arrived.
        if (controller.HomePosition != match.Arrival && match.Arrival != default)
        {
            controller = new(controller.Player, controller.Faction, controller.PreferredConstructionSource, match.Arrival);
            entities.SetComponent(controllerEntity, controller);
        }

        OwnedState owned = CaptureOwnedState(context, controllerEntity, controller, true);
        FactionIntelligenceSnapshot intelligence = CaptureIntelligence(controller.Faction);
        owned.KnownEnemies = CountKnownEnemies(intelligence);
        owned.AirThreat = AssessAirThreat(context, intelligence);
        owned.DeepOffensiveCommitted = true;
        owned.CombatUnits.RemoveAll(unit => HasOwnTask(entities, unit));
        EnsureTacticalBehavior(context, controller, owned, configuration, false);
        DirectMortars(context, controller, owned, intelligence, configuration);
        PlaceSupportTeams(context, controller, owned, intelligence, configuration);
        LaunchSmokeForSquads(context, controller, owned, intelligence, configuration);
        StormHouses(context, controller, owned, intelligence, configuration);
        EntityId[] attackers = DirectArtillery(context, controller, intelligence, [.. owned.CombatUnits.Order()]);
        if (attackers.Length > 0 && !TryBreach(context, controllerEntity, controller, owned, attackers, configuration, out _))
            AdvanceInLocalGroups(context, controller, attackers, match.Town, configuration);
        entities.SetComponent(controllerEntity, state with
        {
            StrategicState = SkirmishStrategicState.Attacking, ActiveGoal = SkirmishStrategicGoal.AttackObjective,
            LastDecisionTick = context.Tick, DeepOffensiveCommitted = true
        });
        return true;
    }
}
