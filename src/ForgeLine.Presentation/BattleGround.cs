using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Free places on both sides of a front that runs across the picture.</summary>
internal sealed class BattleGround
{
    private const float NoMansLandMeters = 9, SmallestRockMeters = .6f;
    private static readonly Vector2 Across = Vector2.Normalize(new(1, -1)), Ahead = Vector2.Normalize(new(1, 1));
    private readonly MatchRuntime _match;
    private readonly AxisAlignedBounds[] _obstacles;
    private readonly (Vector2 Position, float Radius)[] _rocks = [];
    private readonly List<(Vector2 Position, float Radius)> _used = [];
    private uint _state;

    /// <param name="scenery">Plants and rocks of the map. Nothing is placed inside its rocks.</param>
    internal BattleGround(MatchRuntime match, Vector2 target, uint seed, ChunkDecorationSnapshot? scenery = null)
    {
        _match = match;
        _state = seed * 0x9E37_79B9;
        Target = Height(target);
        _obstacles = [.. match.Battlefield.StaticNavigationObstacles.Where(o => o.Maximum.X > target.X - 400 && o.Minimum.X < target.X + 400 &&
            o.Maximum.Z > target.Y - 400 && o.Minimum.Z < target.Y + 400)];
        if (scenery is not null)
            _rocks = [.. scenery.Chunks.Where(c => c.Bounds.Maximum.X > target.X - 400 && c.Bounds.Minimum.X < target.X + 400 && c.Bounds.Maximum.Z > target.Y - 400 && c.Bounds.Minimum.Z < target.Y + 400)
                .SelectMany(c => c.Instances.Where(i => i.Classification == ScatterClassification.Rock).Select(i => c.Transform(i)))
                .Select(t => (new Vector2(t.PositionMeters.X, t.PositionMeters.Z), MathF.Max(t.SizeMeters.X, t.SizeMeters.Z) * .5f)).Where(t => t.Item2 > SmallestRockMeters)];
    }

    internal Vector3 Target { get; }

    internal static Vector3 Forward(bool own) => new Vector3(Ahead.X, 0, Ahead.Y) * (own ? 1 : -1);

    internal Quaternion Facing(bool own, float spread = 0) => Quaternion.CreateFromAxisAngle(Vector3.UnitY,
        MathF.PI * (own ? .25f : 1.25f) + (Next() - .5f) * 2 * spread);

    /// <summary>A place at the given distance along the front and behind it. It moves along until it is free.</summary>
    internal Vector3 Place(bool own, float along, float behind, float clearance)
    {
        for (int step = 0; step < 40; step++)
            if (TryUse(own, along, behind + step * 2, clearance, out Vector3 position)) return position;
        throw new InvalidOperationException("The battle has no free place for its field works.");
    }

    /// <summary>A random free place. Most lie near the middle of the front.</summary>
    internal Vector3 Scatter(bool own, float width, float depth, float clearance)
    {
        for (int attempt = 0; attempt < 4_000; attempt++)
        {
            // A crowded front grows instead of failing.
            float growth = 1 + attempt / 1_000f;
            float along = (Next() + Next() - 1) * width * growth, behind = NoMansLandMeters + Next() * Next() * depth * growth;
            if (TryUse(own, along, behind, clearance, out Vector3 position)) return position;
        }
        throw new InvalidOperationException("The battle has no free place left.");
    }

    /// <summary>A free place within 25 m of another one, or null if there is none.</summary>
    internal Vector3? Beside(Vector3 place, float clearance)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            (float sine, float cosine) = MathF.SinCos(Next() * MathF.Tau);
            if (TryUse(new Vector2(place.X, place.Z) + new Vector2(sine, cosine) * (2 * clearance + Next() * 18), clearance, out Vector3 position)) return position;
        }
        return null;
    }

    private bool TryUse(bool own, float along, float behind, float clearance, out Vector3 position) =>
        TryUse(new Vector2(Target.X, Target.Z) + Across * along - Ahead * (own ? behind : -behind), clearance, out position);

    /// <summary>Takes one exact place if nothing stands there.</summary>
    internal bool TryUse(Vector2 point, float clearance, out Vector3 position)
    {
        position = default;
        if (!_match.Terrain.TrySampleHeight(point.X, point.Y, out _)) return false;
        if (clearance > 0)
        {
            foreach (AxisAlignedBounds o in _obstacles)
                if (point.X > o.Minimum.X - clearance && point.X < o.Maximum.X + clearance &&
                    point.Y > o.Minimum.Z - clearance && point.Y < o.Maximum.Z + clearance) return false;
            foreach (var (other, radius) in _used)
                if (Vector2.Distance(other, point) < radius + clearance) return false;
            foreach (var (rock, radius) in _rocks)
                if (Vector2.Distance(rock, point) < radius + clearance) return false;
            _used.Add((point, clearance));
        }
        position = Height(point);
        return true;
    }

    private Vector3 Height(Vector2 point) => _match.Terrain.TrySampleHeight(point.X, point.Y, out float height)
        ? new(point.X, height, point.Y) : throw new InvalidOperationException("The battle lies outside the terrain.");

    private float Next()
    {
        _state ^= _state << 13; _state ^= _state >> 17; _state ^= _state << 5;
        return (_state & 0xFFFF) / 65536f;
    }
}
