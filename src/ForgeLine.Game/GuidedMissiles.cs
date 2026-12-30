using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Why a guided missile did not reach its target.</summary>
public enum MissileLoss : byte
{
    None = 0,
    Smoke = 1,
    /// <summary>A house, a wall or a hill came between the shooter and the target.</summary>
    Obstacle = 2,
    ShooterPinned = 3,
    ShooterMoved = 4,
    ShooterGone = 5,
    TargetGone = 6,
    /// <summary>It flew through the signal of a jammer.</summary>
    Jammed = 7,
    /// <summary>It followed the flares of an aircraft.</summary>
    Flares = 8
}

/// <summary>A missile in flight that its shooter steers.</summary>
/// <param name="Warned">The target has already answered with smoke or could not.</param>
public readonly record struct GuidedMissile(EntityId Target, SimulationTick LaunchedAt, MissileLoss Loss, bool Warned);

/// <summary>Belongs to every unit with guided missiles and keeps how its last one ended.</summary>
public readonly record struct MissileReport(EntityId Missile, EntityId Target, MissileLoss Loss, SimulationTick EndedAt);

/// <summary>Set by the player. The vehicle keeps its smoke charges when a missile flies at it.</summary>
public readonly record struct KeepsSmoke;

internal static class MissileGuidance
{
    private const float LostTurnRadians = .26f, LostDive = .09f;

    /// <summary>
    /// The shooter steers the missile to the target as long as it sees it and stays where it is. A missile that is lost once
    /// never hits its target: it turns away and falls to the ground.
    /// </summary>
    internal static GuidedMissile Steer(SimulationContext context, EntityId projectile, GuidedMissile missile, Vector3 position,
        ILineOfFirePolicy lineOfFire, SmokeScreenSet? smoke, ref ProjectileState state)
    {
        if (missile.Loss != MissileLoss.None) return missile;
        EntityRegistry entities = context.Entities;
        MissileLoss loss = Loss(entities, state.Source, missile.Target, lineOfFire, smoke, out Vector3 aim);
        if (loss == MissileLoss.None && entities.HasComponent<Jammed>(projectile) && Jammer.Deflects(projectile, missile.Target)) loss = MissileLoss.Jammed;
        if (loss == MissileLoss.None && FlareLauncher.Deceives(entities, missile.Target, position, context.Tick)) loss = MissileLoss.Flares;
        Vector3 way = aim - position;
        float speed = state.Velocity.Length();
        if (loss == MissileLoss.None)
        {
            if (way.LengthSquared() > .0001f) state = state with { Velocity = Vector3.Normalize(way) * speed };
            return missile;
        }
        // To which side it turns depends only on the missile, so replays match.
        float turn = projectile.Index % 2 == 0 ? LostTurnRadians : -LostTurnRadians;
        Vector3 turned = Vector3.Transform(Vector3.Normalize(state.Velocity) with { Y = 0 }, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn));
        state = state with { Velocity = Vector3.Normalize((turned.LengthSquared() > .0001f ? Vector3.Normalize(turned) : Vector3.UnitZ) - Vector3.UnitY * LostDive) * speed };
        End(entities, state.Source, projectile, missile.Target, loss, context.Tick);
        return missile with { Loss = loss };
    }

    /// <summary>Tells the shooter how the missile ended. No loss means that it hit something.</summary>
    internal static void End(EntityRegistry entities, EntityId shooter, EntityId missile, EntityId target, MissileLoss loss, SimulationTick tick)
    {
        if (entities.IsAlive(shooter) && entities.HasComponent<MissileReport>(shooter)) entities.SetComponent(shooter, new MissileReport(missile, target, loss, tick));
    }

    private static MissileLoss Loss(EntityRegistry entities, EntityId shooter, EntityId target, ILineOfFirePolicy lineOfFire, SmokeScreenSet? smoke, out Vector3 aim)
    {
        aim = default;
        if (!entities.IsAlive(shooter) || !entities.TryGetComponent(shooter, out WorldTransform eye) || entities.TryGetComponent(shooter, out HealthState own) && own.IsDepleted) return MissileLoss.ShooterGone;
        if (entities.TryGetComponent(shooter, out SuppressionState fire) && fire.Level == SuppressionLevel.Pinned) return MissileLoss.ShooterPinned;
        if (entities.TryGetComponent(shooter, out WeaponSetupState setup) && setup.Status != WeaponSetupStatus.Ready) return MissileLoss.ShooterMoved;
        if (!entities.IsAlive(target) || !entities.TryGetComponent(target, out WorldTransform place) || entities.TryGetComponent(target, out HealthState health) && health.IsDepleted) return MissileLoss.TargetGone;
        aim = place.Position;
        if (smoke?.BlocksVisual(eye.Position, aim) == true) return MissileLoss.Smoke;
        return lineOfFire.HasLineOfFire(shooter, target, eye.Position, aim) ? MissileLoss.None : MissileLoss.Obstacle;
    }
}

/// <summary>
/// Vehicles with smoke charges put a wall of smoke between themselves and a missile that flies at them. Nobody notices the launch
/// when the own side does not see the shooter, and then the missile is too fast for the smoke.
/// </summary>
public sealed class MissileWarningSystem(FactionIntelligenceStore intelligence) : ISimulationSystem
{
    /// <summary>The crew needs this long to notice the launch. A missile from close by is faster.</summary>
    public const int ReactionTicks = FixedTickClock.DefaultTicksPerSecond;
    private readonly List<EntityId> _seen = [];

    // Before the smoke is published, so that it hides the vehicle from the same tick on.
    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        _seen.Clear();
        foreach (EntityId projectile in entities.Query<GuidedMissile, ProjectileState>(QueryIterationOrder.StableByEntityIndex))
        {
            GuidedMissile missile = entities.GetComponent<GuidedMissile>(projectile);
            if (missile.Loss == MissileLoss.None && !missile.Warned && context.Tick.Value >= missile.LaunchedAt.Value + ReactionTicks &&
                entities.TryGetComponent(missile.Target, out Combatant target) && intelligence.IsEntityCurrentlyIdentified(target.Faction, entities.GetComponent<ProjectileState>(projectile).Source)) _seen.Add(projectile);
        }
        foreach (EntityId projectile in _seen)
        {
            GuidedMissile missile = entities.GetComponent<GuidedMissile>(projectile);
            entities.SetComponent(projectile, missile with { Warned = true });
            if (entities.IsAlive(missile.Target) && !entities.HasComponent<KeepsSmoke>(missile.Target) &&
                entities.TryGetComponent(missile.Target, out WorldTransform vehicle) &&
                entities.TryGetComponent(entities.GetComponent<ProjectileState>(projectile).Source, out WorldTransform shooter))
                SmokeLauncher.TryLaunch(context, missile.Target, shooter.Position - vehicle.Position);
        }
    }
}
