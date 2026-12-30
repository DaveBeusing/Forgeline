namespace ForgeLine.Navigation;

/// <summary>
/// The sectors of a map, divided into the parts that hang together. Water can cut a sector in two, and a route over
/// whole sectors would then lead to the wrong bank. A route over regions can always be walked inside its sectors.
/// </summary>
internal sealed class NavigationRegionGraph
{
    private static readonly (int X, int Z)[] Sides = [(1, 0), (0, 1)];
    private readonly int[] _regionOfCell;
    private readonly NavigationSectorCoordinate[] _sectors;
    private readonly Edge[][] _edges;

    private NavigationRegionGraph(int[] regionOfCell, NavigationSectorCoordinate[] sectors, Edge[][] edges)
    {
        _regionOfCell = regionOfCell;
        _sectors = sectors;
        _edges = edges;
    }

    internal int RegionCount => _sectors.Length;

    /// <summary>The region of a cell, or -1 where nobody of this movement class can stand.</summary>
    internal int RegionOf(NavigationGrid grid, NavigationCellCoordinate cell) => _regionOfCell[grid.GetIndex(cell)];

    internal static NavigationRegionGraph Build(NavigationGrid grid, NavigationSectorGraph graph, in NavigationCapabilities capabilities)
    {
        var regions = new int[grid.CellCount];
        Array.Fill(regions, -1);
        var sectors = new List<NavigationSectorCoordinate>();
        var open = new Stack<NavigationCellCoordinate>();
        for (int index = 0; index < regions.Length; index++)
        {
            NavigationCellCoordinate first = grid.GetCoordinate(index);
            if (regions[index] >= 0 || !grid.IsTraversable(first, capabilities)) continue;
            NavigationSectorCoordinate sector = graph.GetSector(first);
            int region = sectors.Count;
            sectors.Add(sector);
            regions[index] = region;
            open.Push(first);
            while (open.TryPop(out NavigationCellCoordinate cell))
                foreach ((int x, int z) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
                {
                    var next = new NavigationCellCoordinate(cell.X + x, cell.Z + z);
                    if (!grid.Contains(next) || regions[grid.GetIndex(next)] >= 0 || graph.GetSector(next) != sector ||
                        !grid.IsTraversable(next, capabilities) || !grid.CanCross(cell, next, capabilities)) continue;
                    regions[grid.GetIndex(next)] = region;
                    open.Push(next);
                }
        }

        var edges = new List<Edge>[sectors.Count];
        for (int i = 0; i < edges.Length; i++) edges[i] = [];
        for (int index = 0; index < regions.Length; index++)
        {
            int region = regions[index];
            if (region < 0) continue;
            NavigationCellCoordinate cell = grid.GetCoordinate(index);
            foreach ((int x, int z) in Sides)
            {
                var next = new NavigationCellCoordinate(cell.X + x, cell.Z + z);
                if (!grid.Contains(next)) continue;
                int other = regions[grid.GetIndex(next)];
                // Two parts of one sector that touch are divided by a wall.
                if (other < 0 || other == region || sectors[other] == sectors[region] || !grid.CanCross(cell, next, capabilities) ||
                    edges[region].Exists(edge => edge.To == other)) continue;
                edges[region].Add(new(other, cell, next));
                edges[other].Add(new(region, next, cell));
            }
        }
        return new(regions, [.. sectors], [.. edges.Select(list => list.OrderBy(edge => edge.To).ToArray())]);
    }

    internal bool TryFindRoute(NavigationGrid grid, int start, int destination, out HighLevelRoute route)
    {
        var frontier = new PriorityQueue<int, (float Cost, int Region)>();
        var best = new Dictionary<int, float> { [start] = 0 };
        var previous = new Dictionary<int, (int Region, Edge Edge)>();
        var closed = new HashSet<int>();
        frontier.Enqueue(start, (Remaining(start), start));
        while (frontier.TryDequeue(out int current, out _))
        {
            if (!closed.Add(current)) continue;
            if (current == destination)
            {
                route = Reconstruct(grid, start, destination, previous, closed.Count);
                return true;
            }
            float cost = best[current] + 1;
            foreach (Edge edge in _edges[current])
            {
                if (best.TryGetValue(edge.To, out float known) && cost >= known) continue;
                best[edge.To] = cost;
                previous[edge.To] = (current, edge);
                frontier.Enqueue(edge.To, (cost + Remaining(edge.To), edge.To));
            }
        }
        route = null!;
        return false;

        float Remaining(int region) => Math.Abs(_sectors[region].X - _sectors[destination].X) + Math.Abs(_sectors[region].Z - _sectors[destination].Z);
    }

    private HighLevelRoute Reconstruct(NavigationGrid grid, int start, int destination, Dictionary<int, (int Region, Edge Edge)> previous, int expanded)
    {
        var sectors = new List<NavigationSectorCoordinate> { _sectors[destination] };
        var portals = new List<NavigationPortal>();
        for (int current = destination; current != start;)
        {
            (int region, Edge edge) = previous[current];
            portals.Add(new(_sectors[region], _sectors[current], edge.From, edge.Into, (grid.GetCellCenter(edge.From) + grid.GetCellCenter(edge.Into)) * .5f));
            sectors.Add(_sectors[region]);
            current = region;
        }
        sectors.Reverse();
        portals.Reverse();
        return new([.. sectors], [.. portals], expanded);
    }

    private readonly record struct Edge(int To, NavigationCellCoordinate From, NavigationCellCoordinate Into);
}
