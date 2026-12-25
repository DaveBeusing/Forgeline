using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// Selects the static obstacles around moving units. A map with towns has more than a thousand of them,
/// and only those within reach of a unit can stop it during the planned seconds.
/// </summary>
internal sealed class NearbyObstacles(AxisAlignedBounds[] obstacles)
{
    /// <summary>Maps with fewer obstacles pass all of them on, as they always did.</summary>
    internal const int Threshold = 256;
    internal const float ReachMeters = 160;
    private const float CellMeters = 64;
    private readonly Dictionary<(int X, int Z), int[]> _byCell = [];
    private readonly HashSet<(int X, int Z)> _cells = [];
    private readonly bool[] _selected = new bool[obstacles.Length];
    private readonly List<int> _result = [];

    internal void Clear() => _cells.Clear();

    internal void Add(Vector3 position) =>
        _cells.Add(((int)MathF.Floor(position.X / CellMeters), (int)MathF.Floor(position.Z / CellMeters)));

    /// <summary>Returns the indices in map order, so the result does not depend on the order of the units.</summary>
    internal IReadOnlyList<int> Collect()
    {
        Array.Clear(_selected);
        foreach (var cell in _cells)
            foreach (int index in Around(cell)) _selected[index] = true;
        _result.Clear();
        for (int i = 0; i < _selected.Length; i++) if (_selected[i]) _result.Add(i);
        return _result;
    }

    private int[] Around((int X, int Z) cell)
    {
        if (_byCell.TryGetValue(cell, out var known)) return known;
        float left = cell.X * CellMeters - ReachMeters, right = (cell.X + 1) * CellMeters + ReachMeters;
        float bottom = cell.Z * CellMeters - ReachMeters, top = (cell.Z + 1) * CellMeters + ReachMeters;
        return _byCell[cell] = [.. Enumerable.Range(0, obstacles.Length).Where(i =>
            obstacles[i].Maximum.X >= left && obstacles[i].Minimum.X <= right &&
            obstacles[i].Maximum.Z >= bottom && obstacles[i].Minimum.Z <= top)];
    }
}
