using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What a transport helicopter does at the place of its order.</summary>
public enum LiftTask : byte
{
    /// <summary>Lands and lets its squads out.</summary>
    Land = 0,

    /// <summary>Hovers and lets its squads down on ropes.</summary>
    Rope = 1,

    /// <summary>Lands and takes squads on board.</summary>
    PickUp = 2,

    /// <summary>Hooks up a load at an own stock and sets it down at the place.</summary>
    Deliver = 3
}

public enum LiftStage : byte
{
    /// <summary>Flies to the squads that it takes along and lands there.</summary>
    Gathering = 0,

    /// <summary>Stands on the ground while squads get in.</summary>
    Boarding = 1,
    Flying = 2,

    /// <summary>Goes down to the ground, or to the height of the ropes.</summary>
    Descending = 3,

    /// <summary>Squads leave it.</summary>
    Unloading = 4
}

/// <summary>Why a transport helicopter gave up its last order.</summary>
public enum LiftBreak : byte
{
    None = 0,
    EnemyFire = 1,

    /// <summary>There is no level and open ground near the goal.</summary>
    NoPlace = 2,
    Fuel = 3,

    /// <summary>Nobody was there to get in, or nobody was on board.</summary>
    Nobody = 4,

    /// <summary>No own stock has enough of the load.</summary>
    NoStock = 5,

    /// <summary>Known air defence on the way is too strong.</summary>
    AirDefence = 6
}

/// <summary>The order of a transport helicopter.</summary>
/// <param name="Goal">Where the player sent it.</param>
/// <param name="Home">Where it started and flies back to.</param>
/// <param name="Place">The place that it chose for the present stage. Others leave it free.</param>
/// <param name="Since">When the present stage began.</param>
public readonly record struct LiftOrder(LiftTask Task, PlayerId Issuer, Vector3 Goal, Vector3 Home, LiftStage Stage, Vector3? Place, SimulationTick Since)
{
    /// <summary>It started from a pad and wants one again.</summary>
    public bool FromPad { get; init; }

    /// <summary>It stays where it lands, because nobody was on board.</summary>
    public bool Stays { get; init; }

    public CargoLoad Load { get; init; }

    /// <summary>The building from which it takes the load.</summary>
    public EntityId Source { get; init; }
}

/// <summary>Belongs to every transport helicopter.</summary>
/// <param name="PressesOn">Set by the player. It also lands under heavy known fire.</param>
public readonly record struct AirLifter(bool PressesOn, LiftBreak Last, SimulationTick EndedAt)
{
    /// <summary>An order to deliver something ends after one flight.</summary>
    public bool FliesOnce { get; init; }

    /// <summary>It loads before the others and gets a pad before them.</summary>
    public bool HasPriority { get; init; }

    /// <summary>What every stock keeps back from it.</summary>
    public int KeepsBack { get; init; }
}

public static class AirLiftRules
{
    /// <summary>It looks for a place within this distance of the goal.</summary>
    public const float SearchMeters = 120.0f;

    /// <summary>Squads this close to the place get in when none were chosen.</summary>
    public const float PickUpMeters = 120.0f;

    /// <summary>Height of the hovering helicopter above the ground, or above the roof below it.</summary>
    public const float RopeMeters = 24.0f;
    private const float RoofMeters = 14.0f;

    /// <summary>One squad after the other goes down the ropes.</summary>
    public const int RopeTicks = 4 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>Who falls from this height or higher does not survive.</summary>
    public const float DeadlyFallMeters = 14.0f;

    /// <summary>What a crash from a low height costs every squad inside, as a share of its full strength.</summary>
    public const double CrashDamage = 0.85;

    /// <summary>For this long it counts what the enemy could do to it at the place.</summary>
    public const double ExposedSeconds = 12.0;

    /// <summary>Fire is heavy when it would cost this share of the full health in that time.</summary>
    public const double HeavyFire = 0.5;

    public static bool Applies(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.HasComponent<AirLifter>(unit);
    }

    public static bool IsBusy(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.HasComponent<LiftOrder>(unit);
    }

    public static TransportOrder OrderOf(LiftTask task) => task switch
    {
        LiftTask.Rope => TransportOrder.Rope,
        LiftTask.PickUp => TransportOrder.PickUp,
        LiftTask.Deliver => TransportOrder.Deliver,
        _ => TransportOrder.Land
    };

    internal static LiftTask? TaskOf(TransportOrder order) => order switch
    {
        TransportOrder.Land or TransportOrder.Unload or TransportOrder.UnloadUnderSmoke or TransportOrder.BringTo => LiftTask.Land,
        TransportOrder.Rope => LiftTask.Rope,
        TransportOrder.PickUp => LiftTask.PickUp,
        TransportOrder.Deliver => LiftTask.Deliver,
        _ => null
    };

