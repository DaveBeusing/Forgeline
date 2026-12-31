using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A building with one place where a helicopter lands and takes on fuel and ammunition.</summary>
/// <param name="Occupant">The helicopter that has the place, from its approach until it leaves.</param>
public readonly record struct Helipad(InventoryId InventoryId, PlayerId Owner, EntityId Occupant)
{
    /// <summary>Height of the deck above the ground.</summary>
    public const float DeckMeters = 0.6f;
}

/// <summary>The steps from a flight to the next one, in their order.</summary>
public enum HelicopterStep : byte
{
    /// <summary>Follows its orders.</summary>
    Free = 0,

    /// <summary>Waits in the air near the pads until one is free.</summary>
    Queued = 1,

    /// <summary>Has a pad and flies to the point from which it lands.</summary>
    Inbound = 2,
    Landing = 3,

    /// <summary>Takes on fuel and ammunition and is repaired.</summary>
    Service = 4,

    /// <summary>Is ready and keeps the pad until somebody else needs it.</summary>
    Ready = 5,

    /// <summary>Flies to free ground and lands there.</summary>
    Parking = 6,

    /// <summary>Stands on free ground. Its engine is off.</summary>
    Parked = 7,

    /// <summary>Carries out a transport order, in the air or on the ground.</summary>
    Lifting = 8
}

/// <summary>What a helicopter waits for.</summary>
public enum HelicopterWait : byte
{
    None = 0,

    /// <summary>All pads are taken.</summary>
    Pad = 1,

    /// <summary>Its side has no pad.</summary>
    NoPad = 2,

    /// <summary>The stock of the pad has no fuel.</summary>
    Fuel = 3,

    /// <summary>The pumps of the pad have no power.</summary>
    Power = 4,

    /// <summary>The stock of the pad has no ammunition. It may still take off.</summary>
    Ammunition = 5
}

/// <param name="Pad">The pad that it flies to or stands on.</param>
/// <param name="Since">When it joined the queue for a pad, or when the present step began.</param>
/// <param name="Place">Where it lands or stands next to the pads.</param>
/// <param name="WantsService">It needs a pad, also while it waits on the ground.</param>
/// <param name="Called">The player gave an order while it was busy with a pad. It leaves as soon as it can.</param>
/// <param name="Overruled">The player sent it out with little ammunition, so it does not turn back for that.</param>
public readonly record struct Helicopter(
    HelicopterStep Step,
    HelicopterWait Wait,
    EntityId Pad,
    SimulationTick Since,
    Vector3 Place,
    bool WantsService,
    bool Called,
    bool Overruled)
{
    public bool IsOnGround => Step is HelicopterStep.Service or HelicopterStep.Ready or HelicopterStep.Parked;
}

public static class HelicopterRules
{
    /// <summary>With less fuel it does not leave the ground.</summary>
    public const double TakeOffFuel = 0.35;

    /// <summary>With less ammunition an armed helicopter turns back.</summary>
    public const double ReturnAmmunition = 0.1;

    /// <summary>Fuel for one more start and landing. It is kept for a pad that is taken.</summary>
    public const double HopSeconds = 45.0;

    /// <summary>Part of its full health that a helicopter loses when the pad below it is destroyed.</summary>
    public const double CollapseDamage = 0.6;

    /// <summary>Seconds that an empty helicopter needs for a full tank, and as many for its weapons.</summary>
    public const double ServiceSeconds = 15.0;

    /// <summary>An order of the player ends what the helicopter does at a pad.</summary>
    internal static void Interrupt(SimulationContext context, EntityId unit)
    {
        AirLiftRules.Forget(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<AirRoute>(context, unit);
        if (context.Entities.TryGetComponent(unit, out Helicopter state))
            context.Entities.SetComponent(unit, state with { Called = state.Step != HelicopterStep.Free, Overruled = !context.Entities.TryGetComponent(unit, out Gunship gunship) || gunship.IsSpent });
    }

    /// <summary>Sends it to the nearest free pad.</summary>
    internal static bool RequestService(SimulationContext context, EntityId unit)
    {
        AirLiftRules.Forget(context, unit);
        if (!context.Entities.TryGetComponent(unit, out Helicopter state)) return false;
        if (state.Step is HelicopterStep.Inbound or HelicopterStep.Landing or HelicopterStep.Service or HelicopterStep.Queued)
        {
            context.Entities.SetComponent(unit, state with { Called = false });
            return true;
        }

        context.Entities.SetComponent(unit, state.Step switch
        {
            HelicopterStep.Ready => state with { Step = HelicopterStep.Service, Called = false },
            HelicopterStep.Parked => state with { WantsService = true, Called = false, Since = context.Tick },
            _ => state with { Step = HelicopterStep.Queued, WantsService = true, Called = false, Since = context.Tick }
        });
        TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, unit);
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        MoveEntitiesCommand.ClearCombatIntent(context, unit);
        return true;
    }

