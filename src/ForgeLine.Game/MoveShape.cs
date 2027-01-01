using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>
/// What a dragged or reversing order adds to a plain move. A width above zero deploys a group in a line
/// that is centered on the destination and faces the heading.
/// </summary>
public readonly record struct MoveShape(float? HeadingRadians = null, float WidthMeters = 0, bool Reverse = false)
{
    public const float MaximumWidthMeters = 400;

    /// <summary>The building that infantry enters at the destination. Absent for plain orders, so that existing replays keep their exact text.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GarrisonPlace? Enter { get; init; }

    /// <summary>The infantry enters although enemies hold the building, and fights them inside.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Assault { get; init; }

    /// <summary>Squads get into vehicles, or vehicles let them out at the destination.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public TransportOrder Transport { get; init; }

    /// <summary>What transport helicopters bring to the place.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public CargoLoad Load { get; init; }

    /// <summary>The vehicle that all squads get into. Without it every squad takes the nearest one with a free place.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? Vehicle { get; init; }

    /// <summary>Damaged squads go to the nearest place that sends new soldiers.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reinforce { get; init; }

    /// <summary>Engineers remove this wire or minefield and what lies next to it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? Clear { get; init; }

    /// <summary>Units build or repair this field defence and what lies next to it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? Work { get; init; }

    /// <summary>Engineers put nets over the position instead.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Camouflage { get; init; }

    /// <summary>Engineers take this wreck apart and go on with the wrecks near it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? Recover { get; init; }

    /// <summary>The units stay with this unit and its group. Absent for plain orders, so that existing replays keep their exact text.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? Protect { get; init; }

    /// <summary>The units look for light targets around the goal until they get another order.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hunt { get; init; }

    /// <summary>A task for drones, or for the teams that start them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DroneOrderKind Drone { get; init; }

    /// <summary>The unit that a drone follows.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? DroneTarget { get; init; }

    /// <summary>A task for aircraft. With a heading they attack along it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public FlightOrderKind Flight { get; init; }

    /// <summary>Whom aircraft attack or escort.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityId? FlightTarget { get; init; }

    private bool IsFlightValid => Flight == FlightOrderKind.None ? FlightTarget is null
        : Enum.IsDefined(Flight) && Flight != FlightOrderKind.Intercept && FlightTarget is not { IsValid: false } && HeadingRadians.HasValue == (Flight == FlightOrderKind.AttackRun) &&
            (FlightTarget is null ? Flight != FlightOrderKind.Escort : Flight is FlightOrderKind.Strike or FlightOrderKind.Escort) &&
            this == new MoveShape(HeadingRadians) { Flight = Flight, FlightTarget = FlightTarget };

    public bool IsValid => IsFlightValid &&
        (Recover is not { } wreck || wreck.IsValid && this == new MoveShape { Recover = Recover }) &&
        (!Hunt || Protect is null && Enter is null && Transport == TransportOrder.None && !Reinforce && Clear is null && Work is null && !Reverse) &&
        Enum.IsDefined(Drone) && (Drone == DroneOrderKind.Follow) == (DroneTarget is { IsValid: true }) && (Drone == DroneOrderKind.Follow || DroneTarget is null) &&
        (Protect is not { } unit || unit.IsValid && !HeadingRadians.HasValue && !Reverse) &&
        (!HeadingRadians.HasValue || float.IsFinite(HeadingRadians.Value)) &&
        float.IsFinite(WidthMeters) && WidthMeters is >= 0 and <= MaximumWidthMeters &&
        (WidthMeters == 0 || HeadingRadians.HasValue) && Enter is not { IsValid: false } && (!Assault || Enter is { IsHouse: true }) &&
        Enum.IsDefined(Transport) && Enum.IsDefined(Load) && (Load == default || Transport == TransportOrder.Deliver) && (Transport == TransportOrder.None || Enter is null) && (!Reinforce || Transport == TransportOrder.None && Enter is null) &&
        (Work is { } place ? place.IsValid && !Reinforce && Transport == TransportOrder.None && Enter is null && Clear is null : !Camouflage) && (Clear is not { } obstacle || obstacle.IsValid && !Reinforce && Transport == TransportOrder.None && Enter is null) && (Vehicle is not { } vehicle || vehicle.IsValid && Transport == TransportOrder.Board);

    public static Vector3 Forward(float headingRadians) => new(MathF.Sin(headingRadians), 0, MathF.Cos(headingRadians));

    public static float Heading(Vector3 direction) => MathF.Atan2(direction.X, direction.Z);
}

