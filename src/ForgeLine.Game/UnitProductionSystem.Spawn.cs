using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed partial class UnitProductionSystem
{
    // Production reserves its paid inputs while all bounded exit positions are occupied.
    // Existing units are never displaced or omitted according to owner/visibility/health.
    private bool TryFindSpawn(EntityRegistry entities, EntityId facilityEntity,
        in UnitProductionFacility facility, UnitDefinition definition, out Vector3 position)
    {
        position = default;
        if (!entities.TryGetComponent(facilityEntity, out WorldTransform transform)) return false;
        var bounds = new List<AxisAlignedBounds>();
        foreach (var entity in entities.Query<WorldTransform, SpatialPresence>())
        {
            if (bounds.Count == 4096) return false;
            var presence = entities.GetComponent<SpatialPresence>(entity);
            if (presence.Metadata.Mobility is SpatialMobility.Passable or SpatialMobility.Airborne) continue;
            var occupant = entities.GetComponent<WorldTransform>(entity);
            // Mobile extents are stored in the vehicle's own axes. A truck passing sideways
            // reaches further than its unrotated box, and overlapping vehicles never separate.
            bounds.Add(presence.Metadata.Mobility == SpatialMobility.Mobile
                ? RotatedBounds(occupant, presence.HalfExtents)
                : presence.CreateEntry(entity, occupant).Bounds);
        }
        Vector3 origin = transform.Position + Vector3.Transform(facility.SpawnOffset, transform.Rotation);
        float spacing = MathF.Max(8, MathF.Max(definition.VisualScale.X, definition.VisualScale.Z) + 2);
        Vector3 half = definition.VisualScale * .5f + new Vector3(.5f, 0, .5f);
        for (int ring = 0; ring <= 2; ring++)
        for (int z = -ring; z <= ring; z++)
        for (int x = -ring; x <= ring; x++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != ring) continue;
            Vector3 candidate = origin + Vector3.Transform(new Vector3(x * spacing, 0, z * spacing), transform.Rotation);
            if (!_unitFactory.TryGroundProductionPosition(definition, candidate, out candidate)) continue;
            bool occupied = false;
            foreach (var obstacle in bounds)
                if (candidate.X + half.X >= obstacle.Minimum.X && candidate.X - half.X <= obstacle.Maximum.X &&
                    candidate.Z + half.Z >= obstacle.Minimum.Z && candidate.Z - half.Z <= obstacle.Maximum.Z)
                { occupied = true; break; }
            if (occupied) continue;
            position = candidate;
            return true;
        }
        return false;
    }

    private static AxisAlignedBounds RotatedBounds(in WorldTransform transform, Vector3 half)
    {
        Vector3 x = Vector3.Abs(Vector3.Transform(Vector3.UnitX * half.X, transform.Rotation));
        Vector3 y = Vector3.Abs(Vector3.Transform(Vector3.UnitY * half.Y, transform.Rotation));
        Vector3 z = Vector3.Abs(Vector3.Transform(Vector3.UnitZ * half.Z, transform.Rotation));
        Vector3 reach = x + y + z;
        return new(transform.Position - reach, transform.Position + reach);
    }
}
