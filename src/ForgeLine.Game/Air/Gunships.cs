using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The three weapons of a gunship. They share one stock of ammunition.</summary>
public readonly record struct GunshipArms(WeaponId Missiles, WeaponId Rockets, WeaponId Gun)
{
    public WeaponId Of(GunshipWeapon weapon) => weapon switch { GunshipWeapon.Rockets => Rockets, GunshipWeapon.Gun => Gun, _ => Missiles };
}

/// <summary>Which weapon a gunship uses.</summary>
public enum GunshipWeapon : byte
{
    /// <summary>The crew takes the one that fits the target and saves the missiles for armour.</summary>
    Crew = 0,
    Missiles = 1,
    Rockets = 2,
    Gun = 3
}

/// <summary>How a gunship attacks a target that it was ordered to attack.</summary>
public enum GunshipAttack : byte
{
    /// <summary>It stays where it is. When a hill is in the way, it rises for the shot and sinks again.</summary>
    Hover = 0,

    /// <summary>It fires its rockets while it flies over the target, turns and comes back.</summary>
    Run = 1
}

public enum GunshipStep : byte
{
    /// <summary>Follows its orders and fires from where it is.</summary>
    Free = 0,

    /// <summary>Is above its cover or on the way up.</summary>
    Risen = 1,

    /// <summary>Is behind its cover for a while.</summary>
    Covered = 2,

    /// <summary>Flies at the target with its rockets.</summary>
    Run = 3,

    /// <summary>Has passed the target and gains distance for the next run.</summary>
    Passed = 4,

    /// <summary>Leaves the reach of known air defence.</summary>
    Avoiding = 5,

    /// <summary>Known air defence is in the way, so it waits in front of it.</summary>
    Waiting = 6
}

/// <summary>Rounds, settings and the present attack of a gunship.</summary>
/// <param name="Weapon">What the player chose.</param>
/// <param name="Active">The weapon that is ready to fire.</param>
/// <param name="Target">Whom it attacks.</param>
/// <param name="Since">When the present step began.</param>
/// <param name="Place">Where it flies on its own. Only meaningful in a run and while it avoids air defence.</param>
/// <param name="Fired">Rounds of the active weapon when it rose.</param>
/// <param name="Steers">One of its missiles is in the air.</param>
/// <param name="Loaded">It took its first rounds aboard.</param>
public readonly record struct Gunship(GunshipWeapon Weapon, GunshipAttack Attack, GunshipWeapon Active, GunshipStep Step, EntityId Target, SimulationTick Since,
    Vector3 Place, int Fired, bool Steers, bool Loaded, int Missiles, int Rockets, int Rounds)
{
    /// <summary>What is left of a weapon.</summary>
    public int Of(GunshipWeapon weapon) => weapon switch { GunshipWeapon.Missiles => Missiles, GunshipWeapon.Rockets => Rockets, GunshipWeapon.Gun => Rounds, _ => Missiles + Rockets + Rounds };

    internal Gunship With(GunshipWeapon weapon, int left) => weapon switch
    {
        GunshipWeapon.Missiles => this with { Missiles = left },
        GunshipWeapon.Rockets => this with { Rockets = left },
        _ => this with { Rounds = left }
    };

    /// <summary>It turns back for new ammunition: without missiles, or without the weapon that the player chose.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSpent => Loaded && !Steers && Of(Weapon == GunshipWeapon.Crew ? GunshipWeapon.Missiles : Weapon) == 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Runs => Step is GunshipStep.Run or GunshipStep.Passed;
}

/// <summary>An aircraft that hovers turns its nose to this place.</summary>
public readonly record struct NosePoint(Vector3 Position);

