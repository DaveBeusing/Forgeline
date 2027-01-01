using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const int SuppressionsPerDecision = 2, MortarRounds = 3, MortarSmokeRounds = 2;
    private const float MortarLineDistanceMeters = 130, MortarHomeDistanceMeters = 30, MortarSpacingMeters = 20;
    /// <summary>Shells and smoke stay this far away from the opponent's own troops.</summary>
    private const float OwnTroopsMeters = 35;
    /// <summary>The place under fire still counts as the same one while the contact moves by this much.</summary>
    private const float SamePlaceMeters = 20;
    private const float ClosestCrossingMeters = 70, FarthestCrossingMeters = 260, LauncherReachMeters = 60, SmokeSpacingMeters = 60;
    private const double SupportAmmunitionShare = .35;
    /// <summary>After this time an enemy out of sight has probably gone somewhere else.</summary>
    private const uint HiddenEnemyTicks = 10 * FixedTickClock.DefaultTicksPerSecond;

    // Radar contacts without a name and enemies that have just gone out of sight cannot be attacked, but the place can be kept under fire.
    // Returns the teams that fire. They stay where they are.
    private HashSet<EntityId> SuppressKnownPositions(SimulationContext context, SkirmishOpponentController controller, IReadOnlyList<EntityId> teams,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        var firing = new HashSet<EntityId>();
        if (_weapons is null || !configuration.Tools.HasFlag(OpponentTools.SuppressiveFire)) return firing;
        int orders = 0;
        foreach (EntityId team in teams)
        {
            if (!entities.TryGetComponent(team, out WeaponState weapon) || !_weapons.TryGet(weapon.WeaponId, out WeaponDefinition? definition) ||
                !SuppressiveFire.CanSuppressArea(definition!) || weapon.Target.IsValid && entities.IsAlive(weapon.Target) || entities.HasComponent<ResupplyOrder>(team) ||
                entities.TryGetComponent(team, out UnitCombatReadiness readiness) && readiness.Ammunition < SupportAmmunitionShare) continue;
            Vector3 position = PositionOf(entities, team);
            bool ordered = entities.TryGetComponent(team, out CombatOrderState order) && order.Kind == CombatOrderKind.SuppressArea;
            float reach = definition!.RangeMeters * .95f;
            Vector3? place = null;
            var reason = OpponentToolReason.UnidentifiedContact;
            float nearest = reach * reach;
            foreach (IntelligenceContact contact in intelligence.Contacts)
            {
                if (!IsHiddenEnemy(context, contact)) continue;
                if (ordered && HorizontalDistanceSquared(order.Destination, contact.LastKnownPosition) <= SamePlaceMeters * SamePlaceMeters)
                {
                    place = order.Destination;
                    break;
                }
                float distance = HorizontalDistanceSquared(position, contact.LastKnownPosition);
                if (distance >= nearest || IsNearOwnTroops(entities, controller.Player, contact.LastKnownPosition)) continue;
                nearest = distance;
                place = contact.LastKnownPosition;
                reason = contact.IsCurrent ? OpponentToolReason.UnidentifiedContact : OpponentToolReason.OutOfSight;
            }
            if (place is not { } target) continue;
            if (!ordered || order.Destination != target)
            {
                if (orders >= SuppressionsPerDecision) continue;
                var command = new SuppressAreaCommand(controller.Player, [team], target, context.Tick, _weapons);
                command.Execute(context);
                if (command.AcceptedTargetCount == 0) continue;
                Record(context, controller.Player, OpponentTools.SuppressiveFire, reason);
                orders++;
            }
            firing.Add(team);
        }
        return firing;
    }

    private bool IsHiddenEnemy(SimulationContext context, in IntelligenceContact contact) => !contact.IsAir && (contact.IsCurrent ? !contact.IsIdentified
        : contact.IsIdentified && IsMortarTarget(contact.IdentityKey) && context.Tick.Value <= contact.LastSeenTick.Value + HiddenEnemyTicks);

    // Mortars never join the attack groups. They follow the line at a safe distance and fire over it.
    private void DirectMortars(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        EntityId[] mortars = [.. owned.CombatUnits.Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Of(type).Has(UnitRole.SupportWeapon) &&
            entities.HasComponent<ArtilleryCapability>(unit))];
        if (mortars.Length == 0) return;
        owned.CombatUnits.RemoveAll(mortars.Contains);
        if (_artilleryWeapons is null || !configuration.Tools.HasFlag(OpponentTools.Mortars)) return;
        CoverCrossingWithSmoke(context, controller, owned, mortars, intelligence, configuration);
        var idle = new List<EntityId>();
        foreach (EntityId mortar in mortars)
        {
            if (entities.HasComponent<ResupplyOrder>(mortar) || IsFiring(entities, mortar)) continue;
            if (TrySelectMortarTarget(entities, controller, intelligence, mortar, out IntelligenceContactKey target))
            {
                var mission = new FireMissionCommand(controller.Player, [mortar], target, MortarRounds, context.Tick);
                mission.Execute(context);
                if (mission.AcceptedTargetCount == 0) continue;
                Record(context, controller.Player, OpponentTools.Mortars, OpponentToolReason.IdentifiedEnemy);
            }
            else idle.Add(mortar);
        }
        PlaceBehindTheLine(context, controller, owned, configuration, idle, MortarLineDistanceMeters, MortarHomeDistanceMeters, MortarSpacingMeters);
    }

    private bool TrySelectMortarTarget(EntityRegistry entities, SkirmishOpponentController controller, FactionIntelligenceSnapshot intelligence,
        EntityId mortar, out IntelligenceContactKey target)
    {
        target = default;
        if (!TryGetMortar(entities, mortar, out ArtilleryWeaponDefinition? weapon)) return false;
        Vector3 position = PositionOf(entities, mortar);
        float best = float.PositiveInfinity;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            // Shells are too slow for vehicles and too weak for buildings.
            if (!contact.IsCurrent || contact.IsAir || contact.IsIdentified && !IsMortarTarget(contact.IdentityKey) || !weapon!.IsInRange(position, contact.LastKnownPosition) ||
                IsNearOwnTroops(entities, controller.Player, contact.LastKnownPosition)) continue;
            float distance = HorizontalDistanceSquared(position, contact.LastKnownPosition);
            if (distance >= best) continue;
            best = distance;
            target = contact.ContactKey;
        }
        return best < float.PositiveInfinity;
    }

    private bool IsMortarTarget(uint identityKey) => IsStrongpoint(identityKey) || ClassOf(identityKey) == TargetClass.Infantry;

    // Smoke hides squads that are pinned down on open ground from the enemy in front of them.
    private void CoverCrossingWithSmoke(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, EntityId[] mortars,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        if (!configuration.Tools.HasFlag(OpponentTools.Smoke)) return;
        foreach (EntityId squad in owned.CombatUnits)
        {
            if (!IsRifleSquad(owned, squad) || entities.HasComponent<Garrison>(squad) ||
                !entities.TryGetComponent(squad, out SuppressionState suppression) || suppression.Level == SuppressionLevel.Normal ||
                !entities.TryGetComponent(squad, out CombatOrderState order) || order.Kind is not (CombatOrderKind.AttackMove or CombatOrderKind.Attack or CombatOrderKind.Retreat) ||
                entities.TryGetComponent(squad, out CoverReaction cover) && cover.Status == CoverReactionStatus.InCover) continue;
            Vector3 position = PositionOf(entities, squad);
            if (!TryFindThreat(intelligence, position, FarthestCrossingMeters, out Vector3 threat) ||
                HorizontalDistanceSquared(position, threat) < ClosestCrossingMeters * ClosestCrossingMeters) continue;
            // Closer to the enemy the smoke covers more of the way.
            Vector3 place = Vector3.Lerp(position, threat, .6f);
            if (IsSmokeNear(entities, place)) continue;
            foreach (EntityId mortar in mortars)
            {
                if (!TryGetMortar(entities, mortar, out ArtilleryWeaponDefinition? weapon) || weapon!.SmokeRadiusMeters <= 0 || !weapon.IsInRange(PositionOf(entities, mortar), place) ||
                    entities.HasComponent<ResupplyOrder>(mortar) || IsFiring(entities, mortar)) continue;
                var mission = new FireMissionCommand(controller.Player, [mortar], place, MortarSmokeRounds, context.Tick) { Smoke = true };
                mission.Execute(context);
                if (mission.AcceptedTargetCount == 0) continue;
                Record(context, controller.Player, OpponentTools.Smoke, OpponentToolReason.PinnedInTheOpen);
                return;
            }
        }
    }

    // Vehicles next to pinned squads use their own launchers, at most one per decision.
    private void LaunchSmokeForSquads(SimulationContext context, SkirmishOpponentController controller, OwnedState owned,
        FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        EntityRegistry entities = context.Entities;
        if (_weapons is null || _artilleryWeapons is null || !configuration.Tools.HasFlag(OpponentTools.Smoke)) return;
        foreach (EntityId vehicle in owned.CombatUnits)
        {
            if (!entities.TryGetComponent(vehicle, out SmokeLauncher launcher) || launcher.Charges == 0) continue;
            Vector3 position = PositionOf(entities, vehicle);
            if (!TryFindThreat(intelligence, position, FarthestCrossingMeters, out Vector3 threat) ||
                HorizontalDistanceSquared(position, threat) < ClosestCrossingMeters * ClosestCrossingMeters || IsSmokeNear(entities, position)) continue;
            int pinned = 0;
            foreach (EntityId squad in owned.CombatUnits)
                if (IsRifleSquad(owned, squad) && entities.TryGetComponent(squad, out SuppressionState suppression) && suppression.Level != SuppressionLevel.Normal &&
                    HorizontalDistanceSquared(position, PositionOf(entities, squad)) <= LauncherReachMeters * LauncherReachMeters) pinned++;
            if (pinned < 2) continue;
            var command = PlayerTacticalActionCommand.LaunchSmoke(controller.Player, [vehicle], context.Tick, _intelligence, _weapons, _artilleryWeapons);
            command.Execute(context);
            if (command.AcceptedTargetCount == 0) continue;
            Record(context, controller.Player, OpponentTools.Smoke, OpponentToolReason.PinnedInTheOpen);
            return;
        }
    }

    private bool TryGetMortar(EntityRegistry entities, EntityId unit, out ArtilleryWeaponDefinition? weapon)
    {
        weapon = null;
        return _artilleryWeapons is not null && entities.TryGetComponent(unit, out ArtilleryCapability capability) && _artilleryWeapons.TryGet(capability.WeaponId, out weapon);
    }

    private static bool IsFiring(EntityRegistry entities, EntityId gun) => entities.HasComponent<FireMissionRequest>(gun) ||
        entities.TryGetComponent(gun, out FireMissionState state) && state.Status is FireMissionStatus.Ordered or FireMissionStatus.Acquiring or FireMissionStatus.Firing or FireMissionStatus.WaitingReload;

    private static bool IsSmokeNear(EntityRegistry entities, Vector3 place)
    {
        foreach (EntityId cloud in entities.Query<SmokeCloud>())
            if (HorizontalDistanceSquared(entities.GetComponent<SmokeCloud>(cloud).Center, place) <= SmokeSpacingMeters * SmokeSpacingMeters) return true;
        return false;
    }

    private static bool IsNearOwnTroops(EntityRegistry entities, PlayerId player, Vector3 place)
    {
        foreach (EntityId unit in entities.Query<ControllableEntity, UnitIdentity>())
            if (entities.GetComponent<ControllableEntity>(unit).Owner == player && entities.TryGetComponent(unit, out WorldTransform transform) &&
                HorizontalDistanceSquared(transform.Position, place) <= OwnTroopsMeters * OwnTroopsMeters) return true;
        return false;
    }
}
