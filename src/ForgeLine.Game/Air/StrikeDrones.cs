using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Why a team with attack drones does not start one.</summary>
public enum StrikeHold : byte
{
    None = 0,

    /// <summary>All drones that it carried are used.</summary>
    NoDrones = 1,

    /// <summary>It steers as many as it can.</summary>
    AllInAir = 2,

    /// <summary>The whole side has as many attack drones in the air as a match allows.</summary>
    SideLimit = 3,

    /// <summary>A jammer reaches the team, so it could not steer anything.</summary>
    Jammed = 4
}

/// <summary>Belongs to a team whose weapon is an attack drone.</summary>
/// <param name="Stock">Drones that are left. The part behind the point is a replacement on its way.</param>
/// <param name="Target">A launch that waits for the end of this tick.</param>
public readonly record struct StrikeLauncher(UnitId Drone, int Capacity, double Stock, int InAir, StrikeHold Hold, EntityId Target)
{
    /// <summary>One operator for each drone. The third soldier prepares the next one.</summary>
    public const int MaximumInAir = 2;

    /// <summary>
    /// Attack drones of one side at the same time. 100 of them, which is more than four sides may have, stay within a small
    /// part of a tick.
    /// </summary>
    public const int MaximumPerSide = 24;

    public bool CanLaunch => Hold == StrikeHold.None && Stock >= 1.0 && InAir < MaximumInAir && !Target.IsValid;
}

public enum StrikePhase : byte
{
    /// <summary>Flies to the place where its side sees the target.</summary>
    Approach = 0,

    /// <summary>Comes down on the target.</summary>
    Dive = 1,

    /// <summary>Lost its target in the dive. It goes straight on into the ground.</summary>
    Missed = 2,

    /// <summary>Nobody sees the target any more, so it flies back and can be used again.</summary>
    Returning = 3,

    Landing = 4,

    /// <summary>Has no team or no battery left and goes down where it is.</summary>
    Lost = 5
}

/// <summary>An attack drone in the air.</summary>
/// <param name="Place">Where its side last saw the target.</param>
/// <param name="SeenAt">When that was.</param>
/// <param name="Warned">The target has noticed the drone and has answered.</param>
public readonly record struct StrikeDrone(
    EntityId Team,
    EntityId Target,
    WeaponId Weapon,
    Vector3 Place,
    SimulationTick SeenAt,
    SimulationTick EndsAt,
    StrikePhase Phase,
    bool Warned);

/// <summary>Starts attack drones, flies them into their targets and brings back those that found none.</summary>
/// <remarks>It runs after the movement, so a drone hits the target where it is in the same tick.</remarks>
public sealed class StrikeDroneSystem : ISimulationSystem
{
    /// <summary>A drone gives up a target that its side has not seen for this long.</summary>
    public const int LostTargetTicks = 3 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>The crew sees or hears a drone from here.</summary>
    public const float NoticeMeters = 130.0f;

    public const float DiveMetersPerSecond = 34.0f;

    /// <summary>Of ten drones that dive between trees, this many reach the ground without a branch.</summary>
    public const float WoodsHitChance = 0.5f;

    // A steep dive meets the roof. From behind, a flat one meets the engine.
    private const float SteepDive = 0.7f;
    private const float FlatDive = 1.6f;
    private const float BehindCosine = 0.5f;
    private const float StartHeightMeters = 1.5f;
    private const float LandingMeters = 10.0f;
    private const float RecoveryMeters = 30.0f;
    private const float HitHeightMeters = 1.0f;
    private const float LinkReserve = 1.15f;

    private readonly UnitFactory _factory;
    private readonly UnitDefinitionCatalog _definitions;
    private readonly WeaponCatalog _weapons;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly CombatRuntime _runtime;
    private readonly InventoryStore _inventories;
    private readonly ITerrainQuery _terrain;
    private readonly List<EntityId> _units = [];
    private readonly Dictionary<PlayerId, int> _perSide = [];
    private readonly Dictionary<EntityId, int> _perTeam = [];

    public StrikeDroneSystem(UnitFactory factory, UnitDefinitionCatalog definitions, WeaponCatalog weapons, FactionIntelligenceStore intelligence,
        InventoryStore inventories, CombatRuntime runtime, ITerrainQuery terrain)
    {
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(weapons);
        ArgumentNullException.ThrowIfNull(intelligence);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(terrain);
        (_factory, _definitions, _weapons, _intelligence, _inventories, _runtime, _terrain) = (factory, definitions, weapons, intelligence, inventories, runtime, terrain);
    }