/// <summary>
/// Leads the attacks of gunships: chooses the weapon, rises above cover for a shot, flies runs with rockets and keeps out of the reach
/// of known air defence. It runs after the tactical orders and before the weapons fire.
/// </summary>
public sealed class GunshipSystem(InventoryStore inventories, WeaponCatalog weapons, FactionIntelligenceStore intelligence,
    AirLiftSystem lift, ITerrainQuery terrain, SpatialGridIndex spatialIndex, ITargetAvailabilityPolicy availability, TerrainLineOfFirePolicy sight) : ISimulationSystem
{
    /// <summary>It sinks again after this many missiles and waits for their hits.</summary>
    public const int Salvo = 2;
    /// <summary>It stays behind its cover for this long between two attacks.</summary>
    public const int CoveredTicks = 5 * FixedTickClock.DefaultTicksPerSecond;
    /// <summary>Distance that it keeps from the reach of known air defence.</summary>
    public const float MarginMeters = 15;
    /// <summary>The nose may be off by this much for weapons that only fire ahead.</summary>
    public const float AheadDegrees = 12;

    private const int RisenTicks = 14 * FixedTickClock.DefaultTicksPerSecond, LookTicks = 10, BurstRounds = 60, SalvoRockets = 8, KnownTicks = 60 * FixedTickClock.DefaultTicksPerSecond;
    private const float SafeMeters = 60, RunMeters = 230, OverMeters = 260, PassMeters = 70, ArrivedMeters = 25, SharedPenaltyMeters = 160, ReachShare = .95f;
    private static readonly GunshipWeapon[] ForArmour = [GunshipWeapon.Missiles, GunshipWeapon.Rockets], ForLight = [GunshipWeapon.Gun, GunshipWeapon.Rockets],
        InRun = [GunshipWeapon.Rockets, GunshipWeapon.Gun, GunshipWeapon.Missiles], AllWeapons = [GunshipWeapon.Missiles, GunshipWeapon.Rockets, GunshipWeapon.Gun];

    private readonly Dictionary<EntityId, int> _missiles = [];
    private readonly SpatialQueryBuffer _near = new(64);
    private EntityId[] _units = [];

    public SimulationPhase Phase => SimulationPhase.Sensors;

    /// <summary>It flies a run or leaves the reach of air defence, so its tactical order does not stop it.</summary>
    internal static bool LeadsItself(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out Gunship state) && (state.Runs || state.Step == GunshipStep.Avoiding);

    /// <summary>It fights this target from where it is, also while it waits behind its cover for the next shot.</summary>
    internal static bool Fights(EntityRegistry entities, EntityId unit, out EntityId target, out Vector3 place)
    {
        (target, place) = (EntityId.Invalid, default);
        if (!entities.TryGetComponent(unit, out Gunship state) || !entities.IsAlive(state.Target) || !entities.TryGetComponent(state.Target, out WorldTransform at)) return false;
        (target, place) = (state.Target, at.Position);
        return true;
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Gunship>() == 0) return;
        _units = [.. entities.Query<Gunship, WeaponState>(QueryIterationOrder.StableByEntityIndex)];
        _missiles.Clear();
        foreach (EntityId missile in entities.Query<GuidedMissile, ProjectileState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<GuidedMissile>(missile).Loss != MissileLoss.None) continue;
            EntityId source = entities.GetComponent<ProjectileState>(missile).Source;
            _missiles[source] = _missiles.GetValueOrDefault(source) + 1;
        }

        foreach (EntityId unit in _units)
        {
            if (!entities.TryGetComponent(unit, out HealthState health) || health.IsDepleted) continue;
            Gunship before = entities.GetComponent<Gunship>(unit), state = Lead(context, unit, before with { Steers = _missiles.ContainsKey(unit) });
            if (state != before) entities.SetComponent(unit, state);
        }
    }

    private Gunship Lead(SimulationContext context, EntityId unit, Gunship state)
    {
        EntityRegistry entities = context.Entities;
        WeaponState weapon = entities.GetComponent<WeaponState>(unit);
        state = state.With(state.Active, weapon.MagazineInitialized ? weapon.MagazineShotsRemaining : state.Of(state.Active));
        AirMovementState flight = entities.GetComponent<AirMovementState>(unit);
        if (!state.Loaded || flight.Status == FlightStatus.Down) state = Load(entities, unit, state);
        bool free = flight.IsAirborne && (!entities.TryGetComponent(unit, out Helicopter pads) || pads.Step == HelicopterStep.Free) && flight.Status != FlightStatus.Sinking;
        if (!free)
        {
            state = Sink(entities, unit, state) with { Step = GunshipStep.Free, Target = EntityId.Invalid };
            Aim(context, unit, null);
            // Nothing is fired from the ground.
            return Arm(entities, unit, state, state.Active, flight.IsAirborne);
        }

        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        bool ordered = entities.TryGetComponent(unit, out CombatOrderState order);
        bool moves = entities.TryGetComponent(unit, out MovementOrder move);
        // Only its own ways may end by themselves. A new order of the player wins.
        bool own = moves && (state.Runs || state.Step == GunshipStep.Avoiding) && move.WorldTarget == state.Place;
        if ((state.Runs || state.Step == GunshipStep.Avoiding) && moves && !own || state.Runs && !(ordered && order.Kind == CombatOrderKind.Attack))
            state = state with { Step = GunshipStep.Free, Since = context.Tick };
        bool travels = moves && !own && !ordered;
        bool attacks = ordered && order.Kind == CombatOrderKind.Attack && entities.IsAlive(order.ExplicitTarget);

        if (!travels && !(ordered && order.Kind is CombatOrderKind.HoldPosition or CombatOrderKind.Retreat) && KeepOut(context, unit, ref state, position, ordered, order, attacks))
        {
            state = Sink(entities, unit, state);
            state = state.Step == GunshipStep.Avoiding ? state with { Target = EntityId.Invalid } : state;
            if (attacks) Report(context, unit, state.Step == GunshipStep.Avoiding ? CombatOrderStatus.Retreating : CombatOrderStatus.Holding, order.ExplicitTarget, moves: state.Step == GunshipStep.Avoiding);
            return FireFrom(context, unit, state, position, mayRise: false, order, attacks);
        }

        if (state.Step is GunshipStep.Avoiding or GunshipStep.Waiting) state = state with { Step = GunshipStep.Free, Since = context.Tick };
        if (ordered && order.Kind == CombatOrderKind.SuppressArea)
        {
            GunshipWeapon area = state.Weapon != GunshipWeapon.Crew ? state.Weapon : state.Rockets > 0 ? GunshipWeapon.Rockets : GunshipWeapon.Gun;
            Aim(context, unit, order.Destination);
            return Arm(entities, unit, Sink(entities, unit, state) with { Step = GunshipStep.Free, Target = EntityId.Invalid }, area, true);
        }

        if (attacks && state.Attack == GunshipAttack.Run && TryRun(context, unit, ref state, position, order)) return state;
        if (state.Runs) state = state with { Step = GunshipStep.Free, Since = context.Tick };
        // On an attack move it stops for its targets, so it may rise for them as well.
        return FireFrom(context, unit, state, position, mayRise: !moves || attacks || ordered && order.Kind == CombatOrderKind.AttackMove, order, attacks);
    }

    /// <summary>Attacks from where it is. For an ordered target it first flies there.</summary>
    private Gunship FireFrom(SimulationContext context, EntityId unit, Gunship state, Vector3 position, bool mayRise, in CombatOrderState order, bool attacks)
    {
        EntityRegistry entities = context.Entities;
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        AirMovementState flight = entities.GetComponent<AirMovementState>(unit);
        // Whoever was sent up by the player stays there.
        mayRise = mayRise && (flight.Height == FlightHeight.Low || state.Step == GunshipStep.Risen) && movement.HighHeightMeters > movement.LowHeightMeters;
        Vector3 above = position with { Y = position.Y + (state.Step == GunshipStep.Risen ? 0 : movement.HighHeightMeters - movement.LowHeightMeters) };
        FactionId faction = entities.GetComponent<Combatant>(unit).Faction;
        bool stops = order.Kind == CombatOrderKind.AttackMove, leads = attacks && state.Step is not (GunshipStep.Avoiding or GunshipStep.Waiting);

        if (attacks) state = state with { Target = order.ExplicitTarget };
        else if (!Waits(state) && (state.Step == GunshipStep.Free && (context.Tick.Value + unit.Index) % LookTicks == 0 || !entities.IsAlive(state.Target))) state = state with { Target = Look(context, unit, state, position, above, mayRise) };

        EntityId target = state.Target;
        if (!target.IsValid || !Known(entities, unit, faction, target, out Vector3 place) || Choose(entities, unit, state, target) is not { } choice)
        {
            if (leads)
            {
                bool lost = !intelligence.TryGetLastIdentifiedPosition(faction, target, out Vector3 last);
                // Nobody sees the target any more, so it flies to where it was.
                if (!lost && Flat(position, last) > ArrivedMeters && Permits(entities, unit, target)) return Chase(context, unit, state, last, order);
                Report(context, unit, CombatOrderStatus.WaitingForIntelligence, EntityId.Invalid, moves: false);
            }

            Aim(context, unit, null);
            state = state.Step is GunshipStep.Risen or GunshipStep.Covered ? Sink(entities, unit, state) with { Step = GunshipStep.Free, Since = context.Tick } : state;
            return Arm(entities, unit, state with { Target = EntityId.Invalid }, state.Active, false);
        }

        WeaponDefinition weapon = Definition(entities, unit, choice);
        float range = weapon.RangeAgainst(FirePolicyRules.ClassOf(entities, target)), low = Vector3.Distance(position, place), high = Vector3.Distance(above, place);
        bool sees = availability.IsTargetAvailable(unit, target), hits = low <= range && low >= weapon.MinimumRangeMeters && sight.HasLineOfFire(unit, target, position, place);
        if (state.Active != choice && state.Step == GunshipStep.Risen) state = state with { Fired = state.Of(choice) };

        switch (state.Step)
        {
            case GunshipStep.Risen:
                int used = state.Fired - state.Of(choice), wanted = choice switch { GunshipWeapon.Missiles => Salvo, GunshipWeapon.Rockets => SalvoRockets, _ => BurstRounds };
                // Smoke takes the target out of sight, so it does not wait up there.
                bool done = used >= wanted || !hits && low <= range && sight.HasLineOfFire(position, place) || state.Of(choice) == 0 || context.Tick.Value >= state.Since.Value + RisenTicks;
                if (done && !state.Steers)
                {
                    state = Sink(entities, unit, state) with { Step = GunshipStep.Covered, Since = context.Tick };
                    hits = false;
                }

                if (leads) Report(context, unit, CombatOrderStatus.Engaging, target, moves: false);
                Aim(context, unit, place);
                return Arm(entities, unit, state, choice, hits && sees && !done, target);

            case GunshipStep.Covered when context.Tick.Value < state.Since.Value + CoveredTicks && mayRise:
                if (leads) Report(context, unit, CombatOrderStatus.Engaging, target, moves: false);
                Aim(context, unit, place);
                return Arm(entities, unit, state, choice, false);

            case GunshipStep.Covered:
                state = state with { Step = GunshipStep.Free, Since = context.Tick };
                break;
        }

        if (hits && sees)
        {
            if (leads) Report(context, unit, CombatOrderStatus.Engaging, target, moves: false);
            Aim(context, unit, place);
            // Two missiles at once are enough for every target.
            return Arm(entities, unit, state, choice, choice != GunshipWeapon.Missiles || _missiles.GetValueOrDefault(unit) < Salvo, target);
        }

        // It takes its place a little closer than its weapon reaches, so that the target does not leave the reach at once.
        if (mayRise && high <= range * (attacks ? ReachShare : 1) && low >= weapon.MinimumRangeMeters && sight.HasLineOfFire(unit, target, above, place))
        {
            entities.SetComponent(unit, flight with { Height = FlightHeight.High });
            if (leads) Report(context, unit, CombatOrderStatus.Engaging, target, moves: false);
            Aim(context, unit, place);
            return Arm(entities, unit, state with { Step = GunshipStep.Risen, Since = context.Tick, Fired = state.Of(choice) }, choice, false);
        }

        // Only smoke is in the way, and that does not last.
        if (leads && low <= range && (sight.HasLineOfFire(position, place) || mayRise && high <= range && sight.HasLineOfFire(above, place)))
        {
            Report(context, unit, CombatOrderStatus.Engaging, target, moves: false);
            Aim(context, unit, place);
            return Arm(entities, unit, state, choice, false);
        }

        if (leads) return Chase(context, unit, Arm(entities, unit, state, choice, false), place, order);
        if (Waits(state))
        {
            Aim(context, unit, place);
            return Arm(entities, unit, state, choice, false);
        }

        Aim(context, unit, null);
        return Arm(entities, unit, state with { Target = EntityId.Invalid }, choice, false);

        // Its speed carries it on after it has stopped for a target, and a tank hides in its own smoke. It comes back and waits before it gives up.
        bool Waits(in Gunship now)
        {
            if (!stops || flight.Status != FlightStatus.Holding || !entities.IsAlive(now.Target) || !Known(entities, unit, faction, now.Target, out Vector3 at) || Choose(entities, unit, now, now.Target) is not { } with) return false;
            WeaponDefinition arm = Definition(entities, unit, with);
            float away = Vector3.Distance(position, at);
            return Flat(position, flight.HoldPoint) > ArrivedMeters || away >= arm.MinimumRangeMeters && away <= arm.RangeAgainst(FirePolicyRules.ClassOf(entities, now.Target)) &&
                (sight.HasLineOfFire(position, at) || mayRise && sight.HasLineOfFire(above, at));
        }
    }

    private static Gunship Chase(SimulationContext context, EntityId unit, Gunship state, Vector3 place, in CombatOrderState order)
    {
        state = Sink(context.Entities, unit, state) with { Step = GunshipStep.Free };
        Aim(context, unit, null);
        // It leaves no front line open, so it follows its target as far as it has to.
        Fly(context, unit, place, order.Issuer);
        Report(context, unit, CombatOrderStatus.Pursuing, EntityId.Invalid, moves: true);
        return Arm(context.Entities, unit, state, state.Active, false);
    }

    /// <summary>One pass over the target after the other, until its rockets are gone.</summary>
    private bool TryRun(SimulationContext context, EntityId unit, ref Gunship state, Vector3 position, in CombatOrderState order)
    {
        EntityRegistry entities = context.Entities;
        EntityId target = order.ExplicitTarget;
        FactionId faction = entities.GetComponent<Combatant>(unit).Faction;
        if (!Known(entities, unit, faction, target, out Vector3 place) || Choose(entities, unit, state, target, run: true) is not GunshipWeapon.Rockets) return false;
        float distance = Flat(position, place);
        if (!state.Runs)
        {
            bool close = distance < RunMeters * .6f;
            Vector3 heading = Direction(entities.GetComponent<AirMovementState>(unit).HeadingRadians);
            if (!TryBegin(close ? GunshipStep.Passed : GunshipStep.Run, close && distance > 1 ? Vector3.Normalize((position - place) with { Y = 0 }) : close ? heading : default, ref state)) return false;
        }
        else if (state.Step == GunshipStep.Run && (distance < PassMeters || state.Rockets == 0))
        {
            Vector3 way = (position - state.Place) with { Y = 0 };
            if (!TryBegin(GunshipStep.Passed, way.LengthSquared() > 1 ? -Vector3.Normalize(way) : Direction(entities.GetComponent<AirMovementState>(unit).HeadingRadians), ref state)) return false;
        }
        else if (state.Step == GunshipStep.Passed && (distance >= RunMeters || Flat(position, state.Place) <= ArrivedMeters || !entities.HasComponent<MovementOrder>(unit)))
        {
            if (!TryBegin(GunshipStep.Run, default, ref state)) return false;
        }

        // The target may move while it comes closer.
        if (state.Step == GunshipStep.Run && distance > PassMeters * 1.5f && !TryBegin(GunshipStep.Run, default, ref state, state.Since)) return false;
        state = Sink(entities, unit, state) with { Target = target };
        Fly(context, unit, state.Place, order.Issuer);
        Aim(context, unit, null);
        Report(context, unit, CombatOrderStatus.Engaging, target, moves: true);
        state = Arm(entities, unit, state, GunshipWeapon.Rockets, state.Step == GunshipStep.Run && availability.IsTargetAvailable(unit, target), target);
        return true;

        bool TryBegin(GunshipStep step, Vector3 way, ref Gunship attack, SimulationTick? since = null)
        {
            Vector3 ahead = (place - position) with { Y = 0 };
            if (way == default) way = ahead.LengthSquared() > 1 ? Vector3.Normalize(ahead) : Vector3.UnitZ;
            Vector3 goal = Inside(place + way * OverMeters);
            if (step == GunshipStep.Run && attack.Rockets == 0 || !IsAirDefence(entities, target) && InReach(entities, unit, goal, MarginMeters)) return false;
            // A short change of the way is not worth a new order.
            if (step == attack.Step && Flat(goal, attack.Place) < 10) return true;
            attack = attack with { Step = step, Since = since ?? context.Tick, Place = goal };
            return true;
        }
    }

    /// <summary>Whether known air defence decides where it flies. It leaves its reach, and it does not fly into it.</summary>
    private bool KeepOut(SimulationContext context, EntityId unit, ref Gunship state, Vector3 position, bool ordered, in CombatOrderState order, bool attacks)
    {
        EntityRegistry entities = context.Entities;
        if (attacks && IsAirDefence(entities, order.ExplicitTarget)) return false;
        if (state.Step == GunshipStep.Avoiding && entities.HasComponent<MovementOrder>(unit) && !InReach(entities, unit, state.Place, MarginMeters)) { Allow(context, unit, true); return true; }
        if (InReach(entities, unit, position, MarginMeters))
        {
            if (!TryFindSafety(entities, unit, position, out Vector3 place)) return false;
            state = state with { Step = GunshipStep.Avoiding, Since = context.Tick, Place = place };
            Fly(context, unit, place, entities.GetComponent<ControllableEntity>(unit).Owner);
            Allow(context, unit, true);
            return true;
        }

        if (!ordered) return false;
        Vector3 goal = attacks && intelligence.TryGetLastIdentifiedPosition(entities.GetComponent<Combatant>(unit).Faction, order.ExplicitTarget, out Vector3 target) ? target
            : entities.TryGetComponent(unit, out MovementOrder move) ? move.WorldTarget : position;
        Vector3 way = (goal - position) with { Y = 0 };
        // It needs this distance to stop.
        float speed = Flat(entities.GetComponent<AirMovementState>(unit).Velocity, default), ahead = 20 + speed * speed / entities.GetComponent<AirMovement>(unit).Acceleration;
        if (way.Length() < 1 || !InReach(entities, unit, position + Vector3.Normalize(way) * MathF.Min(ahead, way.Length()), MarginMeters)) return false;
        if (state.Step != GunshipStep.Waiting) state = state with { Step = GunshipStep.Waiting, Since = context.Tick };
        Allow(context, unit, false);
        return true;
    }

    private bool InReach(EntityRegistry entities, EntityId unit, Vector3 place, float margin)
    {
        foreach ((Vector3 enemy, _, float range, bool airDefence) in lift.KnownThreats(entities, unit))
            if (airDefence && Flat(enemy, place) <= range + margin) return true;
        return false;
    }

    /// <summary>The nearest place that no known air defence reaches.</summary>
    private bool TryFindSafety(EntityRegistry entities, EntityId unit, Vector3 position, out Vector3 place)
    {
        const int directions = 16;
        for (float distance = SafeMeters; distance <= 900; distance += SafeMeters)
            for (int index = 0; index < directions; index++)
            {
                Vector3 wanted = position + Direction(index * MathF.Tau / directions) * distance;
                place = Inside(wanted);
                if (Flat(place, wanted) < 1 && !InReach(entities, unit, place, SafeMeters)) return true;
            }

        place = default;
        return false;
    }

    /// <summary>The nearest enemy that one of its weapons is made for, armour first. Others of its side take other targets.</summary>
    private EntityId Look(SimulationContext context, EntityId unit, Gunship state, Vector3 position, Vector3 above, bool mayRise)
    {
        EntityRegistry entities = context.Entities;
        FirePolicyState policy = FirePolicyRules.PolicyOf(entities, unit);
        if (policy.Policy == FirePolicy.HoldFire || entities.TryGetComponent(unit, out AutoTargetState automatic) && !automatic.Enabled) return EntityId.Invalid;
        FactionId faction = entities.GetComponent<Combatant>(unit).Faction;
        EntityId best = EntityId.Invalid;
        float shortest = float.MaxValue;
        spatialIndex.QueryRadius(position, Definition(entities, unit, GunshipWeapon.Missiles).RangeMeters, _near, new SpatialQueryFilter(), SpatialQueryOrder.StableEntityId);
        foreach (EntityId other in _near.Results)
        {
            if (policy.Policy == FirePolicy.ReturnFire && other != policy.RetaliationTarget || !Known(entities, unit, faction, other, out Vector3 place) || Choose(entities, unit, state, other) is not { } choice) continue;
            WeaponDefinition weapon = Definition(entities, unit, choice);
            float range = weapon.RangeAgainst(FirePolicyRules.ClassOf(entities, other)), distance = Vector3.Distance(position, place);
            bool reaches = distance <= range && distance >= weapon.MinimumRangeMeters && sight.HasLineOfFire(unit, other, position, place) ||
                mayRise && Vector3.Distance(above, place) <= range && Vector3.Distance(above, place) >= weapon.MinimumRangeMeters && sight.HasLineOfFire(unit, other, above, place);
            if (!reaches) continue;
            float cost = distance + (choice == GunshipWeapon.Missiles ? 0 : 1000);
            foreach (EntityId friend in _units)
                if (friend != unit && entities.GetComponent<Gunship>(friend).Target == other && entities.GetComponent<Combatant>(friend).Faction == faction) cost += SharedPenaltyMeters;
            if (cost < shortest) (best, shortest) = (other, cost);
        }

        return best;
    }

    /// <summary>An enemy that may be attacked, at the place where its side last saw it.</summary>
    private bool Known(EntityRegistry entities, EntityId unit, FactionId faction, EntityId target, out Vector3 place)
    {
        place = default;
        if (!entities.IsAlive(target) || entities.HasComponent<Passenger>(target) || !entities.TryGetComponent(target, out Combatant other) || other.Faction == faction ||
            !entities.TryGetComponent(target, out HealthState health) || health.IsDepleted || !Permits(entities, unit, target)) return false;
        if (!availability.IsTargetAvailable(unit, target)) return intelligence.TryGetLastIdentifiedPosition(faction, target, out place, out SimulationTick seen) && seen.Value + KnownTicks >= intelligence.CurrentTick.Value;
        place = entities.GetComponent<WorldTransform>(target).Position;
        return true;
    }

    private static bool Permits(EntityRegistry entities, EntityId unit, EntityId target) =>
        FirePolicyRules.PolicyOf(entities, unit).Permits(target, FirePolicyRules.ClassOf(entities, target));

    /// <summary>The weapon for a target, or null when none that is left can hurt it.</summary>
    private GunshipWeapon? Choose(EntityRegistry entities, EntityId unit, in Gunship state, EntityId target, bool run = false)
    {
        if (!entities.TryGetComponent(target, out Targetable targetable)) return null;
        GunshipArms arms = entities.GetComponent<GunshipArms>(unit);
        ReadOnlySpan<GunshipWeapon> order = state.Weapon != GunshipWeapon.Crew ? [state.Weapon] : run ? InRun : targetable.Class is TargetClass.ArmoredVehicle or TargetClass.Structure ? ForArmour : ForLight;
        foreach (GunshipWeapon weapon in order)
            if (state.Of(weapon) > 0 && weapons.GetRequired(arms.Of(weapon)).Effectiveness.CanEngage(targetable.Class)) return weapon;

        return null;
    }

    private WeaponDefinition Definition(EntityRegistry entities, EntityId unit, GunshipWeapon weapon) => weapons.GetRequired(entities.GetComponent<GunshipArms>(unit).Of(weapon));

    /// <summary>Something that is made to hit aircraft.</summary>
    private bool IsAirDefence(EntityRegistry entities, EntityId target) =>
        entities.TryGetComponent(target, out WeaponState weapon) && FirePolicyRules.ReachesAir(weapons, weapon.WeaponId);

    /// <summary>Takes rounds from the ammunition that came aboard, missiles first.</summary>
    private Gunship Load(EntityRegistry entities, EntityId unit, Gunship state)
    {
        if (!entities.TryGetComponent(unit, out AmmunitionState ammunition)) return state;
        double spare = inventories.GetAvailableQuantity(ammunition.InventoryId, ResourceIds.Ammunition) + 1e-6;
        foreach (GunshipWeapon weapon in AllWeapons) spare -= state.Of(weapon) * Definition(entities, unit, weapon).AmmunitionPerShot;
        foreach (GunshipWeapon weapon in AllWeapons)
        {
            WeaponDefinition definition = Definition(entities, unit, weapon);
            int more = Math.Min(definition.MagazineSize - state.Of(weapon), (int)Math.Floor(Math.Max(0, spare) / definition.AmmunitionPerShot));
            if (more <= 0) continue;
            state = state.With(weapon, state.Of(weapon) + more);
            spare -= more * definition.AmmunitionPerShot;
        }

        return state with { Loaded = true };
    }

    /// <summary>Makes a weapon ready. Its target replaces what the weapon found by itself.</summary>
    private static Gunship Arm(EntityRegistry entities, EntityId unit, Gunship state, GunshipWeapon choice, bool fires, EntityId target = default)
    {
        WeaponState weapon = entities.GetComponent<WeaponState>(unit), next = weapon with
        {
            WeaponId = entities.GetComponent<GunshipArms>(unit).Of(choice), MagazineShotsRemaining = state.Of(choice), MagazineInitialized = true,
            FireEnabled = fires && state.Of(choice) > 0, Target = fires ? target : EntityId.Invalid
        };
        // The next weapon does not wait for the pause of the last one.
        if (choice != state.Active) next = next with { NextFireTick = default };
        if (next != weapon) entities.SetComponent(unit, next);
        return state with { Active = choice };
    }

    private static Gunship Sink(EntityRegistry entities, EntityId unit, Gunship state)
    {
        if (state.Step == GunshipStep.Risen && entities.TryGetComponent(unit, out AirMovementState flight)) entities.SetComponent(unit, flight with { Height = FlightHeight.Low });
        return state;
    }

    private static void Aim(SimulationContext context, EntityId unit, Vector3? place)
    {
        if (place is { } aim) Put(context.Entities, unit, new NosePoint(aim));
        else TacticalCommandUtilities.RemoveIfPresent<NosePoint>(context, unit);
    }

    private static void Fly(SimulationContext context, EntityId unit, Vector3 place, PlayerId owner)
    {
        if (TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder current) && current.WorldTarget == place) return;
        Put(context.Entities, unit, new MovementOrder(owner, place, context.Tick, context.Tick, MovementOrderKind.LocalApproach));
    }

    private static void Allow(SimulationContext context, EntityId unit, bool allowed) => Put(context.Entities, unit, new TacticalMovementConstraint(allowed));

    private static void Report(SimulationContext context, EntityId unit, CombatOrderStatus status, EntityId target, bool moves)
    {
        if (!moves && status is not CombatOrderStatus.Holding) TacticalCommandUtilities.ClearMovementIntent(context, unit);
        Allow(context, unit, moves);
        TacticalCombatSystem.SetTacticalState(context, unit, status, target, context.Entities.TryGetComponent(target, out WorldTransform place) ? place.Position : default, target.IsValid, !moves);
    }

    private static void Put<T>(EntityRegistry entities, EntityId unit, T value) where T : struct
    {
        if (entities.HasComponent<T>(unit)) entities.SetComponent(unit, value);
        else entities.AddComponent(unit, value);
    }

    private Vector3 Inside(Vector3 place)
    {
        var bounds = terrain.WorldBounds;
        const float border = 40;
        return new(Math.Clamp(place.X, bounds.Minimum.X + border, bounds.Maximum.X - border), place.Y, Math.Clamp(place.Z, bounds.Minimum.Z + border, bounds.Maximum.Z - border));
    }

    private static Vector3 Direction(float heading) => new(MathF.Sin(heading), 0, MathF.Cos(heading));

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}

