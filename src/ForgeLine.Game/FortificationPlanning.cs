using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The segments of a drawn line, from its start on.</summary>
public sealed record FortificationLine(IReadOnlyList<Vector3> Segments, BuildingOrientation Orientation)
{
    /// <param name="definition">The segment to repeat.</param>
    /// <param name="start">Where the player started to draw.</param>
    /// <param name="end">Where the pointer is now.</param>
    /// <param name="orientation">Used while the line is shorter than one segment.</param>
    public static FortificationLine Between(
        BuildingDefinition definition, Vector3 start, Vector3 end, BuildingOrientation orientation)
    {
        ArgumentNullException.ThrowIfNull(definition);
        float length = ConstructionGrid.SegmentLength(definition);
        Vector3 span = end - start;
        bool alongX = MathF.Abs(span.X) >= MathF.Abs(span.Z);
        if (MathF.Max(MathF.Abs(span.X), MathF.Abs(span.Z)) >= length * 0.5f)
            orientation = alongX ? BuildingOrientation.North : BuildingOrientation.East;
        else
            alongX = orientation is BuildingOrientation.North or BuildingOrientation.South;

        Vector3 first = ConstructionGrid.Snap(start, definition, orientation);
        Vector3 last = ConstructionGrid.Snap(alongX ? start with { X = end.X } : start with { Z = end.Z }, definition, orientation);
        Vector3 travel = last - first;
        float distance = alongX ? travel.X : travel.Z;
        int count = Math.Min((int)MathF.Round(MathF.Abs(distance) / length) + 1, Fortification.MaximumLineSegments);
        Vector3 step = (alongX ? Vector3.UnitX : Vector3.UnitZ) * (MathF.Sign(distance) * length);
        var segments = new Vector3[count];
        for (int index = 0; index < count; index++) segments[index] = first + step * index;
        return new(segments, orientation);
    }
}

/// <summary>What a planned line would block for its owner.</summary>
/// <param name="EnclosedUnits">Own ground units that could no longer reach the command core.</param>
/// <param name="EnclosedBuildings">Own buildings with a loading dock that trucks could no longer reach.</param>
/// <param name="CutsRoad">The line crosses an open road of the supply network.</param>
public readonly record struct FortificationRouteImpact(int EnclosedUnits, int EnclosedBuildings, bool CutsRoad)
{
    public bool HasWarning => EnclosedUnits > 0 || EnclosedBuildings > 0 || CutsRoad;
}

/// <summary>
/// Compares which ground is connected before and after a planned line. It uses the same cells as the route search.
/// Only own units and buildings are reported, so the result tells nothing about the enemy.
/// </summary>
public sealed class FortificationRouteCheck
{
    /// <summary>Half the width of the widest truck and a little room.</summary>
    private const float RoadHalfWidthMeters = 2.5f;

    private static readonly NavigationCapabilities Truck = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
    private static readonly NavigationCapabilities Foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
    private readonly Stack<int> _open = new();
    private readonly HashSet<int> _planned = [];
    private readonly List<AxisAlignedBounds> _walls = [];
    private NavigationBarriers? _plannedWalls;
    private bool _onlyVehicles;

    public FortificationRouteImpact Evaluate(
        EntityRegistry entities,
        PlayerId player,
        EntityId commandCore,
        NavigationGrid grid,
        LogisticsNetwork roads,
        IReadOnlyList<BuildingPlacementPreview> line,
        BuildingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(roads);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(definition);
        // Own troops walk through trenches and wire and know the lanes between their mines.
        if (definition.Fortification == FortificationKind.None || Fortification.IsPassable(definition.Fortification) && definition.Fortification != FortificationKind.Wire) return default;
        bool wire = definition.Fortification == FortificationKind.Wire;
        _onlyVehicles = definition.Fortification == FortificationKind.TankTrap;

        _planned.Clear();
        _walls.Clear();
        bool cutsRoad = false;
        foreach (BuildingPlacementPreview segment in line)
        {
            if (!segment.IsValid) continue;
            if (Fortification.IsOnBorder(definition.Fortification)) _walls.Add(segment.Bounds);
            else AddCells(grid, segment.Bounds);
            cutsRoad |= CrossesRoad(roads, segment.Bounds);
        }
        // Wire encloses nobody, but trucks crawl through it.
        if (wire) return new(0, 0, cutsRoad);
        var misplaced = new List<AxisAlignedBounds>();
        _plannedWalls = NavigationBarriers.Create(grid.Origin, grid.Width, grid.Height, grid.Settings.CellSizeMeters, _walls, misplaced);
        foreach (AxisAlignedBounds wall in misplaced) AddCells(grid, wall);
        if (_planned.Count == 0 && _plannedWalls is null || !entities.TryGetComponent(commandCore, out WorldTransform core)) return default;

        bool[] trucksBefore = Reach(grid, core.Position, Truck, planned: false), trucksAfter = Reach(grid, core.Position, Truck, planned: true);
        bool[] footBefore = Reach(grid, core.Position, Foot, planned: false), footAfter = Reach(grid, core.Position, Foot, planned: true);
        int units = 0, buildings = 0;
        foreach (EntityId entity in entities.Query<ControllableEntity, WorldTransform>())
        {
            if (entity == commandCore || entities.GetComponent<ControllableEntity>(entity).Owner != player) continue;
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position;
            if (entities.TryGetComponent(entity, out NavigationAgent agent) && entities.HasComponent<GroundMovement>(entity))
            {
                bool foot = agent.Capabilities.MovementClass == NavigationMovementClass.Infantry;
                if (IsCutOff(grid, position, foot ? footBefore : trucksBefore, foot ? footAfter : trucksAfter)) units++;
            }
            else if (entities.HasComponent<BuildingLoadingDock>(entity) && IsCutOff(grid, position, trucksBefore, trucksAfter))
            {
                buildings++;
            }
        }
        return new(units, buildings, cutsRoad);
    }

