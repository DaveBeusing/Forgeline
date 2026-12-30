using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>A unit that another unit starts in the field. It flies only near that unit and only for a while.</summary>
/// <param name="RangeMeters">How far the link to the team reaches.</param>
/// <param name="FlightTicks">How long one flight lasts, with the way back and the landing.</param>
/// <param name="MarksTargets">Whether it points at targets for the guns.</param>
public sealed record DroneLinkSetup(float RangeMeters, int FlightTicks, bool MarksTargets)
{
    public bool IsValid => float.IsFinite(RangeMeters) && RangeMeters > 0 && FlightTicks > 0;
}

/// <summary>What the player wants from a drone. Absent for all other orders.</summary>
public enum DroneOrderKind : byte
{
    None = 0,

    /// <summary>Hovers over a place.</summary>
    Watch = 1,

    /// <summary>Flies around a place.</summary>
    Circle = 2,

    /// <summary>Stays above a unit as long as its own side sees it.</summary>
    Follow = 3,

    /// <summary>Comes back and lands at its team.</summary>
    Return = 4
}

public enum DronePhase : byte
{
    /// <summary>Does what it was told.</summary>
    Working = 0,

    /// <summary>Flies back to its team, by order or because the time runs out.</summary>
    Returning = 1,

    /// <summary>Goes down next to its team.</summary>
    Landing = 2,

    /// <summary>Has no link or no time left. It goes down where it is and is lost.</summary>
    Lost = 3
}

/// <summary>The drone knows its team and what it has to do.</summary>
/// <param name="Order">None means that it follows plain movement orders or hovers.</param>
/// <param name="Place">The place that it watches or flies around, or where it last saw its target.</param>
public readonly record struct DroneLink(
    EntityId Team,
    DroneLinkSetup Setup,
    SimulationTick EndsAt,
    DronePhase Phase,
    DroneOrderKind Order,
    Vector3 Place,
    EntityId Target)
{
    public float SecondsLeft(SimulationTick now) =>
        EndsAt > now ? (EndsAt.Value - now.Value) / (float)FixedTickClock.DefaultTicksPerSecond : 0.0f;
}

/// <summary>The team has one drone at a time.</summary>
/// <param name="Active">The drone in the air.</param>
/// <param name="Stock">1 when a drone is there. Below, the share of a replacement that has arrived.</param>
/// <param name="ReadyAt">When the battery is changed after a flight.</param>
/// <param name="Order">An order to start that waits for the next tick.</param>
public readonly record struct DroneLauncher(
    UnitId Drone,
    EntityId Active,
    double Stock,
    SimulationTick ReadyAt,
    DroneOrderKind Order,
    Vector3 Place,
    EntityId Target)
{
    public const int BatteryTicks = 15 * FixedTickClock.DefaultTicksPerSecond;
    public const int ReplacementTicks = 20 * FixedTickClock.DefaultTicksPerSecond;

    public bool CanStart(SimulationTick now) => !Active.IsValid && Stock >= 1.0 && now >= ReadyAt;
}

public static class DroneRules
{
    /// <summary>Drones stay a little inside the range of their link.</summary>
    public const float LeashFraction = 0.96f;

    /// <summary>Radius of the circle around an area.</summary>
    public const float CircleRadiusMeters = 90.0f;

    /// <summary>Where the team is. A squad inside a vehicle is where the vehicle is.</summary>
    public static bool TryPlaceOf(EntityRegistry entities, EntityId team, out Vector3 place)
    {
        place = default;
        if (!entities.IsAlive(team) || entities.TryGetComponent(team, out HealthState health) && health.IsDepleted) return false;
        EntityId there = entities.TryGetComponent(team, out Passenger passenger) ? passenger.Vehicle : team;
        if (!entities.IsAlive(there) || !entities.TryGetComponent(there, out WorldTransform transform)) return false;
        place = transform.Position;
        return true;
    }

