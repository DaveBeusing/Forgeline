using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <summary>Finds the roads near a place. Large maps have thousands, and every waiting truck asks for several places per step.</summary>
internal sealed class RoadCorridorIndex
{
    private const float CellMeters = 64;
    private readonly List<RoadTrafficCorridor> _roads = [];
    private readonly List<RoadTrafficCorridor> _current = [];
    private readonly Dictionary<(int X, int Z), List<int>> _byCell = [];
    private readonly HashSet<int> _seen = [];
    private int _count = -1;

    /// <summary>The next refresh compares every road again.</summary>
    internal void Invalidate() => _count = -1;

    internal void Refresh(EntityRegistry entities)
    {
        int count = entities.GetComponentCount<RoadTrafficCorridor>();
        if (count == _count) return;
        _count = count;
        _current.Clear();
        foreach (EntityId road in entities.Query<RoadTrafficCorridor>()) _current.Add(entities.GetComponent<RoadTrafficCorridor>(road));
        if (_current.SequenceEqual(_roads)) return;
        _roads.Clear();
        _roads.AddRange(_current);
        _byCell.Clear();
        for (int index = 0; index < _roads.Count; index++)
        {
            RoadTrafficCorridor road = _roads[index];
            Vector3 margin = new(road.HalfWidth);
            ForEachCell(Vector3.Min(road.Start, road.End) - margin, Vector3.Max(road.Start, road.End) + margin, cell =>
            {
                if (!_byCell.TryGetValue(cell, out List<int>? roads)) _byCell[cell] = roads = [];
                roads.Add(index);
            });
        }
    }

    /// <summary>Adds the roads that a vehicle of this size may touch on its way.</summary>
    internal void Collect(Vector3 start, Vector3 end, float radius, List<RoadTrafficCorridor> result)
    {
        Vector3 margin = new(radius);
        Vector3 low = Vector3.Min(start, end) - margin, high = Vector3.Max(start, end) + margin;
        _seen.Clear();
        for (int z = Cell(low.Z); z <= Cell(high.Z); z++)
            for (int x = Cell(low.X); x <= Cell(high.X); x++)
                if (_byCell.TryGetValue((x, z), out List<int>? roads))
                    foreach (int index in roads)
                        if (_roads[index].MayTouch(start, end, radius) && _seen.Add(index)) result.Add(_roads[index]);
    }

    private static void ForEachCell(Vector3 low, Vector3 high, Action<(int X, int Z)> visit)
    {
        for (int z = Cell(low.Z); z <= Cell(high.Z); z++)
            for (int x = Cell(low.X); x <= Cell(high.X); x++) visit((x, z));
    }

    private static int Cell(float meters) => (int)MathF.Floor(meters / CellMeters);
}