    internal static bool TryGetFreePad(EntityRegistry entities, EntityId building, out Helipad pad) =>
        entities.TryGetComponent(building, out pad) && !pad.Occupant.IsValid;

    /// <summary>The middle of the deck.</summary>
    public static Vector3 DeckOf(EntityRegistry entities, EntityId pad)
    {
        WorldTransform transform = entities.GetComponent<WorldTransform>(pad);
        float half = entities.TryGetComponent(pad, out SpatialPresence presence) ? presence.HalfExtents.Y : 0.0f;
        return transform.Position + Vector3.UnitY * (Helipad.DeckMeters - half);
    }

    /// <summary>A new helicopter starts on the deck of the building that made it.</summary>
    internal static void PlaceOnDeck(EntityRegistry entities, EntityId unit, EntityId building, SimulationTick tick)
    {
        Helipad pad = entities.GetComponent<Helipad>(building);
        WorldTransform transform = entities.GetComponent<WorldTransform>(unit);
        Vector3 deck = DeckOf(entities, building), place = deck + Vector3.UnitY * MathF.Abs(transform.Scale.Y) * 0.5f;
        Quaternion rotation = entities.GetComponent<WorldTransform>(building).Rotation;
        entities.SetComponent(unit, transform with { Position = place, Rotation = rotation });
        entities.SetComponent(unit, AirMovementState.At(place, HeadingOf(rotation)) with { Status = FlightStatus.Down });
        entities.SetComponent(unit, new Helicopter(HelicopterStep.Service, HelicopterWait.None, building, tick, place, true, false, false));
        entities.AddComponent(unit, new LandingOrder(deck) { Heading = HeadingOf(rotation), OnDeck = true });
        entities.SetComponent(building, pad with { Occupant = unit });
    }

    /// <summary>Helicopters land along this direction and keep their nose in it.</summary>
    internal static float HeadingOf(Quaternion rotation)
    {
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rotation);
        return MathF.Atan2(forward.X, forward.Z);
    }
}

/// <summary>
/// Leads helicopters to the pads of their side one after the other, fills them up there and finds free ground for those
/// that wait or have nothing to do.
/// </summary>
public sealed class HelipadSystem : ISimulationSystem
{
    private const float ApproachMeters = 70.0f;
    private const float ApproachReachedMeters = 20.0f;
    /// <summary>Nobody keeps a pad from farther away.</summary>
    private const float ReservationMeters = 400.0f;
    private const float ParkingReachedMeters = 8.0f;
    private const float QueueMeters = 90.0f;
    /// <summary>It hovers for this long and then lands next to the pads.</summary>
    private const int PatienceTicks = 10 * FixedTickClock.DefaultTicksPerSecond;
    private const int RecheckTicks = FixedTickClock.DefaultTicksPerSecond;
    private const float ParkingSearchMeters = 220.0f;
    private const double Full = 0.999;
    private const double Epsilon = 1e-9;

    private readonly InventoryStore _inventories;
    private readonly CombatRuntime _runtime;
    private readonly LandingGround _ground;
    private readonly List<EntityId> _pads = [];
    private readonly List<EntityId> _units = [];
    private readonly List<EntityId> _waiting = [];
    private readonly List<Vector3> _places = [];