    internal static void Begin(SimulationContext context, EntityId unit, LiftTask task, PlayerId issuer, Vector3 goal)
    {
        EntityRegistry entities = context.Entities;
        Helicopter state = entities.GetComponent<Helicopter>(unit);
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        // An order on the way keeps the first starting place, so that nobody ends in front of the enemy.
        bool under = entities.TryGetComponent(unit, out LiftOrder before);
        bool onPad = state.Pad.IsValid && entities.GetComponent<AirMovementState>(unit).Status == FlightStatus.Down;
        var order = new LiftOrder(task, issuer, goal, under ? before.Home : position, LiftStage.Gathering, null, context.Tick) { FromPad = under ? before.FromPad : state.Pad.IsValid };
        if (!onPad) HelipadSystem.ReleasePad(entities, unit, state.Pad);
        if (entities.GetComponent<AirMovementState>(unit).Status != FlightStatus.Down) TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<AirRoute>(context, unit);
        VehicleDockingService.Put(entities, unit, order);
        entities.SetComponent(unit, new Helicopter(HelicopterStep.Lifting, HelicopterWait.None, onPad ? state.Pad : EntityId.Invalid, context.Tick, position, false, false, true));
        entities.SetComponent(unit, entities.GetComponent<AirLifter>(unit) with { Last = LiftBreak.None });
    }

    /// <summary>Squads are on their way to it. It comes down for them if it has to, and then waits.</summary>
    internal static void Await(SimulationContext context, EntityId unit, PlayerId issuer)
    {
        Begin(context, unit, LiftTask.PickUp, issuer, context.Entities.GetComponent<WorldTransform>(unit).Position);
        context.Entities.SetComponent(unit, context.Entities.GetComponent<LiftOrder>(unit) with { Stays = true });
    }

    /// <summary>Another order takes the place of this one.</summary>
    internal static void Forget(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (!entities.HasComponent<LiftOrder>(unit)) return;
        entities.RemoveComponent<LiftOrder>(unit);
        LeaveBehind(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<UnloadOrder>(context, unit);
        if (!entities.TryGetComponent(unit, out Helicopter state) || state.Step != HelicopterStep.Lifting) return;
        bool down = entities.GetComponent<AirMovementState>(unit).Status == FlightStatus.Down;
        if (!down) TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
        entities.SetComponent(unit, state with
        {
            Step = !down ? HelicopterStep.Free : state.Pad.IsValid ? HelicopterStep.Service : HelicopterStep.Parked,
            Place = entities.GetComponent<WorldTransform>(unit).Position,
            Since = context.Tick
        });
    }

    /// <summary>Squads that have not got in yet stay where they are.</summary>
    internal static void LeaveBehind(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        TacticalCommandUtilities.RemoveIfPresent<AwaitsPassengers>(context, unit);
        var squads = new List<EntityId>();
        foreach (EntityId squad in entities.Query<BoardOrder>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<BoardOrder>(squad).Vehicle == unit) squads.Add(squad);
        foreach (EntityId squad in squads)
        {
            if (entities.GetComponent<BoardOrder>(squad).StartedAtTick != default) TacticalCommandUtilities.ClearMovementIntent(context, squad);
            entities.RemoveComponent<BoardOrder>(squad);
        }
    }

    /// <summary>The height at which squads leave on ropes, or nothing if something too high stands there.</summary>
    internal static float? RopeHeight(ITerrainQuery terrain, SolidObstacleSet? obstacles, Vector3 place)
    {
        if (!terrain.TrySampleHeight(place.X, place.Z, out float ground)) return null;
        float height = ground + RopeMeters;
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
            if (obstacles?.TryRoof(place.X + x * 6.0f, place.Z + z * 6.0f, out float roof) == true) height = MathF.Max(height, roof + RoofMeters);
        return height <= ground + AirMovement.MinimumClearanceMeters ? height : null;
    }
}

/// <summary>Finds the places where transport helicopters land or hover. The preview of an order asks it as well.</summary>
public sealed class LiftPlaces
{
    private const float RopeExitMeters = 25.0f;
    private static readonly NavigationCapabilities Foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
    private readonly LandingGround _ground;
    private readonly ITerrainQuery _terrain;
    private readonly Func<NavigationGrid>? _grid;
    private readonly SolidObstacleSet? _obstacles;