    /// <summary>The nearest place to a target that the link reaches.</summary>
    public static Vector3 Reachable(Vector3 team, Vector3 target, float rangeMeters)
    {
        var way = new Vector2(target.X - team.X, target.Z - team.Z);
        float reach = rangeMeters * LeashFraction;
        if (way.LengthSquared() <= reach * reach) return target;
        way = Vector2.Normalize(way) * reach;
        return new Vector3(team.X + way.X, target.Y, team.Z + way.Y);
    }

    /// <summary>Own units are always known. Enemies only while the own side sees them.</summary>
    internal static bool Knows(EntityRegistry entities, FactionIntelligenceStore intelligence, PlayerId owner, EntityId target) =>
        entities.IsAlive(target) && entities.HasComponent<WorldTransform>(target) &&
        (entities.TryGetComponent(target, out ControllableEntity control) && control.Owner == owner ||
            intelligence.IsEntityCurrentlyIdentified(UnitFactory.ToFactionId(owner), target));

    /// <summary>
    /// Gives the order to drones in the air and to teams. A team without a drone in the air starts one. The other orders
    /// of a team go on.
    /// </summary>
    internal static int Order(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, DroneOrderKind order, Vector3 place, EntityId target)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        int accepted = 0;
        foreach (EntityId unit in units)
        {
            if (!entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != owner) continue;
            EntityId drone = unit;
            if (entities.TryGetComponent(unit, out DroneLauncher launcher))
            {
                if (launcher.CanStart(context.Tick))
                {
                    if (order == DroneOrderKind.Return || entities.HasComponent<Jammed>(unit) || !entities.HasComponent<WorldTransform>(unit) || entities.HasComponent<Passenger>(unit)) continue;
                    entities.SetComponent(unit, launcher with { Order = order, Place = place, Target = target });
                    accepted++;
                    continue;
                }

                drone = launcher.Active;
            }

            if (!entities.IsAlive(drone) || !entities.TryGetComponent(drone, out DroneLink link) || link.Phase >= DronePhase.Landing) continue;
            // A team and its drone can be selected together.
            if (taken.Add(drone))
            {
                TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, drone);
                TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, drone);
                TacticalCommandUtilities.ClearMovementIntent(context, drone);
                entities.SetComponent(drone, link with
                {
                    Phase = order == DroneOrderKind.Return ? DronePhase.Returning : DronePhase.Working,
                    Order = order == DroneOrderKind.Return ? DroneOrderKind.None : order,
                    Place = place,
                    Target = target
                });
            }

            accepted++;
        }

        return accepted;
    }

    /// <summary>A plain order of the player replaces the task of the drone.</summary>
    internal static void Interrupt(SimulationContext context, EntityId unit)
    {
        if (context.Entities.TryGetComponent(unit, out DroneLink link) && link.Phase < DronePhase.Landing)
            context.Entities.SetComponent(unit, link with { Phase = DronePhase.Working, Order = DroneOrderKind.None, Target = EntityId.Invalid });
    }
}

/// <summary>Starts drones, keeps them inside their link, brings them back in time and replaces lost ones.</summary>
public sealed class DroneSystem : ISimulationSystem
{
    private const float ArrivalMeters = 4.0f;
    /// <summary>It starts to go down this close to its team, which may walk on.</summary>
    private const float LandingMeters = 10.0f;
    private const float RecoveryMeters = 30.0f;
    private const float ReserveSeconds = 5.0f;
    private const float DriftSeconds = 1.5f;
    private const float CircleStepRadians = 0.45f;
    private const float StartHeightMeters = 1.5f;

    private readonly UnitFactory _factory;
    private readonly UnitDefinitionCatalog _definitions;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly InventoryStore _inventories;
    private readonly CombatRuntime _runtime;
    private readonly List<EntityId> _units = [];

