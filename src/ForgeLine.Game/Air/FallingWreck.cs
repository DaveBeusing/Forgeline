using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A unit that was shot down and has not reached the ground yet.</summary>
public readonly record struct FallingWreck(Vector3 Velocity, double Damage, float RadiusMeters)
{
    /// <summary>Part of its full health that a unit does as damage where it hits the ground.</summary>
    public const double DamagePart = 0.5;

    internal static FallingWreck? Of(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out AirMovementState state) && state.IsAirborne &&
        entities.TryGetComponent(unit, out AirMovement movement)
            ? new(state.Velocity, entities.TryGetComponent(unit, out HealthState health) ? health.Maximum * DamagePart : 0.0,
                movement.Radius * 2.0f)
            : null;
}

/// <summary>
/// Lets shot down units fall in the direction of their flight. Where they come down they damage everything, whoever
/// it belongs to. The way depends only on place and speed at the moment of the hit.
/// </summary>
public sealed class FallingWreckSystem : ISimulationSystem
{
    public static readonly WeaponEffectiveness Effectiveness = new(TargetClassMask.Ground, penetration: 60.0);

    private const float Gravity = 9.81f;
    private const float SpinRadiansPerSecond = 1.5f;
    /// <summary>Part of the horizontal speed that is left after one second.</summary>
    private const float Glide = 0.8f;
    private const double EdgeDamage = 0.25;

    private readonly CombatRuntime _runtime;
    private readonly ITerrainQuery _terrain;
    private readonly SpatialGridIndex _index;
    private readonly SpatialQueryBuffer _hits = new(32);
    private readonly List<EntityId> _landed = new();

    public FallingWreckSystem(CombatRuntime runtime, ITerrainQuery terrain, SpatialGridIndex index)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _index = index ?? throw new ArgumentNullException(nameof(index));
    }

    /// <summary>Before the damage of the same tick is resolved.</summary>
    public SimulationPhase Phase => SimulationPhase.Combat;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        float seconds = (float)context.TickDuration.TotalSeconds;
        if (seconds <= 0.0f || context.Entities.GetComponentCount<FallingWreck>() == 0) return;
        _landed.Clear();
        float glide = MathF.Pow(Glide, seconds);
        AxisAlignedBounds map = _terrain.WorldBounds;
        foreach (EntityId wreck in context.Entities.Query<FallingWreck, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            FallingWreck falling = context.Entities.GetComponent<FallingWreck>(wreck);
            WorldTransform transform = context.Entities.GetComponent<WorldTransform>(wreck);
            Vector3 velocity = new(falling.Velocity.X * glide, falling.Velocity.Y - Gravity * seconds, falling.Velocity.Z * glide);
            Vector3 next = transform.Position + velocity * seconds;
            float margin = falling.RadiusMeters;
            next.X = Math.Clamp(next.X, map.Minimum.X + margin, map.Maximum.X - margin);
            next.Z = Math.Clamp(next.Z, map.Minimum.Z + margin, map.Maximum.Z - margin);
            float ground = _terrain.TrySampleHeight(next.X, next.Z, out float height) ? height : map.Minimum.Y;
            float lowest = ground + MathF.Abs(transform.Scale.Y) * 0.5f;
            bool down = next.Y <= lowest;
            if (down)
            {
                next.Y = lowest;
                _landed.Add(wreck);
                Strike(context, wreck, falling, next with { Y = ground });
            }

            context.Entities.SetComponent(wreck, transform with
            {
                Position = next,
                Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, SpinRadiansPerSecond * seconds) * transform.Rotation)
            });
            context.Entities.SetComponent(wreck, falling with { Velocity = velocity });
        }

        foreach (EntityId wreck in _landed) context.Entities.RemoveComponent<FallingWreck>(wreck);
    }

    private void Strike(SimulationContext context, EntityId wreck, in FallingWreck falling, Vector3 place)
    {
        if (falling.Damage <= 0.0) return;
        _index.QueryRadius(place, falling.RadiusMeters, _hits, order: SpatialQueryOrder.StableEntityId);
        foreach (EntityId target in _hits.Results)
        {
            if (!context.Entities.TryGetComponent(target, out HealthState health) || health.IsDepleted ||
                !context.Entities.TryGetComponent(target, out WorldTransform transform) ||
                context.Entities.TryGetComponent(target, out AirMovementState flight) && flight.IsAirborne) continue;
            double distance = Vector2.Distance(new(transform.Position.X, transform.Position.Z), new(place.X, place.Z));
            // Something large is hit at its edge while its middle is far away.
            double part = Math.Clamp(1.0 - distance / falling.RadiusMeters * (1.0 - EdgeDamage), EdgeDamage, 1.0);
            _runtime.QueueDamage(EntityId.Invalid, target, wreck, DirectorateContent.WeaponIds.FallingWreck, place,
                -Vector3.UnitY, new DamagePayload(falling.Damage * part));
        }
    }
}
