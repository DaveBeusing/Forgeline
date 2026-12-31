using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A building with a runway and four stands.</summary>
/// <param name="Reversed">Aircraft land and start against its direction, because there is more room on that side.</param>
/// <param name="Runway">Whoever lands or starts. Nobody else may be on the runway.</param>
public readonly record struct Airfield(InventoryId InventoryId, PlayerId Owner, bool Reversed, EntityId Runway, EntityId Stand0, EntityId Stand1, EntityId Stand2, EntityId Stand3)
{
    /// <summary>Damage on the runway. The own crew and engineers fill it in.</summary>
    public int Craters { get; init; }

    /// <summary>When a shell last hit the runway.</summary>
    public SimulationTick? LastHit { get; init; }

    public bool IsOpen => Craters < AirfieldRules.ClosingCraters;

    public EntityId Stand(int index) => index switch { 0 => Stand0, 1 => Stand1, 2 => Stand2, _ => Stand3 };

    internal Airfield With(int index, EntityId unit) => index switch { 0 => this with { Stand0 = unit }, 1 => this with { Stand1 = unit }, 2 => this with { Stand2 = unit }, _ => this with { Stand3 = unit } };

    internal int FreeStand()
    {
        for (int index = 0; index < AirfieldGeometry.Stands; index++) if (!Stand(index).IsValid) return index;
        return -1;
    }
}

/// <summary>A hole in a runway.</summary>
/// <param name="Place">Across and along the runway, seen from the middle of the field.</param>
/// <param name="Filled">How much of it is repaired, from 0 to 1.</param>
public readonly record struct RunwayCrater(EntityId Field, Vector2 Place, double Filled, SimulationTick Since);

/// <summary>The steps of an aircraft from one flight to the next one, in their order.</summary>
public enum AircraftStep : byte
{
    /// <summary>Follows its orders in the air.</summary>
    Free = 0,

    /// <summary>Circles near the airfield until it may land.</summary>
    Queued = 1,

    /// <summary>Flies to the runway, touches down and rolls out.</summary>
    Landing = 2,
    TaxiIn = 3,

    /// <summary>Takes on fuel and ammunition and is repaired.</summary>
    Service = 4,
    Ready = 5,
    TaxiOut = 6,
    TakeOff = 7,

    /// <summary>Flies to the border of the map, because no airfield can take it.</summary>
    Leaving = 8,

    /// <summary>Is served outside the map.</summary>
    Away = 9
}

/// <summary>What an aircraft waits for.</summary>
public enum AircraftWait : byte
{
    None = 0,

    /// <summary>All stands are taken.</summary>
    Stand = 1,

    /// <summary>Its side has no airfield.</summary>
    NoField = 2,

    /// <summary>The runway has too many holes.</summary>
    Runway = 3,

    /// <summary>Somebody else lands or starts.</summary>
    Turn = 4,
    Fuel = 5,
    Power = 6,

    /// <summary>It may still start.</summary>
    Ammunition = 7
}

/// <param name="Field">The airfield that keeps a stand for it.</param>
/// <param name="Since">When the present step began, or when it joined the queue.</param>
/// <param name="Travelled">Metres on the present way: approach, taxiway or runway.</param>
/// <param name="Speed">Speed on that way.</param>
/// <param name="Called">The player gave an order while it could not follow it.</param>
public readonly record struct Aircraft(AircraftStep Step, AircraftWait Wait, EntityId Field, int Stand, SimulationTick Since, float Travelled, float Speed, bool WantsService, bool Called)
{
    /// <summary>The way to the runway.</summary>
    public TurnPath Approach { get; init; }

    /// <summary>Height at the beginning of the approach.</summary>
    public float ApproachHeight { get; init; }

    /// <summary>The airfield leads it along a fixed way, or it is outside the map.</summary>
    public bool IsLed => Step is >= AircraftStep.Landing and <= AircraftStep.TakeOff or AircraftStep.Away;

    public bool IsOnGround => Step is >= AircraftStep.TaxiIn and <= AircraftStep.TaxiOut;
}

public static class AirfieldRules
{
    /// <summary>One hole is easy to avoid. Two close the runway.</summary>
    public const int ClosingCraters = 2;

    /// <summary>More than this many holes make no difference.</summary>
    public const int MaximumCraters = 12;

    /// <summary>Seconds and steel for one hole. Every squad of engineers next to the field works as fast as the crew.</summary>
    public const double FillSeconds = 30, FillSteel = 25;

    /// <summary>The crew stays under cover for this long after a hit on the runway.</summary>
    public const int CoverTicks = 8 * FixedTickClock.DefaultTicksPerSecond;

    public const float EngineerMeters = 150;
    public const int MaximumEngineers = 4;

    /// <summary>What fuel and ammunition cost outside the map, compared with an airfield, and how much longer it takes.</summary>
    public const double AwayPrice = 1.5, AwaySeconds = 30;

    /// <summary>Fuel for the approach and one more round. It is kept when the stands are taken.</summary>
    public const double ReserveSeconds = 40;

    /// <summary>Aircraft without an order land after this time.</summary>
    public const int IdleTicks = 4 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>Seconds for a full tank and full weapons.</summary>
    public const double ServiceSeconds = 40;

    /// <summary>Seconds that the crew needs for a wreck that just reached its stand, and steel for each point of health.</summary>
    public const double RepairSeconds = 80, SteelPerHealth = 0.2;

    /// <summary>Part of its full health that an aircraft loses on a field that is destroyed.</summary>
    public const double CollapseDamage = 0.6;

    /// <summary>An order of the player ends what the aircraft does at the field as soon as that is safe.</summary>
    internal static void Interrupt(SimulationContext context, EntityId unit)
    {
        AirFlightRules.Leave(context.Entities, unit);
        if (context.Entities.TryGetComponent(unit, out Aircraft state)) context.Entities.SetComponent(unit, state with { Called = state.Step != AircraftStep.Free });
    }

    /// <summary>Sends it back to an airfield.</summary>
    internal static bool RequestService(SimulationContext context, EntityId unit)
    {
        if (!context.Entities.TryGetComponent(unit, out Aircraft state)) return false;
        if (state.Step == AircraftStep.Ready) state = state with { Step = AircraftStep.Service, Since = context.Tick };
        else if (state.Step is AircraftStep.Free or AircraftStep.TakeOff) state = state with { Step = state.Step == AircraftStep.Free ? AircraftStep.Queued : state.Step, WantsService = true, Since = context.Tick };
        context.Entities.SetComponent(unit, state with { Called = false });
        ClearOrders(context, unit);
        return true;
    }

