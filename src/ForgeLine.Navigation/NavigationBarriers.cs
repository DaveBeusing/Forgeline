using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Navigation;

/// <summary>
/// Thin walls that stand on the border between two cells. They close the way across the border and leave both cells
/// open, so that units can stand directly behind a wall. A wall that would block its whole cell could not protect anyone.
/// </summary>
public sealed class NavigationBarriers
{
    /// <summary>How far the centre line of a wall may lie from the border of the cells.</summary>
    public const float ToleranceMeters = 0.05f;

    private readonly int _width;
    private readonly bool[] _east;
    private readonly bool[] _south;

    private NavigationBarriers(int width, int height)
    {
        _width = width;
        _east = new bool[checked(width * height)];
        _south = new bool[checked(width * height)];
    }

    /// <summary>Whether the border between two neighbouring cells is closed. A diagonal step needs all four borders around its corner.</summary>
    public bool Blocks(NavigationCellCoordinate from, NavigationCellCoordinate to)
    {
        int stepX = to.X - from.X, stepZ = to.Z - from.Z;
        if (stepX == 0 || stepZ == 0) return BlocksStep(from, stepX, stepZ);
        return BlocksStep(from, stepX, 0) || BlocksStep(from, 0, stepZ) ||
            BlocksStep(new(from.X + stepX, from.Z), 0, stepZ) || BlocksStep(new(from.X, from.Z + stepZ), stepX, 0);
    }

    /// <summary>Whether a wall closes a border. Every other wall blocks the cells that it covers.</summary>
    public static bool StandsOnBorder(Vector2 origin, float cellSize, in AxisAlignedBounds wall)
    {
        Vector3 size = wall.Maximum - wall.Minimum;
        float across = size.X >= size.Z ? wall.Center.Z - origin.Y : wall.Center.X - origin.X;
        return MathF.Abs(across - BorderOf(across, cellSize) * cellSize) <= ToleranceMeters && MathF.Min(size.X, size.Z) < cellSize * 0.5f;
    }

    private static int BorderOf(float across, float cellSize) => (int)MathF.Round(across / cellSize);

    /// <param name="origin">The corner of the first cell.</param>
    /// <param name="width">Cells along X.</param>
    /// <param name="height">Cells along Z.</param>
    /// <param name="cellSize">Length of a cell in metres.</param>
    /// <param name="walls">The walls to place.</param>
    /// <param name="misplaced">Receives the walls that do not stand on a border. They have to block their cells.</param>
    public static NavigationBarriers? Create(
        Vector2 origin, int width, int height, float cellSize,
        IEnumerable<AxisAlignedBounds> walls, ICollection<AxisAlignedBounds>? misplaced = null)
    {
        ArgumentNullException.ThrowIfNull(walls);
        NavigationBarriers? result = null;
        foreach (AxisAlignedBounds wall in walls)
        {
            Vector3 size = wall.Maximum - wall.Minimum;
            bool alongX = size.X >= size.Z;
            float across = alongX ? wall.Center.Z - origin.Y : wall.Center.X - origin.X;
            float start = alongX ? wall.Minimum.X - origin.X : wall.Minimum.Z - origin.Y;
            float end = alongX ? wall.Maximum.X - origin.X : wall.Maximum.Z - origin.Y;
            int border = BorderOf(across, cellSize), rows = alongX ? height : width, columns = alongX ? width : height;
            if (!StandsOnBorder(origin, cellSize, wall))
            {
                misplaced?.Add(wall);
                continue;
            }
            // The edge of the map is closed anyway.
            if (border <= 0 || border >= rows) continue;
            result ??= new(width, height);
            int first = Math.Max(0, (int)MathF.Floor(start / cellSize)), last = Math.Min(columns - 1, (int)MathF.Ceiling(end / cellSize) - 1);
            for (int cell = first; cell <= last; cell++)
                if (alongX) result._south[(border - 1) * width + cell] = true;
                else result._east[cell * width + border - 1] = true;
        }
        return result;
    }

    private bool BlocksStep(NavigationCellCoordinate from, int stepX, int stepZ)
    {
        if (stepX != 0) return _east[from.Z * _width + Math.Min(from.X, from.X + stepX)];
        return stepZ != 0 && _south[Math.Min(from.Z, from.Z + stepZ) * _width + from.X];
    }
}
