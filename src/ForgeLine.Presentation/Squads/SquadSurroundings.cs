using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation.Squads;

/// <summary>A straight piece of cover that soldiers line up along.</summary>
/// <param name="Middle">Middle of the line, on the ground plan (x, z).</param>
/// <param name="Along">Direction of the line.</param>
internal readonly record struct CoverLine(Vector2 Middle, Vector2 Along, float HalfLength);

/// <summary>
/// What soldiers look at to find their places: roads, walls, buildings and trenches. Everything comes from the map and from
/// the copied tick, and is only read.
/// </summary>
internal sealed class SquadSurroundings
{
    internal const float BodyRadius = .45f;
    private const float CellMeters = 16, RoadHalfWidth = 5, WallReach = 3.6f, BridgeStep = .3f, Touch = 1e-3f;
    // The simulation leaves this share of a tall house standing.
    private const float CoreShare = .4f;
    private readonly ITerrainQuery? _terrain;
    // Walls and rocks of the map first, then its houses.
    private readonly List<GroundBox> _solid = [];
    private readonly List<(int Object, GroundBox Walls, bool KeepsCore)> _houses = [];
    private readonly int _firstHouse;
    private readonly List<(Vector2 From, Vector2 To, float HalfWidth)> _roads = [];
    private readonly Dictionary<(int, int), List<int>> _solidCells = [], _roadCells = [], _buildingCells = [], _trenchCells = [];
    private readonly Stack<List<int>> _spare = [];
    private readonly List<GroundBox> _buildings = [], _trenches = [];
    private int[] _collapsed = [];

    internal SquadSurroundings(ITerrainQuery? terrain, IEnumerable<GroundBox> solid, IEnumerable<(Vector2 From, Vector2 To, float HalfWidth)> roads,
        IEnumerable<(int Object, GroundBox Walls, bool KeepsCore)>? houses = null)
    {
        _terrain = terrain;
        foreach (GroundBox box in solid) Add(_solidCells, _solid, box);
        _firstHouse = _solid.Count;
        foreach (var house in houses ?? []) { _houses.Add(house); Add(_solidCells, _solid, house.Walls); }
        foreach ((Vector2 from, Vector2 to, float width) in roads)
        {
            Register(_roadCells, Vector2.Min(from, to) - new Vector2(width), Vector2.Max(from, to) + new Vector2(width), _roads.Count);
            _roads.Add((from, to, width));
        }
    }

    internal static SquadSurroundings Of(MatchRuntime match)
    {
        BattlefieldDefinition map = match.Battlefield;
        Dictionary<string, Vector3> nodes = map.RoadNodes.ToDictionary(static node => node.Key, static node => node.Position);
        // The simulation covers a turned house with boxes that stick out. Soldiers go right up to its walls.
        return new(match.Terrain,
            map.StaticNavigationObstacles.Take(map.StaticNavigationObstacles.Count - map.Settlement.Obstacles.Count).Select(static solid => GroundBox.Of(solid)),
            map.RoadEdges.Select(edge => (Flat(nodes[edge.SourceNodeKey]), Flat(nodes[edge.DestinationNodeKey]), RoadHalfWidth))
                .Concat(map.Settlement.Streets.Select(static street => (street.Start, street.End, street.WidthMeters * .5f))),
            match.Services.SettlementBuildings.Buildings.Select(house => (house.ObjectIndex, GroundBox.Of(map.Settlement.Objects[house.ObjectIndex]), house.RetainsCore)));
    }