    public LiftPlaces(LandingGround ground, ITerrainQuery terrain, Func<NavigationGrid>? grid = null, SolidObstacleSet? obstacles = null)
    {
        _ground = ground ?? throw new ArgumentNullException(nameof(ground));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        (_grid, _obstacles) = (grid, obstacles);
    }

    /// <summary>The free place nearest to the goal.</summary>
    /// <param name="taken">Places of others.</param>
    public bool TryFind(EntityRegistry entities, LiftTask task, Vector3 goal, float room, IReadOnlyList<Vector3> taken, EntityId unit, out Vector3 place)
    {
        ArgumentNullException.ThrowIfNull(taken);
        if (task != LiftTask.Rope) return _ground.TryFind(entities, goal, room, AirLiftRules.SearchMeters, taken, unit, out place);
        float step = room * 1.5f;
        for (int ring = 0; ring * step <= AirLiftRules.SearchMeters; ring++)
        {
            int places = Math.Max(1, ring * 6);
            for (int index = 0; index < places; index++)
            {
                float angle = MathF.Tau * index / places;
                place = goal + new Vector3(MathF.Sin(angle), 0.0f, MathF.Cos(angle)) * (ring * step);
                if (!CanRope(place, room, taken)) continue;
                _terrain.TrySampleHeight(place.X, place.Z, out place.Y);
                return true;
            }
        }

        place = default;
        return false;
    }

    public bool IsFree(EntityRegistry entities, LiftTask task, Vector3 place, float room, IReadOnlyList<Vector3> taken, EntityId unit) =>
        task == LiftTask.Rope ? CanRope(place, room, taken) : _ground.IsFree(entities, place, room, taken, unit);

    /// <summary>The height at which it stays above the place, or nothing where it lands.</summary>
    public float? HoverHeight(LiftTask task, Vector3 place) => task switch
    {
        LiftTask.Rope => AirLiftRules.RopeHeight(_terrain, _obstacles, place),
        LiftTask.Deliver => place.Y + AirSupplyRules.HoverMeters,
        _ => null
    };

    private bool CanRope(Vector3 place, float room, IReadOnlyList<Vector3> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        foreach (Vector3 other in taken)
            if (Vector2.DistanceSquared(new(other.X, other.Z), new(place.X, place.Z)) < room * room * 4.0f) return false;
        AxisAlignedBounds map = _terrain.WorldBounds;
        if (place.X - room < map.Minimum.X || place.X + room > map.Maximum.X || place.Z - room < map.Minimum.Z || place.Z + room > map.Maximum.Z ||
            AirLiftRules.RopeHeight(_terrain, _obstacles, place) is null) return false;
        if (_grid?.Invoke() is not { } grid) return true;
        if (grid.IsOpenGround(place, Foot)) return true;
        // Nobody goes down into the water. From a roof the squads need a way to the ground.
        return _obstacles?.TryRoof(place.X, place.Z, out _) == true &&
            ExitSearch.TryFind(grid, _terrain, new(place.X, place.Z), Vector2.UnitY, null, [], out Vector3 exit) &&
            Vector2.Distance(new(exit.X, exit.Z), new(place.X, place.Z)) <= RopeExitMeters;
    }
}

/// <summary>The place that a helicopter would take for an order.</summary>
/// <param name="Place">Nothing without a free place near the goal.</param>
/// <param name="HoverHeight">The height at which it would stay above the place, or nothing where it lands.</param>
/// <param name="IsDangerous">Known enemies could shoot it down there.</param>
public readonly record struct LiftChoice(EntityId Unit, Vector3? Place, float? HoverHeight, float Room, bool IsDangerous);

/// <summary>Leads transport helicopters through their orders.</summary>
public sealed partial class AirLiftSystem : ISimulationSystem
{
    private const float ReachedMeters = 8.0f;
    private const float WalkMeters = 60.0f;
    private const float RopeToleranceMeters = 0.6f;
    private const int LookIntervalTicks = 10;
    private const int BoardingTicks = 90 * FixedTickClock.DefaultTicksPerSecond;
    private const ulong KnownTicks = 60 * FixedTickClock.DefaultTicksPerSecond;
    /// <summary>Below this height it lands, whatever happens.</summary>
    private const float CommittedMeters = 6.0f;

    private readonly LiftPlaces _places;
    private readonly ITerrainQuery _terrain;
    private readonly InventoryStore _inventories;
    private readonly FactionIntelligenceStore? _intelligence;
    private readonly Dictionary<uint, (double DamagePerSecond, float Range, bool AirDefence)> _fire = [];
    private readonly Dictionary<FactionId, (Vector3 Position, double DamagePerSecond, float Range, bool AirDefence)[]> _threats = [];
    private readonly List<EntityId> _units = [];
    private readonly List<Vector3> _taken = [];

