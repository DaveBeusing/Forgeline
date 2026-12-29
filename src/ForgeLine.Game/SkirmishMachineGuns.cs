using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const int MachineGunTeams = 2;
    private const float MachineGunLineDistanceMeters = 40;
    private const float MachineGunHomeDistanceMeters = 80;
    private const float MachineGunSpacingMeters = 24;
    /// <summary>A team stays where it is set up until the line has moved on by this much.</summary>
    private const float MachineGunFollowMeters = 40;

    // Machine gun teams are slow, helpless on their way and lost in close combat. They do not join the attack groups,
    // but set up behind the advancing squads, or in front of the base while nobody advances.
    private void PlaceMachineGunTeams(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        SkirmishOpponentConfiguration configuration)
    {
        EntityId[] teams = [.. owned.CombatUnits.Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && type == UnitIds.MachineGunTeam)];
        if (teams.Length == 0) return;
        owned.CombatUnits.RemoveAll(teams.Contains);

        bool advancing = TryFindAdvancingSquads(context, controller, owned, out Vector3 line);
        Vector3 ahead = (advancing ? line : SelectOffensiveWaypoint(controller, configuration.Aggression)) - controller.HomePosition;
        ahead.Y = 0;
        if (ahead.LengthSquared() < 1) return;
        ahead = Vector3.Normalize(ahead);
        Vector3 centre = advancing ? line - ahead * MachineGunLineDistanceMeters : controller.HomePosition + ahead * MachineGunHomeDistanceMeters;
        for (int index = 0; index < teams.Length; index++)
        {
            EntityId team = teams[index];
            Vector3 post = centre + new Vector3(ahead.Z, 0, -ahead.X) * ((index - (teams.Length - 1) * .5f) * MachineGunSpacingMeters);
            if (context.Entities.HasComponent<ResupplyOrder>(team) ||
                context.Entities.TryGetComponent(team, out WeaponState weapon) && weapon.Target.IsValid && context.Entities.IsAlive(weapon.Target) ||
                IsWithin(context.Entities.GetComponent<WorldTransform>(team).Position, post) ||
                context.Entities.TryGetComponent(team, out CombatOrderState order) && order.Kind == CombatOrderKind.AttackMove && order.HasDestination && IsWithin(order.Destination, post))
            {
                continue;
            }

            new AttackMoveCommand(controller.Player, [team], post, context.Tick).Execute(context);
        }

        static bool IsWithin(Vector3 position, Vector3 post) =>
            HorizontalDistanceSquared(position, post) <= MachineGunFollowMeters * MachineGunFollowMeters;
    }
}
