using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What hangs below a transport helicopter.</summary>
public enum CargoLoad : byte
{
    Ammunition = 0,
    Fuel = 1,

    /// <summary>Equipment for new soldiers.</summary>
    Replacements = 2,

    /// <summary>Steel for buildings and field defences.</summary>
    Materials = 3
}

/// <summary>A load on the rope of a transport helicopter.</summary>
/// <param name="FreeSpeed">The top speed of the helicopter without a load.</param>
public readonly record struct SlungLoad(CargoLoad Load, InventoryId InventoryId, float FreeSpeed);

/// <summary>A lasting order. The helicopter flies again and again until it gets another order or the way becomes too dangerous.</summary>
/// <param name="Waits">Why the next flight has not begun yet: no own stock has enough, or enemies fire at the goal.</param>
public readonly record struct AirRoute(CargoLoad Load, PlayerId Issuer, Vector3 Goal, LiftBreak Waits);

/// <summary>A small open supply point. Own units nearby take from it, and whoever stands alone next to it owns it.</summary>
/// <param name="Captor">The enemy who is taking it, or nobody.</param>
/// <param name="Since">When the captor came.</param>
public readonly record struct SupplyCrate(InventoryId InventoryId, PlayerId Owner, PlayerId Captor, SimulationTick Since)
{
    /// <summary>What enemies see in it. It is no building and no unit.</summary>
    public const uint IdentityKey = 0xB1000002;
    public const float SupplyMeters = 45.0f;
    public const float CaptureMeters = 15.0f;
    public const int CaptureTicks = 5 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>A crate that is this close takes further loads.</summary>
    public const float MergeMeters = 40.0f;
    public const int MaximumLoads = 4;
    public const double Health = 120.0;
    public static readonly Vector3 HalfExtents = new(1.6f, 1.1f, 1.6f);
}

/// <summary>What the player chose for the flights with loads.</summary>
public enum AirCargoSetting : byte
{
    /// <summary>1 for a single flight, 0 for a lasting route.</summary>
    Once = 0,

    /// <summary>1 when it loads before the others and gets a pad before them.</summary>
    Priority = 1,

    /// <summary>What the stock keeps back, from the values of <see cref="AirSupplyRules.StockLimits"/>.</summary>
    KeepsBack = 2
}

public static class AirSupplyRules
{
    /// <summary>40% of what a supply truck carries.</summary>
    public const double LoadQuantity = 96.0;

    /// <summary>It does not fly for less.</summary>
    public const double LeastQuantity = 24.0;
    public const float LoadedSpeed = 20.0f;
    public const int LoadingTicks = 6 * FixedTickClock.DefaultTicksPerSecond;
    public const int SetDownTicks = 3 * FixedTickClock.DefaultTicksPerSecond;

    /// <summary>Its height above the ground while the load is hooked up or set down.</summary>
    public const float HoverMeters = 14.0f;

    /// <summary>Field defences and buildings this close to a crate are paid from it.</summary>
    public const float MaterialMeters = 60.0f;

    /// <summary>Known air defence on the way is too strong when it would cost this share of the full health.</summary>
    public const double RouteFire = 0.5;

    /// <summary>What a stock can keep back.</summary>
    public static readonly double[] StockLimits = [0, 100, 200, 400];

    private static readonly (ResourceId, double)[][] Contents =
    [
        [(ResourceIds.Ammunition, 1.0)],
        [(ResourceIds.Fuel, 1.0)],
        [(ResourceIds.Steel, 0.65), (ResourceIds.Electronics, 0.35)],
        [(ResourceIds.Steel, 1.0)]
    ];

    /// <summary>The resources of a load and their shares.</summary>
    public static IReadOnlyList<(ResourceId Resource, double Share)> ContentsOf(CargoLoad load) => Contents[(int)load];

    public static bool IsLoaded(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.HasComponent<SlungLoad>(unit);
    }