    public AirLiftSystem(LiftPlaces places, ITerrainQuery terrain, InventoryStore inventories, FactionIntelligenceStore? intelligence = null,
        UnitDefinitionCatalog? units = null, WeaponCatalog? weapons = null)
    {
        _places = places ?? throw new ArgumentNullException(nameof(places));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _inventories = inventories ?? throw new ArgumentNullException(nameof(inventories));
        _intelligence = intelligence;
        if (units is null || weapons is null) return;
        foreach (UnitDefinition unit in units.Definitions)
        {
            if (!unit.HasDirectWeapon) continue;
            WeaponDefinition weapon = weapons.GetRequired(unit.WeaponId);
            if ((weapon.Effectiveness.ValidTargets & TargetClassMask.Helicopter) == 0) continue;
            double magazine = Math.Max(1, weapon.MagazineSize);
            double seconds = (magazine * weapon.FireIntervalTicks + weapon.ReloadTicks) / FixedTickClock.DefaultTicksPerSecond;
            _fire[(uint)unit.Id.Value] = (magazine * weapon.Damage.Amount / seconds, weapon.RangeAgainst(TargetClass.Helicopter), unit.Roles.Has(UnitRole.AirDefence));
        }

        if (weapons.TryGet(DirectorateContent.WeaponIds.PositionFlak, out WeaponDefinition? flak))
            _fire[BattlefieldContactIdentity.AirDefencePosition] = (flak!.MagazineSize * flak.Damage.Amount * FixedTickClock.DefaultTicksPerSecond / (flak.MagazineSize * flak.FireIntervalTicks + flak.ReloadTicks), flak.RangeMeters, true);
    }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        _threats.Clear();
        if (entities.GetComponentCount<AirLifter>() == 0) return;
        SetDownBeforeLanding(entities);
        ContinueRoutes(context);
        _units.Clear();
        foreach (EntityId unit in entities.Query<LiftOrder, Helicopter>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
        foreach (EntityId unit in _units)
            if (!entities.TryGetComponent(unit, out HealthState health) || !health.IsDepleted) Advance(context, unit, entities.GetComponent<LiftOrder>(unit));
    }

