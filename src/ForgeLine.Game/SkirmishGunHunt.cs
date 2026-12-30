using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    /// <summary>A gun reaches the base from far behind the troops that cover it.</summary>
    private const float GunThreatMeters = 900;
    private const int GunHunters = 3;
    /// <summary>A gun that nobody has seen for so long is somewhere else.</summary>
    private const ulong GunMemoryTicks = 60 * 20;

    // Armed vehicles that move fast enough to reach a gun before it leaves.
    private static bool IsHunter(UnitRole roles) => roles.Has(UnitRole.BattleTank | UnitRole.TroopCarrier | UnitRole.Scout) &&
        !roles.Has(UnitRole.Infantry | UnitRole.Drone | UnitRole.TroopTruck);

    // Nobody defends a base for long under artillery fire. The nearest vehicles go for a gun that was identified,
    // while everybody else meets the enemies that come first.
    private void HuntGuns(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration, Predicate<EntityId>? raiders)
    {
        if (!configuration.Tools.HasFlag(OpponentTools.HuntGuns)) return;
        IntelligenceContact? gun = null;
        float nearest = GunThreatMeters * GunThreatMeters;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            float distance = HorizontalDistanceSquared(contact.LastKnownPosition, controller.HomePosition);
            if (!contact.IsIdentified || !UnitRoles.Of(new(contact.IdentityKey)).Has(UnitRole.Artillery) ||
                context.Tick.Value - contact.LastSeenTick.Value > GunMemoryTicks || distance >= nearest) continue;
            nearest = distance;
            gun = contact;
        }
        if (gun is not { } found) return;

        Vector3 place = found.LastKnownPosition;
        EntityId[] hunters = [.. owned.CombatUnits
            .Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && IsHunter(UnitRoles.Of(type)) &&
                !context.Entities.HasComponent<ResupplyOrder>(unit) && raiders?.Invoke(unit) != true &&
                HorizontalDistanceSquared(PositionOf(context.Entities, unit), controller.HomePosition) < GunThreatMeters * GunThreatMeters)
            .OrderBy(unit => HorizontalDistanceSquared(PositionOf(context.Entities, unit), place)).ThenBy(static unit => unit).Take(GunHunters)];
        if (hunters.Length == 0) return;
        owned.CombatUnits.RemoveAll(hunters.Contains);
        if (_intelligence.TryResolveCurrentlyIdentifiedEntity(controller.Faction, found.ContactKey, out EntityId target) && context.Entities.IsAlive(target))
        {
            if (HaveCombatOrder(context, hunters, CombatOrderKind.Attack, place, target)) return;
            new AttackCommand(controller.Player, hunters, target, context.Tick, GunThreatMeters).Execute(context);
        }
        else
        {
            if (HaveCombatOrder(context, hunters, CombatOrderKind.AttackMove, place)) return;
            new AttackMoveCommand(controller.Player, hunters, place, context.Tick, FormationTemplate.Line, configuration.ObjectivePressureLeashMeters).Execute(context);
        }
        Record(context, controller.Player, OpponentTools.HuntGuns, OpponentToolReason.IdentifiedEnemy);
    }
}
