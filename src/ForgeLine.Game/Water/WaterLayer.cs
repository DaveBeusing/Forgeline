using System.Numerics;

namespace ForgeLine.Game;

/// <summary>Where ships of one size can go, and the ways between two places. Ships of the same size share one layer.</summary>
public sealed class WaterLayer
{
    /// <summary>Ships keep this much farther away from the shore than they have to, where there is room.</summary>
    private const float ComfortMeters = 16;
    private const float ShoreCost = 1.5f;
    private const float HullMarginMeters = .5f;
    private const int Straight = 3, Diagonal = 4;
    private static readonly (int X, int Z)[] s_around = [(0, -1), (1, 0), (0, 1), (-1, 0), (1, -1), (1, 1), (-1, 1), (-1, -1)];

    private readonly WaterMap _map;
    private readonly float _needed, _least;
    private readonly bool[] _sailable;
    private readonly float[] _clearance;
    private readonly int[] _areas, _openAreas;
    private readonly float[] _cost;
    private readonly int[] _from, _round;
    private readonly PriorityQueue<int, (float Cost, int Cell)> _frontier = new();
    private bool[] _closed;
    private int _search;

    public WaterLayer(WaterMap map, in ShipMovement ship)
    {
        ArgumentNullException.ThrowIfNull(map);
        _map = map;
        _needed = ship.ClearanceMeters;
        _least = MathF.Min(_needed, ship.BeamMeters / 2 + HullMarginMeters);
        int cells = map.Columns * map.Rows;
        _sailable = new bool[cells];
        _closed = new bool[cells];
        for (int cell = 0; cell < cells; cell++)
            _sailable[cell] = map.Depth(cell) >= ship.DraftMeters && (!map.IsBelowDeck(cell) || ship.HeightMeters <= WaterMap.BridgeClearanceMeters);
        _clearance = MeasureClearance();
        for (int cell = 0; cell < cells; cell++) _sailable[cell] = _clearance[cell] >= _needed;
        _areas = Label(_sailable);
        _openAreas = [.. _areas];
        _cost = new float[cells];
        _from = new int[cells];
        _round = new int[cells];
    }

    /// <summary>Cells where the middle of such a ship can be while all bridges stand.</summary>
    public int SailableCells => _sailable.Count(static cell => cell);

    /// <summary>The number of cells in each separate water, from the largest to the smallest.</summary>
    public IReadOnlyList<int> AreaSizes => [.. _areas.Where(static area => area != 0).GroupBy(static area => area).Select(static area => area.Count()).OrderDescending()];

    /// <summary>Closes the water below fallen bridges.</summary>
    public void Close(IEnumerable<string> fallen)
    {
        ArgumentNullException.ThrowIfNull(fallen);
        Array.Clear(_closed);
        int reach = (int)MathF.Ceiling(_needed / WaterMap.CellMeters - .5f);
        foreach (string key in fallen)
            foreach (int cell in _map.Bridges.GetValueOrDefault(key, []))
                for (int z = -reach; z <= reach; z++)
                    for (int x = -reach; x <= reach; x++)
                        if (Neighbour(cell, x, z) is { } near) _closed[near] = true;
        var open = new bool[_sailable.Length];
        for (int cell = 0; cell < open.Length; cell++) open[cell] = _sailable[cell] && !_closed[cell];
        Label(open).CopyTo(_openAreas, 0);
    }

    public bool IsOpen(int cell) => _sailable[cell] && !_closed[cell];

    public bool IsOpen(float x, float z) => _map.CellAt(x, z) is { } cell && IsOpen(cell);

    /// <summary>
    /// From a place to the nearest one where the ship cannot be, without the steps between the cells. Negative on land. Long ways are cut off.
    /// </summary>
    public float Clearance(float x, float z)
    {
        float column = Math.Clamp(x / WaterMap.CellMeters - .5f, 0, _map.Columns - 1), row = Math.Clamp(z / WaterMap.CellMeters - .5f, 0, _map.Rows - 1);
        int left = Math.Min((int)column, _map.Columns - 2), top = Math.Min((int)row, _map.Rows - 2), cell = top * _map.Columns + left;
        return float.Lerp(float.Lerp(At(cell), At(cell + 1), column - left), float.Lerp(At(cell + _map.Columns), At(cell + _map.Columns + 1), column - left), row - top);

        float At(int index) => _clearance[index] > 0 ? _clearance[index] : -WaterMap.CellMeters / 2f;
    }

