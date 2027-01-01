using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public readonly record struct PrototypeRoadAccessMetrics(
    int ConnectedBuildings,
    long AddedConnections,
    long RemovedConnections);

public sealed class RoadAccessSystem : ISimulationSystem
{
    /// <summary>Buildings of one side that are at most this far apart by truck also supply each other without a road.</summary>
    public const double DirectDistanceMeters = 500.0;

    /// <summary>A building further from a road than this gets no deliveries.</summary>
    public const double DefaultAccessDistanceMeters = 700.0;

    private readonly LogisticsNetwork _network;
    private readonly IReadOnlyDictionary<string, LogisticsNodeId> _roadNodes;
    private readonly Dictionary<EntityId, LogisticsEdgeId> _buildingEdges = new();
    private readonly NavigationWorld? _streets;
    private readonly PriorityQueue<int, (float, int)> _open = new();
    private readonly Dictionary<int, float> _driven = new();
    private readonly List<EntityId> _stale = new();
    private readonly double _maximumAccessDistanceMeters;
    private long _addedConnections;
    private long _removedConnections;

    public RoadAccessSystem(
        LogisticsNetwork network,
        IReadOnlyDictionary<string, LogisticsNodeId> roadNodes,
        double maximumAccessDistanceMeters = DefaultAccessDistanceMeters,
        NavigationWorld? streets = null)
    {
        _network = network ??
            throw new ArgumentNullException(nameof(network));
        _roadNodes = roadNodes ??
            throw new ArgumentNullException(nameof(roadNodes));

        if (!double.IsFinite(maximumAccessDistanceMeters) ||
            maximumAccessDistanceMeters <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumAccessDistanceMeters));
        }

        _maximumAccessDistanceMeters =
            maximumAccessDistanceMeters;
        _streets = streets;
    }

    public SimulationPhase Phase =>
        SimulationPhase.EntityLifecycle;

    public PrototypeRoadAccessMetrics Metrics { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        ConnectEligibleBuildings(context);
        RemoveStaleConnections(context);

        Metrics =
            new PrototypeRoadAccessMetrics(
                _buildingEdges.Count,
                _addedConnections,
                _removedConnections);
    }

    private void ConnectEligibleBuildings(
        SimulationContext context)
    {
        foreach (EntityId entity in
                 context.Entities.Query<CompletedBuilding>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            if (_buildingEdges.ContainsKey(entity) ||
                !_network.TryGetNodeForEntity(
                    entity,
                    out LogisticsNodeId buildingNode) ||
                !_network.TryGetNode(
                    buildingNode,
                    out LogisticsNode node))
            {
                continue;
            }
            if (_streets is not null) DriveFrom(_streets.Grid, node.WorldPosition);
            if (!TryFindNearestRoadNode(
                    node.WorldPosition,
                    out LogisticsNodeId roadNode,
                    out double distance))
            {
                continue;
            }

            LogisticsEdgeId edge =
                _network.AddEdge(
                    buildingNode,
                    roadNode,
                    LogisticsTransportMode.GroundRoad,
                    distanceMeters: Math.Max(1.0, distance),
                    baseCost: Math.Max(0.1, distance / 250.0),
                    capacityPerSecond: 120.0,
                    bidirectional: true,
                    enabled: true);

            _buildingEdges.Add(
                entity,
                edge);
            _addedConnections++;
            if (_streets is not null) ConnectNeighbors(context.Entities, entity, buildingNode);
        }
    }

    /// <summary>
    /// Between walls and embankments the air distance says little about the way of a truck. In a real place the nearest
    /// road is therefore the one a truck reaches first, and buildings close to each other are connected directly.
    /// </summary>
    private void DriveFrom(NavigationGrid grid, Vector3 position)
    {
        _open.Clear();
        _driven.Clear();
        NavigationCapabilities truck = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        foreach (int index in FreeCellsAround(grid, position, truck))
        {
            _driven[index] = 0;
            _open.Enqueue(index, (0, index));
        }
        while (_open.TryDequeue(out int index, out var reached))
        {
            if (reached.Item1 > _driven[index]) continue;
            var from = new NavigationCellCoordinate(index % grid.Width, index / grid.Width);
            for (int z = -1; z <= 1; z++)
                for (int x = -1; x <= 1; x++)
                {
                    var to = new NavigationCellCoordinate(from.X + x, from.Z + z);
                    float meters = reached.Item1 + grid.Settings.CellSizeMeters * (x != 0 && z != 0 ? 1.41421356f : 1);
                    if ((x | z) == 0 || meters > _maximumAccessDistanceMeters || !grid.IsTraversable(to, truck) || !grid.CanCross(from, to, truck) ||
                        x != 0 && z != 0 && !(grid.IsTraversable(new(from.X + x, from.Z), truck) && grid.IsTraversable(new(from.X, from.Z + z), truck))) continue;
                    int next = grid.GetIndex(to);
                    if (_driven.TryGetValue(next, out float known) && known <= meters) continue;
                    _driven[next] = meters;
                    _open.Enqueue(next, (meters, next));
                }
        }
    }

    private bool TryGetDrivenDistance(NavigationGrid grid, Vector3 position, out double distance)
    {
        distance = double.PositiveInfinity;
        foreach (int index in FreeCellsAround(grid, position, NavigationCapabilities.For(NavigationMovementClass.Wheeled)))
            if (_driven.TryGetValue(index, out float meters)) distance = Math.Min(distance, meters);
        return double.IsFinite(distance);
    }

    // Buildings stand on blocked cells. Trucks stop in the free ones around them.
    private static List<int> FreeCellsAround(NavigationGrid grid, Vector3 position, NavigationCapabilities truck)
    {
        const int maximumRing = 4;
        var cells = new List<int>();
        if (!grid.TryWorldToCell(position, out NavigationCellCoordinate center)) return cells;
        for (int ring = 0; ring <= maximumRing && cells.Count == 0; ring++)
            for (int z = center.Z - ring; z <= center.Z + ring; z++)
                for (int x = center.X - ring; x <= center.X + ring; x++)
                    if (Math.Max(Math.Abs(x - center.X), Math.Abs(z - center.Z)) == ring && grid.IsTraversable(new(x, z), truck))
                        cells.Add(grid.GetIndex(new(x, z)));
        return cells;
    }

    private void ConnectNeighbors(EntityRegistry entities, EntityId building, LogisticsNodeId node)
    {
        PlayerId owner = entities.GetComponent<CompletedBuilding>(building).Owner;
        foreach (EntityId other in _buildingEdges.Keys.Order())
        {
            if (other == building || !entities.TryGetComponent(other, out CompletedBuilding neighbor) || neighbor.Owner != owner ||
                !_network.TryGetNodeForEntity(other, out LogisticsNodeId otherNode) || !_network.TryGetNode(otherNode, out LogisticsNode place) ||
                !TryGetDrivenDistance(_streets!.Grid, place.WorldPosition, out double distance) || distance > DirectDistanceMeters) continue;
            _network.AddEdge(node, otherNode, LogisticsTransportMode.GroundRoad, distanceMeters: Math.Max(1.0, distance),
                baseCost: Math.Max(0.1, distance / 250.0), capacityPerSecond: 120.0, bidirectional: true, enabled: true);
        }
    }

    private bool TryFindNearestRoadNode(
        Vector3 position,
        out LogisticsNodeId selected,
        out double distance)
    {
        selected = LogisticsNodeId.None;
        distance = double.PositiveInfinity;

        foreach (LogisticsNodeId candidateId in
                 _roadNodes.Values.OrderBy(
                     static nodeId => nodeId))
        {
            if (!_network.TryGetNode(
                    candidateId,
                    out LogisticsNode candidate) ||
                !candidate.Enabled)
            {
                continue;
            }

            double candidateDistance =
                HorizontalDistance(
                    position,
                    candidate.WorldPosition);

            if (candidateDistance >
                _maximumAccessDistanceMeters)
            {
                continue;
            }
            // A road that no truck reaches is the last choice.
            if (_streets is not null)
                candidateDistance = TryGetDrivenDistance(_streets.Grid, candidate.WorldPosition, out double driven)
                    ? driven : candidateDistance + _maximumAccessDistanceMeters;

            if (!selected.IsSpecified ||
                candidateDistance < distance ||
                (candidateDistance == distance &&
                 candidateId < selected))
            {
                selected = candidateId;
                distance = candidateDistance;
            }
        }

        return selected.IsSpecified;
    }

    private void RemoveStaleConnections(
        SimulationContext context)
    {
        _stale.Clear();

        foreach (var pair in _buildingEdges)
        {
            if (!context.Entities.IsAlive(pair.Key) ||
                !_network.TryGetEdge(
                    pair.Value,
                    out _))
            {
                _stale.Add(pair.Key);
            }
        }

        for (int index = 0;
             index < _stale.Count;
             index++)
        {
            EntityId entity = _stale[index];

            if (_buildingEdges.TryGetValue(
                    entity,
                    out LogisticsEdgeId edge))
            {
                _network.RemoveEdge(edge);
            }

            _buildingEdges.Remove(entity);
            _removedConnections++;
        }
    }

    private static double HorizontalDistance(
        Vector3 left,
        Vector3 right)
    {
        double x =
            left.X - right.X;
        double z =
            left.Z - right.Z;
        return Math.Sqrt(
            x * x +
            z * z);
    }
}
