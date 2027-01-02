using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const float SupportLineDistanceMeters = 40;
    private const float SupportHomeDistanceMeters = 80;
    private const float SupportSpacingMeters = 24;
    /// <summary>A team stays where it is set up until the line has moved on by this much.</summary>
    private const float SupportFollowMeters = 40;

    // Machine gun, anti-tank and marksman teams are slow, helpless on their way and lost in close combat. They do not join the attack groups,
    // but set up behind the advancing squads, or in front of the base while nobody advances.
    private void PlaceSupportTeams(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        if (!configuration.Tools.HasFlag(OpponentTools.SupportTeams)) return;
        EntityId[] teams = [.. owned.CombatUnits.Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) &&
            UnitRoles.Of(type).Has(UnitRole.SupportWeapon | UnitRole.Marksman) && !context.Entities.HasComponent<ArtilleryCapability>(unit))];
        if (teams.Length == 0) return;
        owned.CombatUnits.RemoveAll(teams.Contains);
        HashSet<EntityId> firing = SuppressKnownPositions(context, controller, teams, intelligence, configuration);
        if (PlaceBehindTheLine(context, controller, owned, configuration, teams, SupportLineDistanceMeters, SupportHomeDistanceMeters, SupportSpacingMeters, firing) is { } reason)
            Record(context, controller.Player, OpponentTools.SupportTeams, reason);
    }

    // Returns why a team got a new post, or nothing if all of them stay.
    private OpponentToolReason? PlaceBehindTheLine(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        SkirmishOpponentConfiguration configuration, IReadOnlyList<EntityId> teams, float behind, float inFrontOfHome, float spacing, HashSet<EntityId>? busy = null)
    {
        if (teams.Count == 0) return null;
        bool advancing = TryFindAdvancingSquads(context, controller, owned, out Vector3 line);
        Vector3? threat = advancing ? null : owned.ThreatenedPlace;
        Vector3 ahead = (advancing ? line : threat ?? SelectOffensiveWaypoint(controller, configuration.Aggression)) - controller.HomePosition;
        ahead.Y = 0;
        if (ahead.LengthSquared() < 1) return null;
        // Whoever threatens the base is met where it is, and not in front of the headquarters.
        if (threat.HasValue) inFrontOfHome = MathF.Max(inFrontOfHome, ahead.Length() - AntiTankBehindThreatMeters);
        ahead = Vector3.Normalize(ahead);
        Vector3 centre = advancing ? line - ahead * behind : controller.HomePosition + ahead * inFrontOfHome;
        bool moved = false;
        for (int index = 0; index < teams.Count; index++)
        {
            EntityId team = teams[index];
            if (busy?.Contains(team) == true) continue;
            Vector3 post = centre + new Vector3(ahead.Z, 0, -ahead.X) * ((index - (teams.Count - 1) * .5f) * spacing);
            // At home the line can run through a building or a loading dock. Whoever stands there stops every truck.
            if (!advancing && _docking is not null && _docking.TryFindGuardPlace(context.Entities, team, post, out Vector3 free)) post = free;
            if (context.Entities.HasComponent<ResupplyOrder>(team) ||
                context.Entities.TryGetComponent(team, out WeaponState weapon) && weapon.Target.IsValid && context.Entities.IsAlive(weapon.Target) ||
                IsWithin(context.Entities.GetComponent<WorldTransform>(team).Position, post) ||
                context.Entities.TryGetComponent(team, out CombatOrderState order) && order.Kind == CombatOrderKind.AttackMove && order.HasDestination && IsWithin(order.Destination, post))
            {
                continue;
            }

            new AttackMoveCommand(controller.Player, [team], post, context.Tick).Execute(context);
            moved = true;
        }
        return !moved ? null : advancing ? OpponentToolReason.BehindTheLine : OpponentToolReason.InFrontOfTheBase;

        static bool IsWithin(Vector3 position, Vector3 post) =>
            HorizontalDistanceSquared(position, post) <= SupportFollowMeters * SupportFollowMeters;
    }
}