    private void Advance(SimulationContext context, EntityId unit, LiftOrder order)
    {
        EntityRegistry entities = context.Entities;
        AirMovementState flight = entities.GetComponent<AirMovementState>(unit);
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        bool down = flight.Status == FlightStatus.Down;
        if (flight.Status == FlightStatus.Sinking) { AirLiftRules.Forget(context, unit); return; }
        if (!down && (context.Tick.Value + unit.Index) % LookIntervalTicks == 0 && !HasFuelFor(entities, unit, position, order.Home)) { BreakOff(context, unit, order, LiftBreak.Fuel); return; }

        switch (order.Stage)
        {
            case LiftStage.Gathering when order.Task == LiftTask.Deliver:
                if (down && !HasFuelToStart(entities, unit))
                {
                    if (!entities.GetComponent<Helicopter>(unit).Pad.IsValid) BreakOff(context, unit, order, LiftBreak.Fuel);
                    return;
                }

                if (entities.TryGetComponent(unit, out SlungLoad carried) && carried.Load == order.Load) { Enter(order with { Stage = LiftStage.Flying, Place = null }); return; }
                if (order.Place is null || (context.Tick.Value + unit.Index) % LookIntervalTicks == 0)
                {
                    // The stock may be empty or lost by now.
                    if (!TryFindSource(entities, unit, order.Issuer, order.Load, position, order.Goal, out EntityId source)) { BreakOff(context, unit, order, LiftBreak.NoStock); return; }
                    if (IsWayTooDangerous(entities, unit, position, entities.GetComponent<WorldTransform>(source).Position, order.Goal)) { BreakOff(context, unit, order, LiftBreak.AirDefence); return; }
                    if (source != order.Source) order = order with { Source = source, Place = null };
                }

                GoDown(LiftTask.Deliver, entities.GetComponent<WorldTransform>(order.Source).Position);
                return;

            case LiftStage.Boarding when order.Task == LiftTask.Deliver:
                if (context.Tick.Value < order.Since.Value + AirSupplyRules.LoadingTicks) return;
                if (TryHookUp(entities, unit, order)) Enter(order with { Stage = LiftStage.Flying, Place = null });
                else Enter(order with { Stage = LiftStage.Gathering, Place = null });
                return;

            case LiftStage.Unloading when order.Task == LiftTask.Deliver:
                if (context.Tick.Value < order.Since.Value + AirSupplyRules.SetDownTicks) return;
                if (entities.TryGetComponent(unit, out SlungLoad load))
                {
                    AirSupplyRules.Unpack(entities, _inventories, load.InventoryId, order.Issuer, order.Place!.Value);
                    Unhook(entities, unit, load);
                }

                if (!entities.HasComponent<QueuedUnitOrders>(unit) && entities.TryGetComponent(unit, out AirRoute route) &&
                    TryNextFlight(context, unit, route, position, order.Home, out _)) { Enter(order with { Stage = LiftStage.Gathering, Place = null }); return; }
                if (entities.HasComponent<QueuedUnitOrders>(unit)) TacticalCommandUtilities.RemoveIfPresent<AirRoute>(context, unit);
                Finish(context, unit, order);
                return;

            case LiftStage.Gathering:
                bool expected = entities.HasComponent<AwaitsPassengers>(unit);
                if (order.Task != LiftTask.PickUp && !expected)
                {
                    bool empty = TransportRules.FreePlaces(entities, unit) == entities.GetComponent<TroopCarrier>(unit).Capacity;
                    if (empty && order.Task == LiftTask.Rope) { BreakOff(context, unit, order, LiftBreak.Nobody); return; }
                    Enter(order with { Stage = LiftStage.Flying, Place = null, Stays = empty });
                    return;
                }

                Vector3 meeting = expected && (order.Stays || order.Task != LiftTask.PickUp) ? Gathering(entities, unit) ?? position : order.Goal;
                if (down && Distance(position, order.Place ?? meeting) <= (order.Place is null ? WalkMeters : ReachedMeters * 2.0f)) 
                {
                    if (!expected) CallNearby(context, unit, order, position);
                    Enter(order with { Stage = LiftStage.Boarding });
                    return;
                }

                GoDown(LiftTask.PickUp, meeting);
                return;

            case LiftStage.Boarding:
                if (entities.HasComponent<AwaitsPassengers>(unit))
                {
                    if (context.Tick.Value < order.Since.Value + BoardingTicks) return;
                    AirLiftRules.LeaveBehind(context, unit);
                }

                bool nobody = TransportRules.FreePlaces(entities, unit) == entities.GetComponent<TroopCarrier>(unit).Capacity;
                if (order.Task == LiftTask.PickUp)
                {
                    if (nobody) BreakOff(context, unit, order, LiftBreak.Nobody);
                    else Finish(context, unit, order);
                }
                else if (nobody) BreakOff(context, unit, order, LiftBreak.Nobody);
                else Enter(order with { Stage = LiftStage.Flying, Place = null });
                return;

            case LiftStage.Flying:
            case LiftStage.Descending:
                if (down && order.Stage == LiftStage.Flying && !HasFuelToStart(entities, unit))
                {
                    // On a pad it is being filled up.
                    if (!entities.GetComponent<Helicopter>(unit).Pad.IsValid) BreakOff(context, unit, order, LiftBreak.Fuel);
                    return;
                }

                bool committed = order.Stage == LiftStage.Descending && Above(position) <= CommittedMeters;
                if (!committed && order.Place is { } aim && !entities.GetComponent<AirLifter>(unit).PressesOn &&
                    (context.Tick.Value + unit.Index) % LookIntervalTicks == 0 && IsUnderHeavyFire(entities, unit, aim)) { BreakOff(context, unit, order, LiftBreak.EnemyFire); return; }
                if (order.Task == LiftTask.Deliver && !committed && (context.Tick.Value + unit.Index) % LookIntervalTicks == 0 &&
                    IsWayTooDangerous(entities, unit, position, position, order.Goal)) { BreakOff(context, unit, order, LiftBreak.AirDefence); return; }
                GoDown(order.Task, order.Goal);
                return;

            default:
                if (entities.HasComponent<UnloadOrder>(unit)) return;
                Finish(context, unit, order);
                return;
        }

        void Enter(LiftOrder next) => entities.SetComponent(unit, next with { Since = context.Tick });

        void GoDown(LiftTask task, Vector3 goal)
        {
            float room = HelipadSystem.Room(entities, unit);
            bool ends = order.Stage is LiftStage.Flying or LiftStage.Descending;
            bool looks = (context.Tick.Value + unit.Index) % LookIntervalTicks == 0;
            // Somebody drove onto the place in the meantime.
            if (order.Place is null || looks && !(order.Stage == LiftStage.Descending && Above(position) <= CommittedMeters) && !IsFree(entities, unit, task, order.Place.Value, room))
            {
                CollectTaken(entities, unit);
                if (!(ends && task == LiftTask.Deliver && TryCrate(entities, order.Issuer, goal, room, out Vector3 found)) && !_places.TryFind(entities, task, goal, room, _taken, unit, out found)) { BreakOff(context, unit, order, LiftBreak.NoPlace); return; }
                TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
                order = order with { Place = found, Stage = ends ? LiftStage.Flying : order.Stage };
                entities.SetComponent(unit, order);
            }

            Vector3 place = order.Place!.Value;
            if (Distance(position, place) > ReachedMeters)
            {
                TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
                if (!entities.TryGetComponent(unit, out MovementOrder move) || Distance(move.WorldTarget, place) > 0.5f)
                    VehicleDockingService.Put(entities, unit, new MovementOrder(order.Issuer, place, context.Tick, context.Tick));
                return;
            }

            float? hover = _places.HoverHeight(task, place);
            if (down && hover is not null)
            {
                // It stands on the very place above which it wants to hover.
                TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
                VehicleDockingService.Put(entities, unit, new MovementOrder(order.Issuer, place, context.Tick, context.Tick));
                return;
            }

            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            VehicleDockingService.Put(entities, unit, new LandingOrder(place) { HoverHeight = hover });
            if (!ends && task != LiftTask.Deliver) return;
            bool there = hover is { } height ? Distance(position, place) <= 1.0f && MathF.Abs(position.Y - height) <= RopeToleranceMeters : down;
            if (!ends)
            {
                if (there) Enter(order with { Stage = LiftStage.Boarding });
                return;
            }

            if (!there)
            {
                if (order.Stage == LiftStage.Flying) Enter(order with { Stage = LiftStage.Descending });
                return;
            }

            if (order.Stays) { Finish(context, unit, order); return; }
            Enter(order with { Stage = LiftStage.Unloading });
            if (task != LiftTask.Deliver) VehicleDockingService.Put(entities, unit, new UnloadOrder(false, order.Goal) { Ropes = task == LiftTask.Rope });
        }
    }

