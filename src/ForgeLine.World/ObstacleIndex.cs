namespace ForgeLine.World;

/// <summary>Finds the boxes near a place without looking at all of them. A real city has a hundred thousand.</summary>
public sealed class ObstacleIndex
{
    private const float SquareMeters = 32;
    private readonly AxisAlignedBounds[] _boxes;
    private readonly int _firstX, _firstZ, _width, _depth;
    // The numbers of the boxes of each square lie one after another, in the order of the boxes.
    private readonly int[] _starts = [], _members = [];

    /// <param name="boxes">Stays the property of the index and must not change any more.</param>
    public ObstacleIndex(AxisAlignedBounds[] boxes)
    {
        _boxes = boxes ?? throw new ArgumentNullException(nameof(boxes));
        if (boxes.Length == 0) return;
        _firstX = _firstZ = int.MaxValue;
        int lastX = int.MinValue, lastZ = int.MinValue;
        foreach (ref readonly AxisAlignedBounds box in boxes.AsSpan())
        {
            _firstX = Math.Min(_firstX, Square(box.Minimum.X)); lastX = Math.Max(lastX, Square(box.Maximum.X));
            _firstZ = Math.Min(_firstZ, Square(box.Minimum.Z)); lastZ = Math.Max(lastZ, Square(box.Maximum.Z));
        }

        (_width, _depth) = (lastX - _firstX + 1, lastZ - _firstZ + 1);
        _starts = new int[checked(_width * _depth + 1)];
        foreach (ref readonly AxisAlignedBounds box in boxes.AsSpan())
            for (int z = Square(box.Minimum.Z); z <= Square(box.Maximum.Z); z++)
                for (int x = Square(box.Minimum.X); x <= Square(box.Maximum.X); x++) _starts[(z - _firstZ) * _width + x - _firstX + 1]++;
        for (int square = 1; square < _starts.Length; square++) _starts[square] += _starts[square - 1];
        _members = new int[_starts[^1]];
        int[] next = _starts[..^1];
        for (int index = 0; index < boxes.Length; index++)
        {
            ref readonly AxisAlignedBounds box = ref boxes[index];
            for (int z = Square(box.Minimum.Z); z <= Square(box.Maximum.Z); z++)
                for (int x = Square(box.Minimum.X); x <= Square(box.Maximum.X); x++) _members[next[(z - _firstZ) * _width + x - _firstX]++] = index;
        }
    }

    public ReadOnlySpan<AxisAlignedBounds> Boxes => _boxes;

    /// <summary>The numbers of all boxes that touch this area, and of some more around it. A long box can come more than once.</summary>
    public Candidates Near(float left, float bottom, float right, float top) => new(this, left, bottom, right, top);

    private static int Square(float meters) => (int)MathF.Floor(meters / SquareMeters);

    public ref struct Candidates
    {
        private readonly ObstacleIndex _index;
        private readonly int _left, _right, _top;
        private int _x, _z;
        private ReadOnlySpan<int> _square;
        private int _next;

        internal Candidates(ObstacleIndex index, float left, float bottom, float right, float top)
        {
            _index = index;
            // Clamped before the conversion, so an area far outside stays a small one.
            _left = Clamp(left, index._firstX, index._width);
            _right = Clamp(right, index._firstX, index._width);
            _top = Clamp(top, index._firstZ, index._depth);
            _x = _left - 1;
            _z = Clamp(bottom, index._firstZ, index._depth);
            _square = default;
            _next = 0;
        }

        public int Current { get; private set; }

        public readonly Candidates GetEnumerator() => this;

        public bool MoveNext()
        {
            while (_next == _square.Length)
            {
                if (_index._boxes.Length == 0) return false;
                if (++_x > _right) { _x = _left; _z++; }
                if (_z > _top) return false;
                int square = _z * _index._width + _x;
                _square = _index._members.AsSpan(_index._starts[square], _index._starts[square + 1] - _index._starts[square]);
                _next = 0;
            }

            Current = _square[_next++];
            return true;
        }

        private static int Clamp(float meters, int first, int count) => (int)Math.Clamp(MathF.Floor(meters / SquareMeters) - first, 0, Math.Max(0, count - 1));
    }
}
