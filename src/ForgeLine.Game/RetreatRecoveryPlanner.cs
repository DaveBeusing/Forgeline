using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.World;

namespace ForgeLine.Game;

public static class RetreatRecoveryPlanner
{
    public static bool TryResolve(
        EntityRegistry entities,
        PlayerId owner,
        IReadOnlyList<EntityId> units,
        out EntityId provider,
        out Vector3 destination,
        out RetreatRecoveryReason reason)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(units);

        provider = EntityId.Invalid;
        destination = default;
        reason = RetreatRecoveryReason.NoProvider;

        if (!owner.IsSpecified ||
            units.Count == 0)
        {
            return false;
        }

        Vector3 centroid =
            ResolveCentroid(
                entities,
                units,
                out int positioned);

        if (positioned == 0)
        {
            return false;
        }

        ResolveNeeds(
            entities,
            units,
            out bool needsRepair,
            out bool needsCare,
            out bool needsSupply);

        // Few places offer everything. Healing comes first, and among damaged units the larger part decides.
        return Find(entities, owner, centroid, needsRepair, needsCare, needsSupply, out provider, out destination, out reason) ||
            needsCare && (needsRepair && Find(entities, owner, centroid, needsRepair, needsCare, false, out provider, out destination, out reason) ||
                Find(entities, owner, centroid, needsRepair && !CareComesFirst(entities, units), CareComesFirst(entities, units), false, out provider, out destination, out reason) ||
                Find(entities, owner, centroid, false, false, true, out provider, out destination, out reason));
    }

    private static bool CareComesFirst(EntityRegistry entities, IReadOnlyList<EntityId> units)
    {
        int infantry = 0, vehicles = 0;
        foreach (EntityId unit in units)
        {
            if (!entities.TryGetComponent(unit, out HealthState health) || health.IsDepleted || health.Current >= health.Maximum) continue;
            if (IsInfantry(entities, unit)) infantry++; else vehicles++;
        }
        return infantry >= vehicles;
    }

    private static bool IsInfantry(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out UnitIdentity identity) && identity.Roles.Has(UnitRole.Infantry);

    private static bool Find(
        EntityRegistry entities,
        PlayerId owner,
        Vector3 centroid,
        bool needsRepair,
        bool needsCare,
        bool needsSupply,
        out EntityId provider,
        out Vector3 destination,
        out RetreatRecoveryReason reason)
    {
        provider = EntityId.Invalid;
        destination = default;
        reason = RetreatRecoveryReason.NoProvider;
        float bestDistanceSquared =
            float.PositiveInfinity;
        float bestRange = 0.0f;
        RetreatRecoveryReason bestReason =
            RetreatRecoveryReason.NoProvider;

        foreach (EntityId candidate in
                 entities.Query<WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            bool hasRepair =
                entities.TryGetComponent(
                    candidate,
                    out RepairProvider repair) &&
                repair.Owner == owner;
            bool hasSupply =
                TryResolveSupplyRange(
                    entities,
                    candidate,
                    owner,
                    out float supplyRange);

            bool hasCare = false;
            if (needsCare)
            {
                // Vehicles with replacements stand at the front, which is no place to retreat to.
                if (!entities.HasComponent<CompletedBuilding>(candidate) ||
                    !(entities.TryGetComponent(candidate, out ReinforcementProvider soldiers) && soldiers.Owner == owner))
                    continue;
                hasCare = true;
            }

            if (!hasRepair &&
                !hasSupply &&
                !hasCare)
            {
                continue;
            }

            if (needsRepair &&
                !hasRepair)
            {
                continue;
            }

            if (needsSupply &&
                !hasSupply)
            {
                continue;
            }

            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    candidate);
            float distanceSquared =
                HorizontalDistanceSquared(
                    centroid,
                    transform.Position);

            if (distanceSquared > bestDistanceSquared ||
                (distanceSquared == bestDistanceSquared &&
                 provider.IsValid &&
                 candidate >= provider))
            {
                continue;
            }

            provider = candidate;
            bestDistanceSquared = distanceSquared;
            bestReason =
                needsCare ? RetreatRecoveryReason.Care :
                hasRepair && hasSupply
                    ? RetreatRecoveryReason.RepairAndSupply
                    : hasRepair
                        ? RetreatRecoveryReason.Repair
                        : RetreatRecoveryReason.Supply;

            float repairRange =
                hasRepair
                    ? repair.RepairRangeMeters
                    : float.PositiveInfinity;
            float resolvedSupplyRange =
                hasSupply
                    ? supplyRange
                    : float.PositiveInfinity;
            bestRange =
                MathF.Min(
                    repairRange,
                    resolvedSupplyRange);

            if (needsCare) bestRange = FieldMedicineRules.BuildingRangeMeters;

            if (!float.IsFinite(bestRange))
            {
                bestRange =
                    MathF.Max(
                        hasRepair
                            ? repair.RepairRangeMeters
                            : 0.0f,
                        hasSupply
                            ? supplyRange
                            : 0.0f);
            }
        }

        if (!provider.IsValid)
        {
            return false;
        }

        WorldTransform providerTransform =
            entities.GetComponent<WorldTransform>(
                provider);
        destination =
            ResolveApproachPoint(
                centroid,
                providerTransform.Position,
                bestRange);
        destination = ClearOfLoadingLanes(entities, providerTransform.Position, destination);
        reason = bestReason;
        return true;
    }

    // Units that recover stand still for a while. In front of a loading bay they would hold up every truck there,
    // so they go to the nearest side of the provider that is free, at the same distance.
    internal static Vector3 ClearOfLoadingLanes(EntityRegistry entities, Vector3 provider, Vector3 destination)
    {
        Vector3 offset = destination - provider;
        for (int step = 0; step < 8; step++)
        {
            float angle = (step + 1) / 2 * (MathF.PI / 4) * (step % 2 == 0 ? 1 : -1);
            Vector3 place = step == 0 ? destination : provider + Vector3.Transform(offset, Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle));
            if (!StandsInTheWay(entities, place)) return place;
        }
        return destination;
    }

    private static bool StandsInTheWay(EntityRegistry entities, Vector3 place)
    {
        const float Clearance = 10, LaneBeyondTheBay = 20, BuildingMargin = 4;
        foreach (EntityId building in entities.Query<CompletedBuilding, BuildingLoadingDock>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(building, out WorldTransform transform)) continue;
            var dock = entities.GetComponent<BuildingLoadingDock>(building);
            Vector3 forward = Vector3.Transform(dock.Forward, transform.Rotation);
            Vector3 bay = transform.Position + Vector3.Transform(dock.ServicePosition, transform.Rotation);
            if (MathF.Abs(place.X - transform.Position.X) < transform.Scale.X * .5f + BuildingMargin &&
                MathF.Abs(place.Z - transform.Position.Z) < transform.Scale.Z * .5f + BuildingMargin) return true;
            Vector3 relative = place - bay;
            relative.Y = 0;
            float length = dock.ApproachLength + LaneBeyondTheBay;
            float along = Math.Clamp(Vector3.Dot(relative, forward), -length, length);
            if ((relative - forward * along).LengthSquared() < Clearance * Clearance) return true;
        }
        return false;
    }

    private static void ResolveNeeds(
        EntityRegistry entities,
        IReadOnlyList<EntityId> units,
        out bool needsRepair,
        out bool needsCare,
        out bool needsSupply)
    {
        needsRepair = false;
        needsCare = false;
        needsSupply = false;

        for (int index = 0;
             index < units.Count;
             index++)
        {
            EntityId unit =
                units[index];

            if (entities.TryGetComponent(
                    unit,
                    out HealthState health) &&
                !health.IsDepleted &&
                health.Current < health.Maximum)
            {
                if (IsInfantry(entities, unit)) needsCare = true;
                else needsRepair = true;
            }

            if (entities.TryGetComponent(
                    unit,
                    out UnitSupplyState supply) &&
                supply.Status != BattlefieldSupplyStatus.Supplied)
            {
                needsSupply = true;
            }

            if (needsRepair &&
                needsCare &&
                needsSupply)
            {
                return;
            }
        }
    }

    private static Vector3 ResolveCentroid(
        EntityRegistry entities,
        IReadOnlyList<EntityId> units,
        out int positioned)
    {
        Vector3 sum = Vector3.Zero;
        positioned = 0;

        for (int index = 0;
             index < units.Count;
             index++)
        {
            EntityId unit =
                units[index];

            if (!entities.TryGetComponent(
                    unit,
                    out WorldTransform transform))
            {
                continue;
            }

            sum += transform.Position;
            positioned++;
        }

        return positioned == 0
            ? Vector3.Zero
            : sum / positioned;
    }

    private static bool TryResolveSupplyRange(
        EntityRegistry entities,
        EntityId candidate,
        PlayerId owner,
        out float range)
    {
        if (entities.TryGetComponent(
                candidate,
                out SupplyProvider provider) &&
            provider.Owner == owner &&
            provider.Enabled)
        {
            range = provider.ResupplyRangeMeters;
            return true;
        }

        if (entities.TryGetComponent(
                candidate,
                out SupplyTruck truck) &&
            truck.Owner == owner)
        {
            range = truck.ResupplyRangeMeters;
            return true;
        }

        range = 0.0f;
        return false;
    }

    private static Vector3 ResolveApproachPoint(
        Vector3 centroid,
        Vector3 provider,
        float supportRange)
    {
        Vector3 direction =
            centroid -
            provider;
        direction.Y = 0.0f;

        if (direction.LengthSquared() <= 0.0001f)
        {
            direction = Vector3.UnitZ;
        }
        else
        {
            direction = Vector3.Normalize(
                direction);
        }

        float approachDistance =
            Math.Clamp(
                supportRange * 0.65f,
                4.0f,
                MathF.Max(
                    4.0f,
                    supportRange - 1.0f));

        return provider +
            direction *
            approachDistance;
    }

    private static float HorizontalDistanceSquared(
        Vector3 left,
        Vector3 right)
    {
        float x =
            right.X -
            left.X;
        float z =
            right.Z -
            left.Z;
        return x * x +
            z * z;
    }
}