    /// <summary>Only an empty cabin leaves enough power for a load.</summary>
    public static bool CanCarry(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!AirLiftRules.Applies(entities, unit)) return false;
        foreach (EntityId squad in entities.Query<Passenger>())
            if (entities.GetComponent<Passenger>(squad).Vehicle == unit) return false;
        return true;
    }

    internal static void Begin(SimulationContext context, EntityId unit, CargoLoad load, PlayerId issuer, Vector3 goal, bool lasts)
    {
        EntityRegistry entities = context.Entities;
        AirLiftRules.LeaveBehind(context, unit);
        AirLiftRules.Begin(context, unit, LiftTask.Deliver, issuer, goal);
        entities.SetComponent(unit, entities.GetComponent<LiftOrder>(unit) with { Load = load });
        if (lasts) entities.AddComponent(unit, new AirRoute(load, issuer, goal, LiftBreak.None));
    }

    /// <summary>An own building with a stock for everything.</summary>
    internal static bool IsSource(EntityRegistry entities, EntityId building, PlayerId owner) =>
        entities.TryGetComponent(building, out CompletedBuilding completed) && completed.Owner == owner &&
        !(entities.TryGetComponent(building, out HealthState health) && health.IsDepleted) &&
        (entities.HasComponent<CommandFacility>(building) || entities.HasComponent<StorageDepot>(building) || entities.HasComponent<SupplyDepot>(building) ||
            entities.HasComponent<LogisticsHub>(building) || entities.HasComponent<Helipad>(building));

    /// <summary>How much of a load the stock gives away.</summary>
    internal static double Offer(InventoryStore inventories, InventoryId stock, CargoLoad load, double keepsBack)
    {
        if (!inventories.Contains(stock)) return 0.0;
        double offer = LoadQuantity;
        foreach ((ResourceId resource, double share) in ContentsOf(load))
            offer = Math.Min(offer, (inventories.GetAvailableQuantity(stock, resource) - keepsBack) / share);
        return Math.Max(0.0, offer);
    }

    /// <summary>The nearest own crate that can pay for something at the place.</summary>
    internal static bool TryFindMaterial(EntityRegistry entities, InventoryStore inventories, PlayerId owner, Vector3 place, ReadOnlySpan<(ResourceId Resource, double Quantity)> costs, out InventoryId stock)
    {
        stock = InventoryId.None;
        float nearest = MaterialMeters;
        foreach (EntityId crate in entities.Query<SupplyCrate, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            SupplyCrate state = entities.GetComponent<SupplyCrate>(crate);
            float distance = Distance(entities.GetComponent<WorldTransform>(crate).Position, place);
            if (state.Owner != owner || distance > nearest || stock.IsSpecified && distance == nearest) continue;
            bool pays = true;
            foreach ((ResourceId resource, double quantity) in costs) pays &= inventories.GetAvailableQuantity(state.InventoryId, resource) >= quantity;
            if (pays) (nearest, stock) = (distance, state.InventoryId);
        }

        return stock.IsSpecified;
    }

    /// <summary>An own crate near the place that has room for one more load.</summary>
    internal static bool TryFindCrate(EntityRegistry entities, InventoryStore inventories, PlayerId owner, Vector3 place, float reach, out EntityId crate)
    {
        crate = EntityId.Invalid;
        float nearest = reach;
        foreach (EntityId candidate in entities.Query<SupplyCrate, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            SupplyCrate state = entities.GetComponent<SupplyCrate>(candidate);
            float distance = Distance(entities.GetComponent<WorldTransform>(candidate).Position, place);
            if (state.Owner != owner || entities.HasComponent<SalvagePile>(candidate) || distance > nearest || crate.IsValid && distance == nearest || inventories.GetRemainingCapacity(state.InventoryId) < LoadQuantity) continue;
            (nearest, crate) = (distance, candidate);
        }

        return crate.IsValid;
    }

    /// <summary>Puts everything from a stock into the crate, or into a new one next to the place.</summary>
    internal static void Unpack(EntityRegistry entities, InventoryStore inventories, InventoryId from, PlayerId owner, Vector3 ground)
    {
        if (!TryFindCrate(entities, inventories, owner, ground, SupplyCrate.MergeMeters, out EntityId crate)) crate = Create(entities, inventories, owner, ground);
        MoveAll(inventories, from, entities.GetComponent<SupplyCrate>(crate).InventoryId);
    }

    /// <summary>Moves as much as the other stock takes. False when something remains.</summary>
    internal static bool MoveAll(InventoryStore inventories, InventoryId from, InventoryId to)
    {
        bool all = true;
        foreach (InventoryResourceQuantity item in inventories.GetResourceQuantities(from))
        {
            double quantity = inventories.GetAddableQuantity(to, item.ResourceId, item.AvailableQuantity);
            if (quantity > 0.0) inventories.Transfer(from, to, item.ResourceId, quantity);
            all &= quantity >= item.AvailableQuantity - 1e-9;
        }

        return all;
    }

    /// <param name="least">A crate for a larger quantity than usual has room for it.</param>
    internal static EntityId Create(EntityRegistry entities, InventoryStore inventories, PlayerId owner, Vector3 ground, double least = 0)
    {
        InventoryId stock = inventories.CreateInventory(new InventorySpecification(Math.Max(least, LoadQuantity * SupplyCrate.MaximumLoads),
            [ResourceIds.Ammunition, ResourceIds.Fuel, ResourceIds.Steel, ResourceIds.Electronics]));
        EntityId crate = entities.CreateEntity();
        entities.AddComponent(crate, new WorldTransform(ground + Vector3.UnitY * SupplyCrate.HalfExtents.Y, Quaternion.Identity, SupplyCrate.HalfExtents * 2.0f));
        entities.AddComponent(crate, new VisualIdentity((uint)WorldVisualId.PropCrate));
        entities.AddComponent(crate, new SupplyCrate(stock, owner, PlayerId.None, default));
        entities.AddComponent(crate, new InventoryStorage(stock));
        entities.AddComponent(crate, HealthState.Full(SupplyCrate.Health));
        entities.AddComponent(crate, new Targetable(TargetClass.LightVehicle));
        entities.AddComponent(crate, new TargetPriority(-50));
        entities.AddComponent(crate, new CombatHitbox(SupplyCrate.HalfExtents));
        Own(entities, crate, stock, owner);
        return crate;
    }

    /// <summary>Everything about a crate that depends on its owner.</summary>
    internal static void Own(EntityRegistry entities, EntityId crate, InventoryId stock, PlayerId owner)
    {
        var faction = new FactionId(checked((uint)owner.Value));
        VehicleDockingService.Put(entities, crate, new SupplyCrate(stock, owner, PlayerId.None, default));
        VehicleDockingService.Put(entities, crate, new SupplyProvider(stock, owner, SupplyCrate.SupplyMeters));
        VehicleDockingService.Put(entities, crate, new ReinforcementProvider(stock, owner, FieldMedicineRules.BuildingRangeMeters));
        VehicleDockingService.Put(entities, crate, new Combatant(faction));
        VehicleDockingService.Put(entities, crate, new IntelligenceSignature(faction, SupplyCrate.IdentityKey));
        VehicleDockingService.Put(entities, crate, new SpatialPresence(SupplyCrate.HalfExtents,
            new SpatialEntryMetadata(owner.Value, (ulong)ControllableEntityCategory.Logistics, SpatialMobility.Mobile)));
    }

    internal static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}

