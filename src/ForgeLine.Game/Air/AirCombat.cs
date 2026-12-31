using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>The weapons of a fighter. They share one stock of ammunition.</summary>
public readonly record struct FighterArms(WeaponId Missiles, WeaponId Gun);

/// <summary>What a fighter does in the air.</summary>
public enum AirCombatStep : byte
{
    /// <summary>Follows its task.</summary>
    Free = 0,

    /// <summary>Flies at its target and fires missiles as soon as they reach it.</summary>
    Approach = 1,

    /// <summary>Has passed the target or is too close behind another turn, so it gains distance first.</summary>
    Extend = 2,

    /// <summary>Is close behind its target and fires the gun.</summary>
    Gun = 3,

    /// <summary>Turns away from a missile that comes closer.</summary>
    Evade = 4
}

/// <summary>Weapons and the present fight of a fighter.</summary>
/// <param name="Since">When the present step began.</param>
/// <param name="Until">When it turns back after it has gained distance.</param>
/// <param name="FiresGun">The gun is ready, otherwise the missiles.</param>
/// <param name="Loaded">It took its first rounds aboard.</param>
public readonly record struct AirFighter(AirCombatStep Step, EntityId Target, SimulationTick Since, SimulationTick Until, int Missiles, int Rounds, bool FiresGun, bool Loaded)
{
    /// <summary>Nothing is left that could hurt an aircraft.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSpent => Loaded && Missiles == 0 && Rounds == 0;
}

/// <summary>
/// Leads fighters in the air: who takes which target, approach, missile, turn, gun and breaking off. It runs after the flights and replaces
/// their course while there is somebody to fight. Everything follows from what the own side knows, the places, the speeds and the weapons.
/// </summary>
public sealed class AirCombatSystem(FactionIntelligenceStore intelligence, WeaponCatalog weapons) : ISimulationSystem
{
    /// <summary>A patrol and an escort take on everybody who comes this close to their place.</summary>
    public const float PatrolMeters = 800;

    /// <summary>They follow a target this far before they turn back.</summary>
    public const float PursuitMeters = 1_200;

    /// <summary>A contact that nobody has seen for longer is no target.</summary>
    public const int FreshTicks = 3 * FixedTickClock.DefaultTicksPerSecond;

    private const int TicksPerSecond = FixedTickClock.DefaultTicksPerSecond, LookTicks = 10;
    private const float SharedMeters = 350, SmallMeters = 700, KeepMeters = 150, WarnedMeters = 260, PassedMeters = 420, LeadSeconds = 12, SideRadians = 1.4f;

