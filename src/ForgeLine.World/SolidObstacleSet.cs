using System.Numerics;

namespace ForgeLine.World;

/// <summary>Something solid that stands on the map at any angle.</summary>
/// <param name="Middle">Middle on the ground plan (x, z).</param>
/// <param name="Across">Unit direction of the first side on the ground plan.</param>
/// <param name="Half">Half the length of both sides.</param>
/// <param name="Bottom">Height of the lower edge.</param>
/// <param name="Top">Height of the upper edge.</param>
public readonly record struct SolidBox(Vector2 Middle, Vector2 Across, Vector2 Half, float Bottom, float Top)
{
    /// <summary>Everybody who stands upright looks and shoots over a box of this height.</summary>
    public const float LowMeters = 3;

    public Vector2 Ahead => new(-Across.Y, Across.X);
    public bool IsLow => Top - Bottom <= LowMeters;

    public bool Covers(float x, float z)
    {
        Vector2 local = ToLocal(new(x, z));
        return MathF.Abs(local.X) <= Half.X && MathF.Abs(local.Y) <= Half.Y;
    }

    /// <summary>Metres from the middle along the first and the second side.</summary>
    public Vector2 ToPlan(Vector2 point) => ToLocal(point);

    internal Vector2 ToLocal(Vector2 point)
    {
        Vector2 way = point - Middle;
        return new(Vector2.Dot(way, Across), Vector2.Dot(way, Ahead));
    }

    /// <summary>The part of the way at which a straight line enters the box, from 0 to 1.</summary>
    public bool TryEnter(Vector3 start, Vector3 end, out float entry)
    {
        Vector2 from = ToLocal(new(start.X, start.Z)), way = ToLocal(new(end.X, end.Z)) - from;
        float leaves = 1;
        entry = 0;
        return Clip(from.X, way.X, -Half.X, Half.X, ref entry, ref leaves) &&
            Clip(from.Y, way.Y, -Half.Y, Half.Y, ref entry, ref leaves) &&
            Clip(start.Y, end.Y - start.Y, Bottom, Top, ref entry, ref leaves);
    }

    private static bool Clip(float from, float way, float low, float high, ref float enters, ref float leaves)
    {
        if (MathF.Abs(way) < 1e-6f) return from >= low && from <= high;
        float first = (low - from) / way, second = (high - from) / way;
        enters = MathF.Max(enters, MathF.Min(first, second));
        leaves = MathF.Min(leaves, MathF.Max(first, second));
        return enters <= leaves;
    }
}

/// <summary>
/// The houses, rocks and buildings that stop sight and shots in this tick. It is derived from the map and the match and
/// never saved. A check only looks at the squares along its line.
/// </summary>
public sealed class SolidObstacleSet
{
    /// <summary>Height above the position of a unit at which it aims and is aimed at.</summary>
    public const float AimHeightMeters = 1.5f;

    private Layer _fixed = Layer.Empty, _built = Layer.Empty;

    /// <summary>Boxes that belong to the map. The list is a new one whenever anything has changed.</summary>
    public IReadOnlyList<SolidBox> Fixed => _fixed.Boxes;
    /// <summary>Boxes that players have built.</summary>
    public IReadOnlyList<SolidBox> Built => _built.Boxes;
    public bool IsEmpty => _fixed.Boxes.Length + _built.Boxes.Length == 0;

    public void SetFixed(IReadOnlyList<SolidBox> boxes) => _fixed = new([.. boxes]);

