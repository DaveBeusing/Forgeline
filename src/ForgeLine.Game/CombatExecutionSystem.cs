using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed class CombatExecutionSystem : ISimulationSystem
{
    private const float DirectionEpsilonSquared = 0.000001f;
    private const float SegmentEpsilon = 0.000001f;
    private const float MissMeters = 5.0f;

    private readonly WeaponCatalog _weapons;
    private readonly InventoryStore _inventories;
    private readonly CombatRuntime _runtime;
    private readonly SpatialGridIndex? _spatialIndex;
    private readonly ITargetAvailabilityPolicy _targetAvailability;
    private readonly ILineOfFirePolicy _lineOfFire;
    private readonly ITerrainQuery? _terrain;
    private readonly SpatialQueryBuffer _projectileQueryBuffer = new(128);
    private readonly List<ProjectileSpawnRequest> _projectileSpawns = new();
    private readonly List<EntityId> _endedAreaFire = new();
    private readonly List<(EntityId Unit, LoudShot Shot)> _loudShots = [];

    public CombatExecutionSystem(
        WeaponCatalog weapons,
        InventoryStore inventories,
        CombatRuntime runtime,
        SpatialGridIndex? spatialIndex = null,
        ITargetAvailabilityPolicy? targetAvailability = null,
        ILineOfFirePolicy? lineOfFire = null,
        ITerrainQuery? terrain = null)
    {
        _weapons = weapons ??
            throw new ArgumentNullException(nameof(weapons));
        _inventories = inventories ??
            throw new ArgumentNullException(nameof(inventories));
        _runtime = runtime ??
            throw new ArgumentNullException(nameof(runtime));
        _spatialIndex = spatialIndex;
        _targetAvailability =
            targetAvailability ??
            AlwaysTargetAvailablePolicy.Instance;
        _lineOfFire =
            lineOfFire ??
            UnobstructedLineOfFirePolicy.Instance;
        _terrain = terrain;
    }

    public SimulationPhase Phase => SimulationPhase.Combat;

    /// <summary>What stops shots on the way. Null when only units and buildings do.</summary>
    public SolidObstacleSet? Obstacles { get; init; }

    /// <summary>Smoke that breaks the guidance of missiles.</summary>
    public SmokeScreenSet? Smoke { get; init; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _runtime.BeginTick(context.Tick);
        _projectileSpawns.Clear();
        _endedAreaFire.Clear();
        _loudShots.Clear();

        ProcessProjectiles(context);
        ProcessWeapons(context);
        EndAreaFire(context);
        NoteLoudShots(context.Entities);
        CreatePendingProjectiles(context);

        _runtime.SetActiveProjectiles(
            checked(
                context.Entities.GetComponentCount<ProjectileState>() +
                context.Entities.GetComponentCount<IndirectFireProjectileState>()));
    }

    private void NoteLoudShots(EntityRegistry entities)
    {
        foreach ((EntityId unit, LoudShot shot) in _loudShots)
        {
            if (entities.HasComponent<LoudShot>(unit)) entities.SetComponent(unit, shot);
            else entities.AddComponent(unit, shot);
        }
    }

    private void ProcessProjectiles(SimulationContext context)
    {
        float deltaSeconds =
            (float)context.TickDuration.TotalSeconds;

        if (deltaSeconds <= 0.0f)
        {
            return;
        }

        foreach (EntityId projectile in
                 context.Entities.Query<ProjectileState, WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            ProjectileState state =
                context.Entities.GetComponent<ProjectileState>(
                    projectile);
            WorldTransform transform =
                context.Entities.GetComponent<WorldTransform>(
                    projectile);

            if (state.HasImpacted)
            {
                _runtime.QueueProjectileRemoval(projectile);
                continue;
            }

            Vector3 start = transform.Position;
            bool guided = context.Entities.TryGetComponent(projectile, out GuidedMissile missile);
            if (guided)
            {
                missile = MissileGuidance.Steer(context, projectile, missile, start, _lineOfFire, Smoke, ref state);
                context.Entities.SetComponent(projectile, missile);
            }

            if (context.Entities.TryGetComponent(projectile, out SeekingMissile seeking) && _weapons.TryGet(state.Weapon, out WeaponDefinition? launcher) && launcher!.Seeker is { } head)
            {
                seeking = SeekingMissile.Fly(context, projectile, seeking, start, head, ref state);
                context.Entities.SetComponent(projectile, seeking);
            }

            Vector3 end =
                start + state.Velocity * deltaSeconds;

            bool lost = guided && missile.Loss != MissileLoss.None || seeking.Loss != MissileLoss.None;
            EntityId target = EntityId.Invalid;
            Vector3 impactPosition = default;
            bool hits = !lost && TryFindProjectileHit(
                context.Entities,
                projectile,
                state,
                start,
                end,
                out target,
                out impactPosition);

            // A lost missile ends in the ground.
            if (lost && _terrain is not null && _terrain.TrySampleHeight(end.X, end.Z, out float ground) && end.Y <= ground)
            {
                end.Y = ground;
                context.Entities.SetComponent(projectile, transform with { Position = end });
                context.Entities.SetComponent(projectile, state with { HasImpacted = true });
                _runtime.RecordImpact(state.Source, EntityId.Invalid, projectile, state.Weapon, end);
                _runtime.QueueProjectileRemoval(projectile);
                continue;
            }

            // The weapon damages a house where the shot meets it. An enemy building in front of the shot takes it as before.
            if (TryStop(start, end, out Vector3 wall) &&
                (!hits || Vector3.DistanceSquared(start, wall) < Vector3.DistanceSquared(start, impactPosition)))
            {
                context.Entities.SetComponent(projectile, transform with { Position = wall });
                context.Entities.SetComponent(projectile, state with { HasImpacted = true });
                _runtime.RecordImpact(state.Source, EntityId.Invalid, projectile, state.Weapon, wall);
                if (guided && !lost) MissileGuidance.End(context.Entities, state.Source, projectile, missile.Target, MissileLoss.Obstacle, context.Tick);
                _runtime.QueueProjectileRemoval(projectile);
                continue;
            }

            if (hits)
            {
                context.Entities.SetComponent(
                    projectile,
                    transform with
                    {
                        Position = impactPosition
                    });
                context.Entities.SetComponent(
                    projectile,
                    state with
                    {
                        HasImpacted = true
                    });

                _runtime.RecordImpact(
                    state.Source,
                    target,
                    projectile,
                    state.Weapon,
                    impactPosition);
                _runtime.QueueDamage(
                    state.Source,
                    target,
                    projectile,
                    state.Weapon,
                    impactPosition,
                    Vector3.Normalize(state.Velocity),
                    state.Damage);
                BurstOnGround(context, state, target, impactPosition);
                if (guided) MissileGuidance.End(context.Entities, state.Source, projectile, missile.Target, MissileLoss.None, context.Tick);
                _runtime.QueueProjectileRemoval(projectile);
                continue;
            }

            int remainingTicks =
                state.RemainingTicks - 1;

            context.Entities.SetComponent(
                projectile,
                transform with
                {
                    Position = end
                });

            if (remainingTicks <= 0)
            {
                _runtime.QueueProjectileRemoval(projectile);
                continue;
            }

            context.Entities.SetComponent(
                projectile,
                state with
                {
                    RemainingTicks = remainingTicks
                });
        }
    }

    private void ProcessWeapons(SimulationContext context)
    {
        foreach (EntityId entity in
                 context.Entities.Query<WeaponState, WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            if (context.Entities.HasComponent<CloseCombat>(entity)) continue;

            WeaponState state =
                context.Entities.GetComponent<WeaponState>(
                    entity);
            WeaponDefinition definition =
                _weapons.GetRequired(state.WeaponId);

            if (!state.MagazineInitialized)
            {
                state = state with
                {
                    MagazineShotsRemaining = definition.MagazineSize,
                    MagazineInitialized = true
                };
                context.Entities.SetComponent(entity, state);
            }

            bool onTarget = TurnGun(context, entity, state, definition);

            if (context.Entities.TryGetComponent(
                    entity,
                    out AreaFire area))
            {
                if (onTarget) FireAtArea(
                    context,
                    entity,
                    state,
                    definition,
                    area);
                continue;
            }

            if (!state.CanAttemptFire(context.Tick))
            {
                continue;
            }

            // The vehicle loads its rack itself.
            if ((definition.RoundReloadTicks is not null || definition.LoadedOnGround) && state.MagazineShotsRemaining == 0) continue;

            // A target that is gone is forgotten below, so the gun does not have to point at it.
            if (!onTarget && context.Entities.IsAlive(state.Target))
            {
                continue;
            }

            if (context.Entities.TryGetComponent(
                    entity,
                    out SuppressionState suppression) &&
                suppression.Level == SuppressionLevel.Pinned)
            {
                continue;
            }

            EntityId target = state.Target;
            if (!context.Entities.IsAlive(target))
            {
                context.Entities.SetComponent(
                    entity,
                    state with
                    {
                        Target = EntityId.Invalid
                    });
                continue;
            }

            if (!context.Entities.TryGetComponent(
                    entity,
                    out Combatant sourceCombatant) ||
                !context.Entities.TryGetComponent(
                    target,
                    out Combatant targetCombatant) ||
                sourceCombatant.Faction == targetCombatant.Faction ||
                !context.Entities.TryGetComponent(
                    target,
                    out HealthState health) ||
                health.IsDepleted ||
                !context.Entities.TryGetComponent(
                    target,
                    out WorldTransform targetTransform))
            {
                continue;
            }

            if (!FirePolicyRules.PolicyOf(context.Entities, entity).Permits(target, FirePolicyRules.ClassOf(context.Entities, target)))
            {
                continue;
            }

            if (context.Entities.TryGetComponent(
                    target,
                    out Targetable targetable) &&
                (!GarrisonRules.CanFight(context.Entities, definition.Effectiveness, target, targetable.Class) || !GarrisonRules.CanAim(context.Entities, entity, target)))
            {
                continue;
            }

            if (!_targetAvailability.IsTargetAvailable(
                    entity,
                    target))
            {
                continue;
            }

            WorldTransform sourceTransform =
                context.Entities.GetComponent<WorldTransform>(
                    entity);

            Vector3 delta =
                targetTransform.Position -
                sourceTransform.Position;
            float distanceSquared =
                delta.LengthSquared();
            float range = RadarOperation.RangeOf(context.Entities, entity, definition, FirePolicyRules.ClassOf(context.Entities, target));
            float maximumRangeSquared = range * range;

            if (distanceSquared > maximumRangeSquared ||
                distanceSquared < definition.MinimumRangeMeters * definition.MinimumRangeMeters ||
                !WeaponSetupSystem.CanFire(context.Entities, entity, sourceTransform.Position, targetTransform.Position) || definition.FiresAhead && !IsAhead(sourceTransform, targetTransform.Position))
            {
                continue;
            }

            bool launches = definition.DeliveryModel == WeaponDeliveryModel.AttackDrone;
            if (launches && !(context.Entities.TryGetComponent(entity, out StrikeLauncher ready) && ready.CanLaunch))
            {
                continue;
            }

            if (definition.NeedsLineOfFire && !_lineOfFire.HasLineOfFire(
                    entity,
                    target,
                    sourceTransform.Position,
                    targetTransform.Position))
            {
                continue;
            }

            if (LauncherRadar.IsOff(context.Entities, entity))
            {
                continue;
            }

            if (definition.Seeker is { } seeker && (!SeekerLock.Reaches(_terrain, definition, targetTransform.Position) || !SeekerLock.Hold(context, entity, target, seeker)))
            {
                continue;
            }

            if (!context.Entities.TryGetComponent(
                    entity,
                    out AmmunitionState ammunition) ||
                !AmmunitionConsumption.TryConsume(
                    _inventories,
                    ammunition,
                    definition.AmmunitionPerShot))
            {
                continue;
            }

            _runtime.RecordShot(
                entity,
                target,
                definition.Id,
                sourceTransform.Position,
                definition.AmmunitionPerShot);

            if (launches)
            {
                context.Entities.SetComponent(entity, context.Entities.GetComponent<StrikeLauncher>(entity) with { Target = target });
                context.Entities.SetComponent(entity, AfterShot(state, definition, context.Tick,
                    UnitExperienceRules.FactorsOf(context.Entities, entity).ReloadTime));
                continue;
            }
            if (definition.HeardMeters is { } heard) _loudShots.Add((entity, new(heard, sourceTransform.Position, context.Tick)));

            bool inFlight = context.Entities.TryGetComponent(target, out AirMovementState air) && air.IsAirborne;
            Vector3 flight = inFlight
                ? air.Velocity
                : Vector3.Zero;

            if (definition.DeliveryModel == WeaponDeliveryModel.Hitscan && inFlight &&
                definition.AirAccuracy is { } accuracy && !accuracy.Hits(entity, target, context.Tick, delta, flight, FirePolicyRules.ClassOf(context.Entities, target)))
            {
                // It passes behind the target, which has moved on.
                Vector3 passed = MissedPoint(targetTransform.Position, delta, flight);
                _runtime.RecordImpact(entity, EntityId.Invalid, EntityId.Invalid, definition.Id, passed);
                Burst(context, entity, target, sourceCombatant.Faction, definition, passed, delta);
            }
            else if (definition.DeliveryModel ==
                WeaponDeliveryModel.Hitscan)
            {
                _runtime.RecordImpact(
                    entity,
                    target,
                    EntityId.Invalid,
                    definition.Id,
                    targetTransform.Position);
                _runtime.QueueDamage(
                    entity,
                    target,
                    EntityId.Invalid,
                    definition.Id,
                    targetTransform.Position,
                    CreateProjectileDirection(
                        delta,
                        sourceTransform.Rotation),
                    definition.Damage);
                if (inFlight) Burst(context, entity, target, sourceCombatant.Faction, definition, targetTransform.Position, delta);
            }
            else
            {
                Vector3 direction =
                    CreateProjectileDirection(
                        delta + flight * FlightSeconds(delta, flight, definition.ProjectileSpeedMetersPerSecond),
                        sourceTransform.Rotation);

                _projectileSpawns.Add(
                    new ProjectileSpawnRequest(
                        entity,
                        target,
                        sourceCombatant.Faction,
                        definition,
                        sourceTransform.Position,
                        direction));
            }

            context.Entities.SetComponent(
                entity,
                AfterShot(
                    state,
                    definition,
                    context.Tick,
                    UnitExperienceRules.FactorsOf(context.Entities, entity).ReloadTime,
                    TransportRules.FireTime(context.Entities, entity)));
        }
    }

    /// <summary>Turns the gun by one tick and says whether it may fire. Weapons without a turning speed always may.</summary>
    private static bool TurnGun(SimulationContext context, EntityId entity, in WeaponState state, WeaponDefinition definition)
    {
        if (definition.TraverseRadiansPerSecond is not { } speed || !context.Entities.TryGetComponent(entity, out GunMount gun)) return true;
        WorldTransform place = context.Entities.GetComponent<WorldTransform>(entity);
        Vector3 aim;
        bool aims = true;
        if (context.Entities.TryGetComponent(entity, out AreaFire area)) aim = area.Center - place.Position;
        else if (context.Entities.IsAlive(state.Target) && context.Entities.TryGetComponent(state.Target, out WorldTransform target))
            aim = target.Position - place.Position;
        else (aim, aims) = (Vector3.Transform(Vector3.UnitZ, place.Rotation), false);

        // Straight above the vehicle every direction is right.
        if (aim.X * aim.X + aim.Z * aim.Z < 1.0f && aims) return true;
        float heading = MathF.Atan2(aim.X, aim.Z);
        GunMount turned = gun.TurnedTowards(heading, speed * (float)context.TickDuration.TotalSeconds);
        if (turned != gun) context.Entities.SetComponent(entity, turned);
        return turned.PointsAt(heading);
    }

    /// <summary>Hurts all other enemies in flight around a bursting shell.</summary>
    private void Burst(SimulationContext context, EntityId source, EntityId target, FactionId faction, WeaponDefinition definition,
        Vector3 place, Vector3 direction)
    {
        if (definition.AirBurst is not { } burst) return;
        foreach (EntityId near in context.Entities.Query<AirMovementState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (near == target || !context.Entities.GetComponent<AirMovementState>(near).IsAirborne) continue;
            Vector3 position = context.Entities.GetComponent<WorldTransform>(near).Position;
            float distance = Vector3.Distance(position, place);
            if (distance > burst.RadiusMeters || !context.Entities.TryGetComponent(near, out Combatant combatant) ||
                combatant.Faction == faction || !context.Entities.TryGetComponent(near, out HealthState health) || health.IsDepleted) continue;
            _runtime.QueueDamage(source, near, EntityId.Invalid, definition.Id, position,
                CreateProjectileDirection(direction, Quaternion.Identity), burst.At(definition.Damage, distance));
        }
    }

    /// <summary>Hurts all other enemies on the ground around the place that a shell hits.</summary>
    private void BurstOnGround(SimulationContext context, in ProjectileState shell, EntityId target, Vector3 place)
    {
        if (_spatialIndex is null || !_weapons.TryGet(shell.Weapon, out WeaponDefinition? definition) || definition!.GroundBurst is not { } burst) return;
        _spatialIndex.QueryRadius(place, burst.RadiusMeters, _projectileQueryBuffer, new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        foreach (EntityId near in _projectileQueryBuffer.Results)
        {
            if (near == target || !context.Entities.IsAlive(near) || !context.Entities.TryGetComponent(near, out Combatant combatant) || combatant.Faction == shell.Faction ||
                context.Entities.HasComponent<Passenger>(near) || !context.Entities.TryGetComponent(near, out HealthState health) || health.IsDepleted ||
                !context.Entities.TryGetComponent(near, out WorldTransform pose)) continue;
            Vector3 way = pose.Position - place;
            if (way.Length() > burst.RadiusMeters) continue;
            _runtime.QueueDamage(shell.Source, near, EntityId.Invalid, shell.Weapon, pose.Position, CreateProjectileDirection(way, Quaternion.Identity), burst.At(shell.Damage, way.Length()));
        }
    }

    private void FireAtArea(
        SimulationContext context,
        EntityId entity,
        in WeaponState state,
        WeaponDefinition definition,
        in AreaFire area)
    {
        // Another order or a resupply trip ends the fire without telling the weapon.
        if (!context.Entities.TryGetComponent(entity, out CombatOrderState order) ||
            order.Kind != CombatOrderKind.SuppressArea ||
            context.Entities.HasComponent<ResupplyOrder>(entity))
        {
            _endedAreaFire.Add(entity);
            return;
        }

        if (!state.IsReady(context.Tick) || definition.LoadedOnGround && state.MagazineShotsRemaining == 0 ||
            definition.FiresAhead && !IsAhead(context.Entities.GetComponent<WorldTransform>(entity), area.Center) ||
            !WeaponSetupSystem.CanFire(context.Entities, entity, context.Entities.GetComponent<WorldTransform>(entity).Position, area.Center) ||
            context.Entities.TryGetComponent(entity, out SuppressionState suppression) &&
            suppression.Level == SuppressionLevel.Pinned)
        {
            return;
        }

        if (!context.Entities.TryGetComponent(entity, out AmmunitionState ammunition) ||
            !AmmunitionConsumption.TryConsume(_inventories, ammunition, definition.AmmunitionPerShot))
        {
            _endedAreaFire.Add(entity);
            return;
        }

        WorldTransform transform = context.Entities.GetComponent<WorldTransform>(entity);
        Vector3 impact = SuppressiveFire.ImpactPoint(area.Center, entity, context.Tick);
        if (_terrain is not null && _terrain.TrySampleHeight(impact.X, impact.Z, out float height)) impact.Y = height;

        if (TryStop(transform.Position, impact, out Vector3 wall)) impact = wall;

        _runtime.RecordShot(entity, EntityId.Invalid, definition.Id, transform.Position, definition.AmmunitionPerShot);
        _runtime.RecordImpact(entity, EntityId.Invalid, EntityId.Invalid, definition.Id, impact);
        _runtime.QueueGroundImpact(entity, definition.Id, impact,
            CreateProjectileDirection(impact - transform.Position, transform.Rotation));
        context.Entities.SetComponent(entity, AfterShot(state, definition, context.Tick, UnitExperienceRules.FactorsOf(context.Entities, entity).ReloadTime));
    }

    // Units aim at this height, so a shot meets exactly what the line of fire has checked.
    private bool TryStop(Vector3 start, Vector3 end, out Vector3 wall)
    {
        wall = default;
        Vector3 aim = Vector3.UnitY * SolidObstacleSet.AimHeightMeters;
        if (Obstacles is not { IsEmpty: false } || !Obstacles.TryHit(start + aim, end + aim, out float part)) return false;
        wall = Vector3.Lerp(start, end, part);
        return true;
    }

    // Runs after the weapon query, which does not allow components to be added or removed.
    private void EndAreaFire(SimulationContext context)
    {
        foreach (EntityId entity in _endedAreaFire)
        {
            context.Entities.RemoveComponent<AreaFire>(entity);
            if (context.Entities.TryGetComponent(entity, out CombatOrderState order) &&
                order.Kind == CombatOrderKind.SuppressArea && !context.Entities.HasComponent<ResupplyOrder>(entity))
            {
                SuppressAreaCommand.HoldPosition(context, entity, order);
            }
        }
    }

    internal static bool IsAhead(in WorldTransform source, Vector3 target, float degrees = GunshipSystem.AheadDegrees)
    {
        Vector3 nose = Vector3.Transform(Vector3.UnitZ, source.Rotation), way = target - source.Position;
        Vector2 ahead = new(nose.X, nose.Z), wanted = new(way.X, way.Z);
        return Vector2.Dot(ahead, wanted) >= ahead.Length() * wanted.Length() * MathF.Cos(degrees * MathF.PI / 180);
    }

    private static Vector3 MissedPoint(Vector3 target, Vector3 delta, Vector3 flight)
    {
        Vector3 behind = flight.LengthSquared() > 1.0f ? -Vector3.Normalize(flight) : Vector3.UnitY;
        return target + behind * MissMeters + delta * 0.1f;
    }

    /// <summary>Seconds until a shot meets a target that keeps its speed, or zero when it never does.</summary>
    private static float FlightSeconds(Vector3 delta, Vector3 velocity, float speed)
    {
        float a = speed * speed - velocity.LengthSquared();
        if (velocity == Vector3.Zero || a <= 0.0f) return 0.0f;
        float b = Vector3.Dot(delta, velocity);
        return (b + MathF.Sqrt(b * b + a * delta.LengthSquared())) / a;
    }

    private static WeaponState AfterShot(
        in WeaponState state,
        WeaponDefinition definition,
        SimulationTick tick,
        double reloadTime,
        double fireTime = 1)
    {
        reloadTime *= fireTime;
        // A gun that takes one round at a time reloads between its shots.
        int interval = definition.MagazineSize == 1 ? UnitExperienceRules.ReloadTicks(definition.FireIntervalTicks, reloadTime)
            : fireTime == 1 ? definition.FireIntervalTicks : Math.Max(1, (int)Math.Round(definition.FireIntervalTicks * fireTime));
        int remainingMagazineShots =
            state.MagazineShotsRemaining - 1;
        SimulationTick nextFireTick =
            new(
                checked(
                    tick.Value +
                    (ulong)interval));

        SimulationTick reloadUntilTick =
            state.ReloadUntilTick;

        if (remainingMagazineShots <= 0 && definition.RoundReloadTicks is null && !definition.LoadedOnGround)
        {
            remainingMagazineShots =
                definition.MagazineSize;

            reloadUntilTick =
                definition.ReloadTicks > 0
                    ? new SimulationTick(
                        checked(
                            tick.Value +
                            (ulong)UnitExperienceRules.ReloadTicks(definition.ReloadTicks, reloadTime)))
                    : tick;
        }

        return state with
        {
            MagazineShotsRemaining =
                remainingMagazineShots,
            NextFireTick = nextFireTick,
            ReloadUntilTick = reloadUntilTick
        };
    }

    private void CreatePendingProjectiles(
        SimulationContext context)
    {
        for (int index = 0;
             index < _projectileSpawns.Count;
             index++)
        {
            ProjectileSpawnRequest spawn =
                _projectileSpawns[index];

            if (!context.Entities.IsAlive(spawn.Source))
            {
                continue;
            }

            EntityId projectile =
                context.Entities.CreateEntity();

            context.Entities.AddComponent(
                projectile,
                new WorldTransform(
                    spawn.Position,
                    Quaternion.Identity,
                    Vector3.One));
            context.Entities.AddComponent(
                projectile,
                new ProjectileState(
                    spawn.Source,
                    spawn.Faction,
                    spawn.Definition.Id,
                    spawn.Direction *
                        spawn.Definition.ProjectileSpeedMetersPerSecond,
                    spawn.Definition.ProjectileLifetimeTicks,
                    spawn.Definition.ProjectileRadiusMeters,
                    spawn.Definition.Damage));

            if (spawn.Definition.DeliveryModel == WeaponDeliveryModel.GuidedMissile)
                context.Entities.AddComponent(projectile, new GuidedMissile(spawn.Target, context.Tick, MissileLoss.None, false));
            if (spawn.Definition.DeliveryModel == WeaponDeliveryModel.SeekingMissile)
                context.Entities.AddComponent(projectile, new SeekingMissile(spawn.Target, context.Tick, MissileLoss.None));

            if (context.Entities.HasComponent<BridgeCombat>(spawn.Target))
                context.Entities.AddComponent(projectile, new BridgeProjectileTarget(spawn.Target));

            _runtime.RecordProjectileSpawned(
                spawn.Source,
                spawn.Target,
                projectile,
                spawn.Definition.Id,
                spawn.Position);
        }
    }

    private bool TryFindProjectileHit(
        EntityRegistry entities,
        EntityId projectile,
        in ProjectileState state,
        Vector3 start,
        Vector3 end,
        out EntityId target,
        out Vector3 impactPosition)
    {
        return _spatialIndex is null
            ? TryFindProjectileHitFromEntities(
                entities,
                projectile,
                state,
                start,
                end,
                out target,
                out impactPosition)
            : TryFindProjectileHitFromSpatialIndex(
                entities,
                projectile,
                state,
                start,
                end,
                out target,
                out impactPosition);
    }

    private bool TryFindProjectileHitFromSpatialIndex(
        EntityRegistry entities,
        EntityId projectile,
        in ProjectileState state,
        Vector3 start,
        Vector3 end,
        out EntityId target,
        out Vector3 impactPosition)
    {
        AxisAlignedBounds sweptBounds =
            CreateSweptBounds(
                start,
                end,
                state.RadiusMeters);

        _spatialIndex!.QueryAabb(
            sweptBounds,
            _projectileQueryBuffer,
            order: SpatialQueryOrder.StableEntityId);

        EntityId bestTarget = EntityId.Invalid;
        float bestT = float.PositiveInfinity;

        ReadOnlySpan<EntityId> candidates =
            _projectileQueryBuffer.Results;

        for (int index = 0;
             index < candidates.Length;
             index++)
        {
            EntityId candidate = candidates[index];

            if (!IsEligibleProjectileTarget(
                    entities,
                    projectile,
                    state,
                    candidate) ||
                !_spatialIndex.TryGetEntry(
                    candidate,
                    out SpatialEntry entry))
            {
                continue;
            }

            AxisAlignedBounds expanded =
                ExpandBounds(
                    entry.Bounds,
                    state.RadiusMeters);

            if (!TryIntersectSegment(
                    start,
                    end,
                    expanded,
                    out float t))
            {
                continue;
            }

            if (t < bestT ||
                (t == bestT &&
                 (!bestTarget.IsValid ||
                  candidate < bestTarget)))
            {
                bestT = t;
                bestTarget = candidate;
            }
        }

        // Bridges are combat geometry only; registering them as spatial obstacles
        // would obstruct an operational crossing.
        if (entities.TryGetComponent(projectile, out BridgeProjectileTarget intent) &&
            entities.TryGetComponent(intent.Bridge, out WorldTransform bridgePose))
        {
            EntityId candidate = intent.Bridge;
            AxisAlignedBounds bounds = ExpandBounds(
                CreateTargetBounds(entities, candidate, bridgePose), state.RadiusMeters);
            if (IsEligibleProjectileTarget(entities, projectile, state, candidate) &&
                TryIntersectSegment(start, end, bounds, out float t) &&
                (t < bestT || (t == bestT && (!bestTarget.IsValid || candidate < bestTarget))))
            {
                bestT = t;
                bestTarget = candidate;
            }
        }

        return CompleteHit(
            start,
            end,
            bestTarget,
            bestT,
            out target,
            out impactPosition);
    }

    private bool TryFindProjectileHitFromEntities(
        EntityRegistry entities,
        EntityId projectile,
        in ProjectileState state,
        Vector3 start,
        Vector3 end,
        out EntityId target,
        out Vector3 impactPosition)
    {
        EntityId bestTarget = EntityId.Invalid;
        float bestT = float.PositiveInfinity;

        foreach (EntityId candidate in
                 entities.Query<HealthState, WorldTransform>(
                     QueryIterationOrder.StableByEntityIndex))
        {
            if (!IsEligibleProjectileTarget(
                    entities,
                    projectile,
                    state,
                    candidate))
            {
                continue;
            }

            WorldTransform transform =
                entities.GetComponent<WorldTransform>(
                    candidate);
            AxisAlignedBounds bounds =
                CreateTargetBounds(
                    entities,
                    candidate,
                    transform);
            AxisAlignedBounds expanded =
                ExpandBounds(
                    bounds,
                    state.RadiusMeters);

            if (!TryIntersectSegment(
                    start,
                    end,
                    expanded,
                    out float t))
            {
                continue;
            }

            if (t < bestT ||
                (t == bestT &&
                 (!bestTarget.IsValid ||
                  candidate < bestTarget)))
            {
                bestT = t;
                bestTarget = candidate;
            }
        }

        return CompleteHit(
            start,
            end,
            bestTarget,
            bestT,
            out target,
            out impactPosition);
    }

    private bool IsEligibleProjectileTarget(
        EntityRegistry entities,
        EntityId projectile,
        in ProjectileState state,
        EntityId candidate)
    {
        if (candidate == projectile ||
            candidate == state.Source ||
            !entities.IsAlive(candidate) ||
            !entities.TryGetComponent(
                candidate,
                out HealthState health) ||
            health.IsDepleted ||
            !entities.TryGetComponent(
                candidate,
                out Combatant combatant))
        {
            return false;
        }

        if (entities.HasComponent<BridgeCombat>(candidate) &&
            (!entities.TryGetComponent(projectile, out BridgeProjectileTarget intent) || intent.Bridge != candidate))
            return false;

        if (combatant.Faction == state.Faction)
        {
            return false;
        }

        // A shell passes over a trench or an obstacle unless that is the target itself. Walls stop it.
        if (Fortification.IsLow(entities, candidate) &&
            (!entities.TryGetComponent(state.Source, out WeaponState gun) || gun.Target != candidate))
            return false;

        if (entities.TryGetComponent(
                candidate,
                out Targetable targetable))
        {
            WeaponDefinition weapon =
                _weapons.GetRequired(
                    state.Weapon);

            if (!weapon.Effectiveness.CanEngage(
                    targetable.Class) &&
                !(Fortification.KindOf(entities, candidate) == FortificationKind.Bunker && GarrisonRules.CanFight(entities, weapon.Effectiveness, candidate, targetable.Class)))
            {
                return false;
            }
        }

        return true;
    }

    private static AxisAlignedBounds CreateTargetBounds(
        EntityRegistry entities,
        EntityId entity,
        in WorldTransform transform)
    {
        if (entities.TryGetComponent(
                entity,
                out SpatialPresence presence))
        {
            return presence.CreateEntry(
                entity,
                transform).Bounds;
        }

        CombatHitbox hitbox =
            entities.TryGetComponent(
                entity,
                out CombatHitbox configured)
                ? configured
                : CombatHitbox.Default;

        return new AxisAlignedBounds(
            transform.Position - hitbox.HalfExtents,
            transform.Position + hitbox.HalfExtents);
    }

    private static AxisAlignedBounds CreateSweptBounds(
        Vector3 start,
        Vector3 end,
        float radius)
    {
        Vector3 expansion =
            new(radius, radius, radius);

        return new AxisAlignedBounds(
            Vector3.Min(start, end) - expansion,
            Vector3.Max(start, end) + expansion);
    }

    private static AxisAlignedBounds ExpandBounds(
        in AxisAlignedBounds bounds,
        float radius)
    {
        Vector3 expansion =
            new(radius, radius, radius);

        return new AxisAlignedBounds(
            bounds.Minimum - expansion,
            bounds.Maximum + expansion);
    }

    private static bool TryIntersectSegment(
        Vector3 start,
        Vector3 end,
        in AxisAlignedBounds bounds,
        out float t)
    {
        Vector3 direction = end - start;
        float minimumT = 0.0f;
        float maximumT = 1.0f;

        if (!ClipAxis(
                start.X,
                direction.X,
                bounds.Minimum.X,
                bounds.Maximum.X,
                ref minimumT,
                ref maximumT) ||
            !ClipAxis(
                start.Y,
                direction.Y,
                bounds.Minimum.Y,
                bounds.Maximum.Y,
                ref minimumT,
                ref maximumT) ||
            !ClipAxis(
                start.Z,
                direction.Z,
                bounds.Minimum.Z,
                bounds.Maximum.Z,
                ref minimumT,
                ref maximumT))
        {
            t = 0.0f;
            return false;
        }

        t = minimumT;
        return true;
    }

    private static bool ClipAxis(
        float start,
        float direction,
        float minimum,
        float maximum,
        ref float minimumT,
        ref float maximumT)
    {
        if (MathF.Abs(direction) <= SegmentEpsilon)
        {
            return start >= minimum &&
                   start <= maximum;
        }

        float inverse = 1.0f / direction;
        float first = (minimum - start) * inverse;
        float second = (maximum - start) * inverse;

        if (first > second)
        {
            (first, second) = (second, first);
        }

        minimumT = MathF.Max(minimumT, first);
        maximumT = MathF.Min(maximumT, second);

        return minimumT <= maximumT &&
               maximumT >= 0.0f &&
               minimumT <= 1.0f;
    }

    private static bool CompleteHit(
        Vector3 start,
        Vector3 end,
        EntityId bestTarget,
        float bestT,
        out EntityId target,
        out Vector3 impactPosition)
    {
        if (!bestTarget.IsValid ||
            !float.IsFinite(bestT))
        {
            target = EntityId.Invalid;
            impactPosition = default;
            return false;
        }

        target = bestTarget;
        impactPosition =
            Vector3.Lerp(
                start,
                end,
                Math.Clamp(bestT, 0.0f, 1.0f));
        return true;
    }

    private static Vector3 CreateProjectileDirection(
        Vector3 targetDelta,
        Quaternion sourceRotation)
    {
        if (targetDelta.LengthSquared() >
            DirectionEpsilonSquared)
        {
            return Vector3.Normalize(targetDelta);
        }

        Vector3 forward =
            Vector3.Transform(
                Vector3.UnitZ,
                sourceRotation);

        return forward.LengthSquared() >
            DirectionEpsilonSquared
                ? Vector3.Normalize(forward)
                : Vector3.UnitZ;
    }

    private readonly record struct ProjectileSpawnRequest(
        EntityId Source,
        EntityId Target,
        FactionId Faction,
        WeaponDefinition Definition,
        Vector3 Position,
        Vector3 Direction);
}