    internal static void ClearOrders(SimulationContext context, EntityId unit, bool keepFlight = false)
    {
        // An aircraft that only fills up for a flight keeps its place in it.
        if (!keepFlight || !AirFlightRules.FillsUpFirst(context.Entities, unit))
        {
            AirFlightRules.Leave(context.Entities, unit);
            TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, unit);
        }

        TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, unit);
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        MoveEntitiesCommand.ClearCombatIntent(context, unit);
    }

    internal static bool HasIntent(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<MovementOrder>(unit) || entities.HasComponent<CombatOrderState>(unit) || entities.HasComponent<QueuedUnitOrders>(unit) || entities.HasComponent<ProtectOrder>(unit) || entities.HasComponent<FlightMember>(unit);

    /// <summary>Height of the runway.</summary>
    public static float DeckOf(EntityRegistry entities, EntityId field)
    {
        WorldTransform transform = entities.GetComponent<WorldTransform>(field);
        return transform.Position.Y + AirfieldGeometry.DeckMeters - (entities.TryGetComponent(field, out SpatialPresence presence) ? presence.HalfExtents.Y : 0);
    }

    /// <summary>A new aircraft starts on a stand of the field that made it.</summary>
    internal static void PlaceOnStand(EntityRegistry entities, EntityId unit, EntityId field, SimulationTick tick)
    {
        Airfield state = entities.GetComponent<Airfield>(field);
        int stand = state.FreeStand();
        entities.SetComponent(field, state.With(stand, unit));
        entities.SetComponent(unit, new Aircraft(AircraftStep.Service, AircraftWait.None, field, stand, tick, 0, 0, true, false));
        AirfieldSystem.StandStill(entities, unit, field, state.Reversed, stand);
    }

    /// <summary>It lands and starts towards the side of the map that is nearer, so that the approach has more room.</summary>
    public static bool IsReversed(in AxisAlignedBounds map, in WorldTransform field)
    {
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, field.Rotation), middle = (map.Minimum + map.Maximum) * 0.5f;
        return Vector3.Dot(ahead, field.Position - middle) < 0;
    }
}

/// <summary>
/// Leads aircraft from the air to a stand and back: who lands next, the way to the runway, the taxiway, fuel, ammunition and
/// the start. Aircraft that no airfield can take are served outside the map.
/// </summary>
public sealed class AirfieldSystem : ISimulationSystem
{
    private const float Second = 1f / FixedTickClock.DefaultTicksPerSecond;
    private const float TaxiSpeed = 10, TaxiAcceleration = 3, SpacingMeters = 30, HoldMeters = 420, HoldReachedMeters = 260, BorderMeters = 40;
    private const float ClimbOutZ = 150, ClimbOutMeters = 18, RunwayHoldMeters = 38, LiftMeters = 20;
    // The last thousandth can be a whole rocket, so weapons are counted to the last one.
    private const double Full = 0.999, FullyArmed = 1 - 1e-6, Epsilon = 1e-9;

    private readonly InventoryStore _inventories;
    private readonly CombatRuntime _runtime;
    private readonly ITerrainQuery _terrain;
    private readonly UnitDefinitionCatalog _definitions;
    private readonly List<EntityId> _fields = [];
    private readonly List<EntityId> _units = [];
    private readonly List<EntityId> _waiting = [];

