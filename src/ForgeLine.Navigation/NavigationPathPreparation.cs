using System.Numerics;

namespace ForgeLine.Navigation;

/// <summary>A search whose end points and place in the route cache are settled. See <see cref="HierarchicalPathfinder.Prepare"/>.</summary>
public readonly struct NavigationPathPreparation
{
    internal NavigationPathPreparation(NavigationVersion version, NavigationFailureReason failure)
    {
        Version = version;
        Failure = failure;
    }

    internal NavigationPathPreparation(
        NavigationWorld world, NavigationSectorGraph graph, in NavigationCapabilities capabilities,
        Vector3 start, Vector3 requestedDestination, Vector3 destination, Vector3? lastSteps,
        NavigationCellCoordinate startCell, NavigationCellCoordinate destinationCell, bool projectedStart,
        Lazy<HierarchicalPathfinder.HighLevelRouteCacheEntry> route, bool routeKnown)
    {
        Version = world.Version;
        World = world;
        Graph = graph;
        Capabilities = capabilities;
        Start = start;
        RequestedDestination = requestedDestination;
        Destination = destination;
        LastSteps = lastSteps;
        StartCell = startCell;
        DestinationCell = destinationCell;
        ProjectedStart = projectedStart;
        Route = route;
        RouteKnown = routeKnown;
    }

    internal NavigationVersion Version { get; }
    internal NavigationFailureReason Failure { get; }
    internal NavigationWorld? World { get; }
    internal NavigationSectorGraph? Graph { get; }
    internal NavigationCapabilities Capabilities { get; }
    internal Vector3 Start { get; }
    internal Vector3 RequestedDestination { get; }
    internal Vector3 Destination { get; }
    /// <summary>Open ground beside a building, behind the middle of the last free cell.</summary>
    internal Vector3? LastSteps { get; }
    internal NavigationCellCoordinate StartCell { get; }
    internal NavigationCellCoordinate DestinationCell { get; }
    internal bool ProjectedStart { get; }
    internal Lazy<HierarchicalPathfinder.HighLevelRouteCacheEntry>? Route { get; }
    internal bool RouteKnown { get; }
}
