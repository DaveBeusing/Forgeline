using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Whoever stands still in this unit sees farther after a while, but only ahead.</summary>
/// <param name="MarksTargets">Whether the unit also points out targets for the guns.</param>
public sealed record ObservationSetup(int Ticks, float ArcDegrees, float RangeMeters, bool MarksTargets = true)
{
    public bool IsValid => Ticks > 0 && float.IsFinite(ArcDegrees) && ArcDegrees is > 0 and <= 360 && float.IsFinite(RangeMeters) && RangeMeters > 0;
}

/// <param name="Direction">Level direction of the view.</param>
/// <param name="Still">Whether the unit stands and looks into that direction.</param>
/// <param name="ReadyAt">From when on the longer view counts. Only meaningful while the unit is still.</param>
public readonly record struct ObservationPost(int Ticks, float ArcDegrees, float RangeMeters, Vector3 Direction, bool Still, SimulationTick ReadyAt)
{
    public bool IsReady(SimulationTick now) => Still && now >= ReadyAt;
}

/// <summary>Enemies detect the unit only from a part of their range while it neither moves nor fires.</summary>
public readonly record struct Concealment(float RangeFactor, SimulationTick LastSeenBusy)
{
    /// <summary>How long the unit has to be quiet first.</summary>
    public const int QuietTicks = 3 * FixedTickClock.DefaultTicksPerSecond;

    public bool IsHidden(SimulationTick now) => now.Value >= LastSeenBusy.Value + QuietTicks;

    /// <summary>The part of the range that is left to an enemy who looks for this unit.</summary>
    public static float FactorOf(EntityRegistry entities, EntityId unit, SimulationTick now) =>
        entities.TryGetComponent(unit, out Concealment concealment) && concealment.IsHidden(now) ? concealment.RangeFactor : 1.0f;
}

/// <summary>A single loud shot. Enemies nearby know for a while where it came from, and the unit is no longer hidden.</summary>
/// <param name="From">Where the unit stood when it fired.</param>
public readonly record struct LoudShot(float HeardMeters, Vector3 From, SimulationTick FiredAt)
{
    public const int NoticedTicks = 3 * FixedTickClock.DefaultTicksPerSecond;

    public bool IsNoticed(SimulationTick now) => now.Value <= FiredAt.Value + NoticedTicks;
}

/// <summary>The unit points at one enemy that it sees. Fire missions of its side come down closer to that enemy.</summary>
public readonly record struct TargetMarker(EntityId Target)
{
    /// <summary>A mark helps every shot that is aimed at a place this close to it.</summary>
    public const float RadiusMeters = 40.0f;
    public const float ScatterFactor = 0.5f;
}

/// <summary>How far a sensor sees in each direction.</summary>
internal readonly struct Sight
{
    public Sight(Vector3 from, float rangeMeters) : this(from, rangeMeters, rangeMeters, Vector2.UnitY, 1.0f)
    {
    }

    private Sight(Vector3 from, float near, float farthest, Vector2 ahead, float arcCosine) =>
        (From, NearMeters, FarthestMeters, Ahead, ArcCosine) = (from, near, farthest, ahead, arcCosine);

    public Vector3 From { get; }

    /// <summary>The range all around.</summary>
    public float NearMeters { get; }

    /// <summary>The range within the sector. The same as <see cref="NearMeters"/> without one.</summary>
    public float FarthestMeters { get; }

    public Vector2 Ahead { get; }

    public float ArcCosine { get; }

    public bool HasSector => FarthestMeters > NearMeters;

    public static Sight Of(EntityRegistry entities, EntityId unit, in VisualSensorState sensor, Vector3 from, SimulationTick now)
    {
        if (!entities.TryGetComponent(unit, out ObservationPost post) || !post.IsReady(now)) return new(from, sensor.RangeMeters);
        // Experience helps an observer as much as anybody else.
        float farthest = post.RangeMeters * (float)UnitExperienceRules.FactorsOf(entities, unit).Sight;
        return new(from, sensor.RangeMeters, MathF.Max(farthest, sensor.RangeMeters), new(post.Direction.X, post.Direction.Z),
            MathF.Cos(post.ArcDegrees * MathF.PI / 360));
    }

    public float RangeTo(Vector3 place)
    {
        if (!HasSector) return NearMeters;
        var way = new Vector2(place.X - From.X, place.Z - From.Z);
        return Vector2.Dot(way, Ahead) >= way.Length() * ArcCosine ? FarthestMeters : NearMeters;
    }
}

/// <summary>Notices who is still. Whoever moves, turns or fires starts again.</summary>
public sealed class ReconnaissanceSystem : ISimulationSystem
{
    /// <summary>A unit pushed aside by others does not count as moving.</summary>
    private const float MovingMetersPerSecond = 0.5f;
    private const float TurnCosine = 0.996f;

    // After movement and before the sensors.
    public SimulationPhase Phase => SimulationPhase.Movement;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        foreach (EntityId unit in entities.Query<Concealment, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (IsMoving(entities, unit) || HasJustFired(entities, unit, context.Tick))
                entities.SetComponent(unit, entities.GetComponent<Concealment>(unit) with { LastSeenBusy = context.Tick });
        }

        foreach (EntityId unit in entities.Query<ObservationPost, GroundMovementState>(QueryIterationOrder.StableByEntityIndex))
        {
            ObservationPost post = entities.GetComponent<ObservationPost>(unit);
            if (IsMoving(entities, unit))
            {
                if (post.Still) entities.SetComponent(unit, post with { Still = false });
                continue;
            }

            Vector3 ahead = MoveShape.Forward(entities.GetComponent<GroundMovementState>(unit).HeadingRadians);
            if (post.Still && Vector3.Dot(ahead, post.Direction) >= TurnCosine) continue;
            entities.SetComponent(unit, post with { Still = true, Direction = ahead, ReadyAt = new(context.Tick.Value + (ulong)post.Ticks) });
        }
    }

    /// <summary>A unit that left a vehicle or a building starts again.</summary>
    internal static void Restart(EntityRegistry entities, EntityId unit, SimulationTick now)
    {
        if (entities.TryGetComponent(unit, out ObservationPost post)) entities.SetComponent(unit, post with { Still = false });
        if (entities.TryGetComponent(unit, out Concealment concealment)) entities.SetComponent(unit, concealment with { LastSeenBusy = now });
    }

    internal static bool IsMoving(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out GroundMovementState movement) &&
        (new Vector2(movement.Velocity.X, movement.Velocity.Z).LengthSquared() > MovingMetersPerSecond * MovingMetersPerSecond ||
            movement.Status == GroundMovementStatus.Moving &&
            !(entities.TryGetComponent(unit, out TacticalMovementConstraint constraint) && !constraint.CanMove));

    // A slow single shot counts from the shot itself, a burst until the weapon is loaded again.
    private static bool HasJustFired(EntityRegistry entities, EntityId unit, SimulationTick now) =>
        entities.TryGetComponent(unit, out LoudShot shot) ? now.Value <= shot.FiredAt.Value + 1 :
        entities.TryGetComponent(unit, out WeaponState weapon) && (weapon.NextFireTick > now || weapon.ReloadUntilTick > now);
}