/// <summary>Lets enemies take crates and removes empty ones.</summary>
public sealed class SupplyCrateSystem(InventoryStore inventories, CombatRuntime runtime) : ISimulationSystem
{
    private const int IntervalTicks = 10;
    internal const double Empty = 1e-6;
    private readonly List<EntityId> _crates = [];

    public SimulationPhase Phase => SimulationPhase.Supply;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<SupplyCrate>() == 0) return;
        _crates.Clear();
        foreach (EntityId crate in entities.Query<SupplyCrate, WorldTransform>(QueryIterationOrder.StableByEntityIndex)) _crates.Add(crate);
        foreach (EntityId crate in _crates)
        {
            SupplyCrate state = entities.GetComponent<SupplyCrate>(crate);
            if (inventories.GetTotalQuantity(state.InventoryId) <= Empty)
            {
                // The steel of wrecks belongs to WreckRecoverySystem.
                if (!entities.HasComponent<SalvagePile>(crate)) runtime.QueueRemoval(crate);
                continue;
            }
            if ((context.Tick.Value + crate.Index) % IntervalTicks != 0) continue;
            PlayerId captor = CaptorOf(entities, state, entities.GetComponent<WorldTransform>(crate).Position);
            if (captor != state.Captor) entities.SetComponent(crate, state with { Captor = captor, Since = context.Tick });
            else if (captor.IsSpecified && context.Tick.Value >= state.Since.Value + SupplyCrate.CaptureTicks) AirSupplyRules.Own(entities, crate, state.InventoryId, captor);
        }
    }

    /// <summary>The only enemy at the crate, when nobody of its owner is there.</summary>
    private static PlayerId CaptorOf(EntityRegistry entities, in SupplyCrate crate, Vector3 place)
    {
        PlayerId captor = PlayerId.None;
        foreach (EntityId unit in entities.Query<UnitIdentity, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
        {
            PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
            if (!owner.IsSpecified || captor == owner || entities.HasComponent<AirMovement>(unit) || entities.HasComponent<Passenger>(unit) ||
                !entities.TryGetComponent(unit, out WorldTransform transform) || AirSupplyRules.Distance(transform.Position, place) > SupplyCrate.CaptureMeters ||
                entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) continue;
            if (owner == crate.Owner || captor.IsSpecified) return PlayerId.None;
            captor = owner;
        }

        return captor;
    }
}