    public AirfieldSystem(InventoryStore inventories, CombatRuntime runtime, ITerrainQuery terrain, UnitDefinitionCatalog definitions)
    {
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(definitions);
        (_inventories, _runtime, _terrain, _definitions) = (inventories, runtime, terrain, definitions);
    }

    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    /// <summary>The place where a side gets what its aircraft need outside the map.</summary>
    internal Func<PlayerId, EntityId> HeadquartersOf { get; init; } = static _ => EntityId.Invalid;

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Aircraft>() == 0) return;

        _fields.Clear();
        foreach (EntityId field in entities.Query<Airfield, WorldTransform>(QueryIterationOrder.StableByEntityIndex)) _fields.Add(field);
        _units.Clear();
        foreach (EntityId unit in entities.Query<Aircraft, AirMovementState>(QueryIterationOrder.StableByEntityIndex)) if (!IsDepleted(entities, unit)) _units.Add(unit);

        foreach (EntityId field in _fields)
        {
            Airfield state = entities.GetComponent<Airfield>(field), before = state;
            for (int stand = 0; stand < AirfieldGeometry.Stands; stand++)
                if (state.Stand(stand) is { IsValid: true } guest && !(IsHere(guest) && entities.GetComponent<Aircraft>(guest).Stand == stand)) state = state.With(stand, EntityId.Invalid);
            if (state.Runway.IsValid && !(IsHere(state.Runway) && entities.GetComponent<Aircraft>(state.Runway).Step is AircraftStep.Landing or AircraftStep.TaxiOut or AircraftStep.TakeOff)) state = state with { Runway = EntityId.Invalid };
            if (state != before) entities.SetComponent(field, state);

            bool IsHere(EntityId unit) => entities.IsAlive(unit) && !IsDepleted(entities, unit) && entities.TryGetComponent(unit, out Aircraft guest) && guest.Field == field;
        }

        foreach (EntityId unit in _units) Advance(context, unit);
        AssignStands(context);
        AssignRunways(context);
    }

    private void Advance(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        Aircraft before = entities.GetComponent<Aircraft>(unit), state = before;
        PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        EntityId nearest = Nearest(entities, owner, position, openOnly: false);
        Vector3 home = nearest.IsValid ? entities.GetComponent<WorldTransform>(nearest).Position : BorderNear(position);
        if (!entities.TryGetComponent(unit, out AirHome known) || Distance(known.Position, home) > 1) Put(entities, unit, new AirHome(home));

        // Its field was destroyed or changed hands.
        if (state.Field.IsValid && !(entities.TryGetComponent(state.Field, out Airfield field) && field.Owner == owner && field.Stand(state.Stand) == unit))
        {
            if (state.IsOnGround || state.Step == AircraftStep.TakeOff && state.Travelled < 40) { Wreck(entities, unit, position); return; }
            state = state with { Field = EntityId.Invalid, Step = AircraftStep.Queued, WantsService = true, Since = context.Tick };
        }

        // Without fuel it falls. On the ground this is the end.
        if (!state.IsLed && entities.GetComponent<AirMovementState>(unit).Status == FlightStatus.Down) { Wreck(entities, unit, position); return; }

        state = state.Step switch
        {
            AircraftStep.Free => Watch(context, unit, state),
            AircraftStep.Queued => Wait(context, unit, state, position, nearest),
            AircraftStep.Landing => Land(context, unit, state),
            AircraftStep.TaxiIn => TaxiIn(context, unit, state),
            AircraftStep.Service => Serve(context, unit, state),
            AircraftStep.Ready => Rest(context, unit, state),
            AircraftStep.TaxiOut => TaxiOut(context, unit, state),
            AircraftStep.TakeOff => TakeOff(context, unit, state),
            AircraftStep.Leaving => Leave(context, unit, state, position, nearest),
            _ => StayAway(context, unit, state, owner)
        };

        if (state != before) entities.SetComponent(unit, state);
        SetTargetClass(entities, unit, state.IsOnGround);
    }

    private static Aircraft Watch(SimulationContext context, EntityId unit, Aircraft state)
    {
        EntityRegistry entities = context.Entities;
        bool idle = !AirfieldRules.HasIntent(entities, unit);
        // The time counts only while it has nothing to do.
        if (!idle && state.Since != context.Tick) state = state with { Since = context.Tick };
        if (entities.GetComponent<AirMovementState>(unit).Status != FlightStatus.Returning && !(idle && context.Tick.Value >= state.Since.Value + AirfieldRules.IdleTicks)) return state;
        AirfieldRules.ClearOrders(context, unit);
        return state with { Step = AircraftStep.Queued, WantsService = true, Called = false, Since = context.Tick };
    }

    private Aircraft Wait(SimulationContext context, EntityId unit, Aircraft state, Vector3 position, EntityId nearest)
    {
        EntityRegistry entities = context.Entities;
        double left = FlightSeconds(entities, unit);
        if (state.Called && AirfieldRules.HasIntent(entities, unit) && !AirFlightRules.FillsUpFirst(entities, unit) && left > AirfieldRules.ReserveSeconds)
        {
            ReleaseStand(entities, unit, state);
            Remove<FlightPace>(entities, unit);
            return new(AircraftStep.Free, AircraftWait.None, EntityId.Invalid, 0, context.Tick, 0, 0, false, false);
        }

        // Nobody may fall down because the stands are taken.
        Vector3 border = BorderNear(position);
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        if (!nearest.IsValid || !state.Field.IsValid && left < Distance(position, border) / movement.MinimumSpeed + AirfieldRules.ReserveSeconds * 0.5)
        {
            Remove<FlightPace>(entities, unit);
            Fly(context, unit, border);
            return state with { Step = AircraftStep.Leaving, Wait = nearest.IsValid ? AircraftWait.Stand : AircraftWait.NoField, Called = false, Since = context.Tick };
        }

        EntityId field = state.Field.IsValid ? state.Field : nearest;
        Airfield there = entities.GetComponent<Airfield>(field);
        Vector3 hold = HoldingPoint(entities, field, there.Reversed);
        bool near = Distance(position, hold) <= HoldReachedMeters;
        if (!near) Fly(context, unit, hold);
        // It flies slowly near the field, so that its turn onto the runway is tight.
        if (Distance(position, hold) <= HoldReachedMeters * 2) Put(entities, unit, new FlightPace(movement.MinimumSpeed));
        else Remove<FlightPace>(entities, unit);
        return state with { Wait = !there.IsOpen ? AircraftWait.Runway : !near ? AircraftWait.None : state.Field.IsValid ? AircraftWait.Turn : AircraftWait.Stand };
    }

    private Aircraft Land(SimulationContext context, EntityId unit, Aircraft state)
    {
        EntityRegistry entities = context.Entities;
        Airfield field = entities.GetComponent<Airfield>(state.Field);
        WorldTransform ground = entities.GetComponent<WorldTransform>(state.Field);
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        float touch = state.Approach.Length, end = touch + AirfieldGeometry.TurnZ * 2 - AirfieldGeometry.TurnMeters, deck = AirfieldRules.DeckOf(entities, state.Field);
        // Before the last turn is over it can still go around.
        if (!field.IsOpen && state.Travelled < touch - AirfieldGeometry.FinalMeters)
        {
            entities.SetComponent(state.Field, field with { Runway = EntityId.Invalid });
            return state with { Step = AircraftStep.Queued, Wait = AircraftWait.Runway, Since = context.Tick };
        }

        // It slows down on the way, and on the runway until it can turn off.
        float left = end - state.Travelled, wanted = state.Travelled < touch ? movement.MinimumSpeed : TaxiSpeed;
        float brake = state.Travelled < touch ? movement.Acceleration : MathF.Max(movement.Acceleration * 0.5f, (state.Speed * state.Speed - TaxiSpeed * TaxiSpeed) / (2 * MathF.Max(left, 1)));
        float speed = MathF.Max(wanted, state.Speed - brake * Second), travelled = state.Travelled + speed * Second;
        if (travelled >= end)
        {
            Move(entities, unit, state.Field, field.Reversed, AirfieldGeometry.In[state.Stand], 0, TaxiSpeed);
            entities.SetComponent(state.Field, field with { Runway = EntityId.Invalid });
            return state with { Step = AircraftStep.TaxiIn, Travelled = 0, Speed = TaxiSpeed, Since = context.Tick, Approach = default, ApproachHeight = 0 };
        }

        (Vector2 place, float heading) = state.Approach.At(MathF.Min(travelled, touch));
        float half = StandingHeight(entities, unit), height;
        if (travelled < touch)
        {
            AxisAlignedBounds map = _terrain.WorldBounds;
            place = Vector2.Clamp(place, new(map.Minimum.X + 1, map.Minimum.Z + 1), new(map.Maximum.X - 1, map.Maximum.Z - 1));
            // From its own height down to the line that leads to the runway, but never into a hill.
            float line = deck + half + (touch - travelled) * AirfieldGeometry.GlideRatio, flat = state.ApproachHeight;
            height = MathF.Min(line, flat);
            float safe = _terrain.TrySampleHeight(place.X, place.Y, out float under) ? under + half + MathF.Min(12, (touch - travelled) * 0.1f) : height;
            height = MathF.Max(height, safe);
        }
        else
        {
            (place, heading) = OnRunway(ground, field.Reversed, travelled - touch - AirfieldGeometry.TurnZ);
            height = deck + half;
        }

        Store(entities, unit, new(place.X, height, place.Y), heading, speed, travelled < touch ? FlightStatus.Landing : FlightStatus.Down);
        return state with { Travelled = travelled, Speed = speed, Wait = AircraftWait.None };
    }

    private Aircraft TaxiIn(SimulationContext context, EntityId unit, Aircraft state)
    {
        TaxiRoute route = AirfieldGeometry.In[state.Stand];
        Airfield field = context.Entities.GetComponent<Airfield>(state.Field);
        float speed = Roll(context.Entities, unit, state, route, route.Length), travelled = MathF.Min(route.Length, state.Travelled + speed * Second);
        if (travelled >= route.Length - 0.05f)
        {
            StandStill(context.Entities, unit, state.Field, field.Reversed, state.Stand);
            return state with { Step = AircraftStep.Service, Travelled = 0, Speed = 0, WantsService = true, Since = context.Tick };
        }

        Move(context.Entities, unit, state.Field, field.Reversed, route, travelled, speed);
        return state with { Travelled = travelled, Speed = speed };
    }

    private Aircraft Serve(SimulationContext context, EntityId unit, Aircraft state)
    {
        EntityRegistry entities = context.Entities;
        Airfield field = entities.GetComponent<Airfield>(state.Field);
        TurnRound(entities, unit, state.Field, field.Reversed);
        double power = !entities.TryGetComponent(state.Field, out PowerConsumer consumer) ? 1 : consumer.Enabled ? Math.Clamp(consumer.SupplyFraction, 0, 1) : 0;
        (bool fueled, bool armed) = Fill(entities, unit, field.InventoryId, power, CostPolicy.WaivesMaterials(field.Owner), 1);
        double tank = Fuel(entities, unit), weapons = Ammunition(entities, unit);
        bool refuels = tank < Full, rearms = weapons < FullyArmed;
        bool repairs = Repair(entities, unit, field);
        if (power <= Epsilon && (refuels || rearms)) return state with { Wait = AircraftWait.Power };
        if (refuels && !fueled) return state with { Wait = AircraftWait.Fuel };
        if (refuels || rearms && armed) return state with { Wait = AircraftWait.None };
        if (repairs) return state with { Wait = AircraftWait.None };
        return state with { Step = AircraftStep.Ready, Wait = rearms ? AircraftWait.Ammunition : AircraftWait.None, WantsService = false, Since = context.Tick };
    }

    private Aircraft Rest(SimulationContext context, EntityId unit, Aircraft state)
    {
        EntityRegistry entities = context.Entities;
        Airfield field = entities.GetComponent<Airfield>(state.Field);
        TurnRound(entities, unit, state.Field, field.Reversed);
        if (!AirfieldRules.HasIntent(entities, unit)) return state with { Called = false, Wait = state.Wait == AircraftWait.Ammunition ? state.Wait : AircraftWait.None };
        if (AirFlightRules.WaitsForOthers(entities, unit)) return state with { Wait = AircraftWait.None };
        if (!field.IsOpen) return state with { Wait = AircraftWait.Runway };
        // Nobody rolls out in front of somebody else.
        float z = AirfieldGeometry.StandZ(state.Stand);
        foreach (EntityId other in _units)
            if (other != unit && OnTaxiway(entities, other, state.Field) is { } there && there > z - SpacingMeters && there < z + SpacingMeters * 1.5f) return state with { Wait = AircraftWait.Turn };
        return state with { Step = AircraftStep.TaxiOut, Wait = AircraftWait.None, Travelled = 0, Speed = 0, Called = false, Since = context.Tick };
    }

    private Aircraft TaxiOut(SimulationContext context, EntityId unit, Aircraft state)
    {
        EntityRegistry entities = context.Entities;
        Airfield field = entities.GetComponent<Airfield>(state.Field);
        TaxiRoute route = AirfieldGeometry.Out[state.Stand];
        // It waits in front of the runway until it is its turn.
        float hold = route.Length - RunwayHoldMeters, speed = Roll(entities, unit, state, route, field.Runway == unit ? route.Length : hold), travelled = MathF.Min(route.Length, state.Travelled + speed * Second);
        if (field.Runway == unit && travelled >= route.Length - 0.5f)
            return state with { Step = AircraftStep.TakeOff, Travelled = -AirfieldGeometry.TurnZ + AirfieldGeometry.TurnMeters, Speed = MathF.Max(speed, 2), Since = context.Tick, Wait = AircraftWait.None };
        Move(entities, unit, state.Field, field.Reversed, route, travelled, speed);
        return state with { Travelled = travelled, Speed = speed, Wait = field.Runway == unit || travelled < hold - 2 ? AircraftWait.None : field.IsOpen ? AircraftWait.Turn : AircraftWait.Runway };
    }

    private Aircraft TakeOff(SimulationContext context, EntityId unit, Aircraft state)
    {
        EntityRegistry entities = context.Entities;
        Airfield field = entities.GetComponent<Airfield>(state.Field);
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        WorldTransform ground = entities.GetComponent<WorldTransform>(state.Field);
        // It leaves the ground shortly before the end of the runway.
        const float lift = AirfieldGeometry.TurnZ - LiftMeters;
        float acceleration = StartAcceleration(movement);
        float speed = MathF.Min(movement.MaximumSpeed, state.Speed + acceleration * Second), z = state.Travelled + speed * Second;
        (Vector2 place, float heading) = OnRunway(ground, field.Reversed, z);
        float half = StandingHeight(entities, unit), deck = AirfieldRules.DeckOf(entities, state.Field) + half, above = MathF.Max(0, z - lift);
        float height = deck + above * above / (above + 60) * 0.5f;
        if (_terrain.TrySampleHeight(place.X, place.Y, out float under)) height = MathF.Max(height, under + half + MathF.Min(ClimbOutMeters, above * 0.1f));
        if (z < ClimbOutZ)
        {
            Store(entities, unit, new(place.X, height, place.Y), heading, speed, above > 0 ? FlightStatus.Moving : FlightStatus.Down);
            return state with { Travelled = z, Speed = speed };
        }

        // From here on it flies by itself, still in this tick.
        ReleaseStand(entities, unit, state);
        entities.SetComponent(state.Field, entities.GetComponent<Airfield>(state.Field) with { Runway = EntityId.Invalid });
        return new(state.WantsService ? AircraftStep.Queued : AircraftStep.Free, AircraftWait.None, EntityId.Invalid, 0, context.Tick, 0, 0, state.WantsService, false);
    }

    private Aircraft Leave(SimulationContext context, EntityId unit, Aircraft state, Vector3 position, EntityId nearest)
    {
        EntityRegistry entities = context.Entities;
        // It turns round for a new order while it has fuel for it.
        if (state.Called && AirfieldRules.HasIntent(entities, unit) && !AirFlightRules.FillsUpFirst(entities, unit) && FlightSeconds(entities, unit) > AirfieldRules.ReserveSeconds)
            return new(AircraftStep.Free, AircraftWait.None, EntityId.Invalid, 0, context.Tick, 0, 0, false, false);
        // A field is ready again before it has left.
        if (nearest.IsValid && entities.GetComponent<Airfield>(nearest) is { IsOpen: true } field && field.FreeStand() >= 0 && FlightSeconds(entities, unit) > AirfieldRules.ReserveSeconds) return state with { Step = AircraftStep.Queued, Since = context.Tick };
        Vector3 border = BorderNear(position);
        if (Distance(position, border) > entities.GetComponent<AirMovement>(unit).BorderMeters + BorderMeters) { Fly(context, unit, border); return state; }
        AirfieldRules.ClearOrders(context, unit, keepFlight: true);
        entities.SetComponent(unit, AirMovementState.At(border, entities.GetComponent<AirMovementState>(unit).HeadingRadians) with { Status = FlightStatus.Down });
        Remove<SpatialPresence>(entities, unit); Remove<Targetable>(entities, unit); Remove<CombatHitbox>(entities, unit); Remove<VisualSensorState>(entities, unit);
        Remove<IntelligenceSignature>(entities, unit); Remove<WeaponState>(entities, unit); Remove<AutoTargetState>(entities, unit);
        return state with { Step = AircraftStep.Away, Wait = AircraftWait.None, Since = context.Tick, Called = false };
    }

    private Aircraft StayAway(SimulationContext context, EntityId unit, Aircraft state, PlayerId owner)
    {
        EntityRegistry entities = context.Entities;
        if (context.Tick.Value < state.Since.Value + (ulong)(AirfieldRules.AwaySeconds * FixedTickClock.DefaultTicksPerSecond)) return state;
        EntityId headquarters = HeadquartersOf(owner);
        InventoryId stock = headquarters.IsValid && entities.TryGetComponent(headquarters, out InventoryStorage storage) ? storage.InventoryId : default;
        (bool fueled, bool armed) = Fill(entities, unit, stock, 1, CostPolicy.WaivesMaterials(owner), AirfieldRules.AwayPrice);
        double tank = Fuel(entities, unit), weapons = Ammunition(entities, unit);
        if (tank < Full) return state with { Wait = fueled ? AircraftWait.None : AircraftWait.Fuel };
        if (weapons < FullyArmed && armed) return state with { Wait = AircraftWait.None };
        // It comes back for an order or for an airfield.
        if (!state.Called && !AirfieldRules.HasIntent(entities, unit) && !Nearest(entities, owner, entities.GetComponent<WorldTransform>(unit).Position, openOnly: true).IsValid)
            return state with { Wait = Nearest(entities, owner, entities.GetComponent<WorldTransform>(unit).Position, openOnly: false).IsValid ? AircraftWait.Stand : AircraftWait.NoField, WantsService = false };
        UnitDefinition definition = _definitions[entities.GetComponent<UnitIdentity>(unit).UnitId];
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position, middle = (_terrain.WorldBounds.Minimum + _terrain.WorldBounds.Maximum) * 0.5f;
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        float heading = MathF.Atan2(middle.X - position.X, middle.Z - position.Z);
        UnitFactory.AttachAirPresence(entities, unit, definition, owner);
        Store(entities, unit, position, heading, movement.MaximumSpeed, FlightStatus.Moving);
        return new(AircraftStep.Free, AircraftWait.None, EntityId.Invalid, 0, context.Tick, 0, 0, false, false);
    }

    // Whoever has the least fuel comes first when it gets tight, otherwise whoever has waited longest.
    private void AssignStands(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        _waiting.Clear();
        foreach (EntityId unit in _units) if (entities.GetComponent<Aircraft>(unit) is { Step: AircraftStep.Queued, Field.IsValid: false }) _waiting.Add(unit);
        Sort(entities);
        foreach (EntityId unit in _waiting)
        {
            EntityId field = Nearest(entities, entities.GetComponent<ControllableEntity>(unit).Owner, entities.GetComponent<WorldTransform>(unit).Position, openOnly: true);
            if (!field.IsValid) continue;
            Airfield state = entities.GetComponent<Airfield>(field);
            int stand = state.FreeStand();
            entities.SetComponent(field, state.With(stand, unit));
            entities.SetComponent(unit, entities.GetComponent<Aircraft>(unit) with { Field = field, Stand = stand });
        }
    }

    private void AssignRunways(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        foreach (EntityId field in _fields)
        {
            Airfield state = entities.GetComponent<Airfield>(field);
            if (!state.IsOpen) continue;
            // Whoever stands at the runway may roll onto it behind an aircraft that turns off.
            if (state.Runway.IsValid) continue;
            _waiting.Clear();
            foreach (EntityId unit in _units)
                if (entities.GetComponent<Aircraft>(unit) is { Step: AircraftStep.Queued or AircraftStep.TaxiOut } waits && waits.Field == field &&
                    (waits.Step == AircraftStep.TaxiOut ? waits.Travelled >= AirfieldGeometry.Out[waits.Stand].Length - 60 : IsNear(entities, unit, field, state.Reversed))) _waiting.Add(unit);
            Sort(entities);
            foreach (EntityId unit in _waiting)
            {
                Aircraft next = entities.GetComponent<Aircraft>(unit);
                if (next.Step == AircraftStep.Queued)
                {
                    if (!TryPlanApproach(entities, unit, field, state, context.Tick.Value >= next.Since.Value + 40 * FixedTickClock.DefaultTicksPerSecond, out TurnPath path)) continue;
                    AirfieldRules.ClearOrders(context, unit, keepFlight: true);
                    Remove<FlightPace>(entities, unit);
                    AirMovementState flight = entities.GetComponent<AirMovementState>(unit);
                    next = next with
                    {
                        Step = AircraftStep.Landing, Wait = AircraftWait.None, Travelled = 0, Speed = new Vector2(flight.Velocity.X, flight.Velocity.Z).Length(), Since = context.Tick,
                        Approach = path, ApproachHeight = entities.GetComponent<WorldTransform>(unit).Position.Y
                    };
                }

                entities.SetComponent(field, state with { Runway = unit });
                if (next.Step == AircraftStep.Landing) entities.SetComponent(unit, Land(context, unit, next));
                break;
            }
        }
    }

    private void Sort(EntityRegistry entities) => _waiting.Sort((left, right) =>
    {
        double one = FlightSeconds(entities, left), two = FlightSeconds(entities, right);
        bool first = entities.GetComponent<Aircraft>(left).Step == AircraftStep.Queued && one < AirfieldRules.ReserveSeconds * 1.5, second = entities.GetComponent<Aircraft>(right).Step == AircraftStep.Queued && two < AirfieldRules.ReserveSeconds * 1.5;
        if (first != second) return first ? -1 : 1;
        int order = first ? one.CompareTo(two) : entities.GetComponent<Aircraft>(left).Since.CompareTo(entities.GetComponent<Aircraft>(right).Since);
        return order != 0 ? order : left.Index.CompareTo(right.Index);
    });

    private static bool IsNear(EntityRegistry entities, EntityId unit, EntityId field, bool reversed) =>
        Distance(entities.GetComponent<WorldTransform>(unit).Position, HoldingPoint(entities, field, reversed)) <= HoldReachedMeters * 1.5f;

    /// <summary>The way ends at the beginning of the runway. It stays on the map, unless the aircraft has waited too long for one that does.</summary>
    private bool TryPlanApproach(EntityRegistry entities, EntityId unit, EntityId field, in Airfield state, bool any, out TurnPath path)
    {
        WorldTransform ground = entities.GetComponent<WorldTransform>(field);
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        float radius = movement.MinimumSpeed / movement.TurnRateRadiansPerSecond * 1.15f;
        (Vector2 start, float heading) = OnRunway(ground, state.Reversed, -AirfieldGeometry.TurnZ - AirfieldGeometry.FinalMeters);
        AxisAlignedBounds map = _terrain.WorldBounds;
        TurnPath[] paths = TurnPath.Between(new(position.X, position.Z), entities.GetComponent<AirMovementState>(unit).HeadingRadians, start, heading, radius);
        foreach (TurnPath candidate in paths)
        {
            // It has to lose its height on the way.
            if ((position.Y - ground.Position.Y) / AirfieldGeometry.GlideRatio > candidate.Length + AirfieldGeometry.FinalMeters && !any) continue;
            bool inside = true;
            for (float way = 0; way <= candidate.Length && inside; way += 20)
            {
                Vector2 place = candidate.At(way).Place;
                inside = place.X > map.Minimum.X + 10 && place.X < map.Maximum.X - 10 && place.Y > map.Minimum.Z + 10 && place.Y < map.Maximum.Z - 10;
            }

            if (!inside && !any) continue;
            path = candidate with { Final = AirfieldGeometry.FinalMeters };
            return true;
        }

        path = default;
        return false;
    }

    /// <summary>Time for a way on the ground that begins and ends without speed. The end of it is slow, because it brakes for the place where it stops.</summary>
    internal static float TaxiSeconds(float meters, float speed = 0) => meters <= 0 ? 0 : meters / TaxiSpeed + (TaxiSpeed * 2 - speed) / TaxiAcceleration * 0.5f;

    /// <summary>How long an aircraft that is ready waits for its neighbour, which rolls past its stand.</summary>
    internal static float BlockedSeconds(EntityRegistry entities, EntityId unit, in Aircraft state, in Airfield field)
    {
        const float gone = AirfieldGeometry.StandX + 42 + SpacingMeters - 5;
        return Rolls(state.Stand, unit, field) is { } travelled ? MathF.Max(0, gone - travelled) / TaxiSpeed + (travelled > 0 ? 0 : TaxiSpeed / TaxiAcceleration * 0.5f) : 0;

        // Those with the lower index start first, unless somebody blocks them too.
        float? Rolls(int stand, EntityId self, in Airfield there)
        {
            if (stand == 0 || there.Stand(stand - 1) is not { IsValid: true } next || !entities.TryGetComponent(next, out Aircraft neighbour)) return null;
            if (neighbour.Step == AircraftStep.TaxiOut) return neighbour.Travelled < gone ? neighbour.Travelled : null;
            return neighbour.Step == AircraftStep.Ready && next.Index < self.Index && entities.HasComponent<FlightMember>(next) && Rolls(stand - 1, next, there) is null ? 0 : null;
        }
    }

    /// <summary>Time from the place where it waits for the runway to the runway.</summary>
    internal static readonly float LineUpSeconds = TaxiSeconds(RunwayHoldMeters);

    /// <summary>Time on the runway until the aircraft flies by itself.</summary>
    internal static float StartSeconds(in AirMovement movement) =>
        StartSeconds(movement, new Aircraft { Travelled = -AirfieldGeometry.TurnZ + AirfieldGeometry.TurnMeters, Speed = 2 });

    /// <summary>What is left of that time for an aircraft that already starts.</summary>
    internal static float StartSeconds(in AirMovement movement, in Aircraft state)
    {
        float way = ClimbOutZ - state.Travelled, acceleration = StartAcceleration(movement), whole = (movement.MaximumSpeed * movement.MaximumSpeed - state.Speed * state.Speed) / (2 * acceleration);
        return way <= whole ? (MathF.Sqrt(state.Speed * state.Speed + 2 * acceleration * way) - state.Speed) / acceleration
            : (movement.MaximumSpeed - state.Speed) / acceleration + (way - whole) / movement.MaximumSpeed;
    }

    private static float StartAcceleration(in AirMovement movement) =>
        MathF.Max(movement.Acceleration, movement.MinimumSpeed * movement.MinimumSpeed / (2 * (AirfieldGeometry.TurnZ - LiftMeters + AirfieldGeometry.TurnZ - AirfieldGeometry.TurnMeters)));

    // It keeps its distance from the one ahead of it and slows down before its stand.
    private float Roll(EntityRegistry entities, EntityId unit, Aircraft state, TaxiRoute route, float end)
    {
        float left = end - state.Travelled;
        Vector2 place = route.At(state.Travelled).Place;
        foreach (EntityId other in _units)
        {
            if (other == unit || !entities.TryGetComponent(other, out Aircraft there) || there.Field != state.Field || there.Step is not (AircraftStep.TaxiIn or AircraftStep.TaxiOut)) continue;
            Vector2 ahead = (there.Step == AircraftStep.TaxiIn ? AirfieldGeometry.In : AirfieldGeometry.Out)[there.Stand].At(there.Travelled).Place;
            // Everybody rolls towards the beginning of the runway, so the one with the smaller number is ahead.
            if (ahead.Y < place.Y - 1 && place.Y - ahead.Y < SpacingMeters * 2 && ahead.X < AirfieldGeometry.StandX - 8 && ahead.X > AirfieldGeometry.RunwayX + 8) left = MathF.Min(left, place.Y - ahead.Y - SpacingMeters);
        }

        if (left <= 0) return 0;
        float allowed = MathF.Min(TaxiSpeed, MathF.Sqrt(2 * TaxiAcceleration * left) + 0.2f);
        return MathF.Min(allowed, state.Speed + TaxiAcceleration * Second);
    }

    private static float? OnTaxiway(EntityRegistry entities, EntityId unit, EntityId field) =>
        entities.TryGetComponent(unit, out Aircraft state) && state.Field == field && state.Step is AircraftStep.TaxiIn or AircraftStep.TaxiOut
            ? (state.Step == AircraftStep.TaxiIn ? AirfieldGeometry.In : AirfieldGeometry.Out)[state.Stand].At(state.Travelled).Place.Y : null;

    private (bool Fueled, bool Armed) Fill(EntityRegistry entities, EntityId unit, InventoryId stock, double power, bool free, double price)
    {
        bool fueled = true, armed = true;
        double seconds = _definitions[entities.GetComponent<UnitIdentity>(unit).UnitId].ServiceSeconds ?? AirfieldRules.ServiceSeconds;
        if (entities.TryGetComponent(unit, out UnitFuelState fuel)) fueled = Pump(stock, fuel.InventoryId, ResourceIds.Fuel, fuel.Capacity, power / seconds, free, price);
        if (entities.TryGetComponent(unit, out AmmunitionState ammunition)) armed = Pump(stock, ammunition.InventoryId, ResourceIds.Ammunition, ammunition.Capacity, power / seconds, free, price);
        if (armed && power > Epsilon && entities.TryGetComponent(unit, out FlareLauncher flares) && flares.Charges < flares.MaximumCharges) entities.SetComponent(unit, flares with { Charges = flares.MaximumCharges });
        return (fueled, armed);
    }

    /// <summary>The crew repairs what stands on the field. True while it does.</summary>
    private bool Repair(EntityRegistry entities, EntityId unit, in Airfield field)
    {
        HealthState health = entities.GetComponent<HealthState>(unit);
        if (health.Current >= health.Maximum) return false;
        double healed = Math.Min(health.Maximum - health.Current, health.Maximum / (AirfieldRules.RepairSeconds * FixedTickClock.DefaultTicksPerSecond)), steel = healed * AirfieldRules.SteelPerHealth;
        if (!CostPolicy.WaivesMaterials(field.Owner))
        {
            if (!_inventories.Contains(field.InventoryId) || _inventories.GetAvailableQuantity(field.InventoryId, ResourceIds.Steel) < steel) return false;
            _inventories.Remove(field.InventoryId, ResourceIds.Steel, steel);
        }

        entities.SetComponent(unit, new HealthState(Math.Min(health.Maximum, health.Current + healed), health.Maximum));
        return true;
    }

    /// <summary>False when the stock is empty while something is missing.</summary>
    private bool Pump(InventoryId stock, InventoryId tank, ResourceId resource, double capacity, double part, bool free, double price)
    {
        if (!_inventories.Contains(tank)) return true;
        double missing = capacity - _inventories.GetQuantity(tank, resource);
        if (missing <= Epsilon) return true;
        double available = free ? missing : _inventories.Contains(stock) ? _inventories.GetAvailableQuantity(stock, resource) / price : 0;
        if (available <= Epsilon) return false;
        double wanted = Math.Min(missing, capacity * part / FixedTickClock.DefaultTicksPerSecond);
        double quantity = _inventories.GetAddableQuantity(tank, resource, Math.Min(wanted, available));
        if (quantity <= Epsilon) return true;
        if (!free) _inventories.Remove(stock, resource, quantity * price);
        _inventories.Add(tank, resource, quantity);
        return true;
    }

    /// <summary>The place where aircraft circle until they may land.</summary>
    internal static Vector3 HoldingPoint(EntityRegistry entities, EntityId field, bool reversed)
    {
        WorldTransform ground = entities.GetComponent<WorldTransform>(field);
        return AirfieldGeometry.ToWorld(ground, reversed, new(AirfieldGeometry.RunwayX, -AirfieldGeometry.TurnZ - HoldMeters), ground.Position.Y);
    }

    private static (Vector2 Place, float Heading) OnRunway(in WorldTransform field, bool reversed, float z)
    {
        Vector3 place = AirfieldGeometry.ToWorld(field, reversed, new(AirfieldGeometry.RunwayX, z), 0);
        return (new(place.X, place.Z), AirfieldGeometry.Heading(field, reversed, Vector2.UnitY));
    }

    private static void Move(EntityRegistry entities, EntityId unit, EntityId field, bool reversed, TaxiRoute route, float travelled, float speed)
    {
        WorldTransform ground = entities.GetComponent<WorldTransform>(field);
        (Vector2 place, Vector2 direction) = route.At(travelled);
        Store(entities, unit, AirfieldGeometry.ToWorld(ground, reversed, place, AirfieldRules.DeckOf(entities, field) + StandingHeight(entities, unit)),
            AirfieldGeometry.Heading(ground, reversed, direction), speed, FlightStatus.Down);
    }

    internal static void StandStill(EntityRegistry entities, EntityId unit, EntityId field, bool reversed, int stand)
    {
        WorldTransform ground = entities.GetComponent<WorldTransform>(field);
        Store(entities, unit, AirfieldGeometry.ToWorld(ground, reversed, new(AirfieldGeometry.StandX, AirfieldGeometry.StandZ(stand)), AirfieldRules.DeckOf(entities, field) + StandingHeight(entities, unit)),
            AirfieldGeometry.Heading(ground, reversed, Vector2.UnitX), 0, FlightStatus.Down);
    }

    // The crew turns it on the spot, so that it can roll out forwards.
    private static void TurnRound(EntityRegistry entities, EntityId unit, EntityId field, bool reversed)
    {
        AirMovementState state = entities.GetComponent<AirMovementState>(unit);
        float wanted = AirfieldGeometry.Heading(entities.GetComponent<WorldTransform>(field), reversed, -Vector2.UnitX), turn = GroundMovementState.NormalizeAngle(wanted - state.HeadingRadians);
        if (MathF.Abs(turn) < 1e-4f) return;
        float heading = GroundMovementState.NormalizeAngle(state.HeadingRadians + Math.Clamp(turn, -0.5f * Second, 0.5f * Second));
        entities.SetComponent(unit, state with { HeadingRadians = heading });
        entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
    }

    private static void Store(EntityRegistry entities, EntityId unit, Vector3 position, float heading, float speed, FlightStatus status)
    {
        WorldTransform before = entities.GetComponent<WorldTransform>(unit);
        heading = GroundMovementState.NormalizeAngle(heading);
        entities.SetComponent(unit, before with { Position = position, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
        (float sine, float cosine) = MathF.SinCos(heading);
        float climb = status == FlightStatus.Down ? 0 : Math.Clamp((position.Y - before.Position.Y) / Second, -speed, speed);
        entities.SetComponent(unit, entities.GetComponent<AirMovementState>(unit) with
        {
            Velocity = new(sine * speed, climb, cosine * speed), HeadingRadians = heading, Status = status, HoldPoint = position, Layer = 0, ObservedOrderTick = SimulationTick.Zero
        });
    }

    private static float StandingHeight(EntityRegistry entities, EntityId unit) => MathF.Abs(entities.GetComponent<WorldTransform>(unit).Scale.Y) * 0.5f;

    // On the ground it is a target for every weapon that reaches vehicles.
    private static void SetTargetClass(EntityRegistry entities, EntityId unit, bool down)
    {
        if (!entities.TryGetComponent(unit, out Targetable target)) return;
        TargetClass wanted = down ? TargetClass.LightVehicle : TargetClass.Aircraft;
        if (target.Class != wanted) entities.SetComponent(unit, target with { Class = wanted });
    }

    private EntityId Nearest(EntityRegistry entities, PlayerId owner, Vector3 position, bool openOnly)
    {
        EntityId best = EntityId.Invalid;
        float distance = float.PositiveInfinity;
        foreach (EntityId field in _fields)
        {
            if (!entities.IsAlive(field) || !entities.TryGetComponent(field, out Airfield state) || state.Owner != owner) continue;
            bool free = state.IsOpen && state.FreeStand() >= 0;
            if (openOnly && !free) continue;
            // A field with a free stand is worth a longer way.
            float there = Distance(position, entities.GetComponent<WorldTransform>(field).Position) + (free ? 0 : 1500);
            if (there < distance) (best, distance) = (field, there);
        }

        return best;
    }

    private Vector3 BorderNear(Vector3 position)
    {
        AxisAlignedBounds map = _terrain.WorldBounds;
        const float inside = 12;
        float west = position.X - map.Minimum.X, east = map.Maximum.X - position.X, south = position.Z - map.Minimum.Z, north = map.Maximum.Z - position.Z, least = MathF.Min(MathF.Min(west, east), MathF.Min(south, north));
        if (least == west) position.X = map.Minimum.X + inside;
        else if (least == east) position.X = map.Maximum.X - inside;
        else if (least == south) position.Z = map.Minimum.Z + inside;
        else position.Z = map.Maximum.Z - inside;
        return position;
    }

    private void Wreck(EntityRegistry entities, EntityId unit, Vector3 position)
    {
        HealthState health = entities.GetComponent<HealthState>(unit);
        _runtime.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, default, position, -Vector3.UnitY, new DamagePayload(health.Maximum * 4));
    }

    private static void ReleaseStand(EntityRegistry entities, EntityId unit, Aircraft state)
    {
        if (state.Field.IsValid && entities.TryGetComponent(state.Field, out Airfield field) && field.Stand(state.Stand) == unit) entities.SetComponent(state.Field, field.With(state.Stand, EntityId.Invalid));
    }

    private static void Fly(SimulationContext context, EntityId unit, Vector3 target)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(unit, out MovementOrder order) && Distance(order.WorldTarget, target) <= 0.5f) return;
        Put(entities, unit, new MovementOrder(entities.GetComponent<ControllableEntity>(unit).Owner, target, context.Tick, context.Tick));
    }

    private static bool IsDepleted(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted;

    private double Fuel(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out UnitFuelState fuel) && fuel.Capacity > 0 && _inventories.Contains(fuel.InventoryId) ? _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / fuel.Capacity : 1;

    private double FlightSeconds(EntityRegistry entities, EntityId unit)
    {
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        return movement.FuelPerSecond > 0 && entities.TryGetComponent(unit, out UnitFuelState fuel) ? Fuel(entities, unit) * fuel.Capacity / movement.FuelPerSecond : double.PositiveInfinity;
    }

    private double Ammunition(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out AmmunitionState ammunition) && ammunition.Capacity > 0 && _inventories.Contains(ammunition.InventoryId)
            ? _inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition) / ammunition.Capacity : 1;

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    private static void Remove<T>(EntityRegistry entities, EntityId entity) where T : struct
    {
        if (entities.HasComponent<T>(entity)) entities.RemoveComponent<T>(entity);
    }

    private static void Put<T>(EntityRegistry entities, EntityId entity, in T component) where T : struct
    {
        if (entities.HasComponent<T>(entity)) entities.SetComponent(entity, component);
        else entities.AddComponent(entity, component);
    }

    /// <summary>What stands on a destroyed field is damaged with it.</summary>
    internal static void Collapse(EntityRegistry entities, CombatRuntime runtime, EntityId field)
    {
        if (!entities.TryGetComponent(field, out Airfield state)) return;
        for (int stand = 0; stand < AirfieldGeometry.Stands; stand++)
            if (entities.IsAlive(state.Stand(stand)) && entities.TryGetComponent(state.Stand(stand), out Aircraft guest) && guest.Field == field && guest.IsOnGround && entities.TryGetComponent(state.Stand(stand), out HealthState health))
                runtime.QueueDamage(EntityId.Invalid, state.Stand(stand), EntityId.Invalid, default, entities.GetComponent<WorldTransform>(state.Stand(stand)).Position, -Vector3.UnitY, new DamagePayload(health.Maximum * AirfieldRules.CollapseDamage));
    }
}
