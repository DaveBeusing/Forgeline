using System.Numerics;

namespace ForgeLine.Intelligence;

/// <summary>
/// A set of map cells, kept as bits in tiles of 64 by 64. A row of a sight circle is entered with one or two
/// operations, however many cells it has, so overlapping circles of a large army stay cheap.
/// </summary>
internal sealed class VisibilityCellSet
{
    private const int TileShift = 6;
    private const int TileMask = (1 << TileShift) - 1;
    private readonly Dictionary<(int X, int Z), Tile> _byPlace = [];
    private readonly List<Tile> _tiles = [];
    // Neighboring tiles fall on different places here, so a circle on a tile border does not search again and again.
    private readonly Tile?[] _recent = new Tile?[4];

    public int Count { get; private set; }

    public bool Contains(VisibilityCellCoordinate cell) =>
        Find(cell.X >> TileShift, cell.Z >> TileShift) is { } tile &&
        (tile.Rows[cell.Z & TileMask] & 1UL << (cell.X & TileMask)) != 0;

    /// <summary>Adds the cells of one row from <paramref name="minimumX"/> to <paramref name="maximumX"/>, both included.</summary>
    /// <returns>How many of them are new.</returns>
    public int AddRow(int z, int minimumX, int maximumX)
    {
        int added = 0;
        int tileZ = z >> TileShift;
        for (int tileX = minimumX >> TileShift; tileX <= maximumX >> TileShift; tileX++)
        {
            int origin = tileX << TileShift;
            int first = Math.Max(minimumX - origin, 0);
            int last = Math.Min(maximumX - origin, TileMask);
            ulong wanted = ulong.MaxValue >> (TileMask - last) & ulong.MaxValue << first;
            Tile tile = Find(tileX, tileZ) ?? Create(tileX, tileZ);
            ref ulong row = ref tile.Rows[z & TileMask];
            int fresh = BitOperations.PopCount(wanted & ~row);
            if (fresh == 0) continue;
            row |= wanted;
            tile.IsUsed = true;
            added += fresh;
        }

        Count += added;
        return added;
    }

    public void Clear()
    {
        foreach (Tile tile in _tiles)
        {
            if (!tile.IsUsed) continue;
            Array.Clear(tile.Rows);
            tile.IsUsed = false;
        }

        Count = 0;
    }

    public Enumerator GetEnumerator() => new(_tiles);

    /// <summary>Writes a value into every place of a rectangle, row by row, whose cell is in the set.</summary>
    public void Fill<T>(Span<T> target, int minimumX, int minimumZ, int width, int height, T value)
    {
        foreach (Tile tile in _tiles)
        {
            if (!tile.IsUsed) continue;
            int left = (tile.X << TileShift) - minimumX, top = (tile.Z << TileShift) - minimumZ;
            if (left >= width || left + TileMask < 0) continue;
            // Cells beyond the left and right border of the rectangle.
            ulong inside = ulong.MaxValue;
            if (left < 0) inside <<= -left;
            if (left + TileMask >= width) inside &= ulong.MaxValue >> (left + TileMask + 1 - width);
            for (int row = Math.Max(0, -top); row <= TileMask && top + row < height; row++)
            {
                ulong cells = tile.Rows[row] & inside;
                while (cells != 0)
                {
                    int first = BitOperations.TrailingZeroCount(cells);
                    int length = BitOperations.TrailingZeroCount(~(cells >> first));
                    target.Slice((top + row) * width + left + first, length).Fill(value);
                    if (first + length > TileMask) break;
                    cells &= ulong.MaxValue << (first + length);
                }
            }
        }
    }

    private Tile? Find(int x, int z)
    {
        ref Tile? recent = ref _recent[(z & 1) << 1 | x & 1];
        if (recent is not null && recent.X == x && recent.Z == z) return recent;
        if (!_byPlace.TryGetValue((x, z), out Tile? tile)) return null;
        recent = tile;
        return tile;
    }

    private Tile Create(int x, int z)
    {
        var tile = new Tile(x, z);
        _byPlace.Add((x, z), tile);
        _tiles.Add(tile);
        return tile;
    }

    internal sealed class Tile(int x, int z)
    {
        public int X { get; } = x;

        public int Z { get; } = z;

        public ulong[] Rows { get; } = new ulong[1 << TileShift];

        public bool IsUsed { get; set; }
    }

    public struct Enumerator
    {
        private readonly List<Tile> _tiles;
        private int _tile;
        private int _row;
        private ulong _pending;

        internal Enumerator(List<Tile> tiles)
        {
            _tiles = tiles;
            _tile = -1;
            _row = TileMask;
            _pending = 0;
            Current = default;
        }

        public VisibilityCellCoordinate Current { get; private set; }

        public bool MoveNext()
        {
            while (_pending == 0)
            {
                if (_row == TileMask)
                {
                    if (++_tile >= _tiles.Count) return false;
                    if (!_tiles[_tile].IsUsed) continue;
                    _row = -1;
                }

                _pending = _tiles[_tile].Rows[++_row];
            }

            Tile tile = _tiles[_tile];
            Current = new VisibilityCellCoordinate(
                (tile.X << TileShift) + BitOperations.TrailingZeroCount(_pending),
                (tile.Z << TileShift) + _row);
            _pending &= _pending - 1;
            return true;
        }
    }
}