    public DroneSystem(UnitFactory factory, UnitDefinitionCatalog definitions, FactionIntelligenceStore intelligence, InventoryStore inventories, CombatRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(intelligence);
        ArgumentNullException.ThrowIfNull(inventories);
        ArgumentNullException.ThrowIfNull(runtime);
        (_factory, _definitions, _intelligence, _inventories, _runtime) = (factory, definitions, intelligence, inventories, runtime);
    }

    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<DroneLauncher>() + entities.GetComponentCount<DroneLink>() + entities.GetComponentCount<StrikeLauncher>() == 0) return;

        Collect<DroneLauncher>(entities);
        foreach (EntityId team in _units) Prepare(context, team, entities.GetComponent<DroneLauncher>(team));
        Collect<StrikeLauncher>(entities);
        foreach (EntityId team in _units)
        {
            StrikeLauncher launcher = entities.GetComponent<StrikeLauncher>(team);
            // The ones in the air may come back.
            if (launcher.Stock + launcher.InAir >= launcher.Capacity) continue;
            double stock = Replace(entities, team, launcher.Drone, launcher.Stock);
            if (stock != launcher.Stock) entities.SetComponent(team, launcher with { Stock = stock });
        }

        Collect<DroneLink>(entities);
        foreach (EntityId drone in _units) Steer(context, drone, entities.GetComponent<DroneLink>(drone));
    }

    private void Collect<T>(EntityRegistry entities) where T : struct
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }

    private void Prepare(SimulationContext context, EntityId team, DroneLauncher launcher)
    {
        EntityRegistry entities = context.Entities;
        DroneLauncher before = launcher;
        if (launcher.Active.IsValid && !entities.IsAlive(launcher.Active)) launcher = launcher with { Active = EntityId.Invalid };
        if (launcher.Order != DroneOrderKind.None)
        {
            if (launcher.CanStart(context.Tick) && !entities.HasComponent<Passenger>(team) && !entities.HasComponent<Jammed>(team)) launcher = launcher with { Active = Start(context, team, launcher), Stock = 0.0 };
            launcher = launcher with { Order = DroneOrderKind.None, Target = EntityId.Invalid };
        }
        else if (!launcher.Active.IsValid && launcher.Stock < 1.0)
        {
            launcher = launcher with { Stock = Replace(entities, team, launcher.Drone, launcher.Stock) };
        }

        if (launcher != before) entities.SetComponent(team, launcher);
    }

    private EntityId Start(SimulationContext context, EntityId team, in DroneLauncher launcher)
    {
        EntityRegistry entities = context.Entities;
        PlayerId owner = entities.GetComponent<ControllableEntity>(team).Owner;
        UnitDefinition definition = _definitions[launcher.Drone];
        Vector3 place = entities.GetComponent<WorldTransform>(team).Position;
        EntityId drone = _factory.Create(definition, place, owner);
        // It rises from the hands of the team.
        Vector3 start = place + Vector3.UnitY * StartHeightMeters;
        entities.SetComponent(drone, entities.GetComponent<WorldTransform>(drone) with { Position = start });
        entities.SetComponent(drone, AirMovementState.At(start));
        entities.AddComponent(drone, new DroneLink(team, definition.Link!, new(context.Tick.Value + (ulong)definition.Link!.FlightTicks),
            DronePhase.Working, launcher.Order, launcher.Place, launcher.Target));
        return drone;
    }

    // The same places that send new soldiers also have drones.
    private double Replace(EntityRegistry entities, EntityId team, UnitId drone, double present)
    {
        if (!entities.TryGetComponent(team, out WorldTransform transform) || entities.HasComponent<Passenger>(team) || !FieldMedicineRules.IsCalm(entities, team)) return present;
        PlayerId owner = entities.GetComponent<ControllableEntity>(team).Owner;
        double share = Math.Min(1.0 / DroneLauncher.ReplacementTicks, Math.Floor(present) + 1.0 - present);
        foreach (EntityId provider in entities.Query<ReinforcementProvider, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            ReinforcementProvider offer = entities.GetComponent<ReinforcementProvider>(provider);
            if (offer.Owner != owner || !_inventories.Contains(offer.InventoryId) ||
                Distance(transform.Position, entities.GetComponent<WorldTransform>(provider).Position) > offer.RangeMeters) continue;
            if (!CostPolicy.WaivesMaterials(owner))
            {
                IReadOnlyList<UnitResourceCost> costs = _definitions[drone].Costs;
                InventoryId stock = offer.InventoryId;
                if (!costs.All(cost => _inventories.GetAvailableQuantity(stock, cost.ResourceId) >= cost.Quantity * share)) continue;
                foreach (UnitResourceCost cost in costs) _inventories.Remove(stock, cost.ResourceId, cost.Quantity * share);
            }

            double arrived = present + share, whole = Math.Floor(present) + 1.0;
            return arrived > whole - 1e-6 ? whole : arrived;
        }

        return present;
    }

    private void Steer(SimulationContext context, EntityId drone, DroneLink link)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(drone, out HealthState health) && health.IsDepleted) return;
        AirMovement movement = entities.GetComponent<AirMovement>(drone);
        AirMovementState state = entities.GetComponent<AirMovementState>(drone);
        Vector3 position = entities.GetComponent<WorldTransform>(drone).Position;
        bool linked = DroneRules.TryPlaceOf(entities, link.Team, out Vector3 team) && Distance(position, team) <= link.Setup.RangeMeters;
        DroneLink before = link;

        if (link.Phase >= DronePhase.Landing && state.Status == FlightStatus.Down)
        {
            End(context, drone, link, recovered: link.Phase == DronePhase.Landing && linked && Distance(position, team) <= RecoveryMeters);
            return;
        }

        float left = link.SecondsLeft(context.Tick);
        bool jammed = entities.HasComponent<Jammed>(drone);
        if (link.Phase != DronePhase.Lost && (!linked || jammed && link.Phase != DronePhase.Landing || left <= 0.0f && link.Phase != DronePhase.Landing))
        {
            link = link with { Phase = DronePhase.Lost, Order = DroneOrderKind.None };
            TacticalCommandUtilities.RemoveIfPresent<QueuedUnitOrders>(context, drone);
            TacticalCommandUtilities.RemoveIfPresent<ProtectOrder>(context, drone);
            TacticalCommandUtilities.ClearMovementIntent(context, drone);
            // Without a hand on the controls it drifts on for a moment.
            Put(entities, drone, new LandingOrder(jammed ? position + (state.Velocity with { Y = 0.0f }) * DriftSeconds : position));
        }
        else if (link.Phase == DronePhase.Working && left <= SecondsHome(entities, drone, movement, position, team))
        {
            link = link with { Phase = DronePhase.Returning, Order = DroneOrderKind.None };
        }

        if (link.Phase == DronePhase.Returning && Distance(position, team) <= LandingMeters)
        {
            link = link with { Phase = DronePhase.Landing };
            TacticalCommandUtilities.ClearMovementIntent(context, drone);
        }

        switch (link.Phase)
        {
            case DronePhase.Landing:
                Put(entities, drone, new LandingOrder(team));
                break;
            case DronePhase.Returning:
                Fly(context, drone, position, team);
                break;
            case DronePhase.Working:
                link = Work(context, drone, link, position, team);
                break;
        }

        if (link != before) entities.SetComponent(drone, link);
    }

    private DroneLink Work(SimulationContext context, EntityId drone, DroneLink link, Vector3 position, Vector3 team)
    {
        EntityRegistry entities = context.Entities;
        float range = link.Setup.RangeMeters;
        switch (link.Order)
        {
            case DroneOrderKind.Follow:
                if (DroneRules.Knows(entities, _intelligence, entities.GetComponent<ControllableEntity>(drone).Owner, link.Target))
                    link = link with { Place = entities.GetComponent<WorldTransform>(link.Target).Position };
                // Nobody sees the target any more, so the drone looks at the last known place.
                else link = link with { Order = DroneOrderKind.Watch, Target = EntityId.Invalid };
                Fly(context, drone, position, DroneRules.Reachable(team, link.Place, range));
                break;
            case DroneOrderKind.Watch:
                Fly(context, drone, position, DroneRules.Reachable(team, link.Place, range));
                break;
            case DroneOrderKind.Circle:
                Vector3 center = DroneRules.Reachable(team, link.Place, range);
                var outward = new Vector2(position.X - center.X, position.Z - center.Z);
                float angle = outward.LengthSquared() > 1.0f ? MathF.Atan2(outward.X, outward.Y) : 0.0f;
                // It always flies towards a point a little ahead of it on the circle.
                if (outward.Length() < DroneRules.CircleRadiusMeters * 2.0f) angle += CircleStepRadians;
                Fly(context, drone, position, DroneRules.Reachable(team,
                    center + new Vector3(MathF.Sin(angle), 0.0f, MathF.Cos(angle)) * DroneRules.CircleRadiusMeters, range));
                break;
            default:
                // A plain order or no order. Both end at the edge of the link, and the team can move away.
                if (entities.TryGetComponent(drone, out MovementOrder order))
                {
                    Vector3 reachable = DroneRules.Reachable(team, order.WorldTarget, range);
                    if (reachable != order.WorldTarget) entities.SetComponent(drone, order with { WorldTarget = reachable });
                }
                else if (Distance(position, team) > range * DroneRules.LeashFraction + ArrivalMeters)
                {
                    Fly(context, drone, position, DroneRules.Reachable(team, position, range));
                }

                break;
        }

        return link;
    }

    private static void Fly(SimulationContext context, EntityId drone, Vector3 position, Vector3 target)
    {
        EntityRegistry entities = context.Entities;
        PlayerId owner = entities.GetComponent<ControllableEntity>(drone).Owner;
        bool flies = entities.TryGetComponent(drone, out MovementOrder order);
        if (Distance(flies ? order.WorldTarget : position, target) <= (flies ? 0.5f : ArrivalMeters)) return;
        // A drone that was told to hold its position still has to come back.
        MoveEntitiesCommand.ClearCombatIntent(context, drone);
        Put(entities, drone, new MovementOrder(owner, target, context.Tick, context.Tick));
    }

    private static float SecondsHome(EntityRegistry entities, EntityId drone, in AirMovement movement, Vector3 position, Vector3 team)
    {
        float pace = AirMovementSystem.PaceOf(entities, drone, movement);
        return Distance(position, team) / pace * 1.1f + MathF.Max(0.0f, position.Y - team.Y) / movement.ClimbRate + movement.MaximumSpeed / movement.Acceleration + ReserveSeconds;
    }

    private void End(SimulationContext context, EntityId drone, in DroneLink link, bool recovered)
    {
        EntityRegistry entities = context.Entities;
        if (entities.IsAlive(link.Team) && entities.TryGetComponent(link.Team, out DroneLauncher launcher) && launcher.Active == drone)
        {
            entities.SetComponent(link.Team, launcher with
            {
                Active = EntityId.Invalid,
                Stock = recovered ? 1.0 : 0.0,
                ReadyAt = new(context.Tick.Value + DroneLauncher.BatteryTicks)
            });
        }

        // Nobody shot it down, so there is neither a wreck nor a message about a kill.
        _runtime.QueueRemoval(drone);
    }

    private static void Put<T>(EntityRegistry entities, EntityId entity, in T component) where T : struct
    {
        if (entities.HasComponent<T>(entity)) entities.SetComponent(entity, component);
        else entities.AddComponent(entity, component);
    }

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