public sealed partial class AirLiftSystem
{
    /// <summary>Starts the next flight of every route whose helicopter is ready.</summary>
    private void ContinueRoutes(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<AirRoute>() == 0) return;
        _units.Clear();
        foreach (EntityId unit in entities.Query<AirRoute, Helicopter>(QueryIterationOrder.StableByEntityIndex))
            if (!entities.HasComponent<LiftOrder>(unit) && entities.GetComponent<AirMovementState>(unit).Status == FlightStatus.Down &&
                (context.Tick.Value + unit.Index) % LookIntervalTicks == 0 && !(entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted)) _units.Add(unit);
        _units.Sort((left, right) =>
        {
            int first = entities.GetComponent<AirLifter>(right).HasPriority.CompareTo(entities.GetComponent<AirLifter>(left).HasPriority);
            return first != 0 ? first : left.Index.CompareTo(right.Index);
        });
        foreach (EntityId unit in _units)
        {
            Helicopter state = entities.GetComponent<Helicopter>(unit);
            if (state.Step is not (HelicopterStep.Ready or HelicopterStep.Parked) || state.WantsService) continue;
            AirRoute route = entities.GetComponent<AirRoute>(unit);
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            if (!TryNextFlight(context, unit, route, position, position, out bool lacksFuel))
            {
                if (!lacksFuel) continue;
                // A full tank is too small, or nobody can fill it.
                if (state.Pad.IsValid || !entities.HasComponent<AirHome>(unit)) EndRoute(context, unit, LiftBreak.Fuel);
                else HelicopterRules.RequestService(context, unit);
                continue;
            }

            AirSupplyRules.Begin(context, unit, route.Load, route.Issuer, route.Goal, lasts: true);
        }
    }

    /// <summary>Whether a further flight of the route can begin now. A route with air defence in its way ends here.</summary>
    private bool TryNextFlight(SimulationContext context, EntityId unit, AirRoute route, Vector3 position, Vector3 home, out bool lacksFuel)
    {
        EntityRegistry entities = context.Entities;
        lacksFuel = false;
        Vector3 from = position;
        if (!entities.HasComponent<SlungLoad>(unit))
        {
            if (!TryFindSource(entities, unit, route.Issuer, route.Load, position, route.Goal, out EntityId source))
                return Wait(LiftBreak.NoStock);

            from = entities.GetComponent<WorldTransform>(source).Position;
        }

        if (IsWayTooDangerous(entities, unit, position, from, route.Goal)) { EndRoute(context, unit, LiftBreak.AirDefence); return false; }
        // Riflemen come and go, so it only waits for them.
        if (!entities.GetComponent<AirLifter>(unit).PressesOn && IsUnderHeavyFire(entities, unit, route.Goal)) return Wait(LiftBreak.EnemyFire);
        Wait(LiftBreak.None);
        lacksFuel = !HasFuelForFlight(entities, unit, position, from, route.Goal, home);
        return !lacksFuel;

        bool Wait(LiftBreak reason)
        {
            if (route.Waits != reason) entities.SetComponent(unit, route with { Waits = reason });
            return false;
        }
    }

    private static void EndRoute(SimulationContext context, EntityId unit, LiftBreak reason)
    {
        EntityRegistry entities = context.Entities;
        TacticalCommandUtilities.RemoveIfPresent<AirRoute>(context, unit);
        entities.SetComponent(unit, entities.GetComponent<AirLifter>(unit) with { Last = reason, EndedAt = context.Tick });
    }

    /// <summary>The own stock with the shortest way for the load.</summary>
    private bool TryFindSource(EntityRegistry entities, EntityId unit, PlayerId owner, CargoLoad load, Vector3 position, Vector3 goal, out EntityId source)
    {
        source = EntityId.Invalid;
        AirLifter lifter = entities.GetComponent<AirLifter>(unit);
        float shortest = float.PositiveInfinity;
        foreach (EntityId building in entities.Query<CompletedBuilding, InventoryStorage>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!AirSupplyRules.IsSource(entities, building, owner) || !entities.TryGetComponent(building, out WorldTransform transform)) continue;
            float way = Distance(position, transform.Position) + Distance(transform.Position, goal);
            if (way < shortest && OfferOf(entities, building, load, lifter) >= AirSupplyRules.LeastQuantity) (shortest, source) = (way, building);
        }

        return source.IsValid;
    }

    // Helicopters with priority load first. What they are about to take is not for the others.
    private double OfferOf(EntityRegistry entities, EntityId building, CargoLoad load, in AirLifter lifter)
    {
        double keepsBack = lifter.KeepsBack;
        if (!lifter.HasPriority)
            foreach (EntityId other in entities.Query<LiftOrder, AirLifter>(QueryIterationOrder.StableByEntityIndex))
                if (entities.GetComponent<AirLifter>(other).HasPriority && entities.GetComponent<LiftOrder>(other) is { Task: LiftTask.Deliver, Stage: LiftStage.Gathering or LiftStage.Boarding } order &&
                    order.Source == building && order.Load == load) keepsBack += AirSupplyRules.LoadQuantity;
        return AirSupplyRules.Offer(_inventories, entities.GetComponent<InventoryStorage>(building).InventoryId, load, keepsBack);
    }

    /// <summary>Hooks a load up after the time for it. False when the stock has not enough any more.</summary>
    private bool TryHookUp(EntityRegistry entities, EntityId unit, LiftOrder order)
    {
        if (!AirSupplyRules.IsSource(entities, order.Source, order.Issuer)) return false;
        InventoryId stock = entities.GetComponent<InventoryStorage>(order.Source).InventoryId;
        // Another load goes back first.
        if (entities.TryGetComponent(unit, out SlungLoad old))
        {
            if (!AirSupplyRules.MoveAll(_inventories, old.InventoryId, stock)) AirSupplyRules.Unpack(entities, _inventories, old.InventoryId, order.Issuer, order.Place!.Value);
            Unhook(entities, unit, old);
        }

        double quantity = OfferOf(entities, order.Source, order.Load, entities.GetComponent<AirLifter>(unit));
        if (quantity < AirSupplyRules.LeastQuantity) return false;
        InventoryId load = _inventories.CreateInventory(new InventorySpecification(AirSupplyRules.LoadQuantity, AirSupplyRules.ContentsOf(order.Load).Select(static item => item.Resource)));
        foreach ((ResourceId resource, double share) in AirSupplyRules.ContentsOf(order.Load)) _inventories.Transfer(stock, load, resource, quantity * share);
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        entities.AddComponent(unit, new SlungLoad(order.Load, load, movement.MaximumSpeed));
        entities.SetComponent(unit, movement with { MaximumSpeed = MathF.Min(movement.MaximumSpeed, AirSupplyRules.LoadedSpeed) });
        return true;
    }

    private void Unhook(EntityRegistry entities, EntityId unit, in SlungLoad load)
    {
        _inventories.DestroyInventory(load.InventoryId);
        entities.SetComponent(unit, entities.GetComponent<AirMovement>(unit) with { MaximumSpeed = load.FreeSpeed });
        entities.RemoveComponent<SlungLoad>(unit);
    }

    /// <summary>A helicopter that comes down for another reason puts its load on the ground first, or into the stock of its pad.</summary>
    private void SetDownBeforeLanding(EntityRegistry entities)
    {
        if (entities.GetComponentCount<SlungLoad>() == 0) return;
        _units.Clear();
        foreach (EntityId unit in entities.Query<SlungLoad, AirMovementState>(QueryIterationOrder.StableByEntityIndex))
        {
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            FlightStatus status = entities.GetComponent<AirMovementState>(unit).Status;
            if (status == FlightStatus.Down || Above(position) <= AirSupplyRules.HoverMeters - 1.0f &&
                (status == FlightStatus.Sinking || entities.TryGetComponent(unit, out LandingOrder landing) && landing.HoverHeight is null)) _units.Add(unit);
        }

        foreach (EntityId unit in _units)
        {
            if (entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) continue;
            SlungLoad load = entities.GetComponent<SlungLoad>(unit);
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            PlayerId owner = entities.GetComponent<ControllableEntity>(unit).Owner;
            EntityId pad = entities.GetComponent<Helicopter>(unit).Pad;
            bool stored = pad.IsValid && entities.TryGetComponent(pad, out Helipad own) && own.Owner == owner && _inventories.Contains(own.InventoryId) &&
                AirSupplyRules.MoveAll(_inventories, load.InventoryId, own.InventoryId);
            if (!stored)
            {
                CollectTaken(entities, unit);
                float room = HelipadSystem.Room(entities, unit);
                // Its own place is taken by itself, so the search ends next to it.
                _taken.Add(position);
                if (!_places.TryFind(entities, LiftTask.Deliver, position, room, _taken, EntityId.Invalid, out Vector3 ground))
                {
                    ground = position;
                    if (_terrain.TrySampleHeight(ground.X, ground.Z, out float height)) ground.Y = height;
                }

                AirSupplyRules.Unpack(entities, _inventories, load.InventoryId, owner, ground);
            }

            Unhook(entities, unit, load);
        }
    }

    /// <summary>What known air defence could do to it on the whole way.</summary>
    private bool IsWayTooDangerous(EntityRegistry entities, EntityId unit, Vector3 position, Vector3 source, Vector3 goal)
    {
        if (entities.GetComponent<AirLifter>(unit).PressesOn || !entities.TryGetComponent(unit, out HealthState health)) return false;
        float empty = entities.TryGetComponent(unit, out SlungLoad load) ? load.FreeSpeed : entities.GetComponent<AirMovement>(unit).MaximumSpeed;
        double damage = 0.0;
        foreach ((Vector3 enemy, double perSecond, float range, bool airDefence) in KnownThreats(entities, unit))
            if (airDefence) damage += perSecond * (Inside(position, source, enemy, range) / empty + Inside(source, goal, enemy, range) / AirSupplyRules.LoadedSpeed);
        return damage >= health.Maximum * AirSupplyRules.RouteFire;
    }

    /// <summary>Length of the part of a way that lies within the range.</summary>
    internal static float Inside(Vector3 from, Vector3 to, Vector3 enemy, float range)
    {
        var start = new Vector2(from.X - enemy.X, from.Z - enemy.Z);
        var way = new Vector2(to.X - from.X, to.Z - from.Z);
        float length = way.Length();
        if (length <= 0.01f) return 0.0f;
        way /= length;
        float middle = -Vector2.Dot(start, way), square = range * range - (start.LengthSquared() - middle * middle);
        if (square <= 0.0f) return 0.0f;
        float half = MathF.Sqrt(square);
        return MathF.Max(0.0f, MathF.Min(length, middle + half) - MathF.Max(0.0f, middle - half));
    }

    private bool HasFuelForFlight(EntityRegistry entities, EntityId unit, Vector3 position, Vector3 source, Vector3 goal, Vector3 home)
    {
        AirMovement movement = entities.GetComponent<AirMovement>(unit);
        if (movement.FuelPerSecond <= 0.0 || !entities.TryGetComponent(unit, out UnitFuelState fuel) || !_inventories.Contains(fuel.InventoryId)) return true;
        float empty = entities.TryGetComponent(unit, out SlungLoad load) ? load.FreeSpeed : movement.MaximumSpeed;
        double seconds = ((Distance(position, source) + Distance(goal, home)) / empty + Distance(source, goal) / AirSupplyRules.LoadedSpeed) * 1.2 + HelicopterRules.HopSeconds * 1.5;
        return _inventories.GetQuantity(fuel.InventoryId, ResourceIds.Fuel) / movement.FuelPerSecond > seconds;
    }
}

