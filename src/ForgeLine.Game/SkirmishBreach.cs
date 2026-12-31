using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>The obstacle that the attack force of a computer opponent is breaking through.</summary>
public readonly record struct SkirmishBreachState(EntityId Obstacle, Vector3 Approach);

public sealed partial class SkirmishOpponentSystem
{
    // A tank fires from further away than the usual pursuit distance.
    private const float BreachLeashMeters = 400;

    private readonly HierarchicalNavigationSystem? _navigation;
    private readonly WeaponCatalog? _weapons;

    /// <summary>Trenches and walls are no threat and no use for artillery shells. They must not count as enemy forces.</summary>
    internal static bool IsIgnoredIdentity(uint identityKey) => identityKey == BridgeCombat.IdentityKey || identityKey == SupplyCrate.IdentityKey ||
        identityKey == BuildingConstructionSystem.IdentityKeyOf(BuildingIds.Trench) ||
        identityKey == BuildingConstructionSystem.IdentityKeyOf(BuildingIds.BarrierWall) ||
        identityKey == BuildingConstructionSystem.IdentityKeyOf(BuildingIds.BarbedWire) ||
        identityKey == BuildingConstructionSystem.IdentityKeyOf(BuildingIds.TankTraps) ||
        identityKey == BuildingConstructionSystem.IdentityKeyOf(BuildingIds.Minefield);

    // The route search already leads around field defences. Only when no way is left does the force open one.
    private bool TryBreach(
        SimulationContext context,
        EntityId controllerEntity,
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId[] attackers,
        SkirmishOpponentConfiguration configuration,
        out Vector3 objective)
    {
        objective = default;
        bool active = context.Entities.TryGetComponent(controllerEntity, out SkirmishBreachState breach);
        if (active && !context.Entities.IsAlive(breach.Obstacle))
        {
            context.Entities.RemoveComponent<SkirmishBreachState>(controllerEntity);
            active = false;
        }

        EntityId[] tanks = attackers.Where(unit => IsSiegeUnit(owned, unit)).ToArray();
        // Rifles cannot damage walls.
        if (tanks.Length == 0 || _navigation is null || _weapons is null) return false;
        if (!active)
        {
            EntityId blocked = attackers.FirstOrDefault(unit => HasNoRoute(context, unit));
            if (!blocked.IsValid || !FortificationBreachPlanner.TryFind(context.Entities, _navigation.World.Grid, controller.Player,
                    context.Entities.GetComponent<WorldTransform>(blocked).Position, SelectDeepOffensiveWaypoint(controller),
                    NavigationCapabilities.For(NavigationMovementClass.Tracked), out FortificationBreach found)) return false;
            breach = new(found.Obstacle, found.Approach);
            context.Entities.AddComponent(controllerEntity, breach);
        }

        objective = breach.Approach;
        Vector3 target = context.Entities.GetComponent<WorldTransform>(breach.Obstacle).Position;
        EntityId[] firing = tanks.Where(unit =>
            context.Entities.TryGetComponent(unit, out WeaponState weapon) &&
            _weapons.TryGet(weapon.WeaponId, out WeaponDefinition? definition) && definition is not null &&
            HorizontalDistanceSquared(context.Entities.GetComponent<WorldTransform>(unit).Position, target) <=
                definition.RangeMeters * definition.RangeMeters * 0.8f &&
            _intelligence.IsEntityCurrentlyIdentified(controller.Faction, breach.Obstacle)).ToArray();
        EntityId[] attack = SelectUnitsNeedingCombatOrder(context, firing, CombatOrderKind.Attack, target, breach.Obstacle);
        if (attack.Length > 0)
            new AttackCommand(controller.Player, attack, breach.Obstacle, context.Tick, BreachLeashMeters).Execute(context);

        // The others cover the breach.
        AdvanceInLocalGroups(context, controller, attackers.Except(firing).ToArray(), breach.Approach, configuration);
        return true;
    }

    // A formation searches one route for all of its members.
    private static bool HasNoRoute(SimulationContext context, EntityId unit)
    {
        NavigationFailureReason reason =
            context.Entities.TryGetComponent(unit, out NavigationFailureState own) ? own.FailureReason
            : context.Entities.TryGetComponent(unit, out MovementGroupMember member) && context.Entities.IsAlive(member.Group) &&
                context.Entities.TryGetComponent(member.Group, out MovementGroupFailureState shared) ? shared.FailureReason
            : NavigationFailureReason.None;
        return reason is NavigationFailureReason.DestinationBlocked or NavigationFailureReason.NoHighLevelRoute or
            NavigationFailureReason.NoLocalRoute or NavigationFailureReason.SearchBudgetExhausted;
    }
}
