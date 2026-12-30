using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The wall or weapon position to destroy, and the last place on the way that can still be reached.</summary>
public readonly record struct FortificationBreach(EntityId Obstacle, Vector3 Approach);

/// <summary>
/// Looks for the way to a destination that has to break through the fewest field defences of other players.
/// It uses the same cells as the route search. Ground that is closed for another reason stays closed.
/// </summary>
public static class FortificationBreachPlanner
{
    /// <summary>A detour of this many cells is preferred to one more obstacle.</summary>
    private const float ObstacleCost = 64;

    /// <summary>The destination is often a building, so the search ends at the ground around it.</summary>
    private const int ArrivalCells = 3;

    public static bool TryFind(
        EntityRegistry entities,
        NavigationGrid grid,
        PlayerId attacker,
        Vector3 from,
        Vector3 to,
        in NavigationCapabilities capabilities,
        out FortificationBreach breach)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(grid);
        breach = default;
        if (!grid.TryWorldToCell(from, out NavigationCellCoordinate start) || !grid.TryWorldToCell(to, out NavigationCellCoordinate goal)) return false;

        List<(EntityId Entity, AxisAlignedBounds Bounds, bool Wall)> obstacles = Obstacles(entities, attacker);
        if (obstacles.Count == 0) return false;
        Dictionary<int, EntityId> blockedCells = BlockedCells(grid, obstacles);
        var costs = new float[grid.CellCount];
        var previous = new int[grid.CellCount];
        Array.Fill(costs, float.PositiveInfinity);
        var open = new PriorityQueue<int, (float Cost, int Index)>();
        int first = grid.GetIndex(start);
        costs[first] = 0;
        previous[first] = -1;
        open.Enqueue(first, (0, first));
        int arrival = -1;
        while (open.TryDequeue(out int index, out var priority))
        {
            if (priority.Cost > costs[index]) continue;
            var cell = new NavigationCellCoordinate(index % grid.Width, index / grid.Width);
            if (Math.Max(Math.Abs(cell.X - goal.X), Math.Abs(cell.Z - goal.Z)) <= ArrivalCells)
            {
                arrival = index;
                break;
            }
            foreach (NavigationCellCoordinate next in (ReadOnlySpan<NavigationCellCoordinate>)
                [new(cell.X - 1, cell.Z), new(cell.X + 1, cell.Z), new(cell.X, cell.Z - 1), new(cell.X, cell.Z + 1)])
            {
                if (!grid.Contains(next)) continue;
                int target = grid.GetIndex(next);
                float step = 1;
                if (!grid.IsTraversable(next, capabilities))
                {
                    if (!blockedCells.ContainsKey(target)) continue;
                    step += ObstacleCost;
                }
                if (!grid.CanCross(cell, next, capabilities))
                {
                    if (!WallBetween(grid, obstacles, cell, next).IsValid) continue;
                    step += ObstacleCost;
                }
                float cost = priority.Cost + step;
                if (cost >= costs[target]) continue;
                costs[target] = cost;
                previous[target] = index;
                open.Enqueue(target, (cost, target));
            }
        }
        if (arrival < 0) return false;

        for (int index = arrival; previous[index] >= 0; index = previous[index])
        {
            var near = new NavigationCellCoordinate(previous[index] % grid.Width, previous[index] / grid.Width);
            var far = new NavigationCellCoordinate(index % grid.Width, index / grid.Width);
            EntityId obstacle = !grid.CanCross(near, far, capabilities) ? WallBetween(grid, obstacles, near, far)
                : !grid.IsTraversable(far, capabilities) ? blockedCells[index] : EntityId.Invalid;
            // The walk goes back from the destination, so the last hit is the first obstacle on the way.
            if (obstacle.IsValid) breach = new(obstacle, grid.GetCellCenter(near));
        }
        return breach.Obstacle.IsValid;
    }

    private static List<(EntityId, AxisAlignedBounds, bool)> Obstacles(EntityRegistry entities, PlayerId attacker)
    {
        var obstacles = new List<(EntityId, AxisAlignedBounds, bool)>();
        foreach (EntityId entity in entities.Query<Fortification, CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
            if (!Fortification.IsPassable(entities, entity) &&
                entities.TryGetComponent(entity, out ControllableEntity owner) && owner.Owner != attacker &&
                entities.TryGetComponent(entity, out WorldTransform transform) && entities.TryGetComponent(entity, out SpatialPresence presence))
                obstacles.Add((entity, presence.CreateEntry(entity, transform).Bounds,
                    entities.GetComponent<Fortification>(entity).Kind is FortificationKind.Wall or FortificationKind.TankTrap));
        return obstacles;
    }

    private static Dictionary<int, EntityId> BlockedCells(
        NavigationGrid grid, List<(EntityId Entity, AxisAlignedBounds Bounds, bool Wall)> obstacles)
    {
        var cells = new Dictionary<int, EntityId>();
        float size = grid.Settings.CellSizeMeters;
        var margin = new Vector3(grid.Settings.StaticObstacleClearanceMeters, 0, grid.Settings.StaticObstacleClearanceMeters);
        foreach ((EntityId entity, AxisAlignedBounds bounds, bool wall) in obstacles)
        {
            if (wall && NavigationBarriers.StandsOnBorder(grid.Origin, size, bounds) || !grid.TryWorldToCell(bounds.Minimum - margin, out NavigationCellCoordinate low) ||
                !grid.TryWorldToCell(bounds.Maximum + margin, out NavigationCellCoordinate high)) continue;
            for (int z = low.Z; z <= high.Z; z++)
                for (int x = low.X; x <= high.X; x++)
                    if (grid.Origin.X + x * size <= bounds.Maximum.X + margin.X && grid.Origin.Y + z * size <= bounds.Maximum.Z + margin.Z)
                        cells.TryAdd(z * grid.Width + x, entity);
        }
        return cells;
    }

    private static EntityId WallBetween(NavigationGrid grid, List<(EntityId Entity, AxisAlignedBounds Bounds, bool Wall)> obstacles,
        NavigationCellCoordinate from, NavigationCellCoordinate to)
    {
        Vector3 start = grid.GetCellCenter(from), end = grid.GetCellCenter(to);
        foreach ((EntityId entity, AxisAlignedBounds bounds, bool wall) in obstacles)
            if (wall && TacticalAreaSet.Intersects(bounds, start, end)) return entity;
        return EntityId.Invalid;
    }
}