    /// <summary>Takes over what stands on the map in this tick.</summary>
    /// <param name="collapsed">Houses of the map that are only rubble now.</param>
    internal void Update(EntityRegistry entities, int[] collapsed)
    {
        if (!ReferenceEquals(_collapsed, collapsed))
        {
            _collapsed = collapsed;
            for (int i = 0; i < _houses.Count; i++)
                _solid[_firstHouse + i] = _houses[i].Walls with { Half = _houses[i].Walls.Half * (!collapsed.Contains(_houses[i].Object) ? 1 : _houses[i].KeepsCore ? CoreShare : 0) };
        }
        Clear(_buildingCells); Clear(_trenchCells); _buildings.Clear(); _trenches.Clear();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            GroundBox box = GroundBox.Of(entities.GetComponent<WorldTransform>(entity));
            if (Fortification.IsTrench(entities, entity)) Add(_trenchCells, _trenches, box, CoverMap.BuiltReachMeters);
            else Add(_buildingCells, _buildings, box);
        }
    }

    private void Clear(Dictionary<(int, int), List<int>> cells)
    {
        foreach (List<int> cell in cells.Values) { cell.Clear(); _spare.Push(cell); }
        cells.Clear();
    }

    private void Add(Dictionary<(int, int), List<int>> cells, List<GroundBox> boxes, in GroundBox box, float margin = BodyRadius)
    {
        // Soldiers also ask right next to a wall.
        Vector2 extent = box.Extent + new Vector2(margin);
        Register(cells, box.Middle - extent, box.Middle + extent, boxes.Count);
        boxes.Add(box);
    }

    internal bool TryFindRoad(Vector2 position, out Vector2 along)
    {
        along = default;
        if (!_roadCells.TryGetValue(Cell(position), out List<int>? cell)) return false;
        float nearest = float.MaxValue;
        foreach (int index in cell)
        {
            (Vector2 from, Vector2 to, float width) = _roads[index];
            Vector2 way = to - from; float length = way.LengthSquared();
            if (length < 1e-4f) continue;
            float distance = Vector2.Distance(position, from + way * Math.Clamp(Vector2.Dot(position - from, way) / length, 0, 1));
            if (distance > width || distance >= nearest) continue;
            nearest = distance; along = way / MathF.Sqrt(length);
        }
        return nearest < float.MaxValue;
    }

    /// <summary>The trench around a squad, or the nearest wall next to it.</summary>
    internal bool TryFindCover(Vector2 position, out CoverLine line)
    {
        if (_trenchCells.TryGetValue(Cell(position), out List<int>? near))
            foreach (int index in near)
            {
                GroundBox trench = _trenches[index];
                Vector2 local = trench.ToLocal(position);
                if (Vector2.Distance(local, Vector2.Clamp(local, -trench.Half, trench.Half)) > CoverMap.BuiltReachMeters) continue;
                line = trench.Half.X >= trench.Half.Y ? new(trench.Middle, trench.Across, trench.Half.X) : new(trench.Middle, trench.Ahead, trench.Half.Y);
                return true;
            }
        line = default;
        float nearest = WallReach;
        FindWall(_solidCells, _solid, position, ref nearest, ref line);
        FindWall(_buildingCells, _buildings, position, ref nearest, ref line);
        return nearest < WallReach;
    }

    private static void FindWall(Dictionary<(int, int), List<int>> cells, List<GroundBox> solid, Vector2 position, ref float nearest, ref CoverLine line)
    {
        (int x, int z) = Cell(position);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!cells.TryGetValue((x + dx, z + dz), out List<int>? cell)) continue;
                foreach (int index in cell)
                {
                    GroundBox box = solid[index];
                    if (box.IsEmpty) continue;
                    Vector2 local = box.ToLocal(position), face = Vector2.Clamp(local, -box.Half, box.Half), away = local - face;
                    float distance = away.Length();
                    if (distance >= nearest || distance < 1e-3f) continue;
                    // A corner belongs to the side that the squad is farther away from.
                    const float gap = BodyRadius + .15f;
                    nearest = distance;
                    line = MathF.Abs(away.Y) >= MathF.Abs(away.X)
                        ? new(box.ToWorld(new(0, face.Y + MathF.Sign(away.Y) * gap)), box.Across, box.Half.X)
                        : new(box.ToWorld(new(face.X + MathF.Sign(away.X) * gap, 0)), box.Ahead, box.Half.Y);
                }
            }
    }

    /// <summary>Moves a soldier out of walls and buildings on the shortest way.</summary>
    internal Vector2 KeepOutside(Vector2 position)
    {
        // Leaving one wall can lead into its neighbour.
        for (int turn = 0; turn < 3; turn++)
        {
            Vector2 before = position;
            position = KeepOutside(_solidCells, _solid, KeepOutside(_buildingCells, _buildings, position));
            if (position == before) break;
        }
        return position;
    }

    private static Vector2 KeepOutside(Dictionary<(int, int), List<int>> cells, List<GroundBox> solid, Vector2 position)
    {
        if (!cells.TryGetValue(Cell(position), out List<int>? cell)) return position;
        foreach (int index in cell)
        {
            GroundBox box = solid[index];
            if (box.IsEmpty) continue;
            Vector2 local = box.ToLocal(position), room = box.Half + new Vector2(BodyRadius) - Vector2.Abs(local);
            if (MathF.Min(room.X, room.Y) <= Touch) continue;
            position = box.ToWorld(room.X < room.Y ? local with { X = local.X + (local.X < 0 ? -room.X : room.X) } : local with { Y = local.Y + (local.Y < 0 ? -room.Y : room.Y) });
        }
        return position;
    }

    internal bool IsInside(Vector2 position) => KeepOutside(position) != position;

    /// <summary>How much higher the ground of a soldier is than his squad. A bridge is level, whatever the ground below it does.</summary>
    internal float RiseAt(Vector2 position, Vector3 squad) =>
        _terrain is not null && _terrain.TrySampleHeight(squad.X, squad.Z, out float ground) && MathF.Abs(ground - squad.Y) <= BridgeStep &&
        _terrain.TrySampleHeight(position.X, position.Y, out float height) ? height - ground : 0;

    /// <summary>
    /// The slope, in metres per metre along x and z, of a level board that touches the ground at both places. This is how a
    /// body lies there, also where the ground bends.
    /// </summary>
    internal Vector2 SlopeAt(Vector2 from, Vector2 to, Vector3 squad)
    {
        const float steepest = 1;
        Vector2 middle = (from + to) * .5f, way = to - from;
        if (_terrain is null || !_terrain.TrySampleHeight(squad.X, squad.Z, out float ground) || MathF.Abs(ground - squad.Y) > BridgeStep ||
            !_terrain.TrySampleHeight(from.X, from.Y, out float start) || !_terrain.TrySampleHeight(to.X, to.Y, out float end) ||
            !_terrain.TrySampleNormal(middle.X, middle.Y, out Vector3 normal) || !(normal.Y > .1f)) return default;
        Vector2 slope = new Vector2(-normal.X, -normal.Z) / normal.Y;
        slope += way * ((end - start - Vector2.Dot(slope, way)) / way.LengthSquared());
        return slope.Length() > steepest ? slope * (steepest / slope.Length()) : slope;
    }

    private void Register(Dictionary<(int, int), List<int>> cells, Vector2 low, Vector2 high, int index)
    {
        (int minimumX, int minimumZ) = Cell(low); (int maximumX, int maximumZ) = Cell(high);
        for (int z = minimumZ; z <= maximumZ; z++)
            for (int x = minimumX; x <= maximumX; x++)
            {
                if (!cells.TryGetValue((x, z), out List<int>? cell)) cells[(x, z)] = cell = _spare.TryPop(out List<int>? spare) ? spare : [];
                cell.Add(index);
            }
    }

    private static (int X, int Z) Cell(Vector2 position) => ((int)MathF.Floor(position.X / CellMeters), (int)MathF.Floor(position.Y / CellMeters));
    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