    public HelipadSystem(InventoryStore inventories, CombatRuntime runtime, LandingGround ground)
    {
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(ground);
        (_inventories, _runtime, _ground) = (inventories, runtime, ground);
    }

    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<Helicopter>() == 0) return;

        _pads.Clear();
        foreach (EntityId pad in entities.Query<Helipad, WorldTransform>(QueryIterationOrder.StableByEntityIndex)) _pads.Add(pad);
        _units.Clear();
        foreach (EntityId unit in entities.Query<Helicopter, AirMovementState>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);

        foreach (EntityId pad in _pads)
        {
            Helipad state = entities.GetComponent<Helipad>(pad);
            if (state.Occupant.IsValid && !(entities.IsAlive(state.Occupant) && entities.TryGetComponent(state.Occupant, out Helicopter guest) &&
                    guest.Pad == pad && !IsDepleted(entities, state.Occupant)))
                entities.SetComponent(pad, state with { Occupant = EntityId.Invalid });
        }

        foreach (EntityId unit in _units) Advance(context, unit);
        AssignPads(context);
    }

    private void Advance(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (IsDepleted(entities, unit)) return;
        Helicopter before = entities.GetComponent<Helicopter>(unit), state = before;
        AirMovementState flight = entities.GetComponent<AirMovementState>(unit);
        PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        EntityId nearest = Nearest(entities, owner, position, freeOnly: false);
        if (nearest.IsValid)
        {
            var home = new AirHome(entities.GetComponent<WorldTransform>(nearest).Position);
            if (!entities.TryGetComponent(unit, out AirHome known) || known != home) Put(entities, unit, home);
        }

        if (state.Step == HelicopterStep.Lifting)
        {
            Lift(entities, unit, state, flight.Status == FlightStatus.Down, owner);
            return;
        }

        // The pad was destroyed or changed hands.
        if (state.Pad.IsValid && !(entities.TryGetComponent(state.Pad, out Helipad own) && own.Occupant == unit && own.Owner == owner))
        {
            TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
            if (flight.Status == FlightStatus.Down) entities.AddComponent(unit, new LandingOrder(position));
            state = state with
            {
                Pad = EntityId.Invalid,
                Step = flight.Status == FlightStatus.Down ? HelicopterStep.Parked : state.Called ? HelicopterStep.Free : HelicopterStep.Queued,
                Place = position,
                WantsService = true
            };
        }

        if (flight.Status is FlightStatus.Down && !state.IsOnGround)
        {
            // It came down where it meant to land, or because its tank was empty.
            if (state.Step == HelicopterStep.Landing && state.Pad.IsValid) state = state with { Step = HelicopterStep.Service, Since = context.Tick };
            else if (!entities.HasComponent<MovementOrder>(unit) || Fuel(entities, unit) <= Epsilon || entities.HasComponent<LandingOrder>(unit))
                state = state with { Step = HelicopterStep.Parked, Pad = EntityId.Invalid, Place = position, WantsService = state.WantsService || Fuel(entities, unit) < HelicopterRules.TakeOffFuel };
        }

        if (state.Called) state = Leave(context, unit, state);

        state = state.Step switch
        {
            HelicopterStep.Free => Watch(context, unit, state, flight),
            HelicopterStep.Queued => Queue(context, unit, state, position, nearest),
            HelicopterStep.Inbound => Approach(context, unit, state, position),
            HelicopterStep.Landing => Land(entities, unit, state),
            HelicopterStep.Service => Serve(entities, unit, state, context.Tick),
            HelicopterStep.Ready => Release(context, unit, state, owner),
            HelicopterStep.Parking => Park(context, unit, state, position),
            _ => Rest(context, unit, state, position, nearest)
        };

        if (state != before) entities.SetComponent(unit, state);
        StandOnGround(entities, unit, entities.GetComponent<AirMovementState>(unit).Status == FlightStatus.Down && !state.Pad.IsValid);
    }

    // It fills up while squads get in, and gives the pad back as soon as it flies.
    private void Lift(EntityRegistry entities, EntityId unit, Helicopter state, bool down, PlayerId owner)
    {
        if (state.Pad.IsValid && !(down && entities.TryGetComponent(state.Pad, out Helipad own) && own.Occupant == unit && own.Owner == owner))
        {
            ReleasePad(entities, unit, state.Pad);
            state = state with { Pad = EntityId.Invalid };
        }

        HelicopterWait wait = state.Pad.IsValid ? Serve(entities, unit, state).Wait : HelicopterWait.None;
        entities.SetComponent(unit, state with { Wait = wait is HelicopterWait.Fuel or HelicopterWait.Power && Fuel(entities, unit) < HelicopterRules.TakeOffFuel ? wait : HelicopterWait.None });
        StandOnGround(entities, unit, down && !state.Pad.IsValid);
    }

    // The order itself is kept while the helicopter cannot take off.
    private Helicopter Leave(SimulationContext context, EntityId unit, Helicopter state)
    {
        EntityRegistry entities = context.Entities;
        if (state.IsOnGround)
        {
            // It fills up completely first and then follows the order.
            if (Fuel(entities, unit) < HelicopterRules.TakeOffFuel) return state with { Called = false, WantsService = true };
            if (!HasIntent(entities, unit)) return state with { Called = false };
        }

        return Free(context, unit, state) with { Overruled = !entities.TryGetComponent(unit, out Gunship gunship) || gunship.IsSpent };
    }

    private static Helicopter Free(SimulationContext context, EntityId unit, Helicopter state)
    {
        ReleasePad(context.Entities, unit, state.Pad);
        TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
        // An order to attack or to protect has no way yet, so it rises first.
        if (state.IsOnGround && !context.Entities.HasComponent<MovementOrder>(unit)) Fly(context, unit, context.Entities.GetComponent<WorldTransform>(unit).Position);
        return new(HelicopterStep.Free, HelicopterWait.None, EntityId.Invalid, context.Tick, state.Place, false, false, state.Overruled);
    }

    private Helicopter Watch(SimulationContext context, EntityId unit, Helicopter state, in AirMovementState flight)
    {
        EntityRegistry entities = context.Entities;
        bool turnsBack = flight.Status == FlightStatus.Returning || !state.Overruled && (entities.TryGetComponent(unit, out Gunship gunship) ? gunship.IsSpent : Ammunition(entities, unit) <= HelicopterRules.ReturnAmmunition);
        if (!turnsBack) return state;
        HelicopterRules.RequestService(context, unit);
        return entities.GetComponent<Helicopter>(unit);
    }

    private Helicopter Queue(SimulationContext context, EntityId unit, Helicopter state, Vector3 position, EntityId nearest)
    {
        EntityRegistry entities = context.Entities;
        // Without a pad it comes down where it is, before the engine stops.
        Vector3 center = nearest.IsValid ? entities.GetComponent<WorldTransform>(nearest).Position : position;
        float away = Distance(position, center);
        bool near = away <= QueueMeters + ApproachReachedMeters;
        state = state with { Wait = !nearest.IsValid ? HelicopterWait.NoPad : away <= ReservationMeters ? HelicopterWait.Pad : HelicopterWait.None };
        if (near && (context.Tick.Value >= state.Since.Value + PatienceTicks || FlightSeconds(entities, unit) < HelicopterRules.HopSeconds) || !nearest.IsValid)
        {
            if ((context.Tick.Value + unit.Index) % RecheckTicks == 0 && TryFindPlace(entities, unit, center, out Vector3 place))
            {
                TacticalCommandUtilities.ClearMovementIntent(context, unit);
                return state with { Step = HelicopterStep.Parking, Place = place };
            }
        }

        if (!near) Fly(context, unit, center + Outward(position, center) * QueueMeters);
        return state;
    }

    private static Helicopter Approach(SimulationContext context, EntityId unit, Helicopter state, Vector3 position)
    {
        EntityRegistry entities = context.Entities;
        Vector3 gate = GateOf(entities, state.Pad);
        // Whoever is already above the pad does not fly back to the gate.
        if (Distance(position, gate) > ApproachReachedMeters && Distance(position, entities.GetComponent<WorldTransform>(state.Pad).Position) > ApproachReachedMeters)
        {
            Fly(context, unit, gate);
            return state with { Wait = HelicopterWait.None };
        }

        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        Land(entities, unit, state);
        return state with { Step = HelicopterStep.Landing, Wait = HelicopterWait.None, Since = context.Tick };
    }

    private static Helicopter Land(EntityRegistry entities, EntityId unit, Helicopter state)
    {
        Put(entities, unit, new LandingOrder(HelicopterRules.DeckOf(entities, state.Pad))
        {
            Heading = HelicopterRules.HeadingOf(entities.GetComponent<WorldTransform>(state.Pad).Rotation),
            OnDeck = true
        });
        return state;
    }

    private Helicopter Serve(EntityRegistry entities, EntityId unit, Helicopter state, SimulationTick tick = default)
    {
        Helipad pad = entities.GetComponent<Helipad>(state.Pad);
        double power = !entities.TryGetComponent(state.Pad, out PowerConsumer consumer) ? 1.0 : consumer.Enabled ? Math.Clamp(consumer.SupplyFraction, 0.0, 1.0) : 0.0;
        bool free = CostPolicy.WaivesMaterials(pad.Owner);
        bool fueled = true, armed = true;
        if (entities.TryGetComponent(unit, out UnitFuelState fuel))
            fueled = Pump(pad.InventoryId, fuel.InventoryId, ResourceIds.Fuel, fuel.Capacity, power, free);
        if (entities.TryGetComponent(unit, out AmmunitionState ammunition))
            armed = Pump(pad.InventoryId, ammunition.InventoryId, ResourceIds.Ammunition, ammunition.Capacity, power, free);

        // New flares come with the ammunition.
        if (armed && power > Epsilon && entities.TryGetComponent(unit, out FlareLauncher flares) && flares.Charges < flares.MaximumCharges)
            entities.SetComponent(unit, flares with { Charges = flares.MaximumCharges });
        double tank = Fuel(entities, unit), weapons = Ammunition(entities, unit);
        bool refuels = tank < Full, rearms = weapons < Full;
        bool repairs = entities.TryGetComponent(unit, out RepairRecoveryState repair) && repair.Status == RepairRecoveryStatus.Repairing;
        if (power <= Epsilon && (refuels || rearms))
            return tank < HelicopterRules.TakeOffFuel ? state with { Wait = HelicopterWait.Power } : Done(state, HelicopterWait.Power);
        if (refuels && !fueled)
            return tank < HelicopterRules.TakeOffFuel ? state with { Wait = HelicopterWait.Fuel } : Done(state, HelicopterWait.Fuel);
        if (refuels && fueled || rearms && armed || repairs) return state with { Wait = HelicopterWait.None };
        return Done(state, rearms ? HelicopterWait.Ammunition : HelicopterWait.None);

        Helicopter Done(Helicopter served, HelicopterWait wait) =>
            served with { Step = HelicopterStep.Ready, Wait = wait, WantsService = false, Overruled = wait == HelicopterWait.Ammunition, Since = tick };
    }

    /// <summary>False when the stock is empty while something is missing.</summary>
    private bool Pump(InventoryId stock, InventoryId tank, ResourceId resource, double capacity, double power, bool free)
    {
        if (!_inventories.Contains(tank)) return true;
        double missing = capacity - _inventories.GetQuantity(tank, resource);
        if (missing <= Epsilon) return true;
        double available = free ? missing : _inventories.Contains(stock) ? _inventories.GetAvailableQuantity(stock, resource) : 0.0;
        if (available <= Epsilon) return false;
        double wanted = Math.Min(missing, capacity * power / (HelicopterRules.ServiceSeconds * FixedTickClock.DefaultTicksPerSecond));
        double quantity = _inventories.GetAddableQuantity(tank, resource, Math.Min(wanted, available));
        if (quantity <= Epsilon) return true;
        if (free) _inventories.Add(tank, resource, quantity);
        else _inventories.Transfer(stock, tank, resource, quantity);
        return true;
    }

    // An order that came with it, such as the meeting point of its factory, takes it away from the pad.
    private Helicopter Release(SimulationContext context, EntityId unit, Helicopter state, PlayerId owner)
    {
        EntityRegistry entities = context.Entities;
        if (HasIntent(entities, unit)) return Free(context, unit, state);
        if (Damaged(entities, unit) && entities.TryGetComponent(unit, out RepairRecoveryState repair) && repair.Status == RepairRecoveryStatus.Repairing)
            return state;
        if (!IsWanted(entities, owner, state.Pad) || (context.Tick.Value + unit.Index) % RecheckTicks != 0 ||
            !TryFindPlace(entities, unit, entities.GetComponent<WorldTransform>(state.Pad).Position, out Vector3 place)) return state;
        ReleasePad(entities, unit, state.Pad);
        TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
        Fly(context, unit, place);
        return state with { Step = HelicopterStep.Parking, Pad = EntityId.Invalid, Place = place, Since = context.Tick };
    }

    private Helicopter Park(SimulationContext context, EntityId unit, Helicopter state, Vector3 position)
    {
        EntityRegistry entities = context.Entities;
        // Somebody drove onto the place in the meantime.
        if ((context.Tick.Value + unit.Index) % RecheckTicks == 0 && !IsFree(entities, unit, state.Place))
        {
            TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
            if (!TryFindPlace(entities, unit, state.Place, out Vector3 other)) return state;
            state = state with { Place = other };
        }

        if (Distance(position, state.Place) > ParkingReachedMeters)
        {
            TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
            Fly(context, unit, state.Place);
            return state;
        }

        if (!entities.HasComponent<LandingOrder>(unit)) TacticalCommandUtilities.ClearMovementIntent(context, unit);
        Put(entities, unit, new LandingOrder(state.Place));
        return state;
    }

    private Helicopter Rest(SimulationContext context, EntityId unit, Helicopter state, Vector3 position, EntityId nearest)
    {
        EntityRegistry entities = context.Entities;
        // A truck can also fill it up here.
        bool needs = Fuel(entities, unit) < HelicopterRules.TakeOffFuel || state.WantsService && (Fuel(entities, unit) < Full || Ammunition(entities, unit) < Full);
        // Its pad is gone, and the next one is farther away.
        if (needs && nearest.IsValid)
        {
            Vector3 there = entities.GetComponent<WorldTransform>(nearest).Position;
            float way = Distance(position, there);
            if (way > ReservationMeters && FlightSeconds(entities, unit) > HelicopterRules.HopSeconds + way / entities.GetComponent<AirMovement>(unit).MaximumSpeed)
            {
                TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
                Fly(context, unit, there);
                return state with { Step = HelicopterStep.Queued, WantsService = true, Wait = HelicopterWait.None, Since = context.Tick };
            }
        }

        return state with
        {
            WantsService = needs,
            Wait = !needs ? HelicopterWait.None : FlightSeconds(entities, unit) <= HelicopterRules.HopSeconds * 0.5 ? HelicopterWait.Fuel : nearest.IsValid ? HelicopterWait.Pad : HelicopterWait.NoPad
        };
    }

    // First come, first served. Each gets the nearest pad that is free at its turn.
    private void AssignPads(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        _waiting.Clear();
        foreach (EntityId unit in _units)
            if (!IsDepleted(entities, unit) && NeedsPad(entities.GetComponent<Helicopter>(unit)) &&
                (entities.GetComponent<Helicopter>(unit).Step != HelicopterStep.Parked || FlightSeconds(entities, unit) > HelicopterRules.HopSeconds * 0.5)) _waiting.Add(unit);
        _waiting.Sort((left, right) =>
        {
            bool first = entities.TryGetComponent(left, out AirLifter one) && one.HasPriority, second = entities.TryGetComponent(right, out AirLifter two) && two.HasPriority;
            if (first != second) return first ? -1 : 1;
            int order = entities.GetComponent<Helicopter>(left).Since.CompareTo(entities.GetComponent<Helicopter>(right).Since);
            return order != 0 ? order : left.Index.CompareTo(right.Index);
        });

        foreach (EntityId unit in _waiting)
        {
            EntityId pad = Nearest(entities, entities.GetComponent<ControllableEntity>(unit).Owner, entities.GetComponent<WorldTransform>(unit).Position, freeOnly: true);
            if (!pad.IsValid || Distance(entities.GetComponent<WorldTransform>(unit).Position, entities.GetComponent<WorldTransform>(pad).Position) > ReservationMeters) continue;
            Helicopter state = entities.GetComponent<Helicopter>(unit);
            entities.SetComponent(pad, entities.GetComponent<Helipad>(pad) with { Occupant = unit });
            entities.SetComponent(unit, state with { Step = HelicopterStep.Inbound, Pad = pad, Wait = HelicopterWait.None });
            TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
            Fly(context, unit, GateOf(entities, pad));
            StandOnGround(entities, unit, false);
        }
    }

    private static Vector3 GateOf(EntityRegistry entities, EntityId pad)
    {
        WorldTransform transform = entities.GetComponent<WorldTransform>(pad);
        return transform.Position - Vector3.Transform(Vector3.UnitZ, transform.Rotation) * ApproachMeters;
    }

    private static bool NeedsPad(in Helicopter state) =>
        !state.Pad.IsValid && state.WantsService && state.Step is HelicopterStep.Queued or HelicopterStep.Parking or HelicopterStep.Parked;

    /// <summary>Whether another helicopter waits, or a new one is finished and has no place.</summary>
    private bool IsWanted(EntityRegistry entities, PlayerId owner, EntityId pad)
    {
        if (IsForProduction(entities, pad)) return true;
        foreach (EntityId unit in _units)
        {
            Helicopter other = entities.GetComponent<Helicopter>(unit);
            if (!other.Pad.IsValid && other.WantsService && other.Step != HelicopterStep.Free && entities.GetComponent<ControllableEntity>(unit).Owner == owner && !IsDepleted(entities, unit)) return true;
        }

        return false;
    }

    private static bool IsForProduction(EntityRegistry entities, EntityId pad) =>
        entities.TryGetComponent(pad, out UnitProductionFacility factory) && factory.Status == UnitProductionStatus.OutputBlocked;

    private EntityId Nearest(EntityRegistry entities, PlayerId owner, Vector3 position, bool freeOnly)
    {
        EntityId best = EntityId.Invalid;
        float distance = float.PositiveInfinity;
        foreach (EntityId pad in _pads)
        {
            if (!entities.TryGetComponent(pad, out Helipad state) || state.Owner != owner ||
                freeOnly && (state.Occupant.IsValid || IsForProduction(entities, pad))) continue;
            float there = Distance(position, entities.GetComponent<WorldTransform>(pad).Position);
            if (there >= distance) continue;
            (best, distance) = (pad, there);
        }

        return best;
    }

    private bool TryFindPlace(EntityRegistry entities, EntityId unit, Vector3 center, out Vector3 place)
    {
        CollectPlaces(entities, unit);
        return _ground.TryFind(entities, center, Room(entities, unit), ParkingSearchMeters, _places, unit, out place);
    }

    private bool IsFree(EntityRegistry entities, EntityId unit, Vector3 place)
    {
        CollectPlaces(entities, unit);
        return _ground.IsFree(entities, place, Room(entities, unit), _places, unit);
    }

    private void CollectPlaces(EntityRegistry entities, EntityId except)
    {
        _places.Clear();
        foreach (EntityId unit in _units)
            if (unit != except && entities.GetComponent<Helicopter>(unit) is { Step: HelicopterStep.Parking or HelicopterStep.Parked } other) _places.Add(other.Place);
    }

    /// <summary>Radius of the free ground that it needs.</summary>
    internal static float Room(EntityRegistry entities, EntityId unit) => entities.GetComponent<AirMovement>(unit).Radius * 1.5f;

    // On free ground it stands in the way of vehicles like any other unit.
    private static void StandOnGround(EntityRegistry entities, EntityId unit, bool stands)
    {
        if (!entities.TryGetComponent(unit, out SpatialPresence presence)) return;
        SpatialMobility mobility = stands ? SpatialMobility.Mobile : SpatialMobility.Airborne;
        if (presence.Metadata.Mobility != mobility)
            entities.SetComponent(unit, new SpatialPresence(presence.HalfExtents, presence.Metadata with { Mobility = mobility }));
    }

    internal static void ReleasePad(EntityRegistry entities, EntityId unit, EntityId pad)
    {
        if (pad.IsValid && entities.TryGetComponent(pad, out Helipad state) && state.Occupant == unit)
            entities.SetComponent(pad, state with { Occupant = EntityId.Invalid });
    }

    private static bool HasIntent(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<MovementOrder>(unit) || entities.HasComponent<CombatOrderState>(unit) || entities.HasComponent<QueuedUnitOrders>(unit) || entities.HasComponent<ProtectOrder>(unit);

    private static bool Damaged(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out HealthState health) && health.Current < health.Maximum;

    private static bool IsDepleted(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted;

    private double Fuel(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out UnitFuelState fuel) && fuel.Capacity > 0.0 && _inventories.Contains(fuel.InventoryId)
            ? _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / fuel.Capacity : 1.0;

    private double FlightSeconds(EntityRegistry entities, EntityId unit)
    {
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        return movement.FuelPerSecond > 0.0 && entities.TryGetComponent(unit, out UnitFuelState fuel) ? Fuel(entities, unit) * fuel.Capacity / movement.FuelPerSecond : double.PositiveInfinity;
    }

    private double Ammunition(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out AmmunitionState ammunition) && ammunition.Capacity > 0.0 && _inventories.Contains(ammunition.InventoryId)
            ? _inventories.GetQuantity(ammunition.InventoryId, ResourceIds.Ammunition) / ammunition.Capacity : 1.0;

    private static void Fly(SimulationContext context, EntityId unit, Vector3 target)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(unit, out MovementOrder order) && Distance(order.WorldTarget, target) <= 0.5f) return;
        Put(entities, unit, new MovementOrder(entities.GetComponent<ControllableEntity>(unit).Owner, target, context.Tick, context.Tick));
    }

    private static Vector3 Outward(Vector3 position, Vector3 center)
    {
        var way = new Vector3(position.X - center.X, 0.0f, position.Z - center.Z);
        return way.LengthSquared() > 1.0f ? Vector3.Normalize(way) : Vector3.UnitX;
    }

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    private static void Put<T>(EntityRegistry entities, EntityId entity, in T component) where T : struct
    {
        if (entities.HasComponent<T>(entity)) entities.SetComponent(entity, component);
        else entities.AddComponent(entity, component);
    }

    /// <summary>What stands on a destroyed pad is damaged with it.</summary>
    internal static void Collapse(EntityRegistry entities, CombatRuntime runtime, EntityId pad)
    {
        if (!entities.TryGetComponent(pad, out Helipad state) || !entities.IsAlive(state.Occupant) ||
            !entities.TryGetComponent(state.Occupant, out Helicopter guest) || guest.Pad != pad || !guest.IsOnGround ||
            !entities.TryGetComponent(state.Occupant, out HealthState health)) return;
        runtime.QueueDamage(EntityId.Invalid, state.Occupant, EntityId.Invalid, default, entities.GetComponent<WorldTransform>(state.Occupant).Position,
            -Vector3.UnitY, new DamagePayload(health.Maximum * HelicopterRules.CollapseDamage));
    }
}