    /// <summary>Replaces the buildings of the players and returns whether anything changed.</summary>
    public bool SetBuilt(IReadOnlyList<SolidBox> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        if (_built.Boxes.AsSpan().SequenceEqual(boxes is List<SolidBox> list ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list) : [.. boxes])) return false;
        _built = new([.. boxes]);
        return true;
    }

    /// <summary>Whether something solid stands between two units. The buildings that they stand in do not count.</summary>
    /// <param name="start">Eye or weapon of the first unit.</param>
    /// <param name="end">The point on the second unit that it looks or aims at.</param>
    /// <param name="ducked">One of the two kneels or lies, so low walls count as well.</param>
    public bool Blocks(Vector3 start, Vector3 end, bool ducked = false) =>
        _fixed.Blocks(start, end, ducked) || _built.Blocks(start, end, ducked);

    /// <summary>The first place where a shot meets something high that it did not start in.</summary>
    /// <param name="part">The part of the way up to there, from 0 to 1.</param>
    public bool TryHit(Vector3 start, Vector3 end, out float part)
    {
        part = float.PositiveInfinity;
        _fixed.FindHit(start, end, ref part);
        _built.FindHit(start, end, ref part);
        return part <= 1;
    }

    /// <summary>The highest roof above a point on the ground.</summary>
    public bool TryRoof(float x, float z, out float height)
    {
        height = float.NegativeInfinity;
        _fixed.FindRoof(x, z, ref height);
        _built.FindRoof(x, z, ref height);
        return float.IsFinite(height);
    }

    // Never changed after it was made. The boxes of each square lie one after another.
    private sealed class Layer
    {
        private const float CellMeters = 32;
        internal static readonly Layer Empty = new([]);
        internal readonly SolidBox[] Boxes;
        private readonly int _firstX, _firstZ, _width, _depth;
        private readonly int[] _starts = [], _members = [];

        internal Layer(SolidBox[] boxes)
        {
            Boxes = boxes;
            if (boxes.Length == 0) return;
            var squares = new (int FromX, int FromZ, int ToX, int ToZ)[boxes.Length];
            int lastX = int.MinValue, lastZ = int.MinValue;
            _firstX = _firstZ = int.MaxValue;
            for (int i = 0; i < boxes.Length; i++)
            {
                Vector2 extent = Vector2.Abs(boxes[i].Across) * boxes[i].Half.X + Vector2.Abs(boxes[i].Ahead) * boxes[i].Half.Y;
                Vector2 low = boxes[i].Middle - extent, high = boxes[i].Middle + extent;
                squares[i] = (Cell(low.X), Cell(low.Y), Cell(high.X), Cell(high.Y));
                _firstX = Math.Min(_firstX, squares[i].FromX); lastX = Math.Max(lastX, squares[i].ToX);
                _firstZ = Math.Min(_firstZ, squares[i].FromZ); lastZ = Math.Max(lastZ, squares[i].ToZ);
            }
            _width = lastX - _firstX + 1; _depth = lastZ - _firstZ + 1;
            _starts = new int[_width * _depth + 1];
            foreach (var square in squares) ForEach(square, cell => _starts[cell + 1]++);
            for (int i = 1; i < _starts.Length; i++) _starts[i] += _starts[i - 1];
            _members = new int[_starts[^1]];
            var next = _starts[..^1];
            for (int i = 0; i < boxes.Length; i++) { int box = i; ForEach(squares[i], cell => _members[next[cell]++] = box); }
        }

        private void ForEach((int FromX, int FromZ, int ToX, int ToZ) square, Action<int> visit)
        {
            for (int z = square.FromZ; z <= square.ToZ; z++)
                for (int x = square.FromX; x <= square.ToX; x++) visit((z - _firstZ) * _width + x - _firstX);
        }

        private static int Cell(float meters) => (int)MathF.Floor(meters / CellMeters);

        private ReadOnlySpan<int> Members(int x, int z)
        {
            x -= _firstX; z -= _firstZ;
            if ((uint)x >= (uint)_width || (uint)z >= (uint)_depth) return default;
            int cell = z * _width + x;
            return _members.AsSpan(_starts[cell], _starts[cell + 1] - _starts[cell]);
        }

        internal bool Blocks(Vector3 start, Vector3 end, bool ducked)
        {
            if (Boxes.Length == 0) return false;
            var walk = new Walk(start, end);
            do
                foreach (int index in Members(walk.X, walk.Z))
                {
                    ref readonly SolidBox box = ref Boxes[index];
                    if ((ducked || !box.IsLow) && box.TryEnter(start, end, out _) && !box.Covers(start.X, start.Z) && !box.Covers(end.X, end.Z)) return true;
                }
            while (walk.Next());
            return false;
        }

        internal void FindHit(Vector3 start, Vector3 end, ref float part)
        {
            if (Boxes.Length == 0) return;
            var walk = new Walk(start, end);
            do
                foreach (int index in Members(walk.X, walk.Z))
                {
                    ref readonly SolidBox box = ref Boxes[index];
                    if (!box.IsLow && box.TryEnter(start, end, out float entry) && entry < part && !box.Covers(start.X, start.Z)) part = entry;
                }
            while (walk.Next());
        }

        internal void FindRoof(float x, float z, ref float height)
        {
            foreach (int index in Members(Cell(x), Cell(z)))
                if (Boxes[index].Covers(x, z)) height = MathF.Max(height, Boxes[index].Top);
        }

        /// <summary>Visits every square that a line touches, from its start to its end.</summary>
        private struct Walk
        {
            private readonly int _stepX, _stepZ;
            private readonly float _perX, _perZ;
            private float _nextX, _nextZ;
            private int _left;
            internal int X, Z;

            internal Walk(Vector3 start, Vector3 end)
            {
                X = Cell(start.X); Z = Cell(start.Z);
                float x = end.X - start.X, z = end.Z - start.Z;
                _left = Math.Abs(Cell(end.X) - X) + Math.Abs(Cell(end.Z) - Z);
                (_stepX, _perX, _nextX) = Axis(start.X, x, X);
                (_stepZ, _perZ, _nextZ) = Axis(start.Z, z, Z);
            }

            private static (int Step, float Per, float Next) Axis(float start, float way, int cell) =>
                way > 0 ? (1, CellMeters / way, ((cell + 1) * CellMeters - start) / way) :
                way < 0 ? (-1, -CellMeters / way, (cell * CellMeters - start) / way) : (0, 0, float.PositiveInfinity);

            internal bool Next()
            {
                if (_left-- <= 0) return false;
                if (_nextX <= _nextZ) { X += _stepX; _nextX += _perX; } else { Z += _stepZ; _nextZ += _perZ; }
                return true;
            }
        }
    }
}