    private static void Finish(SimulationContext context, EntityId unit, in LiftOrder order)
    {
        EntityRegistry entities = context.Entities;
        if (order.Stays || entities.HasComponent<QueuedUnitOrders>(unit)) AirLiftRules.Forget(context, unit);
        else GoHome(context, unit, order);
    }

    private static void BreakOff(SimulationContext context, EntityId unit, in LiftOrder order, LiftBreak reason)
    {
        EntityRegistry entities = context.Entities;
        entities.SetComponent(unit, entities.GetComponent<AirLifter>(unit) with { Last = reason, EndedAt = context.Tick });
        TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, unit);
        // A route waits for fuel, for stock and until enemies at the goal are gone. Everything else ends it.
        if (reason is LiftBreak.AirDefence or LiftBreak.NoPlace) TacticalCommandUtilities.RemoveIfPresent<AirRoute>(context, unit);
        AirLiftRules.LeaveBehind(context, unit);
        if (entities.GetComponent<AirMovementState>(unit).Status == FlightStatus.Down && Distance(entities.GetComponent<WorldTransform>(unit).Position, order.Home) <= ReachedMeters)
        {
            AirLiftRules.Forget(context, unit);
            return;
        }

        GoHome(context, unit, order);
    }

    // From here on the system for the pads leads it, as after any other flight.
    private static void GoHome(SimulationContext context, EntityId unit, in LiftOrder order)
    {
        EntityRegistry entities = context.Entities;
        AirLiftRules.Forget(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<LandingOrder>(context, unit);
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        Helicopter state = entities.GetComponent<Helicopter>(unit);
        HelipadSystem.ReleasePad(entities, unit, state.Pad);
        // On the ground it needs an order to take off.
        VehicleDockingService.Put(entities, unit, new MovementOrder(order.Issuer, order.Home, context.Tick, context.Tick));
        entities.SetComponent(unit, state with
        {
            Step = order.FromPad ? HelicopterStep.Queued : HelicopterStep.Parking,
            Pad = EntityId.Invalid,
            Place = order.Home,
            WantsService = order.FromPad,
            Called = false,
            Since = context.Tick
        });
    }

    private static void CallNearby(SimulationContext context, EntityId unit, in LiftOrder order, Vector3 position)
    {
        EntityRegistry entities = context.Entities;
        var squads = new List<EntityId>();
        foreach (EntityId squad in entities.Query<UnitIdentity, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<ControllableEntity>(squad).Owner == order.Issuer && GarrisonRules.IsInfantry(entities, squad) && !entities.HasComponent<BoardOrder>(squad) &&
                Distance(entities.GetComponent<WorldTransform>(squad).Position, position) <= AirLiftRules.PickUpMeters) squads.Add(squad);
        squads.Sort((left, right) =>
        {
            int nearer = Distance(entities.GetComponent<WorldTransform>(left).Position, position).CompareTo(Distance(entities.GetComponent<WorldTransform>(right).Position, position));
            return nearer != 0 ? nearer : left.Index.CompareTo(right.Index);
        });
        int free = TransportRules.FreePlaces(entities, unit);
        EntityId[] chosen = [.. squads.Take(free)];
        foreach (EntityId squad in chosen)
            MoveEntitiesCommand.ForgetOrders(context, squad);

        TransportRules.Board(context, order.Issuer, chosen, unit, context.Tick);
    }

    /// <summary>The middle of the squads that are on their way to it.</summary>
    private static Vector3? Gathering(EntityRegistry entities, EntityId unit)
    {
        Vector3 sum = Vector3.Zero;
        int count = 0;
        foreach (EntityId squad in entities.Query<BoardOrder, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<BoardOrder>(squad).Vehicle != unit) continue;
            sum += entities.GetComponent<WorldTransform>(squad).Position;
            count++;
        }

        return count == 0 ? null : sum / count;
    }