    private void AddCells(NavigationGrid grid, in AxisAlignedBounds bounds)
    {
        float clearance = grid.Settings.StaticObstacleClearanceMeters;
        var margin = new Vector3(clearance, 0, clearance);
        Vector3 low = Vector3.Max(bounds.Minimum - margin, new(grid.Origin.X, float.MinValue, grid.Origin.Y));
        if (!grid.TryWorldToCell(low, out NavigationCellCoordinate first)) return;
        for (int z = first.Z; z < grid.Height && grid.Origin.Y + z * grid.Settings.CellSizeMeters <= bounds.Maximum.Z + clearance; z++)
            for (int x = first.X; x < grid.Width && grid.Origin.X + x * grid.Settings.CellSizeMeters <= bounds.Maximum.X + clearance; x++)
                _planned.Add(z * grid.Width + x);
    }

    internal static bool CrossesRoad(LogisticsNetwork roads, in AxisAlignedBounds bounds)
    {
        var margin = new Vector3(RoadHalfWidthMeters, 0, RoadHalfWidthMeters);
        var lane = new AxisAlignedBounds(bounds.Minimum - margin, bounds.Maximum + margin);
        foreach (LogisticsEdge edge in roads.GetEdges())
            if (edge.Enabled && edge.Mode == LogisticsTransportMode.GroundRoad &&
                roads.TryGetNode(edge.Source, out LogisticsNode source) && roads.TryGetNode(edge.Destination, out LogisticsNode destination) &&
                TacticalAreaSet.Intersects(lane, source.WorldPosition, destination.WorldPosition)) return true;
        return false;
    }

    // Buildings stand on blocked cells, so the search starts from and looks at the free ground around them.
    private bool[] Reach(NavigationGrid grid, Vector3 core, in NavigationCapabilities capabilities, bool planned)
    {
        var reached = new bool[grid.CellCount];
        _open.Clear();
        foreach (int index in FreeCellsAround(grid, core, capabilities))
        {
            reached[index] = true;
            _open.Push(index);
        }
        while (_open.TryPop(out int index))
        {
            int x = index % grid.Width, z = index / grid.Width;
            var from = new NavigationCellCoordinate(x, z);
            Visit(grid, from, new(x - 1, z), capabilities, planned, reached);
            Visit(grid, from, new(x + 1, z), capabilities, planned, reached);
            Visit(grid, from, new(x, z - 1), capabilities, planned, reached);
            Visit(grid, from, new(x, z + 1), capabilities, planned, reached);
        }
        return reached;
    }

    private void Visit(NavigationGrid grid, NavigationCellCoordinate from, NavigationCellCoordinate to,
        in NavigationCapabilities capabilities, bool planned, bool[] reached)
    {
        if (!grid.Contains(to)) return;
        int index = grid.GetIndex(to);
        if (reached[index] || !grid.IsTraversable(to, capabilities) || !grid.CanCross(from, to, capabilities) ||
            planned && !(_onlyVehicles && capabilities.MovementClass == NavigationMovementClass.Infantry) && (_planned.Contains(index) || _plannedWalls?.Blocks(from, to) == true)) return;
        reached[index] = true;
        _open.Push(index);
    }

    private bool IsCutOff(NavigationGrid grid, Vector3 position, bool[] before, bool[] after)
    {
        bool reachable = false;
        foreach (int index in FreeCellsAround(grid, position, null))
        {
            if (after[index]) return false;
            reachable |= before[index];
        }
        return reachable;
    }

    /// <summary>The cell itself, or the closest ring of cells that are free now and stay free.</summary>
    private List<int> FreeCellsAround(NavigationGrid grid, Vector3 position, NavigationCapabilities? capabilities)
    {
        const int maximumRing = 3;
        var cells = new List<int>();
        if (!grid.TryWorldToCell(position, out NavigationCellCoordinate center)) return cells;
        for (int ring = 0; ring <= maximumRing && cells.Count == 0; ring++)
            for (int z = Math.Max(0, center.Z - ring); z <= Math.Min(grid.Height - 1, center.Z + ring); z++)
                for (int x = Math.Max(0, center.X - ring); x <= Math.Min(grid.Width - 1, center.X + ring); x++)
                    if (Math.Max(Math.Abs(x - center.X), Math.Abs(z - center.Z)) == ring &&
                        !_planned.Contains(z * grid.Width + x) && grid.IsTraversable(new(x, z), capabilities ?? Foot)) cells.Add(z * grid.Width + x);
        return cells;
    }
}