    private readonly List<EntityId> _units = [];
    private readonly List<(EntityId Unit, FactionId Side, Vector3 Place, Vector3 Velocity, TargetClass Class)> _flyers = [];
    private readonly Dictionary<EntityId, (Vector3 Velocity, float Distance)> _warned = [];
    private readonly Dictionary<(FactionId Side, EntityId Target), int> _taken = [];

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<AirFighter>() == 0) return;
        Collect(entities);
        _units.Clear();
        foreach (EntityId unit in entities.Query<AirFighter, AirMovementState>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
        foreach (EntityId unit in _units)
        {
            AirFighter before = entities.GetComponent<AirFighter>(unit), state = Lead(context, unit, before);
            if (state != before) entities.SetComponent(unit, state);
        }
    }

    private void Collect(EntityRegistry entities)
    {
        _flyers.Clear();
        _taken.Clear();
        _warned.Clear();
        foreach (EntityId unit in entities.Query<AirMovementState, Combatant>(QueryIterationOrder.StableByEntityIndex))
        {
            AirMovementState air = entities.GetComponent<AirMovementState>(unit);
            if (!air.IsAirborne || !entities.TryGetComponent(unit, out HealthState health) || health.IsDepleted || !entities.TryGetComponent(unit, out Targetable target)) continue;
            _flyers.Add((unit, entities.GetComponent<Combatant>(unit).Faction, entities.GetComponent<WorldTransform>(unit).Position, air.Velocity, target.Class));
            if (entities.TryGetComponent(unit, out AirFighter fighter) && fighter.Target.IsValid) Take(entities.GetComponent<Combatant>(unit).Faction, fighter.Target, 1);
        }

        foreach (EntityId projectile in entities.Query<SeekingMissile, ProjectileState>(QueryIterationOrder.StableByEntityIndex))
        {
            SeekingMissile missile = entities.GetComponent<SeekingMissile>(projectile);
            if (missile.Loss != MissileLoss.None || !entities.HasComponent<AirFighter>(missile.Target) || !entities.TryGetComponent(missile.Target, out WorldTransform place)) continue;
            float distance = Vector3.Distance(place.Position, entities.GetComponent<WorldTransform>(projectile).Position);
            if (!_warned.TryGetValue(missile.Target, out var nearest) || distance < nearest.Distance) _warned[missile.Target] = (entities.GetComponent<ProjectileState>(projectile).Velocity, distance);
        }
    }

    private void Take(FactionId side, EntityId target, int count) => _taken[(side, target)] = _taken.GetValueOrDefault((side, target)) + count;

    private AirFighter Lead(SimulationContext context, EntityId unit, AirFighter state)
    {
        EntityRegistry entities = context.Entities;
        AirMovementState air = entities.GetComponent<AirMovementState>(unit);
        if (!air.IsAirborne || !entities.TryGetComponent(unit, out Aircraft aircraft) || aircraft.Step != AircraftStep.Free || air.Status is FlightStatus.Returning or FlightStatus.Sinking ||
            !entities.TryGetComponent(unit, out FlightMember member) || !entities.IsAlive(member.Flight) || entities.GetComponent<AirFlight>(member.Flight) is not { IsScheduled: true } flight)
            return Leave(state, context.Tick);

        HealthState health = entities.GetComponent<HealthState>(unit);
        if (state.IsSpent || health.Fraction < AirFlightRules.LeastHealth)
        {
            // Whoever cannot fight any more leaves the flight and flies home.
            AirFlightRules.Leave(entities, unit);
            AirfieldRules.RequestService(context, unit);
            return Leave(state, context.Tick);
        }

        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        FactionId side = entities.GetComponent<Combatant>(unit).Faction;
        float fastest = AirMovementSystem.PaceOf(entities, unit, movement);
        Vector3 nose = new(MathF.Sin(air.HeadingRadians), 0, MathF.Cos(air.HeadingRadians));
        if (_warned.TryGetValue(unit, out var missile) && missile.Distance < WarnedMeters)
        {
            // Across the way of the missile, on the side to which it has to turn less.
            Vector3 across = Vector3.Normalize(new Vector3(missile.Velocity.Z, 0, -missile.Velocity.X) + nose * 1e-3f);
            if (Vector3.Dot(across, nose) < 0) across = -across;
            Fly(entities, unit, position + across * 400, fastest);
            return Change(state, AirCombatStep.Evade, context.Tick);
        }

        EntityId target = state.Target;
        if ((context.Tick.Value + unit.Index) % LookTicks == 0 || !IsTarget(context, unit, side, flight, target, PursuitMeters, out _)) target = Choose(context, unit, side, flight, state, position);
        if (target != state.Target)
        {
            if (state.Target.IsValid) Take(side, state.Target, -1);
            if (target.IsValid) Take(side, target, 1);
            state = state with { Target = target, Step = AirCombatStep.Free, Since = context.Tick };
        }

        if (!target.IsValid)
        {
            Rise(entities, unit, air, FlightHeight.High);
            return Change(state, AirCombatStep.Free, context.Tick);
        }

        (_, _, Vector3 place, Vector3 velocity, _) = _flyers.Find(flyer => flyer.Unit == target);
        // Close below or above it, so that nothing is in the way of the gun.
        Rise(entities, unit, air, place.Y - position.Y > (movement.HighHeightMeters - movement.LowHeightMeters) * 0.5f || air.Height == FlightHeight.High && position.Y - place.Y < (movement.HighHeightMeters - movement.LowHeightMeters) * 0.5f
            ? FlightHeight.High : FlightHeight.Low);
        Vector3 way = (place - position) with { Y = 0 };
        float distance = way.Length(), off = distance > 1 ? MathF.Acos(Math.Clamp(Vector3.Dot(way / distance, nose), -1, 1)) : 0;
        if (state.Step == AirCombatStep.Extend && context.Tick < state.Until && distance < PursuitMeters)
        {
            Fly(entities, unit, position + nose * 400, fastest);
            return state;
        }

        // Two that turn around each other would never get their nose at each other. So one of them gains distance first, and not both for the same time.
        if (off > SideRadians && distance < PassedMeters)
        {
            float seconds = 1.5f + 3 * Share(unit, target, context.Tick);
            Fly(entities, unit, position + nose * 400, fastest);
            return Change(state, AirCombatStep.Extend, context.Tick) with { Until = new(context.Tick.Value + (ulong)(seconds * TicksPerSecond)) };
        }

        // To where the target will be. In reach of the gun it aims at the target itself and keeps behind it.
        FighterArms arms = entities.GetComponent<FighterArms>(unit);
        bool close = distance <= weapons.GetRequired(arms.Gun).RangeMeters && off < SideRadians;
        Vector3 aim = close ? place + velocity * 0.4f : place + velocity * MathF.Min(distance / fastest, LeadSeconds);
        float pace = close && distance < KeepMeters ? MathF.Max(velocity.Length(), movement.MinimumSpeed) : fastest;
        Fly(entities, unit, aim, pace);
        return Change(state, close ? AirCombatStep.Gun : AirCombatStep.Approach, context.Tick);
    }

    private static AirFighter Leave(AirFighter state, SimulationTick tick) => state.Step == AirCombatStep.Free && !state.Target.IsValid ? state : state with { Step = AirCombatStep.Free, Target = EntityId.Invalid, Since = tick };

    private static AirFighter Change(AirFighter state, AirCombatStep step, SimulationTick tick) => state.Step == step ? state : state with { Step = step, Since = tick };

    /// <summary>The nearest one that the side knows of. Aircraft that attack come first, and everybody takes another one if there are enough.</summary>
    private EntityId Choose(SimulationContext context, EntityId unit, FactionId side, in AirFlight flight, in AirFighter state, Vector3 position)
    {
        if (flight.Kind == FlightOrderKind.Intercept) return IsTarget(context, unit, side, flight, flight.Target, PursuitMeters, out _) ? flight.Target : EntityId.Invalid;
        EntityId best = EntityId.Invalid;
        float least = float.PositiveInfinity;
        foreach ((EntityId other, FactionId faction, Vector3 place, _, TargetClass kind) in _flyers)
        {
            if (faction == side || !IsTarget(context, unit, side, flight, other, other == state.Target ? PursuitMeters : PatrolMeters, out _)) continue;
            if (kind == TargetClass.Drone && state.Rounds == 0) continue;
            float cost = Vector3.Distance(position, place) + (kind == TargetClass.Drone ? SmallMeters : 0) + (_taken.GetValueOrDefault((side, other)) - (other == state.Target ? 1 : 0)) * SharedMeters - (other == state.Target ? KeepMeters : 0);
            if (cost < least) (best, least) = (other, cost);
        }

        return best;
    }

    /// <summary>Whether it flies, belongs to somebody else, is known and is close enough to the place of the task.</summary>
    private bool IsTarget(SimulationContext context, EntityId unit, FactionId side, in AirFlight flight, EntityId target, float meters, out Vector3 place)
    {
        place = default;
        EntityRegistry entities = context.Entities;
        if (!target.IsValid || !entities.IsAlive(target) || !entities.TryGetComponent(target, out Combatant other) || other.Faction == side || !entities.TryGetComponent(target, out AirMovementState air) || !air.IsAirborne ||
            !entities.TryGetComponent(target, out HealthState health) || health.IsDepleted || !FirePolicyRules.PolicyOf(entities, unit).Permits(target, FirePolicyRules.ClassOf(entities, target)) ||
            !intelligence.TryGetContact(side, IntelligenceContactKey.FromEntity(target), out IntelligenceContact contact) || contact.LastSeenTick.Value + FreshTicks < context.Tick.Value) return false;
        place = contact.LastKnownPosition;
        return flight.Kind == FlightOrderKind.Intercept || new Vector2(place.X - flight.Place.X, place.Z - flight.Place.Z).LengthSquared() <= meters * meters;
    }

    private static void Rise(EntityRegistry entities, EntityId unit, in AirMovementState air, FlightHeight height)
    {
        if (air.Height != height) entities.SetComponent(unit, air with { Height = height });
    }

    private static void Fly(EntityRegistry entities, EntityId unit, Vector3 place, float pace)
    {
        var course = new FlightCourse(place, pace, false);
        if (entities.HasComponent<FlightCourse>(unit)) entities.SetComponent(unit, course);
        else entities.AddComponent(unit, course);
    }

    /// <summary>Between 0 and 1. It depends only on who fights whom and when, so every replay gives the same result.</summary>
    private static float Share(EntityId unit, EntityId target, SimulationTick tick)
    {
        ulong hash = (tick.Value + 1) * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)unit.Index * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(uint)target.Index * 0x165667B19E3779F9UL;
        hash = (hash ^ hash >> 30) * 0xBF58476D1CE4E5B9UL;
        hash = (hash ^ hash >> 27) * 0x94D049BB133111EBUL;
        return (hash >> 40) / (float)(1 << 24);
    }
}