/// <summary>Finds level ground without buildings, vehicles and loading lanes on which a helicopter can land.</summary>
public sealed class LandingGround
{
    private const float MaximumSlope = 0.12f;
    private static readonly NavigationCapabilities Ground = NavigationCapabilities.For(NavigationMovementClass.Tracked);

    private readonly ITerrainQuery _terrain;
    private readonly SpatialGridIndex _index;
    private readonly Func<NavigationGrid>? _grid;
    private readonly SpatialQueryBuffer _near = new(64);

    public LandingGround(ITerrainQuery terrain, SpatialGridIndex index, Func<NavigationGrid>? grid = null)
    {
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _grid = grid;
    }

    /// <summary>The free place nearest to the wanted one.</summary>
    /// <param name="taken">Places that others use or fly to.</param>
    public bool TryFind(EntityRegistry entities, Vector3 center, float room, float searchMeters, IReadOnlyList<Vector3> taken, EntityId except, out Vector3 place)
    {
        float step = room * 1.5f;
        for (int ring = 0; ring * step <= searchMeters; ring++)
        {
            int places = Math.Max(1, ring * 6);
            for (int index = 0; index < places; index++)
            {
                float angle = MathF.Tau * index / places;
                place = center + new Vector3(MathF.Sin(angle), 0.0f, MathF.Cos(angle)) * (ring * step);
                if (!IsFree(entities, place, room, taken, except)) continue;
                _terrain.TrySampleHeight(place.X, place.Z, out place.Y);
                return true;
            }
        }

        place = default;
        return false;
    }

