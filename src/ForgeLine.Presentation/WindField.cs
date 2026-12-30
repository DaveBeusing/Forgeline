using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>One wind for everything: clouds, trees, grass, smoke and dust. Gusts and clouds travel with it at the same speed.</summary>
public static class WindField
{
    public const float SpeedMetersPerSecond = 14;
    /// <summary>Plants repeat their movement after this time, so a gust is this long too.</summary>
    internal const float GustSeconds = 8;
    private const float GustMeters = SpeedMetersPerSecond * GustSeconds;

    /// <summary>Where the wind blows to.</summary>
    public static Vector3 Direction { get; } = Vector3.Normalize(new(3.2f, 0, 1.4f));
    /// <summary>Plants bend around this axis, so their tops lean where the wind blows to.</summary>
    internal static Vector3 BendAxis { get; } = new(Direction.Z, 0, -Direction.X);

    /// <summary>How late a gust arrives, as an angle. Its front is not straight. Ground cover uses the same formula.</summary>
    internal static float Phase(Vector3 position)
    {
        float along = position.X * Direction.X + position.Z * Direction.Z, across = position.X * Direction.Z - position.Z * Direction.X;
        return .9f * MathF.Sin(across * .021f + along * .004f) - along * (MathF.Tau / GustMeters);
    }

    /// <summary>How far the clouds have moved, in shares of the cloud map.</summary>
    internal static Vector2 CloudOffset(double seconds)
    {
        double share = seconds * SpeedMetersPerSecond / GraphicsCloudFrame.TileMeters;
        return new(Wrap(share * Direction.X), Wrap(share * Direction.Z));

        static float Wrap(double value)
        {
            float part = (float)(value - Math.Floor(value));
            return part < 1 ? part : 0;
        }
    }
}