/// <summary>Chooses between the missiles and the gun of a fighter and decides when they fire.</summary>
public sealed class FighterWeaponSystem(InventoryStore inventories, WeaponCatalog weapons) : ISimulationSystem
{
    /// <summary>So many missiles of one fighter are on their way at the same time.</summary>
    public const int Salvo = 2;

    /// <summary>The seeker of a missile finds a target this far beside the nose. The gun has to point at it.</summary>
    public const float SeekerDegrees = 35;

    private readonly List<EntityId> _units = [];
    private readonly Dictionary<EntityId, int> _flying = [];

    public SimulationPhase Phase => SimulationPhase.Combat;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<AirFighter>() == 0) return;
        _flying.Clear();
        foreach (EntityId projectile in entities.Query<SeekingMissile, ProjectileState>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<SeekingMissile>(projectile).Loss == MissileLoss.None)
            {
                EntityId source = entities.GetComponent<ProjectileState>(projectile).Source;
                _flying[source] = _flying.GetValueOrDefault(source) + 1;
            }

        _units.Clear();
        foreach (EntityId unit in entities.Query<AirFighter, WeaponState>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
        foreach (EntityId unit in _units)
        {
            AirFighter before = entities.GetComponent<AirFighter>(unit);
            WeaponState old = entities.GetComponent<WeaponState>(unit);
            FighterArms arms = entities.GetComponent<FighterArms>(unit);
            WeaponDefinition missile = weapons.GetRequired(arms.Missiles), gun = weapons.GetRequired(arms.Gun);
            AirMovementState air = entities.GetComponent<AirMovementState>(unit);
            AirFighter state = old.MagazineInitialized && before.Loaded ? before.FiresGun ? before with { Rounds = old.MagazineShotsRemaining } : before with { Missiles = old.MagazineShotsRemaining } : before;
            if (!state.Loaded || !air.IsAirborne) state = Load(entities, unit, state, missile, gun);
            EntityId target = air.IsAirborne && entities.IsAlive(state.Target) ? state.Target : EntityId.Invalid;
            bool fires = false, small = target.IsValid && FirePolicyRules.ClassOf(entities, target) == TargetClass.Drone;
            bool usesGun = state.FiresGun;
            if (target.IsValid)
            {
                WorldTransform place = entities.GetComponent<WorldTransform>(unit);
                Vector3 there = entities.GetComponent<WorldTransform>(target).Position;
                float distance = Vector3.Distance(place.Position, there);
                usesGun = state.Rounds > 0 && (state.Missiles == 0 || small || distance <= gun.RangeMeters);
                fires = CombatExecutionSystem.IsAhead(place, there, usesGun ? GunshipSystem.AheadDegrees : SeekerDegrees) && (usesGun ? distance <= gun.RangeMeters : distance <= missile.RangeMeters && distance >= missile.MinimumRangeMeters && _flying.GetValueOrDefault(unit) < Salvo);
            }

            WeaponState next = old with
            {
                WeaponId = usesGun ? arms.Gun : arms.Missiles, MagazineShotsRemaining = usesGun ? state.Rounds : state.Missiles, MagazineInitialized = true,
                FireEnabled = fires, Target = fires ? target : EntityId.Invalid
            };
            if (usesGun != before.FiresGun) next = next with { NextFireTick = default };
            state = state with { FiresGun = usesGun };
            if (next != old) entities.SetComponent(unit, next);
            if (state != before) entities.SetComponent(unit, state);
        }
    }

    /// <summary>Counts what the crew on the ground has brought aboard, the missiles first.</summary>
    private AirFighter Load(EntityRegistry entities, EntityId unit, AirFighter state, WeaponDefinition missile, WeaponDefinition gun)
    {
        double aboard = entities.TryGetComponent(unit, out AmmunitionState ammunition) ? inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition) + 1e-6 : 0;
        int missiles = Math.Min(missile.MagazineSize, (int)Math.Floor(aboard / missile.AmmunitionPerShot));
        int rounds = Math.Min(gun.MagazineSize, (int)Math.Floor((aboard - missiles * missile.AmmunitionPerShot) / gun.AmmunitionPerShot));
        return state with { Missiles = missiles, Rounds = Math.Max(rounds, 0), Loaded = true };
    }
}
