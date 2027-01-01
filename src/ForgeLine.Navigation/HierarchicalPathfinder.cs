using System.Collections.Concurrent;
using System.Numerics;

namespace ForgeLine.Navigation;

public sealed class HierarchicalPathfinder
{
    private readonly ConcurrentDictionary<
        HighLevelRouteCacheKey,
        Lazy<HighLevelRouteCacheEntry>> _highLevelCache = new();
    private NavigationWorld _world;
    private readonly int _maximumFallbackExpandedNodes;

    /// <summary>The smallest limit of the general search. It is a quarter of a map of 4 km in cells of 16 m, and finer maps get the same share.</summary>
    private const int LeastFallbackNodes = 16_384;

    public HierarchicalPathfinder(NavigationWorld world, int? maximumFallbackExpandedNodes = null)
    {
        _world = world ??
            throw new ArgumentNullException(nameof(world));
        _maximumFallbackExpandedNodes = maximumFallbackExpandedNodes ?? Math.Max(LeastFallbackNodes, world.Grid.CellCount / 4);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_maximumFallbackExpandedNodes, nameof(maximumFallbackExpandedNodes));
    }

    public NavigationWorld World => Volatile.Read(ref _world);

    public int HighLevelCacheEntryCount => _highLevelCache.Count;

    public void UpdateWorld(NavigationWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Volatile.Write(ref _world, world);
        _highLevelCache.Clear();
    }

    public NavigationSearchResult FindPath(
        Vector3 start,
        Vector3 destination,
        in NavigationCapabilities capabilities,
        bool projectBlockedEndpoints = false) =>
        FindPath(Prepare(start, destination, capabilities, projectBlockedEndpoints));

    /// <summary>
    /// Does the part of a search that depends on the searches before it. A match prepares its searches one after the
    /// other and only then hands them to workers, so that the result is the same with any number of workers.
    /// </summary>
    public NavigationPathPreparation Prepare(
        Vector3 start,
        Vector3 destination,
        in NavigationCapabilities capabilities,
        bool projectBlockedEndpoints = false)
    {
        NavigationWorld world = World;
        NavigationGrid grid = world.Grid;
        Vector3 requestedDestination = destination;
        bool projectedStart = false, openEnd = false;
        Vector3? lastSteps = null;

        if (!grid.TryWorldToCell(
                start,
                out NavigationCellCoordinate startCell))
        {
            return new(world.Version, NavigationFailureReason.StartOutsideWorld);
        }

        if (!grid.TryWorldToCell(
                destination,
                out NavigationCellCoordinate destinationCell))
        {
            return new(world.Version, NavigationFailureReason.DestinationOutsideWorld);
        }

        if (!grid.IsTraversable(startCell, capabilities))
        {
            if (!projectBlockedEndpoints ||
                !TryProjectEndpoint(grid, start, capabilities, out startCell, out _))
            {
                return new(world.Version, NavigationFailureReason.StartBlocked);
            }

            projectedStart = true;
        }

        if (!grid.IsTraversable(destinationCell, capabilities))
        {
            if (!projectBlockedEndpoints ||
                !TryProjectEndpoint(grid, destination, capabilities, out destinationCell, out openEnd))
            {
                return new(world.Version, NavigationFailureReason.DestinationBlocked);
            }

            destination = grid.GetCellCenter(destinationCell);
            if (openEnd) lastSteps = requestedDestination;
        }

        NavigationSectorGraph graph =
            world.GetSectorGraph(capabilities);
        NavigationSectorCoordinate startSector =
            graph.GetSector(startCell);
        NavigationSectorCoordinate destinationSector =
            graph.GetSector(destinationCell);

        var cacheKey = new HighLevelRouteCacheKey(
            world.Version,
            capabilities,
            startSector,
            destinationSector,
            world.SectorSettings.SplitSectors ? world.GetRegionGraph(capabilities).RegionOf(grid, startCell) : -1,
            world.SectorSettings.SplitSectors ? world.GetRegionGraph(capabilities).RegionOf(grid, destinationCell) : -1);

        bool cacheHit = true;
        if (!_highLevelCache.TryGetValue(cacheKey, out var cached))
        {
            cached = GetOrCreateHighLevelRoute(world, graph, cacheKey, out cacheHit);
        }

        return new(world, graph, capabilities, start, requestedDestination, destination, lastSteps,
            startCell, destinationCell, projectedStart, cached, cacheHit);
    }

    /// <summary>Finishes a prepared search. Any thread may call this.</summary>
    public NavigationSearchResult FindPath(in NavigationPathPreparation prepared)
    {
        if (prepared.Route is not { } cached) return Failure(prepared.Version, prepared.Failure);
        NavigationWorld world = prepared.World!;
        NavigationGrid grid = world.Grid;
        NavigationSectorGraph graph = prepared.Graph!;
        NavigationCapabilities capabilities = prepared.Capabilities;
        NavigationCellCoordinate startCell = prepared.StartCell, destinationCell = prepared.DestinationCell;

        HighLevelRouteCacheEntry highLevel = cached.Value;

        if (!highLevel.Found ||
            highLevel.Route is null)
        {
            return Failure(
                world.Version,
                NavigationFailureReason.NoHighLevelRoute);
        }

        LocalPathSearchResult local;

        bool refined = LocalPathSearch.TryFindPath(
            grid,
            graph,
            highLevel.Route,
            startCell,
            destinationCell,
            capabilities,
            corridorExpansion: 0,
            out local);
        int localExpanded = local.ExpandedNodeCount;

        if (!refined)
        {
            refined = LocalPathSearch.TryFindPath(
                grid,
                graph,
                highLevel.Route,
                startCell,
                destinationCell,
                capabilities,
                corridorExpansion: 1,
                out local);
            localExpanded += local.ExpandedNodeCount;
        }

        if (!refined)
        {
            // Only failed corridors enter the bounded general search. Use the
            // same topology, diagonal clearance and deterministic frontier.
            refined = LocalPathSearch.TryFindPath(
                grid, graph, highLevel.Route, startCell, destinationCell,
                capabilities, corridorExpansion: 0, out local,
                maximumExpandedNodes: _maximumFallbackExpandedNodes,
                restrictToCorridor: false);
            localExpanded += local.ExpandedNodeCount;
        }

        if (!refined)
        {
            return Failure(world.Version, local.BudgetExhausted
                ? NavigationFailureReason.SearchBudgetExhausted
                : NavigationFailureReason.NoLocalRoute);
        }

        Vector3[] waypoints =
            CreateWaypoints(
                grid,
                local.Cells,
                prepared.Destination);
        if (prepared.ProjectedStart && waypoints[0] != grid.GetCellCenter(startCell))
        {
            waypoints = [grid.GetCellCenter(startCell), .. waypoints];
        }
        if (prepared.LastSteps is { } end)
            waypoints = local.Cells.Length <= 1 && grid.IsOpenLine(prepared.Start, end, capabilities.MovementClass != NavigationMovementClass.Infantry) ? [end] : [.. waypoints, end];
        float length =
            CalculateRouteLength(prepared.Start, waypoints);

        var diagnostics = new NavigationPathDiagnostics(
            highLevel.Route.ExpandedNodeCount,
            localExpanded,
            local.Cells.Length,
            length,
            prepared.RouteKnown);

        var path = new NavigationPath(
            world.Version,
            capabilities.MovementClass,
            prepared.RequestedDestination,
            highLevel.Route.Sectors.ToArray(),
            highLevel.Route.Portals.ToArray(),
            local.Cells,
            waypoints,
            diagnostics);

        return new NavigationSearchResult(
            world.Version,
            NavigationFailureReason.None,
            path);
    }

    private Lazy<HighLevelRouteCacheEntry> GetOrCreateHighLevelRoute(
        NavigationWorld world,
        NavigationSectorGraph graph,
        HighLevelRouteCacheKey key,
        out bool cacheHit)
    {
        // Keep closure creation on the miss path. Concurrent misses still
        // publish one lazy entry and evaluate its graph search only once.
        var candidate = new Lazy<HighLevelRouteCacheEntry>(
            () => CreateHighLevelRouteEntry(world, graph, key),
            LazyThreadSafetyMode.ExecutionAndPublication);
        Lazy<HighLevelRouteCacheEntry> cached =
            _highLevelCache.GetOrAdd(key, candidate);
        cacheHit = !ReferenceEquals(candidate, cached);
        return cached;
    }

    private static bool TryProjectEndpoint(
        NavigationGrid grid,
        Vector3 position,
        in NavigationCapabilities capabilities,
        out NavigationCellCoordinate projected,
        out bool open)
    {
        projected = default;
        // A house blocks whole cells. Soldiers still find room between its wall and the middle of the next free cell.
        bool onFoot = open = capabilities.MovementClass == NavigationMovementClass.Infantry && grid.IsOpenGround(position, capabilities);
        if (!grid.TryWorldToCell(position, out NavigationCellCoordinate origin))
        {
            return false;
        }

        float bestDistance = float.PositiveInfinity;
        if (onFoot)
        {
            for (int z = origin.Z - 2; z <= origin.Z + 2; z++)
                for (int x = origin.X - 2; x <= origin.X + 2; x++)
                {
                    var candidate = new NavigationCellCoordinate(x, z);
                    if (!grid.IsTraversable(candidate, capabilities)) continue;
                    Vector3 center = grid.GetCellCenter(candidate), delta = center - position;
                    float distance = delta.X * delta.X + delta.Z * delta.Z;
                    if (distance >= bestDistance || !grid.IsOpenLine(position, center)) continue;
                    bestDistance = distance;
                    projected = candidate;
                }
            if (float.IsFinite(bestDistance)) return true;
            open = false;
        }

        for (int z = origin.Z - 2; z <= origin.Z + 2; z++)
        {
            for (int x = origin.X - 2; x <= origin.X + 2; x++)
            {
                var candidate = new NavigationCellCoordinate(x, z);
                if (!grid.IsTraversable(candidate, capabilities))
                {
                    continue;
                }

                Vector3 delta = grid.GetCellCenter(candidate) - position;
                float distance = delta.X * delta.X + delta.Z * delta.Z;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    projected = candidate;
                }
            }
        }

        return float.IsFinite(bestDistance);
    }

    private static Vector3[] CreateWaypoints(
        NavigationGrid grid,
        NavigationCellCoordinate[] cells,
        Vector3 destination)
    {
        if (cells.Length <= 1)
        {
            return [destination];
        }

        var waypoints = new Vector3[cells.Length - 1];

        for (int index = 1; index < cells.Length; index++)
        {
            waypoints[index - 1] =
                index == cells.Length - 1
                    ? destination
                    : grid.GetCellCenter(cells[index]);
        }

        return waypoints;
    }

    private static float CalculateRouteLength(
        Vector3 start,
        ReadOnlySpan<Vector3> waypoints)
    {
        Vector3 previous = start;
        float total = 0.0f;

        for (int index = 0; index < waypoints.Length; index++)
        {
            Vector3 current = waypoints[index];
            Vector2 delta = new(
                current.X - previous.X,
                current.Z - previous.Z);
            total += delta.Length();
            previous = current;
        }

        return total;
    }

    private static HighLevelRouteCacheEntry CreateHighLevelRouteEntry(
        NavigationWorld world,
        NavigationSectorGraph graph,
        HighLevelRouteCacheKey key)
    {
        bool found = key.StartRegion >= 0
            ? world.GetRegionGraph(key.Capabilities).TryFindRoute(world.Grid, key.StartRegion, key.DestinationRegion, out HighLevelRoute route)
            : HighLevelRouteSearch.TryFindRoute(
                graph,
                key.Start,
                key.Destination,
                out route);

        return new HighLevelRouteCacheEntry(
            found,
            found ? route : null);
    }

    private static NavigationSearchResult Failure(
        NavigationVersion version,
        NavigationFailureReason reason)
    {
        return new NavigationSearchResult(
            version,
            reason,
            Path: null);
    }

    private readonly record struct HighLevelRouteCacheKey(
        NavigationVersion Version,
        NavigationCapabilities Capabilities,
        NavigationSectorCoordinate Start,
        NavigationSectorCoordinate Destination,
        int StartRegion,
        int DestinationRegion);

    internal readonly record struct HighLevelRouteCacheEntry(
        bool Found,
        HighLevelRoute? Route);
}
