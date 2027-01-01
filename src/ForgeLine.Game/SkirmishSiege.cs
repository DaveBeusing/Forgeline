using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    private const float ArtilleryFiringDistanceMeters = 680.0f;
    private const float ArtilleryFlankDistanceMeters = 600.0f;
    private const float ArtilleryFlankDegrees = 50.0f;
    private const float FlankThreatRadiusMeters = 400.0f;
    private const float FlankThreatDetourMeters = 100.0f;
    private const float TankFiringDistanceMeters = 200.0f;
    private const float SiegeAdvanceMeters = 400.0f;
    private const float SiegeRouteAllowance = 1.4f;
    private const double SiegeContinuationFuel = 0.40;
    private const double AmmunitionReservedForCore = 0.60;
    private const float SpotterStandoffMeters = 220.0f;
    private const float LookoutToleranceMeters = 32.0f;

    private readonly ArtilleryWeaponCatalog? _artilleryWeapons;

    // Rifles cannot damage buildings. Only these units can destroy a command core.
    private static bool IsSiegeUnit(OwnedState owned, EntityId unit) =>
        owned.UnitByEntity.TryGetValue(unit, out UnitId type) &&
        UnitRoles.Is(type, UnitRole.BattleTank | UnitRole.Artillery);

    // Stopping for fuel just short of the firing position would waste the whole journey.
    private bool CanReachFiringPosition(
        SimulationContext context,
        OwnedState owned,
        EntityId unit,
        Vector3 enemyBase,
        SkirmishOpponentConfiguration configuration)
    {
        if (!IsSiegeUnit(owned, unit) ||
            !context.Entities.TryGetComponent(unit, out WorldTransform transform) ||
            !context.Entities.TryGetComponent(unit, out UnitCombatReadiness readiness) ||
            readiness.OverallReadiness < configuration.RetreatThreshold ||
            readiness.Ammunition < configuration.ResupplyThreshold)
        {
            return false;
        }

        float firingDistance = context.Entities.HasComponent<ArtilleryCapability>(unit)
            ? ArtilleryFiringDistanceMeters
            : TankFiringDistanceMeters;
        float remaining = MathF.Max(0.0f,
            MathF.Sqrt(HorizontalDistanceSquared(transform.Position, enemyBase)) - firingDistance);
        return remaining <= SiegeAdvanceMeters &&
            (!context.Entities.TryGetComponent(unit, out UnitFuelState fuel) ||
             _inventories.Contains(fuel.InventoryId) &&
             _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) >=
                remaining * SiegeRouteAllowance * fuel.ConsumptionPerMeter);
    }

    // Once refuelled on the way, heavy units drive on instead of waiting for the rest of the force.
    // Artillery also leaves home on its own: it fires from beyond the reach of most defenders.
    private static bool ContinuesSiegeAdvance(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        EntityId unit,
        SkirmishOpponentConfiguration configuration) =>
        IsSiegeUnit(owned, unit) &&
        context.Entities.TryGetComponent(unit, out WorldTransform transform) &&
        (context.Entities.HasComponent<ArtilleryCapability>(unit) || !IsNearHome(controller, transform.Position)) &&
        context.Entities.TryGetComponent(unit, out UnitCombatReadiness readiness) &&
        readiness.OverallReadiness >= configuration.RetreatThreshold &&
        readiness.Ammunition >= configuration.ResupplyThreshold &&
        (readiness.Fuel >= DepartureFuel ||
         readiness.Fuel >= SiegeContinuationFuel &&
         HasDeparted(context, controller, unit) &&
         !context.Entities.HasComponent<ResupplyOrder>(unit));

    // Guns do not join the main advance. They would drive into the fighting without any use for it.
    private EntityId[] DirectArtillery(
        SimulationContext context,
        SkirmishOpponentController controller,
        FactionIntelligenceSnapshot intelligence,
        EntityId[] attackers)
    {
        Vector3 enemyBase = SelectDeepOffensiveWaypoint(controller);
        EntityId[] guns = attackers.Where(context.Entities.HasComponent<ArtilleryCapability>).ToArray();
        foreach (EntityId gun in guns)
        {
            Vector3 position = context.Entities.GetComponent<WorldTransform>(gun).Position;
            bool ordered = context.Entities.TryGetComponent(gun, out CombatOrderState order);
            if (HorizontalDistanceSquared(position, enemyBase) <=
                ArtilleryFiringDistanceMeters * ArtilleryFiringDistanceMeters)
            {
                if (!ordered || order.Kind != CombatOrderKind.HoldPosition)
                    new HoldPositionCommand(controller.Player, [gun], context.Tick).Execute(context);
                continue;
            }

            // A gun keeps its flank once it is on the way. Changing sides would waste its fuel.
            Vector3 destination = ordered && order.Kind == CombatOrderKind.AttackMove && order.HasDestination &&
                HorizontalDistanceSquared(order.Destination, enemyBase) <=
                    ArtilleryFiringDistanceMeters * ArtilleryFiringDistanceMeters
                    ? order.Destination
                    : SelectFiringPosition(controller, intelligence, enemyBase, position);
            if (SelectUnitsNeedingCombatOrder(context, [gun], CombatOrderKind.AttackMove, destination).Length > 0)
                new AttackMoveCommand(controller.Player, [gun], destination, context.Tick).Execute(context);
        }

        return attackers.Except(guns).ToArray();
    }

    // The closer flank, unless visible enemies make the detour to the other one worthwhile.
    private static Vector3 SelectFiringPosition(
        SkirmishOpponentController controller,
        FactionIntelligenceSnapshot intelligence,
        Vector3 enemyBase,
        Vector3 gun)
    {
        Vector3 towardHome = Vector3.Normalize((controller.HomePosition - enemyBase) with { Y = 0.0f });
        return new[] { -ArtilleryFlankDegrees, ArtilleryFlankDegrees }
            .Select(degrees => enemyBase + ArtilleryFlankDistanceMeters *
                Vector3.Transform(towardHome, Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(degrees))))
            .MinBy(position => MathF.Sqrt(HorizontalDistanceSquared(position, gun)) +
                FlankThreatDetourMeters * intelligence.Contacts.Count(contact =>
                    contact.IsCurrent &&
                    HorizontalDistanceSquared(contact.LastKnownPosition, position) <=
                        FlankThreatRadiusMeters * FlankThreatRadiusMeters));
    }

    // A gun outranges its own sight. Once one is on its way, an unescorted scout is better than none.
    private void SendArtillerySpotter(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence,
        SkirmishOpponentConfiguration configuration)
    {
        if (intelligence.Contacts.Any(IsScoutedCommandCore) ||
            !owned.UnitByEntity.Any(pair => UnitRoles.Is(pair.Value, UnitRole.Artillery) &&
                context.Entities.TryGetComponent(pair.Key, out WorldTransform transform) &&
                !IsNearHome(controller, transform.Position)))
        {
            return;
        }

        Vector3 enemyBase = SelectDeepOffensiveWaypoint(controller);
        Vector3 towardHome = Vector3.Normalize((controller.HomePosition - enemyBase) with { Y = 0.0f });
        Vector3 lookout = enemyBase + towardHome * SpotterStandoffMeters;
        EntityId spotter = EntityId.Invalid;
        double bestFuel = configuration.OffensiveFuelThreshold;

        foreach (EntityId scout in owned.CombatUnits)
        {
            if (!owned.UnitByEntity.TryGetValue(scout, out UnitId type) || !UnitRoles.Is(type, UnitRole.Scout) ||
                !context.Entities.TryGetComponent(scout, out UnitCombatReadiness readiness))
            {
                continue;
            }

            // A scout stranded without fuel must not keep a fresh one from going.
            if (TacticalCommandUtilities.TryGetMovementIntent(context, scout, out MovementOrder movement) &&
                !(context.Entities.TryGetComponent(scout, out GroundMovementState motion) &&
                    motion.Status == GroundMovementStatus.OutOfFuel) &&
                HorizontalDistanceSquared(movement.WorldTarget, lookout) <= LookoutToleranceMeters * LookoutToleranceMeters)
            {
                owned.CombatUnits.Remove(scout);
                return;
            }

            if (readiness.Fuel >= bestFuel)
            {
                bestFuel = readiness.Fuel;
                spotter = scout;
            }
        }

        if (!spotter.IsValid) return;

        // Holding cancels a refill that would otherwise call the scout back.
        if (context.Entities.HasComponent<ResupplyOrder>(spotter))
        {
            new HoldPositionCommand(controller.Player, [spotter], context.Tick).Execute(context);
        }

        new MoveEntitiesCommand(controller.Player, [spotter], lookout, context.Tick).Execute(context);
        owned.CombatUnits.Remove(spotter);
    }

    // Buildings do not move, so a scouted command core stays a valid target out of sight.
    private static bool IsScoutedCommandCore(IntelligenceContact contact) =>
        contact.IsIdentified && CentralDivideStartingBaseFactory.IsCommandCoreIdentity(contact.IdentityKey);

    private void TryIssueArtilleryMission(
        SimulationContext context,
        SkirmishOpponentController controller,
        OwnedState owned,
        FactionIntelligenceSnapshot intelligence,
        SkirmishOpponentConfiguration configuration,
        ref SkirmishOpponentState state)
    {
        if (state.LastArtilleryTick != SimulationTick.Zero &&
            context.Tick.Value < checked(state.LastArtilleryTick.Value + configuration.ArtilleryCadenceTicks))
        {
            return;
        }

        foreach (EntityId gun in owned.UnitByEntity
                     .Where(pair => UnitRoles.Is(pair.Value, UnitRole.Artillery) && context.Entities.IsAlive(pair.Key))
                     .Select(static pair => pair.Key)
                     .OrderBy(static entity => entity)
                     .ToArray())
        {
            if (!TrySelectArtilleryTarget(context, controller, intelligence, gun, out IntelligenceContactKey target)) continue;

            var mission = new FireMissionCommand(controller.Player, [gun], target, requestedRounds: 2, context.Tick);
            mission.Execute(context);
            if (mission.AcceptedTargetCount > 0) state = state with { LastArtilleryTick = context.Tick };
        }
    }

    // The command core decides the match. Otherwise the closest contact is the most urgent one.
    private bool TrySelectArtilleryTarget(
        SimulationContext context,
        SkirmishOpponentController controller,
        FactionIntelligenceSnapshot intelligence,
        EntityId gun,
        out IntelligenceContactKey target)
    {
        target = default;
        if (!context.Entities.TryGetComponent(gun, out WorldTransform transform)) return false;

        ArtilleryWeaponDefinition? weapon = null;
        if (_artilleryWeapons is not null &&
            context.Entities.TryGetComponent(gun, out ArtilleryCapability capability))
        {
            _artilleryWeapons.TryGet(capability.WeaponId, out weapon);
        }

        bool coreOnly = context.Entities.TryGetComponent(gun, out UnitCombatReadiness readiness) &&
            readiness.Ammunition < AmmunitionReservedForCore &&
            HasDeparted(context, controller, gun);
        float best = float.PositiveInfinity;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            bool commandCore = IsScoutedCommandCore(contact);
            if ((coreOnly || !contact.IsCurrent) && !commandCore || contact.IsAir ||
                contact.State is not (IntelligenceState.Detected or IntelligenceState.Identified) ||
                weapon is not null && !weapon.IsInRange(transform.Position, contact.LastKnownPosition))
            {
                continue;
            }

            float distance = commandCore
                ? -1.0f
                : HorizontalDistanceSquared(transform.Position, contact.LastKnownPosition);
            if (distance >= best) continue;
            best = distance;
            target = contact.ContactKey;
        }

        return best < float.PositiveInfinity;
    }
}
