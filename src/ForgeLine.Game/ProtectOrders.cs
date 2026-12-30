using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>
/// The unit stays with a group that somebody else commands. The first living entity of <see cref="Company"/> leads.
/// <see cref="MaximumSpeed"/> keeps the unit behind the group while both travel. Zero lets it wait.
/// </summary>
public readonly record struct ProtectOrder(
    PlayerId Owner,
    IReadOnlyList<EntityId> Company,
    Vector3? Goal = null,
    float MaximumSpeed = float.MaxValue);

internal static class ProtectRules
{
    public const int MaximumCompany = 64;
    private const float NeighborMeters = 40.0f;

    /// <summary>The unit that was picked and everybody who travels with it. Empty when nobody can be protected.</summary>
    public static EntityId[] Company(EntityRegistry entities, PlayerId owner, EntityId anchor, ReadOnlySpan<EntityId> protectors)
    {
        if (!CanBeProtected(entities, owner, anchor)) return [];

        var chosen = new HashSet<EntityId>(protectors.Length);
        foreach (EntityId unit in protectors) chosen.Add(unit);
        Vector3 center = entities.GetComponent<WorldTransform>(anchor).Position;
        var company = new List<(float Distance, EntityId Entity)>();
        foreach (EntityId candidate in entities.Query<ControllableEntity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (candidate == anchor || chosen.Contains(candidate) || entities.HasComponent<ProtectOrder>(candidate) ||
                !CanBeProtected(entities, owner, candidate)) continue;
            float distance = HorizontalDistance(center, entities.GetComponent<WorldTransform>(candidate).Position);
            if (TravelsWith(entities, anchor, candidate, distance)) company.Add((distance, candidate));
        }

        return [anchor, .. company.OrderBy(static member => member.Distance).ThenBy(static member => member.Entity)
            .Take(MaximumCompany - 1).Select(static member => member.Entity)];
    }

    public static bool CanProtect(EntityRegistry entities, EntityId unit, IReadOnlyList<EntityId> company) =>
        company.Count > 0 && !company.Contains(unit) &&
        entities.HasComponent<Combatant>(unit) && entities.HasComponent<WorldTransform>(unit) &&
        !entities.HasComponent<CargoTransport>(unit) && !entities.HasComponent<SupplyTruck>(unit) &&
        (entities.HasComponent<GroundMovement>(unit) || entities.HasComponent<AirMovement>(unit));

    private static bool CanBeProtected(EntityRegistry entities, PlayerId owner, EntityId unit) =>
        IsPresent(entities, unit) && entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner == owner &&
        control.Category != ControllableEntityCategory.Building &&
        (entities.HasComponent<GroundMovement>(unit) || entities.HasComponent<AirMovement>(unit));

    public static bool IsPresent(EntityRegistry entities, EntityId unit) =>
        entities.IsAlive(unit) && entities.HasComponent<WorldTransform>(unit) &&
        (!entities.TryGetComponent(unit, out HealthState health) || !health.IsDepleted);

    // Units under the same order belong together at any distance. Without an order, neighbors do.
    private static bool TravelsWith(EntityRegistry entities, EntityId anchor, EntityId candidate, float distance)
    {
        if (entities.TryGetComponent(anchor, out MovementGroupMember movement))
            return entities.TryGetComponent(candidate, out MovementGroupMember other) && other.Group == movement.Group;
        if (entities.TryGetComponent(anchor, out CargoConvoyMember convoy))
            return entities.TryGetComponent(candidate, out CargoConvoyMember other) && other.Group == convoy.Group;
        return distance <= NeighborMeters && !Travels(entities, anchor) && !Travels(entities, candidate);
    }

    private static bool Travels(EntityRegistry entities, EntityId unit) => TryGetDestination(entities, unit, out _);

    public static bool TryGetDestination(EntityRegistry entities, EntityId unit, out Vector3 destination)
    {
        if (entities.TryGetComponent(unit, out MovementGroupMember member) &&
            entities.TryGetComponent(member.Group, out MovementGroupOrder group))
        {
            destination = group.Destination;
            return true;
        }

        bool travels = true;
        if (entities.TryGetComponent(unit, out NavigationPendingPath pending)) destination = pending.OriginalOrder.WorldTarget;
        else if (entities.TryGetComponent(unit, out NavigationRouteState route)) destination = route.OriginalOrder.WorldTarget;
        else
        {
            travels = entities.TryGetComponent(unit, out MovementOrder order);
            destination = order.WorldTarget;
        }

        return travels;
    }

    public static float HorizontalDistance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}

/// <summary>
/// Keeps protecting units behind their group. They share its destination, so they need a single route, and only
/// their speed changes on the way. A group that stands is approached and then left alone.
/// </summary>
public sealed class ProtectSystem : ISimulationSystem
{
    /// <summary>Distance to the last vehicle of the group.</summary>
    public const float GapMeters = 22.0f;
    private const float RowMeters = 12.0f;
    private const float CarrierGapMeters = 12.0f;
    private const float StartMeters = 25.0f;
    private const float LostMeters = 120.0f;
    private const float CompanyMeters = 200.0f;
    private const float NewGoalMeters = 8.0f;
    private const float NewChaseMeters = 40.0f;