/// <summary>Turns a unit on the spot after its move. It waits while the unit still travels.</summary>
public readonly record struct ArrivalFacing(float HeadingRadians, int BlockedTicks = 0)
{
    public const float ToleranceRadians = MathF.PI / 180;
    /// <summary>A neighbor can block the turn. The unit then keeps its heading, so that queued orders continue.</summary>
    public const int MaximumBlockedTicks = 100;
}

/// <summary>Drives a vehicle backwards while its hull stays within the front armor arc of the original heading.</summary>
public readonly record struct ReverseMovement(float HeadingRadians)
{
    public const float SpeedFactor = 0.5f;
    public const float MaximumDistanceMeters = 80;
    /// <summary>Equals half of the front arc in <see cref="ForgeLine.Combat.ArmorFacing"/>.</summary>
    public const float MaximumHullTurnRadians = MathF.PI / 4;
    /// <summary>Beyond this angle the vehicle cannot back up to its target and drives there normally.</summary>
    public const float AbandonAngleRadians = MathF.PI / 3;
    public const float PrecisionRangeMeters = 4;
    public const int MaximumBlockedTicks = 40;

    /// <summary>Only a target behind the vehicle can be reached in reverse.</summary>
    public static bool CanReach(Vector3 position, float headingRadians, Vector3 target) =>
        RearAngle(position, headingRadians, target) <= MaximumHullTurnRadians;

    /// <summary>Angle between the rear of the vehicle and the direction to the target.</summary>
    public static float RearAngle(Vector3 position, float headingRadians, Vector3 target)
    {
        Vector3 away = position - target;
        return away.X * away.X + away.Z * away.Z <= 0.0001f ? 0
            : MathF.Abs(GroundMovementState.NormalizeAngle(MoveShape.Heading(away) - headingRadians));
    }

    /// <summary>Shortens the move to the maximum distance.</summary>
    public static Vector3 Limit(Vector3 origin, Vector3 target)
    {
        float x = target.X - origin.X, z = target.Z - origin.Z;
        float distance = MathF.Sqrt(x * x + z * z);
        return distance <= MaximumDistanceMeters ? target : Vector3.Lerp(origin, target, MaximumDistanceMeters / distance);
    }

    /// <summary>Infantry turns freely, and logistics trucks belong to their own routing.</summary>
    public static bool Supports(NavigationMovementClass movementClass, UnitRole roles) =>
        movementClass != NavigationMovementClass.Infantry && !roles.Has(UnitRole.Truck);

    internal static bool Supports(EntityRegistry entities, EntityId entity) =>
        entities.TryGetComponent(entity, out NavigationAgent agent) &&
        Supports(agent.Capabilities.MovementClass, entities.TryGetComponent(entity, out UnitIdentity identity) ? identity.Roles : default);
}

/// <summary>Facing and width that a movement group takes up at its destination.</summary>
public readonly record struct MovementGroupShape(float HeadingRadians, float WidthMeters, bool Reverse);

/// <summary>
/// The place of one unit in a shaped group. It is fixed with the order, so a lost or detached unit
/// leaves a gap instead of shifting the line that the player drew.
/// </summary>
public readonly record struct FormationPlace(Vector3 Position);

internal static class MoveShapeState
{
    /// <summary>Every new order replaces the facing and reverse intent of the previous one.</summary>
    public static void Clear(SimulationContext context, EntityId entity)
    {
        TacticalCommandUtilities.RemoveIfPresent<ArrivalFacing>(context, entity);
        TacticalCommandUtilities.RemoveIfPresent<FormationPlace>(context, entity);
        TacticalCommandUtilities.RemoveIfPresent<FlightPace>(context, entity);
        EndReverse(context, entity);
    }

    public static void Measure(SimulationContext context, IReadOnlyList<EntityId> units, out float radius, out float bodyRadius)
    {
        radius = bodyRadius = 0;
        for (int index = 0; index < units.Count; index++)
        {
            radius = MathF.Max(radius, context.Entities.GetComponent<GroundMovement>(units[index]).Radius);
            bodyRadius = MathF.Max(bodyRadius, FormationLayout.BodyRadius(context.Entities.GetComponent<WorldTransform>(units[index]).Scale));
        }
        bodyRadius = MathF.Max(bodyRadius, radius);
    }

    public static void EndReverse(SimulationContext context, EntityId entity)
    {
        if (!context.Entities.HasComponent<ReverseMovement>(entity)) return;
        context.Entities.RemoveComponent<ReverseMovement>(entity);
        // Speed is measured along the hull. Without a stop the vehicle would jump from backwards to forwards.
        if (context.Entities.TryGetComponent(entity, out GroundMovementState state))
            context.Entities.SetComponent(entity, state with { Velocity = Vector3.Zero });
    }
}