    /// <summary>
    /// Whether the hull has water around it. Ways keep farther away from the shore, so a ship that had to leave its way never
    /// gets caught on a corner.
    /// </summary>
    public bool CanFloat(float x, float z, float clearance = 0) =>
        _map.CellAt(x, z) is { } cell && !_closed[cell] && Clearance(x, z) >= MathF.Max(clearance, _least);

    /// <summary>The width of the widest open water, measured from the middle.</summary>
    internal float WidestClearance => _clearance.Max();

    /// <summary>The nearest place on the same water as <paramref name="from"/>, also if a fallen bridge lies between them now.</summary>
    public Vector3? NearestReachable(Vector3 place, Vector3 from)
    {
        if (Nearest(from, _areas, null) is not { } start) return null;
        return Nearest(place, _areas, _areas[start]) is { } cell ? (Equals(_map.CellAt(place.X, place.Z), cell) ? place with { Y = _map.Surface(cell) } : _map.Center(cell)) : null;
    }

    /// <summary>The corners of the way without its start, or null if there is none at the moment.</summary>
    public IReadOnlyList<Vector3>? FindWay(Vector3 from, Vector3 to)
    {
        if (Nearest(from, _openAreas, null) is not { } start || _map.CellAt(to.X, to.Z) is not { } goal || _openAreas[goal] != _openAreas[start]) return null;
        if (IsClear(from, to, _needed + ComfortMeters / 2)) return [to];
        int columns = _map.Columns;
        _search++;
        _frontier.Clear();
        (_cost[start], _from[start], _round[start]) = (0, -1, _search);
        _frontier.Enqueue(start, (0, start));
        while (_frontier.TryDequeue(out int cell, out (float Cost, int Cell) entry))
        {
            if (cell == goal) break;
            float cost = _cost[cell];
            if (entry.Cost > cost + Left(cell) + .001f) continue;
            foreach ((int x, int z) in s_around)
            {
                if (Neighbour(cell, x, z) is not { } next || !IsOpen(next)) continue;
                if (x != 0 && z != 0 && (!IsOpen(cell + x) || !IsOpen(cell + z * columns))) continue;
                float way = cost + (x != 0 && z != 0 ? 1.41421356f : 1) * (1 + (Price(cell) + Price(next)) / 2);
                if (_round[next] == _search && _cost[next] <= way) continue;
                (_cost[next], _from[next], _round[next]) = (way, cell, _search);
                _frontier.Enqueue(next, (way + Left(next), next));
            }
        }
        if (_round[goal] != _search) return null;
        var cells = new List<Vector3> { to };
        for (int cell = _from[goal]; cell >= 0; cell = _from[cell]) cells.Add(_map.Center(cell));
        cells.Reverse();
        return Shorten(from, cells);

        float Left(int cell)
        {
            int x = Math.Abs(cell % columns - goal % columns), z = Math.Abs(cell / columns - goal / columns);
            return Math.Max(x, z) + .41421356f * Math.Min(x, z);
        }
    }

    /// <summary>Whether the middle of the ship can go straight from one place to the other.</summary>
    public bool IsClear(Vector3 from, Vector3 to, float clearance = 0)
    {
        Vector2 way = new(to.X - from.X, to.Z - from.Z);
        float length = way.Length();
        if (length < .01f) return true;
        Vector2 step = way / length;
        for (float along = 0; ; along += 3)
        {
            Vector2 place = new Vector2(from.X, from.Z) + step * MathF.Min(along, length);
            if (!CanFloat(place.X, place.Y, clearance)) return false;
            if (along >= length) return true;
        }
    }

