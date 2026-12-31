using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Where an airfield can stand: on level ground near the base, with room to land and to start.</summary>
public static class AirfieldSites
{
    /// <summary>The ground may rise by this much below the whole field. The deck lies on its highest place.</summary>
    public const float ReliefMeters = 1.5f;

    /// <summary>A building area is only a little larger than an airfield, so it may also stand around it.</summary>
    public const float BaseRadiusMeters = 700;

    /// <summary>Free map behind the runway, and before it on the side from which aircraft land.</summary>
    public const float DepartureMeters = 100, ApproachMeters = 420;

    private const float SampleMeters = 8, StepMeters = 24;

    /// <summary>Lowest and highest ground below a building.</summary>
    internal static bool TryMeasure(ITerrainQuery terrain, in AxisAlignedBounds site, out float lowest, out float highest)
    {
        (lowest, highest) = (float.PositiveInfinity, float.NegativeInfinity);
        Vector3 size = site.Maximum - site.Minimum;
        int columns = (int)MathF.Ceiling(size.X / SampleMeters), rows = (int)MathF.Ceiling(size.Z / SampleMeters);
        for (int column = 0; column <= columns; column++)
            for (int row = 0; row <= rows; row++)
            {
                if (!terrain.TrySampleHeight(site.Minimum.X + size.X * column / columns, site.Minimum.Z + size.Z * row / rows, out float height)) return false;
                (lowest, highest) = (MathF.Min(lowest, height), MathF.Max(highest, height));
            }

        return true;
    }

    /// <summary>One side needs room for the start and the other one for the way to the runway.</summary>
    internal static bool HasRoomToFly(in AxisAlignedBounds map, Vector3 position, BuildingOrientation orientation)
    {
        bool alongX = orientation is BuildingOrientation.East or BuildingOrientation.West;
        const float half = AirfieldGeometry.LengthMeters * 0.5f;
        float before = (alongX ? position.X - map.Minimum.X : position.Z - map.Minimum.Z) - half, behind = (alongX ? map.Maximum.X - position.X : map.Maximum.Z - position.Z) - half;
        return MathF.Min(before, behind) >= DepartureMeters && MathF.Max(before, behind) >= ApproachMeters;
    }

    /// <summary>Places that are free now, the nearest one to the Command Core first. They lie apart from each other.</summary>
    public static IReadOnlyList<BuildingPlacementResult> Find(BuildingPlacementService placement, EntityRegistry entities, PlayerId player, int count)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(entities);
        var found = new List<BuildingPlacementResult>(count);
        foreach (Vector3 core in CoresOf(entities, player))
        {
            const int reach = (int)(BaseRadiusMeters / StepMeters);
            var steps = new List<(int X, int Z)>();
            for (int x = -reach; x <= reach; x++)
                for (int z = -reach; z <= reach; z++) if (x * x + z * z <= reach * reach) steps.Add((x, z));
            steps.Sort(static (left, right) =>
            {
                int order = (left.X * left.X + left.Z * left.Z).CompareTo(right.X * right.X + right.Z * right.Z);
                return order != 0 ? order : (left.X, left.Z).CompareTo((right.X, right.Z));
            });
            foreach ((int x, int z) in steps)
                foreach (BuildingOrientation orientation in (ReadOnlySpan<BuildingOrientation>)[BuildingOrientation.North, BuildingOrientation.East, BuildingOrientation.South, BuildingOrientation.West])
                {
                    if (found.Count == count) return found;
                    Vector3 place = ConstructionGrid.Snap(core + new Vector3(x, 0, z) * StepMeters, placement.AirfieldDefinition, orientation);
                    // The most common reasons are the cheapest ones to find.
                    if (found.Exists(other => Vector3.Distance(other.GroundPosition with { Y = 0 }, place with { Y = 0 }) < AirfieldGeometry.LengthMeters) || !placement.MayBeLevel(place, orientation)) continue;
                    BuildingPlacementResult result = placement.Evaluate(entities, player, BuildingIds.Airfield, place, orientation, playerGrid: true);
                    if (result.IsValid) found.Add(result);
                }
        }

        return found;
    }

    private static List<Vector3> CoresOf(EntityRegistry entities, PlayerId player)
    {
        var cores = new List<Vector3>();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<CompletedBuilding>(entity) is var building && building.BuildingId == BuildingIds.CommandCore && building.Owner == player) cores.Add(entities.GetComponent<WorldTransform>(entity).Position);
        return cores;
    }
}
