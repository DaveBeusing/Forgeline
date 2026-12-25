namespace ForgeLine.Game;

[Flags]
internal enum SettlementUse : byte
{
    None = 0,
    /// <summary>Starts, sites, resources and the map border.</summary>
    Reserved = 1,
    /// <summary>The road and its shoulders.</summary>
    Road = 2,
    /// <summary>Next to a road: free of buildings.</summary>
    Roadside = 4,
    Building = 8,
    Street = 16,
    Field = 32,
    Object = 64,
    /// <summary>The whole area of a settlement.</summary>
    Place = 128
}

/// <summary>A local coordinate system on the map. Axis U is to the right of axis V, and yaw 0 points V to +Z.</summary>
internal readonly struct SettlementFrame(long x, long z, int step)
{
    /// <summary>Directions are multiples of 7.5 degrees.</summary>
    internal const int Steps = 48;
    private const long Unit = 1_000_000;
    private static readonly long[] Sines = [.. Enumerable.Range(0, Steps).Select(i => (long)Math.Round(Math.Sin(i * Math.PI * 2 / Steps) * Unit))];

    internal long X { get; } = x;
    internal long Z { get; } = z;
    internal int Step { get; } = Wrap(step);
    internal ushort YawCentidegrees => (ushort)(Step * 36000 / Steps);
    internal long Sine => Sines[Step];
    internal long Cosine => Sines[Wrap(Step + Steps / 4)];

    internal (long X, long Z) ToWorld(long u, long v) =>
        (X + (u * Cosine + v * Sine) / Unit, Z + (v * Cosine - u * Sine) / Unit);

    internal (long U, long V) ToLocal(long x, long z)
    {
        long dx = x - X, dz = z - Z;
        return ((dx * Cosine - dz * Sine) / Unit, (dx * Sine + dz * Cosine) / Unit);
    }

    internal SettlementFrame At(long u, long v, int turn = 0)
    {
        var (x, z) = ToWorld(u, v);
        return new(x, z, Step + turn);
    }

    /// <summary>Half size of the axis-aligned box around a rectangle.</summary>
    internal (long X, long Z) Extent(long halfU, long halfV) =>
        ((halfU * Math.Abs(Cosine) + halfV * Math.Abs(Sine)) / Unit, (halfU * Math.Abs(Sine) + halfV * Math.Abs(Cosine)) / Unit);

    /// <summary>The step whose U axis is closest to a direction.</summary>
    internal static int Along(long dx, long dz)
    {
        int best = 0;
        long largest = long.MinValue;
        for (int step = 0; step < Steps; step++)
        {
            long value = dx * Sines[Wrap(step + Steps / 4)] - dz * Sines[step];
            if (value > largest) (largest, best) = (value, step);
        }
        return best;
    }

    private static int Wrap(int step) => (step % Steps + Steps) % Steps;
}

/// <summary>Two-meter cells that record how the ground is used.</summary>
internal sealed class SettlementRaster
{
    private const int Cell = 2000;
    private readonly int _width, _height;
    private readonly SettlementUse[] _cells;

    internal SettlementRaster(int widthMeters, int heightMeters)
    {
        _width = widthMeters * 1000 / Cell;
        _height = heightMeters * 1000 / Cell;
        _cells = new SettlementUse[_width * _height];
    }

    internal void Fill(SettlementFrame frame, long halfU, long halfV, SettlementUse use) => Visit(frame, halfU, halfV, use, true);

    /// <summary>Whether a rectangle, or its centre, lies on ground with one of these uses or outside the map.</summary>
    internal bool Touches(SettlementFrame frame, long halfU, long halfV, SettlementUse use) =>
        (At(frame.X, frame.Z) & use) != 0 || Visit(frame, halfU, halfV, use, false);

    internal SettlementUse At(long x, long z) => x < 0 || z < 0 || x / Cell >= _width || z / Cell >= _height
        ? (SettlementUse)byte.MaxValue : _cells[z / Cell * _width + x / Cell];

    internal bool AnyAround(long x, long z, int radius, SettlementUse use)
    {
        long minX = Math.Max(0, (x - radius) / Cell), maxX = Math.Min(_width - 1, (x + radius) / Cell);
        long minZ = Math.Max(0, (z - radius) / Cell), maxZ = Math.Min(_height - 1, (z + radius) / Cell);
        for (long row = minZ; row <= maxZ; row++)
            for (long column = minX; column <= maxX; column++)
                if ((_cells[row * _width + column] & use) != 0) return true;
        return false;
    }

    private bool Visit(SettlementFrame frame, long halfU, long halfV, SettlementUse use, bool fill)
    {
        var (extentX, extentZ) = frame.Extent(halfU, halfV);
        long minX = Floor(frame.X - extentX), maxX = Floor(frame.X + extentX), minZ = Floor(frame.Z - extentZ), maxZ = Floor(frame.Z + extentZ);
        for (long row = minZ; row <= maxZ; row++)
            for (long column = minX; column <= maxX; column++)
            {
                var (u, v) = frame.ToLocal(column * Cell + Cell / 2, row * Cell + Cell / 2);
                if (Math.Abs(u) > halfU || Math.Abs(v) > halfV) continue;
                bool inside = column >= 0 && row >= 0 && column < _width && row < _height;
                if (fill) { if (inside) _cells[row * _width + column] |= use; }
                else if (!inside || (_cells[row * _width + column] & use) != 0) return true;
            }
        return false;
    }

    private static long Floor(long value) => value >= 0 ? value / Cell : (value - Cell + 1) / Cell;
}