    public bool IsFree(EntityRegistry entities, Vector3 place, float room, IReadOnlyList<Vector3> taken, EntityId except)
    {
        foreach (Vector3 other in taken)
            if (Vector2.DistanceSquared(new(other.X, other.Z), new(place.X, place.Z)) < room * room * 4.0f) return false;
        if (!IsLevel(place, room)) return false;

        var reach = new Vector3(room, 0.0f, room);
        AxisAlignedBounds map = _terrain.WorldBounds;
        var area = new AxisAlignedBounds((place - reach) with { Y = map.Minimum.Y }, (place + reach) with { Y = map.Maximum.Y + AirMovement.MinimumClearanceMeters });
        _index.QueryAabb(area, _near);
        foreach (EntityId entity in _near.Results)
            if (entity != except && !(entities.TryGetComponent(entity, out AirMovementState flight) && flight.IsAirborne)) return false;

        // Trucks need their lanes to the loading docks.
        var wide = new Vector3(48.0f, 0.0f, 48.0f);
        _index.QueryAabb(new AxisAlignedBounds(area.Minimum - wide, area.Maximum + wide), _near);
        foreach (EntityId entity in _near.Results)
            if (entities.TryGetComponent(entity, out BuildingLoadingDock dock) && entities.TryGetComponent(entity, out WorldTransform building) &&
                VehicleDockPose.TryCreate(dock, building, WorldTransform.Identity with { Scale = new Vector3(3.4f, 2.5f, 6.8f) }, out VehicleDockPose pose) &&
                pose.IntersectsLane(area)) return false;
        return true;
    }

