using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>A unit of the supporting group. It passes a place beside the direct way before it goes for the enemy base.</summary>
internal readonly record struct SupportingAttack(Vector3 By, bool Passed);

public sealed partial class SkirmishOpponentSystem
{
    /// <summary>How far beside the direct way the group must pass. Less would be the same attack.</summary>
    private const float SupportingOffsetMeters = 260;
    private const float SupportingArrivalMeters = 90;

    private readonly Dictionary<ulong, int> _attackDirections = [];

    /// <summary>From how many directions the player has attacked at the same time at most. Only for reports.</summary>
    public int CaptureAttackDirections(PlayerId player) => _attackDirections.GetValueOrDefault(player.Value);

    // Sends a part of a leaving force around the side. The units that are left go on as usual.
    private EntityId[] SendSupportingGroup(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        EntityId[] attackers, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        int wanted = configuration.Commander.SupportingUnits;
        if (wanted == 0 || !owned.DeepOffensiveCommitted) return attackers;

        int supporting = attackers.Count(unit => entities.TryGetComponent(unit, out SupportingAttack attack) && !attack.Passed);
        if (supporting == 0)
        {
            EntityId[] leaving = [.. attackers.Where(unit => !entities.HasComponent<SupportingAttack>(unit) && !IsSiegeUnit(owned, unit) &&
                IsNearHome(controller, PositionOf(entities, unit)))];
            // The main group has to stay the larger one.
            if (leaving.Length >= wanted && attackers.Length >= wanted * 2 + 1 && TryFindSideWay(controller, out Vector3 side))
                foreach (EntityId unit in leaving.Take(wanted))
                {
                    entities.AddComponent(unit, new SupportingAttack(side, false));
                    supporting++;
                }
        }

        _attackDirections[controller.Player.Value] = Math.Max(_attackDirections.GetValueOrDefault(controller.Player.Value), supporting > 0 ? 2 : 1);
        if (supporting == 0) return attackers;

        var main = new List<EntityId>(attackers.Length);
        var group = new List<EntityId>(supporting);
        Vector3 by = default;
        foreach (EntityId unit in attackers)
        {
            if (!entities.TryGetComponent(unit, out SupportingAttack attack) || attack.Passed) { main.Add(unit); continue; }
            if (HorizontalDistanceSquared(PositionOf(entities, unit), attack.By) <= SupportingArrivalMeters * SupportingArrivalMeters)
            {
                entities.SetComponent(unit, attack with { Passed = true });
                main.Add(unit);
                continue;
            }
            by = attack.By;
            group.Add(unit);
        }

        if (group.Count > 0) AdvanceInLocalGroups(context, controller, [.. group], by, configuration);
        return [.. main];
    }

    // A known site far enough beside the direct way, nearest to its middle. Sites can always be reached.
    private bool TryFindSideWay(SkirmishOpponentController controller, out Vector3 side)
    {
        side = default;
        Vector3 home = controller.HomePosition, way = SelectDeepOffensiveWaypoint(controller) - home;
        way.Y = 0;
        float length = way.Length();
        if (length < SupportingOffsetMeters) return false;
        way /= length;
        float best = float.PositiveInfinity;
        foreach (BattlefieldSiteDefinition site in _battlefield.Sites)
        {
            Vector3 offset = site.Position - home;
            float along = offset.X * way.X + offset.Z * way.Z, across = MathF.Abs(offset.X * way.Z - offset.Z * way.X);
            if (across < SupportingOffsetMeters || along < length * .25f || along > length * .85f) continue;
            // As far forward as possible without a long detour.
            float cost = MathF.Abs(along - length * .6f) + across * .5f;
            if (cost >= best) continue;
            best = cost;
            side = site.Position;
        }
        return best < float.PositiveInfinity;
    }

    // Whoever comes home starts over and can be sent around the side again.
    private static void ForgetSupportingGroup(EntityRegistry entities, SkirmishOpponentController controller, OwnedState owned)
    {
        foreach (EntityId unit in owned.CombatUnits)
            if (entities.TryGetComponent(unit, out SupportingAttack attack) && attack.Passed && IsNearHome(controller, PositionOf(entities, unit)))
                entities.RemoveComponent<SupportingAttack>(unit);
    }
}