    internal SolidObstacleSet? Obstacles { get; init; }

    internal SmokeScreenSet? Smoke { get; init; }

    internal TacticalAreaSet? Areas { get; init; }

    public SimulationPhase Phase => SimulationPhase.Combat;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<StrikeLauncher>() + entities.GetComponentCount<StrikeDrone>() == 0) return;

        Collect<StrikeDrone>(entities);
        foreach (EntityId drone in _units) Fly(context, drone, entities.GetComponent<StrikeDrone>(drone));
        Count(entities);
        Collect<StrikeLauncher>(entities);
        foreach (EntityId team in _units) Launch(context, team, entities.GetComponent<StrikeLauncher>(team));
        Report(entities);
    }

    private void Collect<T>(EntityRegistry entities) where T : struct
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }

    private void Launch(SimulationContext context, EntityId team, StrikeLauncher launcher)
    {
        if (!launcher.Target.IsValid) return;
        EntityRegistry entities = context.Entities;
        EntityId target = launcher.Target;
        launcher = launcher with { Target = EntityId.Invalid };
        if (entities.IsAlive(target) && entities.TryGetComponent(target, out WorldTransform aim) &&
            entities.TryGetComponent(team, out WorldTransform place) && entities.TryGetComponent(team, out WeaponState weapon))
        {
            UnitDefinition definition = _definitions[launcher.Drone];
            PlayerId owner = entities.GetComponent<ControllableEntity>(team).Owner;
            // Several teams can fire in the same tick. The last ones may find the side full and keep their drone.
            if (_perSide.GetValueOrDefault(owner) >= StrikeLauncher.MaximumPerSide)
            {
                entities.SetComponent(team, launcher);
                entities.SetComponent(team, weapon with { NextFireTick = context.Tick, ReloadUntilTick = context.Tick });
                if (entities.TryGetComponent(team, out AmmunitionState ammunition))
                    _inventories.Add(ammunition.InventoryId, ResourceIds.Ammunition, _weapons.GetRequired(weapon.WeaponId).AmmunitionPerShot);
                return;
            }

            EntityId drone = _factory.Create(definition, place.Position, owner);
            _perSide[owner] = _perSide.GetValueOrDefault(owner) + 1;
            _perTeam[team] = _perTeam.GetValueOrDefault(team) + 1;
            Vector3 start = place.Position + Vector3.UnitY * StartHeightMeters;
            entities.SetComponent(drone, entities.GetComponent<WorldTransform>(drone) with { Position = start });
            entities.SetComponent(drone, AirMovementState.At(start));
            entities.AddComponent(drone, new StrikeDrone(team, target, weapon.WeaponId, aim.Position, context.Tick,
                new(context.Tick.Value + (ulong)definition.Link!.FlightTicks), StrikePhase.Approach, false));
            launcher = launcher with { Stock = launcher.Stock - 1.0 };
        }

        entities.SetComponent(team, launcher);
    }

    // The next shots of this side depend on what is in the air now.
    private void Count(EntityRegistry entities)
    {
        _perSide.Clear();
        _perTeam.Clear();
        foreach (EntityId drone in entities.Query<StrikeDrone, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
        {
            PlayerId owner = entities.GetComponent<ControllableEntity>(drone).Owner;
            EntityId team = entities.GetComponent<StrikeDrone>(drone).Team;
            _perSide[owner] = _perSide.GetValueOrDefault(owner) + 1;
            _perTeam[team] = _perTeam.GetValueOrDefault(team) + 1;
        }

    }

    private void Report(EntityRegistry entities)
    {
        foreach (EntityId team in _units)
        {
            StrikeLauncher launcher = entities.GetComponent<StrikeLauncher>(team);
            PlayerId owner = entities.GetComponent<ControllableEntity>(team).Owner;
            int flying = _perTeam.GetValueOrDefault(team);
            StrikeHold hold = launcher.Stock < 1.0 ? StrikeHold.NoDrones
                : entities.HasComponent<Jammed>(team) ? StrikeHold.Jammed
                : flying >= StrikeLauncher.MaximumInAir ? StrikeHold.AllInAir
                : _perSide.GetValueOrDefault(owner) >= StrikeLauncher.MaximumPerSide ? StrikeHold.SideLimit : StrikeHold.None;
            StrikeLauncher updated = launcher with { InAir = flying, Hold = hold };
            if (updated != launcher) entities.SetComponent(team, updated);
        }
    }

    private void Fly(SimulationContext context, EntityId drone, StrikeDrone strike)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(drone, out HealthState health) && health.IsDepleted) return;
        StrikeDrone before = strike;
        AirMovement movement = entities.GetComponent<AirMovement>(drone);
        AirMovementState state = entities.GetComponent<AirMovementState>(drone);
        Vector3 position = entities.GetComponent<WorldTransform>(drone).Position;
        PlayerId owner = entities.GetComponent<ControllableEntity>(drone).Owner;
        bool linked = DroneRules.TryPlaceOf(entities, strike.Team, out Vector3 team) &&
            Distance(position, team) <= _definitions[entities.GetComponent<UnitIdentity>(drone).UnitId].Link!.RangeMeters * LinkReserve;

        if (strike.Phase >= StrikePhase.Landing && state.Status == FlightStatus.Down)
        {
            if (strike.Phase == StrikePhase.Landing && linked && Distance(position, team) <= RecoveryMeters &&
                entities.TryGetComponent(strike.Team, out StrikeLauncher launcher))
                entities.SetComponent(strike.Team, launcher with { Stock = Math.Min(launcher.Capacity, launcher.Stock + 1.0) });
            _runtime.QueueRemoval(drone);
            return;
        }

        bool alive = entities.IsAlive(strike.Target) && !(entities.TryGetComponent(strike.Target, out HealthState left) && left.IsDepleted);
        bool seen = alive && DroneRules.Knows(entities, _intelligence, owner, strike.Target);
        if (seen) strike = strike with { Place = entities.GetComponent<WorldTransform>(strike.Target).Position, SeenAt = context.Tick };

        bool jammed = entities.HasComponent<Jammed>(drone);
        if (strike.Phase is StrikePhase.Approach or StrikePhase.Returning && (!linked || jammed || context.Tick >= strike.EndsAt))
        {
            strike = strike with { Phase = StrikePhase.Lost };
            TacticalCommandUtilities.ClearMovementIntent(context, drone);
            Put(entities, drone, new LandingOrder(position));
        }
        else if (strike.Phase == StrikePhase.Approach && (!alive || context.Tick.Value > strike.SeenAt.Value + LostTargetTicks))
        {
            strike = strike with { Phase = StrikePhase.Returning };
        }

        if (strike.Phase == StrikePhase.Returning && Distance(position, team) <= LandingMeters)
        {
            strike = strike with { Phase = StrikePhase.Landing };
            TacticalCommandUtilities.ClearMovementIntent(context, drone);
        }

        switch (strike.Phase)
        {
            case StrikePhase.Approach:
                strike = strike with { Warned = strike.Warned || Warn(context, drone, strike, position) };
                if (seen && ReadyToDive(entities, strike, movement, state, position))
                {
                    TacticalCommandUtilities.ClearMovementIntent(context, drone);
                    entities.AddComponent(drone, default(Diving));
                    strike = strike with { Phase = FindsAWay(drone, strike) ? StrikePhase.Dive : StrikePhase.Missed };
                }
                else Go(context, drone, owner, strike.Place);
                break;
            case StrikePhase.Dive or StrikePhase.Missed:
                if (!Dive(context, drone, ref strike, state, position, seen)) return;
                break;
            case StrikePhase.Returning:
                Go(context, drone, owner, team);
                break;
            case StrikePhase.Landing:
                Put(entities, drone, new LandingOrder(team));
                break;
        }

        if (strike != before) entities.SetComponent(drone, strike);
    }

    private static bool ReadyToDive(EntityRegistry entities, in StrikeDrone strike, in AirMovement movement, in AirMovementState state, Vector3 position)
    {
        float height = position.Y - strike.Place.Y;
        // Just after the start it still climbs.
        if (height < movement.HeightOf(state.Height) * 0.6f) return false;
        Vector3 way = strike.Place - position;
        way.Y = 0.0f;
        float distance = way.Length();
        if (distance <= height * SteepDive) return true;
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, entities.GetComponent<WorldTransform>(strike.Target).Rotation);
        return distance <= height * FlatDive && Vector3.Dot(ahead, way / distance) > BehindCosine;
    }

    // Trees catch some of them. The result depends only on the drone and the target, so replays match.
    private bool FindsAWay(EntityId drone, in StrikeDrone strike)
    {
        if (Areas is null || Areas.VisualScreenAt(strike.Place).Length == 0) return true;
        uint hash = unchecked((uint)drone.Index * 2654435761u ^ (uint)drone.Generation * 40503u ^ (uint)strike.Target.Index * 2246822519u);
        hash = unchecked((hash ^ hash >> 15) * 2246822519u);
        return (hash >> 8) / (float)(1 << 24) < WoodsHitChance;
    }

    /// <summary>One step down. False when the drone is gone.</summary>
    private bool Dive(SimulationContext context, EntityId drone, ref StrikeDrone strike, in AirMovementState state, Vector3 position, bool seen)
    {
        EntityRegistry entities = context.Entities;
        float step = DiveMetersPerSecond * (float)context.TickDuration.TotalSeconds;
        Vector3 aim = strike.Place + Vector3.UnitY * HitHeightMeters;
        // The camera needs a free view to the end. A cloud around the target hides it.
        if (strike.Phase == StrikePhase.Dive && (!seen || entities.HasComponent<Jammed>(drone) || Smoke?.Contains(strike.Place) == true)) strike = strike with { Phase = StrikePhase.Missed };
        bool locked = strike.Phase == StrikePhase.Dive;
        Vector3 direction = locked || state.Status != FlightStatus.Diving ? aim - position : state.Velocity;
        // Without its target it flies past.
        if (!locked && state.Status != FlightStatus.Diving) direction += Vector3.Normalize(direction with { Y = 0 } + Vector3.UnitZ * 0.001f) * MissMeters;
        float distance = (aim - position).Length();
        direction = Vector3.Normalize(direction);
        Vector3 next = position + direction * step;
        if (Obstacles is { IsEmpty: false } && Obstacles.TryHit(position, locked && distance < step ? aim : next, out float part))
        {
            Crash(drone, strike, position + direction * (step * part));
            return false;
        }

        if (locked && distance <= step)
        {
            _runtime.RecordImpact(strike.Team, strike.Target, drone, strike.Weapon, aim);
            _runtime.QueueDamage(strike.Team, strike.Target, drone, strike.Weapon, aim, direction, _weapons.GetRequired(strike.Weapon).Damage);
            _runtime.QueueRemoval(drone);
            return false;
        }

        if (_terrain.TrySampleHeight(next.X, next.Z, out float ground) && next.Y <= ground)
        {
            Crash(drone, strike, next with { Y = ground });
            return false;
        }

        float heading = MathF.Atan2(direction.X, direction.Z);
        entities.SetComponent(drone, entities.GetComponent<WorldTransform>(drone) with
        {
            Position = next,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading)
        });
        entities.SetComponent(drone, state with { Velocity = direction * DiveMetersPerSecond, HeadingRadians = heading, Status = FlightStatus.Diving });
        return true;
    }

    private const float MissMeters = 12.0f;

    private void Crash(EntityId drone, in StrikeDrone strike, Vector3 place)
    {
        _runtime.RecordImpact(strike.Team, EntityId.Invalid, drone, strike.Weapon, place);
        _runtime.QueueRemoval(drone);
    }

    /// <summary>A crew that sees or hears the drone puts smoke around itself. It drives on, because no order changes.</summary>
    private static bool Warn(SimulationContext context, EntityId drone, in StrikeDrone strike, Vector3 position)
    {
        EntityRegistry entities = context.Entities;
        if (!entities.IsAlive(strike.Target) || !entities.TryGetComponent(strike.Target, out WorldTransform vehicle) ||
            Distance(position, vehicle.Position) > NoticeMeters) return false;
        if (entities.HasComponent<KeepsSmoke>(strike.Target)) return true;
        SmokeLauncher.TryCover(context, strike.Target);
        return true;
    }

    private static void Go(SimulationContext context, EntityId drone, PlayerId owner, Vector3 place)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(drone, out MovementOrder order) && Distance(order.WorldTarget, place) <= 0.5f) return;
        Put(entities, drone, new MovementOrder(owner, place, context.Tick, context.Tick));
    }

    private static void Put<T>(EntityRegistry entities, EntityId entity, in T component) where T : struct
    {
        if (entities.HasComponent<T>(entity)) entities.SetComponent(entity, component);
        else entities.AddComponent(entity, component);
    }

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}

/// <summary>Marks a drone in its last dive. The movement in the air leaves it alone.</summary>
public readonly record struct Diving;
