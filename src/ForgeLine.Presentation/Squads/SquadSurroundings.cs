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
    private const float CellMeters = 16, RoadHalfWidth = 5, WallReach = 3.6f, BridgeStep = .3f;
    private readonly ITerrainQuery? _terrain;
    private readonly List<AxisAlignedBounds> _solid = [];
    private readonly List<(Vector2 From, Vector2 To, float HalfWidth)> _roads = [];
    private readonly Dictionary<(int, int), List<int>> _solidCells = [], _roadCells = [], _buildingCells = [];
    private readonly Stack<List<int>> _spare = [];
    private readonly List<AxisAlignedBounds> _buildings = [];
    private IReadOnlyList<BuiltCover> _trenches = [];

    internal SquadSurroundings(ITerrainQuery? terrain, IEnumerable<AxisAlignedBounds> solid, IEnumerable<(Vector2 From, Vector2 To, float HalfWidth)> roads)
    {
        _terrain = terrain;
        foreach (AxisAlignedBounds bounds in solid) { Register(_solidCells, bounds.Minimum, bounds.Maximum, _solid.Count); _solid.Add(bounds); }
        foreach ((Vector2 from, Vector2 to, float width) in roads)
        {
            Vector2 low = Vector2.Min(from, to) - new Vector2(width), high = Vector2.Max(from, to) + new Vector2(width);
            Register(_roadCells, new(low.X, 0, low.Y), new(high.X, 0, high.Y), _roads.Count);
            _roads.Add((from, to, width));
        }
    }

    internal static SquadSurroundings Of(BattlefieldDefinition map, ITerrainQuery terrain)
    {
        ArgumentNullException.ThrowIfNull(map);
        Dictionary<string, Vector3> nodes = map.RoadNodes.ToDictionary(static node => node.Key, static node => node.Position);
        return new(terrain, map.StaticNavigationObstacles,
            map.RoadEdges.Select(edge => (Flat(nodes[edge.SourceNodeKey]), Flat(nodes[edge.DestinationNodeKey]), RoadHalfWidth))
                .Concat(map.Settlement.Streets.Select(static street => (street.Start, street.End, street.WidthMeters * .5f))));
    }

    /// <summary>Takes over what stands on the map in this tick.</summary>
    internal void Update(EntityRegistry entities, CoverMap? cover)
    {
        _trenches = cover?.Built ?? [];
        foreach (List<int> cell in _buildingCells.Values) { cell.Clear(); _spare.Push(cell); }
        _buildingCells.Clear(); _buildings.Clear();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (Fortification.IsTrench(entities, entity)) continue;
            WorldTransform place = entities.GetComponent<WorldTransform>(entity);
            Vector3 half = Vector3.Abs(Vector3.Transform(Vector3.UnitX * place.Scale.X * .5f, place.Rotation)) + Vector3.Abs(Vector3.Transform(Vector3.UnitZ * place.Scale.Z * .5f, place.Rotation));
            half.Y = MathF.Abs(place.Scale.Y) * .5f;
            Register(_buildingCells, place.Position - half, place.Position + half, _buildings.Count);
            _buildings.Add(new(place.Position - half, place.Position + half));
        }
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
        foreach (BuiltCover trench in _trenches)
        {
            Vector2 low = Flat(trench.Bounds.Minimum), high = Flat(trench.Bounds.Maximum);
            if (Vector2.Distance(position, Vector2.Clamp(position, low, high)) > CoverMap.BuiltReachMeters) continue;
            Vector2 half = (high - low) * .5f, middle = (low + high) * .5f;
            line = half.X >= half.Y ? new(middle, Vector2.UnitX, half.X) : new(middle, Vector2.UnitY, half.Y);
            return true;
        }
        line = default;
        float nearest = WallReach;
        FindWall(_solidCells, _solid, position, ref nearest, ref line);
        FindWall(_buildingCells, _buildings, position, ref nearest, ref line);
        return nearest < WallReach;
    }

    private static void FindWall(Dictionary<(int, int), List<int>> cells, List<AxisAlignedBounds> solid, Vector2 position, ref float nearest, ref CoverLine line)
    {
        (int x, int z) = Cell(position);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!cells.TryGetValue((x + dx, z + dz), out List<int>? cell)) continue;
                foreach (int index in cell)
                {
                    Vector2 low = Flat(solid[index].Minimum), high = Flat(solid[index].Maximum), face = Vector2.Clamp(position, low, high), away = position - face;
                    float distance = away.Length();
                    if (distance >= nearest || distance < 1e-3f) continue;
                    // A corner belongs to the side that the squad is farther away from.
                    bool alongX = MathF.Abs(away.Y) >= MathF.Abs(away.X);
                    float gap = BodyRadius + .15f;
                    nearest = distance;
                    line = alongX
                        ? new(new((low.X + high.X) * .5f, face.Y + MathF.Sign(away.Y) * gap), Vector2.UnitX, (high.X - low.X) * .5f)
                        : new(new(face.X + MathF.Sign(away.X) * gap, (low.Y + high.Y) * .5f), Vector2.UnitY, (high.Y - low.Y) * .5f);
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

    private static Vector2 KeepOutside(Dictionary<(int, int), List<int>> cells, List<AxisAlignedBounds> solid, Vector2 position)
    {
        if (!cells.TryGetValue(Cell(position), out List<int>? cell)) return position;
        foreach (int index in cell)
        {
            Vector2 low = Flat(solid[index].Minimum) - new Vector2(BodyRadius), high = Flat(solid[index].Maximum) + new Vector2(BodyRadius);
            float left = position.X - low.X, right = high.X - position.X, back = position.Y - low.Y, front = high.Y - position.Y;
            float least = MathF.Min(MathF.Min(left, right), MathF.Min(back, front));
            if (least <= 0) continue;
            position = least == left ? new(low.X, position.Y) : least == right ? new(high.X, position.Y) : least == back ? new(position.X, low.Y) : new(position.X, high.Y);
        }
        return position;
    }

    internal bool IsInside(Vector2 position) => KeepOutside(position) != position;

    /// <summary>How much higher the ground of a soldier is than his squad. A bridge is level, whatever the ground below it does.</summary>
    internal float RiseAt(Vector2 position, Vector3 squad) =>
        _terrain is not null && _terrain.TrySampleHeight(squad.X, squad.Z, out float ground) && MathF.Abs(ground - squad.Y) <= BridgeStep &&
        _terrain.TrySampleHeight(position.X, position.Y, out float height) ? height - ground : 0;

    private void Register(Dictionary<(int, int), List<int>> cells, Vector3 low, Vector3 high, int index)
    {
        // Soldiers also ask right next to a wall.
        (int minimumX, int minimumZ) = Cell(Flat(low) - new Vector2(BodyRadius)); (int maximumX, int maximumZ) = Cell(Flat(high) + new Vector2(BodyRadius));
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