    // The navigation grid knows water, cliffs and the houses of the map.
    private bool IsLevel(Vector3 place, float room)
    {
        AxisAlignedBounds map = _terrain.WorldBounds;
        if (place.X - room < map.Minimum.X || place.X + room > map.Maximum.X || place.Z - room < map.Minimum.Z || place.Z + room > map.Maximum.Z) return false;
        float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
        for (int z = -2; z <= 2; z++)
        for (int x = -2; x <= 2; x++)
        {
            var spot = new Vector3(place.X + x * room * 0.5f, 0.0f, place.Z + z * room * 0.5f);
            if (!_terrain.TrySampleHeight(spot.X, spot.Z, out spot.Y)) return false;
            lowest = MathF.Min(lowest, spot.Y);
            highest = MathF.Max(highest, spot.Y);
        }

        if (highest - lowest > room * 2.0f * MaximumSlope) return false;
        if (_grid?.Invoke() is not { } grid) return true;
        Vector3 Corner(float x, float z) => place + new Vector3(x * room, 0.0f, z * room);
        return grid.IsOpenGround(place, Ground) && grid.IsOpenLine(Corner(-1, -1), Corner(1, 1)) && grid.IsOpenLine(Corner(-1, 1), Corner(1, -1)) &&
            grid.IsOpenLine(Corner(-1, 0), Corner(1, 0)) && grid.IsOpenLine(Corner(0, -1), Corner(0, 1));
    }
}
