using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// A smooth surface over the terrain from which every flying unit measures its height. It never lies below the
/// ground and rises gently before each hill, so that a unit that follows it never has to look ahead. Two units at one
/// place share one reference, which is what keeps the layers above it apart. It is derived from the terrain and the
/// few buildings that reach higher than the lowest flight, such as a cathedral. Their ruins keep the detour.
/// </summary>
internal sealed class FlightSurface
{
    /// <summary>Steepest rise along one axis of the map.</summary>
    public const float MaximumSlope = 0.16f;

    private const float CellMeters = 32.0f;
    private const float RoofMarginMeters = 4.0f;
    private const int SamplesPerCell = 2;

    private readonly float[] _heights;
    private readonly int _columns;
    private readonly int _rows;
    private readonly float _originX;
    private readonly float _originZ;

    public FlightSurface(ITerrainQuery terrain, IReadOnlyList<AxisAlignedBounds>? buildings = null)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        AxisAlignedBounds map = terrain.WorldBounds;
        _originX = map.Minimum.X;
        _originZ = map.Minimum.Z;
        _columns = (int)MathF.Ceiling((map.Maximum.X - map.Minimum.X) / CellMeters) + 1;
        _rows = (int)MathF.Ceiling((map.Maximum.Z - map.Minimum.Z) / CellMeters) + 1;
        _heights = new float[_columns * _rows];
        Array.Fill(_heights, float.NegativeInfinity);

        // Each corner takes the highest ground of the cells around it, so the surface between corners covers them.
        float spacing = CellMeters / SamplesPerCell;
        for (int row = 0; row <= (_rows - 1) * SamplesPerCell; row++)
        for (int column = 0; column <= (_columns - 1) * SamplesPerCell; column++)
        {
            float x = MathF.Min(_originX + column * spacing, map.Maximum.X);
            float z = MathF.Min(_originZ + row * spacing, map.Maximum.Z);
            if (!terrain.TrySampleHeight(x, z, out float ground)) continue;
            for (int r = Math.Max(0, (row - 1) / SamplesPerCell); r <= Math.Min(_rows - 1, row / SamplesPerCell + 1); r++)
            for (int c = Math.Max(0, (column - 1) / SamplesPerCell); c <= Math.Min(_columns - 1, column / SamplesPerCell + 1); c++)
                _heights[r * _columns + c] = MathF.Max(_heights[r * _columns + c], ground);
        }

        foreach (AxisAlignedBounds building in buildings ?? [])
        {
            if (building.Maximum.Y - building.Minimum.Y <= AirMovement.MinimumClearanceMeters) continue;
            float roof = building.Maximum.Y - AirMovement.MinimumClearanceMeters + RoofMarginMeters;
            for (int row = Math.Max(0, (int)((building.Minimum.Z - _originZ) / CellMeters)); row <= Math.Min(_rows - 1, (int)MathF.Ceiling((building.Maximum.Z - _originZ) / CellMeters)); row++)
            for (int column = Math.Max(0, (int)((building.Minimum.X - _originX) / CellMeters)); column <= Math.Min(_columns - 1, (int)MathF.Ceiling((building.Maximum.X - _originX) / CellMeters)); column++)
                _heights[row * _columns + column] = MathF.Max(_heights[row * _columns + column], roof);
        }

        const float fall = CellMeters * MaximumSlope;
        for (int row = 0; row < _rows; row++)
        for (int column = 0; column < _columns; column++)
        {
            Raise(row, column, row - 1, column, fall);
            Raise(row, column, row, column - 1, fall);
        }

        for (int row = _rows - 1; row >= 0; row--)
        for (int column = _columns - 1; column >= 0; column--)
        {
            Raise(row, column, row + 1, column, fall);
            Raise(row, column, row, column + 1, fall);
        }
    }

    public float HeightAt(float x, float z)
    {
        float column = Math.Clamp((x - _originX) / CellMeters, 0.0f, _columns - 1);
        float row = Math.Clamp((z - _originZ) / CellMeters, 0.0f, _rows - 1);
        int left = Math.Min((int)column, _columns - 2);
        int top = Math.Min((int)row, _rows - 2);
        float acrossX = column - left;
        float acrossZ = row - top;
        int corner = top * _columns + left;
        float near = float.Lerp(_heights[corner], _heights[corner + 1], acrossX);
        float far = float.Lerp(_heights[corner + _columns], _heights[corner + _columns + 1], acrossX);
        return float.Lerp(near, far, acrossZ);
    }

    private void Raise(int row, int column, int fromRow, int fromColumn, float fall)
    {
        if (fromRow < 0 || fromColumn < 0 || fromRow >= _rows || fromColumn >= _columns) return;
        ref float height = ref _heights[row * _columns + column];
        height = MathF.Max(height, _heights[fromRow * _columns + fromColumn] - fall);
    }
}
