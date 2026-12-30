namespace ForgeLine.Navigation;

internal readonly record struct LocalPathSearchResult(
    NavigationCellCoordinate[] Cells,
    int ExpandedNodeCount,
    bool BudgetExhausted = false);

internal static class LocalPathSearch
{
    private static readonly (int X, int Z, float Cost)[] s_neighbors =
    [
        (0, -1, 1.0f),
        (1, 0, 1.0f),
        (0, 1, 1.0f),
        (-1, 0, 1.0f),
        (1, -1, 1.41421356f),
        (1, 1, 1.41421356f),
        (-1, 1, 1.41421356f),
        (-1, -1, 1.41421356f)
    ];

    public static bool TryFindPath(
        NavigationGrid grid,
        NavigationSectorGraph graph,
        HighLevelRoute highLevelRoute,
        NavigationCellCoordinate start,
        NavigationCellCoordinate destination,
        in NavigationCapabilities capabilities,
        int corridorExpansion,
        out LocalPathSearchResult result,
        int maximumExpandedNodes = int.MaxValue,
        bool restrictToCorridor = true)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(highLevelRoute);
        ArgumentOutOfRangeException.ThrowIfNegative(corridorExpansion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumExpandedNodes);

        if (start == destination)
        {
            result = new LocalPathSearchResult([start], ExpandedNodeCount: 1);
            return true;
        }

        int startIndex = grid.GetIndex(start);
        int destinationIndex = grid.GetIndex(destination);

        // Keep insertion cost for stale-entry rejection and explicit progress /
        // cell tie-breaking. Reuse only exclusively leased, bounded storage.
        LocalPathFrontier frontier = LocalPathFrontier.Rent();
        try
        {
            HashSet<NavigationSectorCoordinate>? corridor = null;
            if (restrictToCorridor)
            {
                corridor = frontier.Corridor;
                BuildCorridor(graph, highLevelRoute, corridorExpansion, corridor);
            }
            Dictionary<int, float> bestCost = frontier.BestCost;
            Dictionary<int, int> previous = frontier.Previous;
            bestCost.Add(startIndex, 0.0f);
            frontier.Enqueue(startIndex, 0.0f, Heuristic(start, destination));
            int expanded = 0;

            while (frontier.TryDequeue(out var entry))
            {
                int currentIndex = entry.Index;
                float currentCost = bestCost[currentIndex];
                if (entry.Cost != currentCost) continue;

                if (expanded == maximumExpandedNodes)
                {
                    result = new LocalPathSearchResult([], expanded, BudgetExhausted: true);
                    return false;
                }

                NavigationCellCoordinate current = grid.GetCoordinate(currentIndex);
                expanded++;
                if (currentIndex == destinationIndex)
                {
                    result = new LocalPathSearchResult(
                        Reconstruct(grid, startIndex, destinationIndex, previous), expanded);
                    return true;
                }

                float currentTraversal = grid.GetTraversalCost(current, capabilities);
                for (int neighborIndex = 0; neighborIndex < s_neighbors.Length; neighborIndex++)
                {
                    (int offsetX, int offsetZ, float moveCost) = s_neighbors[neighborIndex];
                    NavigationCellCoordinate next = new(current.X + offsetX, current.Z + offsetZ);
                    if (!grid.Contains(next) ||
                        !grid.IsTraversable(next, capabilities) ||
                        !grid.CanCross(current, next, capabilities) ||
                        (corridor is not null && !corridor.Contains(graph.GetSector(next))))
                    {
                        continue;
                    }

                    bool diagonal = offsetX != 0 && offsetZ != 0;
                    if (diagonal && !CanTraverseDiagonal(grid, current, offsetX, offsetZ, capabilities))
                    {
                        continue;
                    }

                    int nextIndex = grid.GetIndex(next);
                    float traversal = 0.5f *
                        (currentTraversal + grid.GetTraversalCost(next, capabilities));
                    float candidate = currentCost + moveCost * traversal + grid.CrossingCost(current, next, capabilities);
                    if (bestCost.TryGetValue(nextIndex, out float known) && candidate >= known)
                    {
                        continue;
                    }

                    bestCost[nextIndex] = candidate;
                    previous[nextIndex] = currentIndex;
                    frontier.Enqueue(nextIndex, candidate, Heuristic(next, destination));
                }
            }

            result = new LocalPathSearchResult([], expanded);
            return false;
        }
        finally
        {
            LocalPathFrontier.Return(frontier);
        }
    }

    private static void BuildCorridor(
        NavigationSectorGraph graph,
        HighLevelRoute route,
        int expansion,
        HashSet<NavigationSectorCoordinate> corridor)
    {
        foreach (NavigationSectorCoordinate sector in route.Sectors)
        {
            corridor.Add(sector);
            for (int offsetZ = -expansion; offsetZ <= expansion; offsetZ++)
            {
                for (int offsetX = -expansion; offsetX <= expansion; offsetX++)
                {
                    NavigationSectorCoordinate candidate = new(sector.X + offsetX, sector.Z + offsetZ);
                    if (graph.Contains(candidate)) corridor.Add(candidate);
                }
            }
        }
    }

    private static bool CanTraverseDiagonal(
        NavigationGrid grid,
        NavigationCellCoordinate current,
        int offsetX,
        int offsetZ,
        in NavigationCapabilities capabilities)
    {
        NavigationCellCoordinate horizontal = new(current.X + offsetX, current.Z);
        NavigationCellCoordinate vertical = new(current.X, current.Z + offsetZ);
        return grid.IsTraversable(horizontal, capabilities) && grid.IsTraversable(vertical, capabilities);
    }

    private static NavigationCellCoordinate[] Reconstruct(
        NavigationGrid grid,
        int startIndex,
        int destinationIndex,
        Dictionary<int, int> previous)
    {
        var reversed = new List<NavigationCellCoordinate>();
        int current = destinationIndex;
        reversed.Add(grid.GetCoordinate(current));
        while (current != startIndex)
        {
            current = previous[current];
            reversed.Add(grid.GetCoordinate(current));
        }
        reversed.Reverse();
        return Simplify(grid, reversed);
    }

    private static NavigationCellCoordinate[] Simplify(NavigationGrid grid, List<NavigationCellCoordinate> path)
    {
        if (path.Count <= 2) return path.ToArray();
        var simplified = new List<NavigationCellCoordinate>(path.Count);
        simplified.Add(path[0]);
        int previousX = Math.Sign(path[1].X - path[0].X);
        int previousZ = Math.Sign(path[1].Z - path[0].Z);
        for (int index = 1; index < path.Count - 1; index++)
        {
            int nextX = Math.Sign(path[index + 1].X - path[index].X);
            int nextZ = Math.Sign(path[index + 1].Z - path[index].Z);
            // Beside posts, the points of the cells do not lie on one line. Each of them counts there.
            if (nextX != previousX || nextZ != previousZ || grid.HasMovedPoint(path[index - 1]) ||
                grid.HasMovedPoint(path[index]) || grid.HasMovedPoint(path[index + 1]))
            {
                simplified.Add(path[index]);
                previousX = nextX;
                previousZ = nextZ;
            }
        }
        simplified.Add(path[^1]);
        return simplified.ToArray();
    }

    private static float Heuristic(NavigationCellCoordinate from, NavigationCellCoordinate to)
    {
        int deltaX = Math.Abs(from.X - to.X);
        int deltaZ = Math.Abs(from.Z - to.Z);
        int diagonal = Math.Min(deltaX, deltaZ);
        int straight = Math.Max(deltaX, deltaZ) - diagonal;
        return diagonal * 1.41421356f + straight;
    }
}
