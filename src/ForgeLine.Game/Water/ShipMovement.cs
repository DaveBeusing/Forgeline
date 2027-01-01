using System.Numerics;
using System.Text.Json.Serialization;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>How a ship moves and how much water it needs. Ships gain speed slowly, turn in a curve and take a long way to stop.</summary>
public readonly record struct ShipMovement
{
    /// <summary>Water between the hull and the shore.</summary>
    public const float ShoreMarginMeters = 2;

    public ShipMovement(float maximumSpeed, float acceleration, float turnRateRadiansPerSecond, float lengthMeters, float beamMeters, float draftMeters, float heightMeters)
    {
        Require(maximumSpeed, nameof(maximumSpeed));
        Require(acceleration, nameof(acceleration));
        Require(turnRateRadiansPerSecond, nameof(turnRateRadiansPerSecond));
        Require(beamMeters, nameof(beamMeters));
        Require(lengthMeters - beamMeters, nameof(lengthMeters));
        Require(draftMeters, nameof(draftMeters));
        Require(heightMeters, nameof(heightMeters));
        MaximumSpeed = maximumSpeed;
        Acceleration = acceleration;
        TurnRateRadiansPerSecond = turnRateRadiansPerSecond;
        LengthMeters = lengthMeters;
        BeamMeters = beamMeters;
        DraftMeters = draftMeters;
        HeightMeters = heightMeters;
    }

    public float MaximumSpeed { get; }
    public float Acceleration { get; }

    /// <summary>At two fifths of the full speed and above. A slower ship turns more slowly.</summary>
    public float TurnRateRadiansPerSecond { get; }

    public float LengthMeters { get; }
    public float BeamMeters { get; }

    /// <summary>Depth of the hull below the surface.</summary>
    public float DraftMeters { get; }

    /// <summary>From the surface to the top of the mast. It decides whether the ship fits below a bridge.</summary>
    public float HeightMeters { get; }

    /// <summary>From its middle to the shore. Longer ships need more room, because their ends swing out in a bend.</summary>
    [JsonIgnore]
    public float ClearanceMeters => MathF.Max(BeamMeters / 2 + ShoreMarginMeters, LengthMeters / 6);

    /// <summary>From its middle to the shore where it can turn around on the spot.</summary>
    [JsonIgnore]
    public float TurningClearanceMeters => LengthMeters / 2 + ShoreMarginMeters;

    /// <summary>Distance between the places of two ships in a group.</summary>
    [JsonIgnore]
    public float SpacingMeters => LengthMeters + BeamMeters;

    private static void Require(float value, string name)
    {
        if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(name);
    }
}

public enum ShipStatus : byte
{
    Holding = 0,
    Moving = 1,

    /// <summary>Has an order, but a fallen bridge closes the way. It sails on when the bridge stands again.</summary>
    Blocked = 2,

    /// <summary>Drifts to a stop without fuel.</summary>
    OutOfFuel = 3
}

public readonly record struct ShipMovementState(
    Vector3 Velocity,
    float HeadingRadians,
    /// <summary>Along the keel. Negative while it goes astern.</summary>
    float Speed,
    ShipStatus Status,
    /// <summary>The course that it chose last. It keeps it for a few ticks.</summary>
    float CourseRadians,
    float CourseSpeed,
    /// <summary>How long it has not come forward although it wants to.</summary>
    int StalledTicks)
{
    public static ShipMovementState At(float headingRadians = 0)
    {
        float heading = GroundMovementState.NormalizeAngle(headingRadians);
        return new(Vector3.Zero, heading, 0, ShipStatus.Holding, heading, 0, 0);
    }
}

/// <summary>The way of a ship to the target of its order.</summary>
/// <param name="Target">The target that the way was made for.</param>
/// <param name="Goal">The place on the water that it goes to. Another ship may already lie at the target.</param>
/// <param name="Points">Empty while there is no way.</param>
/// <param name="Revision">The state of the bridges that the way was made for.</param>
public readonly record struct ShipRoute(Vector3 Target, Vector3 Goal, IReadOnlyList<Vector3> Points, int Next, int Revision);
