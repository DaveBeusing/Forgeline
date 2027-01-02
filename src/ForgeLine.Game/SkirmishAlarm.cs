using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>The last time somebody fired straight at a building of an opponent. It names the building, not who fired.</summary>
public readonly record struct BuildingAlarm(Vector3 Place, SimulationTick Tick)
{
    // Aircraft and guns hit from where no squad can go, so nobody is sent to the place.
    internal static void Record(EntityRegistry entities, EntityId source, EntityId target, SimulationTick tick)
    {
        if (!entities.TryGetComponent(target, out CompletedBuilding building) || !entities.TryGetComponent(source, out ControllableEntity attacker) || attacker.Owner == building.Owner ||
            entities.HasComponent<AirMovement>(source) || entities.HasComponent<Aircraft>(source) || entities.HasComponent<ArtilleryCapability>(source) || !entities.TryGetComponent(target, out WorldTransform place)) return;
        foreach (EntityId entity in entities.Query<SkirmishOpponentController>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<SkirmishOpponentController>(entity).Player != building.Owner) continue;
            var alarm = new BuildingAlarm(place.Position, tick);
            if (entities.HasComponent<BuildingAlarm>(entity)) entities.SetComponent(entity, alarm);
            else entities.AddComponent(entity, alarm);
            return;
        }
    }
}

public sealed partial class SkirmishOpponentSystem
{
    private const ulong AlarmTicks = 600, TankThreatTicks = 6_000;
    /// <summary>Whoever shoots at a building stands in front of it. Defenders go this far past the building.</summary>
    private const float AlarmLeadMeters = 60;
    private const float AntiTankBehindThreatMeters = 110, TankThreatMeters = 900;
    private const int EarlyAntiTankUnits = 4;

    /// <summary>Where the base is threatened: the nearest enemy in sight, or the building that was shot at last.</summary>
    private static Vector3? ThreatenedPlace(SimulationContext context, EntityId controllerEntity, SkirmishOpponentController controller, FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        if (FindClosestCurrentContact(intelligence, controller.HomePosition, configuration.DefensiveRadiusMeters) is { } contact) return contact.LastKnownPosition;
        if (!context.Entities.TryGetComponent(controllerEntity, out BuildingAlarm alarm) || alarm.Tick.Value + AlarmTicks < context.Tick.Value) return null;
        Vector3 way = (alarm.Place - controller.HomePosition) with { Y = 0 };
        float distance = way.Length();
        return distance > configuration.DefensiveRadiusMeters ? null : distance < 1 ? alarm.Place : alarm.Place + way / distance * AlarmLeadMeters;
    }

    /// <summary>Armoured vehicles that were near the base in the last minutes. Those far away wait until the main force stands, otherwise a single scouted tank would delay the whole industry.</summary>
    private int CountTanksNearHome(SimulationContext context, SkirmishOpponentController controller, FactionIntelligenceSnapshot intelligence) => intelligence.Contacts.Count(contact =>
        contact.IsIdentified && ClassOf(contact.IdentityKey) == TargetClass.ArmoredVehicle && contact.LastSeenTick.Value + TankThreatTicks >= context.Tick.Value &&
        HorizontalDistanceSquared(contact.LastKnownPosition, controller.HomePosition) <= TankThreatMeters * TankThreatMeters);

    // Rifles do nothing to a tank. As long as more tanks are near than the opponent has answers, it does not wait for its main force.
    private bool TryOrderTankDefence(SimulationContext context, OwnedState owned, EntityId facilityEntity, in UnitProductionFacility facility, SkirmishOpponentConfiguration configuration)
    {
        if (!LacksTankDefence(owned, configuration)) return false;
        UnitId unit = facility.Supports(UnitProductionCapability.Infantry) ? UnitIds.AntiTankTeam :
            facility.Supports(UnitProductionCapability.Vehicle) && configuration.Tools.HasFlag(OpponentTools.SpecialUnits) &&
                Holds(owned, _units[UnitIds.MissileCarrier], 1) ? UnitIds.MissileCarrier : UnitId.None;
        if (!unit.IsSpecified || !TechnologyStateQueries.IsCapabilityUnlocked(context.Entities, facility.Owner, _units[unit].RequiredTechnologyCapability)) return false;
        // The last steel belongs to the next truck. Without trucks no more would arrive.
        if (!HasLogisticsReplacementReserve(facility, unit) && RequiresCargoReplacementReserve(owned, configuration)) return false;
        int queued = owned.PendingRequestsPerFacility.GetValueOrDefault(facilityEntity);
        if (queued > configuration.MaximumQueuedUnitsPerFacility) return false;
        foreach (EntityId request in context.Entities.Query<UnitProductionRequest>(QueryIterationOrder.StableByEntityIndex))
            if (context.Entities.GetComponent<UnitProductionRequest>(request) is var order && order.Facility == facilityEntity && order.UnitId == unit) return false;
        QueueUnitProduction(context, owned, facilityEntity, facility.Owner, unit, ProductionPriority.High, queued);
        if (_units[unit].Roles.Has(UnitRole.Infantry)) Record(context, facility.Owner, OpponentTools.SupportTeams, OpponentToolReason.UnitForATask);
        else RecordChoice(context, facility.Owner, unit, OpponentUnitReason.KnownArmor);
        return true;
    }

    private static bool LacksTankDefence(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        configuration.Tools.HasFlag(OpponentTools.SupportTeams) && Ordered(owned, UnitIds.AntiTankTeam) + Ordered(owned, UnitIds.MainBattleTank) + CountOf(owned, UnitRole.TankHunter) <
            Math.Min(EarlyAntiTankUnits, owned.TanksNearHome);

    /// <summary>Tanks near the base at a time when nothing can be built against them make this research more urgent than a threatened base.</summary>
    private static bool NeedsTankDefenceResearch(SimulationContext context, OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        LacksTankDefence(owned, configuration) && !TechnologyStateQueries.IsCompleted(context.Entities, owned.Player, TechnologyIds.MechanizedSystems);
}
