namespace ForgeLine.Combat;

/// <summary>What a shell does to enemies in flight around the place where it bursts.</summary>
public sealed record AirBurst
{
    /// <param name="radiusMeters">Beyond this distance nothing happens.</param>
    /// <param name="edgeFraction">Part of the damage that is left at the radius.</param>
    public AirBurst(float radiusMeters, float edgeFraction)
    {
        if (!float.IsFinite(radiusMeters) || radiusMeters is <= 0.0f or > 32.0f)
            throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (!(edgeFraction is > 0.0f and <= 1.0f)) throw new ArgumentOutOfRangeException(nameof(edgeFraction));
        RadiusMeters = radiusMeters;
        EdgeFraction = edgeFraction;
    }

    public float RadiusMeters { get; }

    public float EdgeFraction { get; }

    public DamagePayload At(in DamagePayload damage, float distanceMeters) => distanceMeters > RadiusMeters
        ? default
        : new DamagePayload(damage.Amount * (1.0 - (1.0 - EdgeFraction) * distanceMeters / RadiusMeters));
}
