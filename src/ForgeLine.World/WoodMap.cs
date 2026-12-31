using System.Numerics;
using System.Security.Cryptography;

namespace ForgeLine.World;

/// <summary>
/// The woods of a real place as square cells. The trees of the picture, sight, cover and speed all read these cells, so the edge of a wood
/// is in the same place for all of them.
/// </summary>
public sealed class WoodMap
{
    public const string Key = "terrain.wood", DisplayName = "WOOD";
    public const int CellMeters = 8;
    /// <summary>Like a row of trees.</summary>
    public const double InfantryDamageMultiplier = CoverSpot.LightMultiplier;

    private readonly bool[] _cells;

    /// <param name="cellsPerSide">Cells in a row, from the upper left corner of the map.</param>
    /// <param name="cells">Row by row.</param>
    public WoodMap(int cellsPerSide, ReadOnlySpan<bool> cells)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cellsPerSide, 1);
        if (cells.Length != (long)cellsPerSide * cellsPerSide) throw new ArgumentException("A wood map needs every cell of the map.", nameof(cells));
        (CellsPerSide, _cells) = (cellsPerSide, cells.ToArray());
        CellCount = _cells.Count(static cell => cell);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData([.. _cells.Select(static cell => cell ? (byte)1 : (byte)0)]));
    }

    public int CellsPerSide { get; }
    /// <summary>Cells with wood.</summary>
    public int CellCount { get; }
    public string Sha256 { get; }

    public bool At(int column, int row) => (uint)column < (uint)CellsPerSide && (uint)row < (uint)CellsPerSide && _cells[row * CellsPerSide + column];

    public bool Contains(float x, float z) => At(CellOf(x), CellOf(z));

    public bool IsNear(float x, float z, float radius)
    {
        for (int row = CellOf(z - radius); row <= CellOf(z + radius); row++)
            for (int column = CellOf(x - radius); column <= CellOf(x + radius); column++)
            {
                if (!At(column, row)) continue;
                float awayX = x - Math.Clamp(x, column * CellMeters, (column + 1) * CellMeters), awayZ = z - Math.Clamp(z, row * CellMeters, (row + 1) * CellMeters);
                if (awayX * awayX + awayZ * awayZ <= radius * radius) return true;
            }
        return false;
    }

    /// <summary>Whether a line touches a wood, seen from above.</summary>
    public bool Crosses(Vector3 start, Vector3 end)
    {
        if (CellCount == 0) return false;
        int column = CellOf(start.X), row = CellOf(start.Z), lastColumn = CellOf(end.X), lastRow = CellOf(end.Z);
        float x = end.X - start.X, z = end.Z - start.Z;
        int right = Math.Sign(lastColumn - column), down = Math.Sign(lastRow - row);
        // Shares of the line up to the next border of a cell, and from one border to the next.
        float nextX = right == 0 ? float.PositiveInfinity : ((column + (right > 0 ? 1 : 0)) * CellMeters - start.X) / x, stepX = right == 0 ? 0 : CellMeters / MathF.Abs(x);
        float nextZ = down == 0 ? float.PositiveInfinity : ((row + (down > 0 ? 1 : 0)) * CellMeters - start.Z) / z, stepZ = down == 0 ? 0 : CellMeters / MathF.Abs(z);
        for (int left = Math.Abs(lastColumn - column) + Math.Abs(lastRow - row); ; left--)
        {
            if (At(column, row)) return true;
            if (left == 0) return false;
            // Rounding must not lead past the last cell.
            if (row == lastRow || column != lastColumn && nextX <= nextZ) { column += right; nextX += stepX; }
            else { row += down; nextZ += stepZ; }
        }
    }

    private static int CellOf(float meters) => (int)MathF.Floor(meters / CellMeters);
}