    // Straight ways replace the steps from cell to cell, but they stay as far from the shore as the steps did.
    private List<Vector3> Shorten(Vector3 from, List<Vector3> cells)
    {
        var result = new List<Vector3>();
        Vector3 start = from;
        for (int next = 0; next < cells.Count;)
        {
            int last = next;
            float clearance = MathF.Min(Clearance(start.X, start.Z), Clearance(cells[next].X, cells[next].Z));
            // Twice the distance each time, then back to the last one that still works.
            for (int step = 1; next + step < cells.Count && Works(next + step); step *= 2) last = next + step;
            for (int step = (last - next + 1) / 2; step > 0; step /= 2)
                if (last + step < cells.Count && Works(last + step)) last += step;
            result.Add(start = cells[last]);
            next = last + 1;

            bool Works(int index)
            {
                float room = clearance;
                for (int i = next; i <= index; i++) room = MathF.Min(room, Clearance(cells[i].X, cells[i].Z));
                return IsClear(start, cells[index], MathF.Min(room, _needed + ComfortMeters) - WaterMap.CellMeters / 2f);
            }
        }
        return result;
    }

    private float Price(int cell) => MathF.Max(0, 1 - (_clearance[cell] - _needed) / ComfortMeters) * ShoreCost;

    private int? Neighbour(int cell, int x, int z)
    {
        int column = cell % _map.Columns + x, row = cell / _map.Columns + z;
        return column < 0 || row < 0 || column >= _map.Columns || row >= _map.Rows ? null : row * _map.Columns + column;
    }

    private int? Nearest(Vector3 place, int[] areas, int? area)
    {
        int column = Math.Clamp((int)MathF.Floor(place.X / WaterMap.CellMeters), 0, _map.Columns - 1), row = Math.Clamp((int)MathF.Floor(place.Z / WaterMap.CellMeters), 0, _map.Rows - 1);
        int? best = null;
        float shortest = float.PositiveInfinity;
        // A ring holds nothing nearer than its own distance.
        for (int ring = 0; ring <= Math.Max(_map.Columns, _map.Rows) && ring * ring <= shortest; ring++)
            for (int z = -ring; z <= ring; z++)
                for (int x = -ring; x <= ring; x += Math.Abs(z) == ring || ring == 0 ? 1 : 2 * ring)
                {
                    if (column + x < 0 || row + z < 0 || column + x >= _map.Columns || row + z >= _map.Rows) continue;
                    int cell = (row + z) * _map.Columns + column + x;
                    if (areas[cell] == 0 || area is { } wanted && areas[cell] != wanted || x * x + z * z >= shortest) continue;
                    (best, shortest) = (cell, x * x + z * z);
                }
        return best;
    }

    private float[] MeasureClearance()
    {
        int columns = _map.Columns, rows = _map.Rows;
        // One row of land around the map, so that ships stay inside.
        int width = columns + 2;
        var steps = new int[width * (rows + 2)];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                if (_sailable[row * columns + column]) steps[(row + 1) * width + column + 1] = int.MaxValue / 2;
        for (int at = width; at < steps.Length; at++)
            if (steps[at] > 0) steps[at] = Math.Min(steps[at], Math.Min(Math.Min(steps[at - 1], steps[at - width]) + Straight, Math.Min(steps[at - width - 1], steps[at - width + 1]) + Diagonal));
        for (int at = steps.Length - width - 1; at >= 0; at--)
            if (steps[at] > 0) steps[at] = Math.Min(steps[at], Math.Min(Math.Min(steps[at + 1], steps[at + width]) + Straight, Math.Min(steps[at + width + 1], steps[at + width - 1]) + Diagonal));
        var result = new float[columns * rows];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                if (steps[(row + 1) * width + column + 1] is > 0 and var distance) result[row * columns + column] = (distance / (float)Straight - .5f) * WaterMap.CellMeters;
        return result;
    }

    private int[] Label(bool[] open)
    {
        var areas = new int[open.Length];
        var waiting = new Stack<int>();
        int count = 0;
        for (int first = 0; first < open.Length; first++)
        {
            if (!open[first] || areas[first] != 0) continue;
            areas[first] = ++count;
            waiting.Push(first);
            while (waiting.TryPop(out int cell))
                foreach ((int x, int z) in s_around.AsSpan(0, 4))
                    if (Neighbour(cell, x, z) is { } next && open[next] && areas[next] == 0) { areas[next] = count; waiting.Push(next); }
        }
        return areas;
    }
}