/// <summary>Changes how transport helicopters fly with loads. Their orders continue.</summary>
public sealed class SetAirCargoCommand : ISimulationCommand
{
    private readonly EntityId[] _units;

    public SetAirCargoCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, AirCargoSetting setting, int value, SimulationTick submittedAtTick)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        if (!IsValid(setting, value)) throw new ArgumentOutOfRangeException(nameof(value));
        (Issuer, Setting, Value, SubmittedAtTick, _units) = (issuer, setting, value, submittedAtTick, units.ToArray());
    }

    public static bool IsValid(AirCargoSetting setting, int value) =>
        setting is AirCargoSetting.Once or AirCargoSetting.Priority ? value is 0 or 1 : setting == AirCargoSetting.KeepsBack && Array.IndexOf(AirSupplyRules.StockLimits, value) >= 0;

    public PlayerId Issuer { get; }

    public ReadOnlySpan<EntityId> Units => _units;

    public AirCargoSetting Setting { get; }

    public int Value { get; }

    public SimulationTick SubmittedAtTick { get; }

    public SimulationTick ExecutedAtTick { get; private set; } = SimulationTick.Zero;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ExecutedAtTick = context.Tick;
        AcceptedTargetCount = RejectedTargetCount = 0;
        EntityRegistry entities = context.Entities;
        foreach (EntityId unit in _units)
        {
            if (!entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != Issuer ||
                !control.IsControllable || !entities.TryGetComponent(unit, out AirLifter lifter))
            {
                RejectedTargetCount++;
                continue;
            }

            AcceptedTargetCount++;
            entities.SetComponent(unit, Setting switch
            {
                AirCargoSetting.Once => lifter with { FliesOnce = Value == 1 },
                AirCargoSetting.Priority => lifter with { HasPriority = Value == 1 },
                _ => lifter with { KeepsBack = Value }
            });
            if (Setting != AirCargoSetting.Once) continue;
            // The present flight becomes the last one, or the first one of a route.
            if (Value == 1) TacticalCommandUtilities.RemoveIfPresent<AirRoute>(context, unit);
            else if (entities.TryGetComponent(unit, out LiftOrder order) && order.Task == LiftTask.Deliver && !entities.HasComponent<AirRoute>(unit))
                entities.AddComponent(unit, new AirRoute(order.Load, order.Issuer, order.Goal, LiftBreak.None));
        }
    }
}