    private bool IsFree(EntityRegistry entities, EntityId unit, LiftTask task, Vector3 place, float room)
    {
        // Squads that wait for it are no obstacle, and it looks again when it is close.
        if (entities.HasComponent<AwaitsPassengers>(unit)) return true;
        CollectTaken(entities, unit);
        return task == LiftTask.Deliver && TryCrate(entities, entities.GetComponent<ControllableEntity>(unit).Owner, place, room, out Vector3 crate) && Distance(crate, place) <= 0.5f ||
            _places.IsFree(entities, task, place, room, _taken, unit);
    }

    /// <summary>The place above an own crate that has room for one more load.</summary>
    private bool TryCrate(EntityRegistry entities, PlayerId owner, Vector3 goal, float room, out Vector3 place)
    {
        place = default;
        if (!AirSupplyRules.TryFindCrate(entities, _inventories, owner, goal, SupplyCrate.MergeMeters, out EntityId crate)) return false;
        place = entities.GetComponent<WorldTransform>(crate).Position - Vector3.UnitY * SupplyCrate.HalfExtents.Y;
        foreach (Vector3 other in _taken) if (Distance(other, place) < room * 2.0f) return false;
        return true;
    }

    private void CollectTaken(EntityRegistry entities, EntityId except) => CollectTaken(entities, [except], _taken);

    /// <summary>Places that other helicopters use or fly to.</summary>
    private static void CollectTaken(EntityRegistry entities, ReadOnlySpan<EntityId> except, List<Vector3> taken)
    {
        taken.Clear();
        foreach (EntityId other in entities.Query<Helicopter>(QueryIterationOrder.StableByEntityIndex))
        {
            if (except.Contains(other)) continue;
            if (entities.TryGetComponent(other, out LiftOrder lift)) { if (lift.Place is { } place) taken.Add(place); }
            else if (entities.GetComponent<Helicopter>(other) is { Step: HelicopterStep.Parking or HelicopterStep.Parked } parked) taken.Add(parked.Place);
        }
    }

    /// <summary>Where the helicopters among the units would go. It changes nothing in the match.</summary>
    public LiftChoice[] Preview(EntityRegistry entities, IReadOnlyList<EntityId> units, LiftTask task, Vector3 goal)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(units);
        EntityId[] flyers = [.. units.Where(unit => entities.IsAlive(unit) && entities.HasComponent<AirLifter>(unit)).Distinct().OrderBy(unit => unit.Index)];
        if (flyers.Length == 0) return [];
        // The new order frees the places of the earlier ones.
        var taken = new List<Vector3>();
        CollectTaken(entities, flyers, taken);
        var choices = new LiftChoice[flyers.Length];
        for (int index = 0; index < flyers.Length; index++)
        {
            EntityId unit = flyers[index];
            float room = HelipadSystem.Room(entities, unit);
            if (!_places.TryFind(entities, task, goal, room, taken, unit, out Vector3 place)) { choices[index] = new(unit, null, null, room, false); continue; }
            taken.Add(place);
            choices[index] = new(unit, place, _places.HoverHeight(task, place), room, IsUnderHeavyFire(entities, unit, place));
        }

