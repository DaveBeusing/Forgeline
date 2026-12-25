using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Navigation;

/// <summary>
/// Thin posts, such as the feet of a conveyor. A post is far narrower than a cell. Its cell stays open when vehicles
/// can pass beside it; they then aim for a crossing point away from the posts instead of the cell centre. A step
/// between two cells is closed when the way between their points runs too close to a post.
/// </summary>
public sealed class NavigationPosts
{
    /// <summary>Smaller cells show the gap between posts themselves, so there posts block the cells they touch.</summary>
    public const float MinimumCellMeters = 8;

    /// <summary>Free way that the widest vehicle needs on each side, measured from the middle of a post.</summary>
    public const float PassageMeters = 5;

    /// <summary>A crossing point does not move farther from a post than this, so that it stays close to the cell centre.</summary>
    private const float PreferredMeters = 7;

    private readonly int _width;
    private readonly int _height;
    private readonly float _cellSize;
    private readonly Vector2 _origin;
    private readonly Dictionary<int, List<Vector2>> _postsByCell = [];
    private readonly Dictionary<int, Vector2> _points = [];
    private readonly Dictionary<int, byte> _closedSteps = [];

    private NavigationPosts(Vector2 origin, int width, int height, float cellSize)
    {
        _origin = origin;
        _width = width;
        _height = height;
        _cellSize = cellSize;
    }

    internal static NavigationPosts Create(Vector2 origin, int width, int height, float cellSize,
        IReadOnlyList<AxisAlignedBounds> posts, bool[] blocked)
    {
        var result = new NavigationPosts(origin, width, height, cellSize);
        var near = new SortedSet<int>();
        foreach (AxisAlignedBounds post in posts)
        {
            var center = new Vector2(post.Center.X, post.Center.Z);
            int x = (int)MathF.Floor((center.X - origin.X) / cellSize), z = (int)MathF.Floor((center.Y - origin.Y) / cellSize);
            if ((uint)x >= (uint)width || (uint)z >= (uint)height) continue;
            int index = z * width + x;
            if (!result._postsByCell.TryGetValue(index, out List<Vector2>? cell)) result._postsByCell[index] = cell = [];
            cell.Add(center);
            for (int nearZ = Math.Max(0, z - 1); nearZ <= Math.Min(height - 1, z + 1); nearZ++)
                for (int nearX = Math.Max(0, x - 1); nearX <= Math.Min(width - 1, x + 1); nearX++)
                    near.Add(nearZ * width + nearX);
        }

        foreach (int index in near)
        {
            if (blocked[index]) continue;
            if (!result.TryFindPoint(index, out Vector2 point)) blocked[index] = true;
            else if (point != result.Center(index)) result._points[index] = point;
        }
        foreach (int index in near) result.CloseSteps(index);
        return result;
    }

    /// <summary>The point that vehicles aim for in a cell, if it is not the cell centre.</summary>
    internal bool TryGetPoint(int index, out Vector2 point) => _points.TryGetValue(index, out point);

    /// <summary>Whether the way between the points of two neighbouring cells runs too close to a post.</summary>
    internal bool Blocks(NavigationCellCoordinate from, NavigationCellCoordinate to) =>
        _closedSteps.TryGetValue(from.Z * _width + from.X, out byte closed) &&
            (closed & Direction(to.X - from.X, to.Z - from.Z)) != 0 ||
        // The other cell knows posts that this one does not see.
        _closedSteps.TryGetValue(to.Z * _width + to.X, out closed) &&
            (closed & Direction(from.X - to.X, from.Z - to.Z)) != 0;

    internal static float DistanceToSegment(Vector2 position, Vector2 from, Vector2 to, out float along)
    {
        Vector2 way = to - from;
        float length = way.LengthSquared();
        along = length == 0 ? 0 : Math.Clamp(Vector2.Dot(position - from, way) / length, 0, 1);
        return Vector2.Distance(position, from + way * along);
    }

    private bool TryFindPoint(int index, out Vector2 best)
    {
        Vector2 center = Center(index);
        List<Vector2> posts = PostsAround(index);
        best = center;
        if (posts.TrueForAll(post => Vector2.Distance(post, center) >= PreferredMeters) && WaysThrough(center, posts) == 2) return true;

        int reach = (int)MathF.Ceiling(_cellSize * 0.5f) - 1;
        var bestRank = (Clearance: float.NegativeInfinity, Ways: 0, Shift: 0f);
        for (int z = -reach; z <= reach; z++)
            for (int x = -reach; x <= reach; x++)
            {
                Vector2 candidate = center + new Vector2(x, z);
                float clearance = PreferredMeters;
                foreach (Vector2 post in posts) clearance = MathF.Min(clearance, Vector2.Distance(post, candidate));
                if (clearance < bestRank.Clearance) continue;
                // Among equally free points, prefer one that leads straight through the cell, between two posts.
                var rank = (Clearance: clearance, Ways: WaysThrough(candidate, posts), Shift: -new Vector2(x, z).LengthSquared());
                if (rank.CompareTo(bestRank) <= 0) continue;
                bestRank = rank;
                best = candidate;
            }
        return bestRank.Clearance >= PassageMeters;
    }

    /// <summary>In how many directions, along X and along Z, a straight way leads through the point to both neighbours.</summary>
    private int WaysThrough(Vector2 point, List<Vector2> posts)
    {
        bool Open(float x, float z) => posts.TrueForAll(post =>
            DistanceToSegment(post, point - new Vector2(x, z) * _cellSize, point + new Vector2(x, z) * _cellSize, out _) >= PassageMeters);
        return (Open(1, 0) ? 1 : 0) + (Open(0, 1) ? 1 : 0);
    }

    private void CloseSteps(int index)
    {
        List<Vector2> posts = PostsAround(index);
        Vector2 from = Point(index);
        int cellX = index % _width, cellZ = index / _width;
        byte closed = 0;
        for (int z = Math.Max(0, cellZ - 1); z <= Math.Min(_height - 1, cellZ + 1); z++)
            for (int x = Math.Max(0, cellX - 1); x <= Math.Min(_width - 1, cellX + 1); x++)
            {
                if (x == cellX && z == cellZ) continue;
                Vector2 to = Point(z * _width + x);
                foreach (Vector2 post in posts)
                    if (DistanceToSegment(post, from, to, out _) < PassageMeters)
                    {
                        closed |= Direction(x - cellX, z - cellZ);
                        break;
                    }
            }
        if (closed != 0) _closedSteps[index] = closed;
    }

    private List<Vector2> PostsAround(int index)
    {
        var result = new List<Vector2>();
        int cellX = index % _width, cellZ = index / _width;
        for (int z = Math.Max(0, cellZ - 1); z <= Math.Min(_height - 1, cellZ + 1); z++)
            for (int x = Math.Max(0, cellX - 1); x <= Math.Min(_width - 1, cellX + 1); x++)
                if (_postsByCell.TryGetValue(z * _width + x, out List<Vector2>? posts)) result.AddRange(posts);
        return result;
    }

    private Vector2 Point(int index) => _points.TryGetValue(index, out Vector2 point) ? point : Center(index);

    private Vector2 Center(int index) =>
        _origin + new Vector2(index % _width + 0.5f, index / _width + 0.5f) * _cellSize;

    // One bit for each of the eight neighbours.
    private static byte Direction(int x, int z)
    {
        int slot = (z + 1) * 3 + x + 1;
        return (byte)(1 << (slot > 4 ? slot - 1 : slot));
    }
}