    private readonly List<EntityId> _protectors = [];
    private readonly List<Vector3> _positions = [];
    private readonly Dictionary<EntityId, int> _rows = [];

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _protectors.Clear();
        _rows.Clear();
        foreach (EntityId unit in context.Entities.Query<ProtectOrder>(QueryIterationOrder.StableByEntityIndex)) _protectors.Add(unit);
        foreach (EntityId unit in _protectors) Follow(context, unit, context.Entities.GetComponent<ProtectOrder>(unit));
    }

    private void Follow(SimulationContext context, EntityId unit, ProtectOrder order)
    {
        EntityRegistry entities = context.Entities;
        EntityId leader = order.Company.FirstOrDefault(member => ProtectRules.IsPresent(entities, member));
        if (!leader.IsValid)
        {
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<ProtectOrder>(unit);
            return;
        }

        int row = _rows.GetValueOrDefault(leader);
        _rows[leader] = row + 1;

        // Supply comes first. The unit returns to its group afterwards.
        if (entities.HasComponent<ResupplyOrder>(unit))
        {
            Store(entities, unit, order with { Goal = null, MaximumSpeed = float.MaxValue });
            return;
        }

        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        Vector3 front = entities.GetComponent<WorldTransform>(leader).Position;
        bool travels = Survey(entities, order.Company, front, position, out Vector3 destination, out Vector3 velocity, out Vector3 nearest);
        float distance = ProtectRules.HorizontalDistance(position, nearest);
        bool flies = entities.HasComponent<AirMovement>(unit);
        float gap = GapMeters + row * RowMeters;
        if (distance < CarrierGapMeters && CarrierConduct.Applies(entities, unit))
        {
            // Its squads are still beside the hull. It would push them if it moved.
            if (ProtectRules.TryGetDestination(entities, unit, out _)) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            Store(entities, unit, order with { Goal = null, MaximumSpeed = float.MaxValue });
            return;
        }

        if (!travels || flies || distance > LostMeters)
        {
            Approach(context, unit, order, position, flies ? front : nearest, distance, flies ? 0.0f : gap, travels || flies);
            return;
        }

        float speed = new Vector2(velocity.X, velocity.Z).Length();
        Vector2 course = speed > 0.5f ? new(velocity.X, velocity.Z) : new(destination.X - front.X, destination.Z - front.Z);
        course = course.LengthSquared() > 0.01f ? Vector2.Normalize(course) : Vector2.UnitY;
        float room = Room(position, course) - gap;
        // It drops back slowly when it is too far forward, and hurries when it is late.
        float pace = speed < 0.5f && room < StartMeters - GapMeters ? 0.0f
            : MathF.Max(speed, 1.0f) * Math.Clamp(1.0f + room / 30.0f, 0.6f, 4.0f);
        bool same = order.Goal is { } goal && ProtectRules.HorizontalDistance(goal, destination) <= NewGoalMeters;
        order = order with { Goal = same ? order.Goal : destination, MaximumSpeed = pace };
        Store(entities, unit, order);
        if (!same) Drive(context, unit, order.Owner, destination);
    }

    private static void Approach(SimulationContext context, EntityId unit, in ProtectOrder order, Vector3 position, Vector3 target,
        float distance, float gap, bool moving)
    {
        bool drives = ProtectRules.TryGetDestination(context.Entities, unit, out _);
        if (!moving && distance <= gap + (drives ? 3.0f : StartMeters))
        {
            if (drives) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            if (order.Goal is not null || drives) Store(context.Entities, unit, order with { Goal = null, MaximumSpeed = float.MaxValue });
            return;
        }

        Vector2 back = new(position.X - target.X, position.Z - target.Z);
        back = back.LengthSquared() > 0.01f ? Vector2.Normalize(back) * gap : Vector2.Zero;
        Vector3 place = target + new Vector3(back.X, 0.0f, back.Y);
        if (order.Goal is { } goal && ProtectRules.HorizontalDistance(goal, place) <= (moving ? NewChaseMeters : NewGoalMeters)) return;
        Store(context.Entities, unit, order with { Goal = place, MaximumSpeed = float.MaxValue });
        Drive(context, unit, order.Owner, place);
    }

    /// <summary>Looks at everybody near the leader. Members that were sent elsewhere no longer count.</summary>
    private bool Survey(EntityRegistry entities, IReadOnlyList<EntityId> company, Vector3 front, Vector3 position,
        out Vector3 destination, out Vector3 velocity, out Vector3 nearest)
    {
        _positions.Clear();
        destination = velocity = default;
        nearest = front;
        bool travels = false;
        foreach (EntityId member in company)
        {
            if (!ProtectRules.IsPresent(entities, member)) continue;
            Vector3 place = entities.GetComponent<WorldTransform>(member).Position;
            if (ProtectRules.HorizontalDistance(front, place) > CompanyMeters) continue;
            _positions.Add(place);
            velocity += entities.TryGetComponent(member, out GroundMovementState ground) ? ground.Velocity
                : entities.TryGetComponent(member, out AirMovementState air) ? air.Velocity : default;
            if (ProtectRules.HorizontalDistance(position, place) < ProtectRules.HorizontalDistance(position, nearest)) nearest = place;
            if (!travels) travels = ProtectRules.TryGetDestination(entities, member, out destination);
        }

        velocity /= _positions.Count;
        return travels;
    }

    /// <summary>How far the unit is behind the last vehicle, along the way the group goes.</summary>
    private float Room(Vector3 position, Vector2 course)
    {
        float last = float.PositiveInfinity;
        foreach (Vector3 place in _positions)
            last = MathF.Min(last, Vector2.Dot(new Vector2(place.X - position.X, place.Z - position.Z), course));
        return last;
    }

    private static void Store(EntityRegistry entities, EntityId unit, in ProtectOrder order) => entities.SetComponent(unit, order);

    private static void Drive(SimulationContext context, EntityId unit, PlayerId owner, Vector3 target)
    {
        var order = new MovementOrder(owner, target, context.Tick, context.Tick);
        if (context.Entities.HasComponent<MovementOrder>(unit)) context.Entities.SetComponent(unit, order);
        else context.Entities.AddComponent(unit, order);
    }
}