        return choices;
    }

    private bool IsUnderHeavyFire(EntityRegistry entities, EntityId unit, Vector3 place)
    {
        if (!entities.TryGetComponent(unit, out HealthState health)) return false;
        double fire = 0.0;
        foreach ((Vector3 enemy, double damage, float range, _) in KnownThreats(entities, unit))
            if (Distance(enemy, place) <= range) fire += damage;
        return fire * AirLiftRules.ExposedSeconds >= health.Maximum * AirLiftRules.HeavyFire;
    }

    /// <summary>Enemies that its side knows and that can hit helicopters.</summary>
    internal (Vector3 Position, double DamagePerSecond, float Range, bool AirDefence)[] KnownThreats(EntityRegistry entities, EntityId unit)
    {
        return entities.TryGetComponent(unit, out Combatant combatant) ? KnownThreats(combatant.Faction) : [];
    }

    internal (Vector3 Position, double DamagePerSecond, float Range, bool AirDefence)[] KnownThreats(FactionId faction)
    {
        if (_intelligence is null) return [];
        if (_threats.TryGetValue(faction, out (Vector3 Position, double DamagePerSecond, float Range, bool AirDefence)[]? threats)) return threats;
        ulong now = _intelligence.CurrentTick.Value;
        _threats.Add(faction, threats = [.. _intelligence.CaptureContacts(faction)
            .Where(contact => !contact.IsAir && contact.IsIdentified && contact.LastSeenTick.Value + KnownTicks >= now && _fire.ContainsKey(contact.IdentityKey))
            .Select(contact => (contact.LastKnownPosition, _fire[contact.IdentityKey].DamagePerSecond, _fire[contact.IdentityKey].Range, _fire[contact.IdentityKey].AirDefence))]);
        return threats;
    }

    private bool HasFuelToStart(EntityRegistry entities, EntityId unit) =>
        !entities.TryGetComponent(unit, out UnitFuelState fuel) || fuel.Capacity <= 0.0 || !_inventories.Contains(fuel.InventoryId) ||
        _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / fuel.Capacity >= HelicopterRules.TakeOffFuel;

    private bool HasFuelFor(EntityRegistry entities, EntityId unit, Vector3 position, Vector3 home)
    {
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        if (movement.FuelPerSecond <= 0.0 || !entities.TryGetComponent(unit, out UnitFuelState fuel) || !_inventories.Contains(fuel.InventoryId)) return true;
        return _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / movement.FuelPerSecond >
            Distance(position, home) / movement.MaximumSpeed * 1.2 + HelicopterRules.HopSeconds;
    }

    private float Above(Vector3 position) => _terrain.TrySampleHeight(position.X, position.Z, out float ground) ? position.Y - ground : float.PositiveInfinity;

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}

/// <summary>Burning lures of an aircraft against missiles that fly at it.</summary>
public readonly record struct FlareLauncher(int Charges, int MaximumCharges, SimulationTick LastUseTick)
{
    /// <summary>It releases them when the missile is this close.</summary>
    public const float DistanceMeters = 160.0f;

    /// <summary>For this long they lead every missile astray, also a second one.</summary>
    public const int BurnTicks = 3 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>Whether flares lead a missile away from the unit. Uses a charge when none burn yet.</summary>
    internal static bool Deceives(EntityRegistry entities, EntityId unit, Vector3 missile, SimulationTick tick)
    {
        if (!entities.TryGetComponent(unit, out FlareLauncher flares) || !entities.TryGetComponent(unit, out WorldTransform place) ||
            !entities.TryGetComponent(unit, out AirMovementState flight) || !flight.IsAirborne ||
            Vector3.DistanceSquared(place.Position, missile) > DistanceMeters * DistanceMeters) return false;
        if (flares.LastUseTick != default && tick.Value < flares.LastUseTick.Value + BurnTicks) return true;
        if (flares.Charges <= 0) return false;
        entities.SetComponent(unit, flares with { Charges = flares.Charges - 1, LastUseTick = tick });
        return true;
    }
}

/// <summary>Allows transport helicopters to break off under heavy known fire, or sends them through it. Their orders continue.</summary>
public sealed class SetLiftRiskCommand : ISimulationCommand
{
    private readonly EntityId[] _units;

    public SetLiftRiskCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, bool pressesOn, SimulationTick submittedAtTick)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        (Issuer, PressesOn, SubmittedAtTick, _units) = (issuer, pressesOn, submittedAtTick, units.ToArray());
    }

    public PlayerId Issuer { get; }

    public ReadOnlySpan<EntityId> Units => _units;

    public bool PressesOn { get; }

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
                !control.IsControllable || !context.Entities.TryGetComponent(unit, out AirLifter lifter))
            {
                RejectedTargetCount++;
                continue;
            }

            context.Entities.SetComponent(unit, lifter with { PressesOn = PressesOn });
            AcceptedTargetCount++;
        }
    }
}
