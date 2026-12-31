using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// Selects the static obstacles around moving units. A map with towns has more than a thousand of them,
/// and only those within reach of a unit can stop it during the planned seconds.
/// </summary>
internal sealed class NearbyObstacles
{
    /// <summary>Maps with fewer obstacles pass all of them on, as they always did.</summary>
    internal const int Threshold = 256;
    internal const float ReachMeters = 160;
    private const float CellMeters = 64;
    private readonly Dictionary<(int X, int Z), int[]> _byCell = [];
    private readonly ObstacleIndex _obstacles;
    private readonly int _left, _bottom, _width, _height;
    // One bit for each cell with a unit, now and at the last selection. Units change their cell rarely.
    private readonly ulong[] _cells, _selectedCells;
    private readonly bool[] _selected;
    private readonly List<int> _result = [];

    internal NearbyObstacles(AxisAlignedBounds[] obstacles)
    {
        _obstacles = new(obstacles);
        _selected = new bool[obstacles.Length];
        if (obstacles.Length > 0)
        {
            // Units beyond this area reach no obstacle.
            _left = Cell(obstacles.Min(static o => o.Minimum.X) - ReachMeters) - 1;
            _bottom = Cell(obstacles.Min(static o => o.Minimum.Z) - ReachMeters) - 1;
            _width = Cell(obstacles.Max(static o => o.Maximum.X) + ReachMeters) + 2 - _left;
            _height = Cell(obstacles.Max(static o => o.Maximum.Z) + ReachMeters) + 2 - _bottom;
        }

        _cells = new ulong[(_width * _height + 63) / 64];
        _selectedCells = new ulong[_cells.Length];
    }

    private static int Cell(float meters) => (int)MathF.Floor(meters / CellMeters);

    internal void Clear() => Array.Clear(_cells);

    internal void Add(Vector3 position)
    {
        int x = Cell(position.X) - _left, z = Cell(position.Z) - _bottom;
        if (x < 0 || z < 0 || x >= _width || z >= _height) return;
        int index = z * _width + x;
        _cells[index >> 6] |= 1UL << index;
    }

    /// <summary>Returns the indices in map order, so the result does not depend on the order of the units.</summary>
    internal IReadOnlyList<int> Collect()
    {
        if (_cells.AsSpan().SequenceEqual(_selectedCells)) return _result;
        _cells.CopyTo(_selectedCells, 0);
        Array.Clear(_selected);
        for (int word = 0; word < _cells.Length; word++)
            for (ulong rest = _cells[word]; rest != 0; rest &= rest - 1)
            {
                int cell = word * 64 + BitOperations.TrailingZeroCount(rest);
                foreach (int index in Around((_left + cell % _width, _bottom + cell / _width))) _selected[index] = true;
            }
        _result.Clear();
        for (int i = 0; i < _selected.Length; i++) if (_selected[i]) _result.Add(i);
        return _result;
    }

    private int[] Around((int X, int Z) cell)
    {
        if (_byCell.TryGetValue(cell, out var known)) return known;
        float left = cell.X * CellMeters - ReachMeters, right = (cell.X + 1) * CellMeters + ReachMeters;
        float bottom = cell.Z * CellMeters - ReachMeters, top = (cell.Z + 1) * CellMeters + ReachMeters;
        return _byCell[cell] = Within(left, bottom, right, top);
    }

    /// <summary>The indices of the obstacles that touch an area, in map order.</summary>
    internal int[] Within(in AxisAlignedBounds area) => Within(area.Minimum.X, area.Minimum.Z, area.Maximum.X, area.Maximum.Z);

    private int[] Within(float left, float bottom, float right, float top)
    {
        var found = new SortedSet<int>();
        foreach (int index in _obstacles.Near(left, bottom, right, top))
        {
            ref readonly AxisAlignedBounds obstacle = ref _obstacles.Boxes[index];
            if (obstacle.Maximum.X >= left && obstacle.Minimum.X <= right && obstacle.Maximum.Z >= bottom && obstacle.Minimum.Z <= top) found.Add(index);
        }
        return [.. found];
    }
}
