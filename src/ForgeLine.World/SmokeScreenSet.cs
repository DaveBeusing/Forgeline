using System.Numerics;

namespace ForgeLine.World;

/// <summary>
/// The smoke that blocks sight during one simulation tick. Like authored screens it has no height and does not
/// matter within <see cref="TacticalAreaSet.CloseVisualRangeMeters"/>.
/// </summary>
public sealed class SmokeScreenSet
{
    /// <summary>Clouds that can exist at once. It bounds the cost of every sight check.</summary>
    public const int MaximumClouds = 64;

    private readonly Vector3[] _clouds = new Vector3[MaximumClouds]; // X, Z and squared radius

    public int Count { get; private set; }

    public void Clear() => Count = 0;

    public bool TryAdd(Vector3 center, float radiusMeters)
    {
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Z)) throw new ArgumentOutOfRangeException(nameof(center));
        if (!float.IsFinite(radiusMeters) || radiusMeters <= 0) throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (Count == MaximumClouds) return false;
        _clouds[Count++] = new(center.X, center.Z, radiusMeters * radiusMeters);
        return true;
    }

    /// <summary>Whether a point lies in a cloud, seen from above.</summary>
    public bool Contains(Vector3 position)
    {
        foreach (Vector3 cloud in _clouds.AsSpan(0, Count))
        {
            float x = cloud.X - position.X, z = cloud.Y - position.Z;
            if (x * x + z * z <= cloud.Z) return true;
        }
        return false;
    }

    public bool BlocksVisual(Vector3 source, Vector3 target)
    {
        if (Count == 0) return false;
        float dx = target.X - source.X, dz = target.Z - source.Z;
        float lengthSquared = dx * dx + dz * dz;
        if (lengthSquared <= TacticalAreaSet.CloseVisualRangeMeters * TacticalAreaSet.CloseVisualRangeMeters) return false;
        foreach (Vector3 cloud in _clouds.AsSpan(0, Count))
        {
            float x = cloud.X - source.X, z = cloud.Y - source.Z;
            float along = Math.Clamp((x * dx + z * dz) / lengthSquared, 0, 1);
            x -= along * dx;
            z -= along * dz;
            if (x * x + z * z <= cloud.Z) return true;
        }
        return false;
    }
}
