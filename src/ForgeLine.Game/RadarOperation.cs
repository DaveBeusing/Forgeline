using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;

namespace ForgeLine.Game;

public static class RadarOperation
{
    public static float IdentificationRange(EntityRegistry entities, EntityId entity,
        RadarSensorState sensor, TechnologyDefinitionCatalog technologies)
    {
        float multiplier = 1.0f;
        if (entities.TryGetComponent(entity, out CompletedBuilding building) &&
            building.BuildingId == BuildingIds.Radar &&
            TechnologyStateQueries.IsCapabilityUnlocked(entities, building.Owner, TechnologyCapabilityIds.SensorFusion) &&
            technologies.TryGet(TechnologyIds.SensorFusion, out TechnologyDefinition? definition))
            multiplier = definition.RadarIdentificationMultiplier;
        return Math.Min(sensor.DetectionRangeMeters, sensor.IdentificationRangeMeters * multiplier);
    }

    public const double MinimumOperationalScale = 1.0;

    /// <summary>What is left of the range of a gun whose radar is off.</summary>
    public const float RangeBySight = .5f;

    /// <summary>
    /// How far a unit or building fires at a target of this class. A building that aims with its own radar has to aim by
    /// eye without power and reaches only half as far.
    /// </summary>
    public static float RangeOf(EntityRegistry entities, EntityId shooter, WeaponDefinition weapon, TargetClass? target)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(weapon);
        float range = weapon.RangeAgainst(target);
        return AimsBySight(entities, shooter) ? Math.Min(range, weapon.RangeMeters * RangeBySight) : range;
    }

    /// <summary>A gun with a radar of its own that has no power.</summary>
    public static bool AimsBySight(EntityRegistry entities, EntityId shooter)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.HasComponent<CompletedBuilding>(shooter) && entities.HasComponent<WeaponState>(shooter) &&
            entities.HasComponent<RadarSensorState>(shooter) && !IsOperational(entities, shooter);
    }

    public static bool IsOperational(EntityRegistry entities, EntityId sensor)
    {
        ArgumentNullException.ThrowIfNull(entities);

        if (!entities.IsAlive(sensor) || !entities.HasComponent<RadarSensorState>(sensor))
            return false;

        if (entities.HasComponent<LauncherRadar>(sensor)) return LauncherRadar.Works(entities, sensor);

        if (!entities.TryGetComponent(sensor, out PowerConsumer consumer))
        {
            // Completed radar structures fail closed if their economic binding is missing.
            // Bare mobile sensors retain the existing independent sensor contract.
            return !entities.HasComponent<CompletedBuilding>(sensor);
        }

        return consumer.Enabled &&
            entities.TryGetComponent(sensor, out PowerNetworkMembership membership) &&
            membership.NetworkId.IsSpecified &&
            consumer.OperationalScale >= MinimumOperationalScale;
    }
}