/// <summary>Chooses the weapon of gunships or how they attack. What is not named stays as it is.</summary>
public sealed class SetGunshipCommand : ISimulationCommand
{
    private readonly EntityId[] _units;

    public SetGunshipCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, GunshipWeapon? weapon, GunshipAttack? attack, SimulationTick submittedAtTick)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        if (weapon is { } known && !Enum.IsDefined(known)) throw new ArgumentOutOfRangeException(nameof(weapon));
        if (attack is { } way && !Enum.IsDefined(way)) throw new ArgumentOutOfRangeException(nameof(attack));
        (Issuer, Weapon, Attack, SubmittedAtTick, _units) = (issuer, weapon, attack, submittedAtTick, units.ToArray());
    }

    /// <summary>Both settings in one number, as a replay keeps them. Zero stands for a setting that stays.</summary>
    internal int Code => (Weapon is { } weapon ? (int)weapon + 1 : 0) * 10 + (Attack is { } attack ? (int)attack + 1 : 0);

    internal static bool IsValid(int code) => code is > 0 and < 50 && code % 10 <= 2;

    internal static SetGunshipCommand Decode(PlayerId issuer, ReadOnlySpan<EntityId> units, int code, SimulationTick submittedAtTick) =>
        new(issuer, units, code / 10 > 0 ? (GunshipWeapon)(code / 10 - 1) : null, code % 10 > 0 ? (GunshipAttack)(code % 10 - 1) : null, submittedAtTick);

    public PlayerId Issuer { get; }

    public ReadOnlySpan<EntityId> Units => _units;

    public GunshipWeapon? Weapon { get; }

    public GunshipAttack? Attack { get; }

    public SimulationTick SubmittedAtTick { get; }

    public SimulationTick ExecutedAtTick { get; private set; } = SimulationTick.Zero;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ExecutedAtTick = context.Tick;
        AcceptedTargetCount = RejectedTargetCount = 0;
        foreach (EntityId unit in _units)
        {
            if (!context.Entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != Issuer ||
                !control.IsControllable || !context.Entities.TryGetComponent(unit, out Gunship gunship))
            {
                RejectedTargetCount++;
                continue;
            }

            context.Entities.SetComponent(unit, gunship with { Weapon = Weapon ?? gunship.Weapon, Attack = Attack ?? gunship.Attack });
            AcceptedTargetCount++;
        }
    }
}
