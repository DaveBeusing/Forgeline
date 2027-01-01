using System.Numerics;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public enum FlightHeight : byte
{
    Low = 0,
    High = 1
}

/// <summary>
/// How a unit flies. With a minimum speed of zero it hovers and moves in every direction. Above zero it always
/// flies forward, turns in a circle and waits by circling.
/// </summary>
public readonly record struct AirMovement
{
    /// <summary>Nothing flies lower above the ground. Every tree, building and bridge stays below this.</summary>
    public const float MinimumClearanceMeters = 40.0f;

    public AirMovement(
        float maximumSpeed,
        float minimumSpeed,
        float acceleration,
        float turnRateRadiansPerSecond,
        float climbRate,
        float radius,
        float separationMeters,
        float lowHeightMeters,
        float highHeightMeters,
        double fuelPerSecond)
    {
        Require(maximumSpeed > 0.0f, maximumSpeed, nameof(maximumSpeed));
        Require(minimumSpeed >= 0.0f && minimumSpeed <= maximumSpeed, minimumSpeed, nameof(minimumSpeed));
        Require(acceleration > 0.0f, acceleration, nameof(acceleration));
        Require(turnRateRadiansPerSecond > 0.0f, turnRateRadiansPerSecond, nameof(turnRateRadiansPerSecond));
        // It has to keep up with the rise of the flight surface at full speed.
        Require(climbRate >= maximumSpeed * 0.25f, climbRate, nameof(climbRate));
        Require(radius > 0.0f, radius, nameof(radius));
        Require(separationMeters >= radius * 2.0f, separationMeters, nameof(separationMeters));
        Require(lowHeightMeters >= MinimumClearanceMeters, lowHeightMeters, nameof(lowHeightMeters));
        Require(highHeightMeters >= lowHeightMeters, highHeightMeters, nameof(highHeightMeters));
        if (!double.IsFinite(fuelPerSecond) || fuelPerSecond < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(fuelPerSecond));
        }

        MaximumSpeed = maximumSpeed;
        MinimumSpeed = minimumSpeed;
        Acceleration = acceleration;
        TurnRateRadiansPerSecond = turnRateRadiansPerSecond;
        ClimbRate = climbRate;
        Radius = radius;
        SeparationMeters = separationMeters;
        LowHeightMeters = lowHeightMeters;
        HighHeightMeters = highHeightMeters;
        FuelPerSecond = fuelPerSecond;
    }

    /// <summary>A load on the rope lowers it.</summary>
    public float MaximumSpeed { get; init; }

    public float MinimumSpeed { get; }

    public float Acceleration { get; }

    public float TurnRateRadiansPerSecond { get; }

    public float ClimbRate { get; }

    public float Radius { get; }

    public float SeparationMeters { get; }

    public float LowHeightMeters { get; }

    public float HighHeightMeters { get; }

    public double FuelPerSecond { get; }

    /// <summary>Distance at which units on the ground hear it. Zero for quiet drones.</summary>
    public float NoiseRangeMeters { get; init; }

    /// <summary>Eyes find it only from this close. Zero for units that are as easy to see as any other.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float SightingRangeMeters { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Hovers => MinimumSpeed <= 0.0f;

    /// <summary>Radius of the tightest circle at full speed. Zero for units that hover.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float TurningRadiusMeters => Hovers ? 0.0f : MaximumSpeed / TurnRateRadiansPerSecond;

    /// <summary>Distance that targets keep from the border, so that the way there and the turn back stay on the map.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float BorderMeters => SeparationMeters + 3.0f * TurningRadiusMeters;

    public float HeightOf(FlightHeight height) =>
        height == FlightHeight.High ? HighHeightMeters : LowHeightMeters;

    private static void Require(bool valid, float value, string parameterName)
    {
        if (!valid || !float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }
}

public enum FlightStatus : byte
{
    /// <summary>Hovers or circles without an order.</summary>
    Holding = 0,
    Moving = 1,

    /// <summary>Flies home, because the fuel is only just enough for the way.</summary>
    Returning = 2,

    /// <summary>Has no fuel and sinks to the ground.</summary>
    Sinking = 3,

    /// <summary>Stands on the ground, without fuel or after a landing.</summary>
    Down = 4,

    /// <summary>Goes down to a place on purpose.</summary>
    Landing = 5,

    /// <summary>An attack drone comes down on its target.</summary>
    Diving = 6
}

public readonly record struct AirMovementState(
    Vector3 Velocity,
    float HeadingRadians,
    FlightStatus Status,
    FlightHeight Height,
    /// <summary>Steps above the ordered height that keep the unit clear of others.</summary>
    int Layer,
    /// <summary>The place where the unit waits, or around which it circles.</summary>
    Vector3 HoldPoint,
    SimulationTick ObservedOrderTick)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAirborne => Status != FlightStatus.Down;

    public static AirMovementState At(Vector3 position, float headingRadians = 0.0f) =>
        new(Vector3.Zero, GroundMovementState.NormalizeAngle(headingRadians), FlightStatus.Holding,
            FlightHeight.Low, 0, position, SimulationTick.Zero);
}

/// <summary>Where a flying unit goes when its fuel runs low.</summary>
public readonly record struct AirHome(Vector3 Position);

/// <summary>A unit that hovers goes down here and stays on the ground. The place may move while it does.</summary>
public readonly record struct LandingOrder(Vector3 Place)
{
    /// <summary>The nose turns this way before it touches down.</summary>
    public float? Heading { get; init; }

    /// <summary>It lands at the height of the place, which is the deck of a building.</summary>
    public bool OnDeck { get; init; }

    /// <summary>It stops at this height above sea level and hovers there instead of landing.</summary>
    public float? HoverHeight { get; init; }
}

/// <summary>The speed that a flying or sailing group keeps, so that its members arrive together.</summary>
public readonly record struct FlightPace(float MetersPerSecond);
