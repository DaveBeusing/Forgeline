using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>An engineer walks to a wreck, takes it apart and goes on with the wrecks near it.</summary>
/// <param name="Place">Where the wreck was when the order was given. The engineer only learns there that it is gone.</param>
/// <param name="Origin">The place of the first wreck. The engineer stays near it.</param>
/// <param name="StartedAtTick">When the current way began.</param>
/// <param name="Meeting">Where the current way ends. Any other way comes from the player.</param>
public readonly record struct RecoverWreckOrder(EntityId Target, Vector3 Place, Vector3 Origin, PlayerId Issuer,
    SimulationTick SubmittedAtTick, SimulationTick StartedAtTick, Vector3 Meeting, bool Working);

/// <summary>How far a wreck is taken apart. The work of both sides counts.</summary>
public readonly record struct WreckSalvage(uint DoneTicks, SimulationTick LastTick)
{
    public float Progress => Math.Clamp(DoneTicks / (float)WreckRecovery.RequiredTicks, 0, 1);
}

/// <summary>Marks a <see cref="SupplyCrate"/> with the steel of wrecks. Trucks empty it, which they never do with a load of a helicopter.</summary>
/// <param name="Served">The player whose trucks come.</param>
public readonly record struct SalvagePile(PlayerId Served)
{
    /// <summary>A truck loads from this distance.</summary>
    public const float LoadingMeters = 16;
}

public static class WreckRecovery
{
    public const uint RequiredTicks = 15 * FixedTickClock.DefaultTicksPerSecond;
    /// <summary>The share of the steel in the price of the lost unit.</summary>
    public const double SteelShare = .2;
    /// <summary>The engineer goes on with visible wrecks this close, and stays this close to the first one.</summary>
    public const float NextMeters = 60, AreaMeters = 140;
    /// <summary>From here the engineer sees that somebody else was faster.</summary>
    public const float NoticeMeters = 30;

    /// <summary>A wreck of a vehicle or an aircraft that lies on the ground.</summary>
    public static bool CanRecover(EntityRegistry entities, EntityId wreck)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.IsAlive(wreck) && entities.TryGetComponent(wreck, out UnitWreckPresentationIdentity identity) && IsMetal(identity.UnitId) &&
            !entities.HasComponent<FallingWreck>(wreck) && entities.HasComponent<WorldTransform>(wreck);
    }

    /// <summary>Soldiers leave no steel, and neither do small drones.</summary>
    public static bool IsMetal(UnitId unit) => !UnitRoles.IsInfantry(unit) && !UnitRoles.Of(unit).Has(UnitRole.Drone);

    public static double SteelOf(UnitDefinition unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return unit.Costs.Where(static cost => cost.ResourceId == ResourceIds.Steel).Sum(static cost => cost.Quantity) * SteelShare;
    }

    /// <summary>The ground below a wreck.</summary>
    public static AxisAlignedBounds BoundsOf(in WorldTransform pose)
    {
        Vector3 half = Vector3.Abs(pose.Scale) * .5f;
        Vector3 x = Vector3.Abs(Vector3.Transform(Vector3.UnitX, pose.Rotation)) * half.X, y = Vector3.Abs(Vector3.Transform(Vector3.UnitY, pose.Rotation)) * half.Y,
            z = Vector3.Abs(Vector3.Transform(Vector3.UnitZ, pose.Rotation)) * half.Z;
        return new(pose.Position - x - y - z, pose.Position + x + y + z);
    }

    internal static HashSet<EntityId> Order(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, EntityId wreck, SimulationTick submittedAt)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        if (!CanRecover(entities, wreck)) return taken;
        Vector3 place = entities.GetComponent<WorldTransform>(wreck).Position;
        foreach (EntityId unit in units)
        {
            if (!entities.IsAlive(unit) || !ObstacleClearing.IsEngineer(entities, unit) || entities.HasComponent<Passenger>(unit) ||
                !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != owner) continue;
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            VehicleDockingService.Put(entities, unit, new RecoverWreckOrder(wreck, place, place, owner, submittedAt, default, default, Working: false));
            taken.Add(unit);
        }
        return taken;
    }
}

public readonly record struct WreckRecoveryMetrics(int Wrecks, double Steel);

/// <summary>Lets engineers take wrecks apart and connects the steel to the trucks of their player.</summary>
public sealed class WreckRecoverySystem(InventoryStore inventories, UnitDefinitionCatalog units, FactionIntelligenceStore intelligence, LogisticsNetwork network,
    IReadOnlyDictionary<string, LogisticsNodeId> roadNodes, CombatRuntime combat, HierarchicalNavigationSystem navigation, ITerrainQuery terrain,
    CargoTransportSystem cargo, AutomatedDistributionSystem distribution) : ISimulationSystem
{
    private const ulong RetryTicks = 40;
    private readonly List<EntityId> _engineers = [], _piles = [];
    private readonly HashSet<EntityId> _claimed = [];
    // Follows from the piles themselves, so nobody has to save it.
    private readonly Dictionary<EntityId, LogisticsNodeId> _nodes = [];
    private int _wrecks;
    private double _steel;

    public SimulationPhase Phase => SimulationPhase.Supply;

    public WreckRecoveryMetrics Metrics => new(_wrecks, _steel);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (_nodes.Count > 0 || entities.GetComponentCount<SalvagePile>() > 0) KeepPiles(context);
        if (entities.GetComponentCount<RecoverWreckOrder>() == 0) return;
        _engineers.Clear();
        _claimed.Clear();
        foreach (EntityId engineer in entities.Query<RecoverWreckOrder>(QueryIterationOrder.StableByEntityIndex)) _engineers.Add(engineer);
        foreach (EntityId engineer in _engineers) Recover(context, engineer);
    }

    private void Recover(SimulationContext context, EntityId engineer)
    {
        EntityRegistry entities = context.Entities;
        RecoverWreckOrder order = entities.GetComponent<RecoverWreckOrder>(engineer);
        bool begun = order.StartedAtTick != default, travels = TacticalCommandUtilities.TryGetMovementIntent(context, engineer, out MovementOrder way);
        // Every other order of the player goes first.
        if (entities.HasComponent<Passenger>(engineer) || entities.HasComponent<CombatOrderState>(engineer) || entities.HasComponent<MovementGroupMember>(engineer) ||
            entities.TryGetComponent(engineer, out HealthState health) && health.IsDepleted || travels && (!begun || way.WorldTarget != order.Meeting))
        {
            entities.RemoveComponent<RecoverWreckOrder>(engineer);
            return;
        }

        Vector3 position = entities.GetComponent<WorldTransform>(engineer).Position;
        bool stands = WreckRecovery.CanRecover(entities, order.Target), notices = AirSupplyRules.Distance(position, order.Place) <= WreckRecovery.NoticeMeters;
        // Two engineers at one wreck are no faster, so the second one looks for another.
        EntityId next = EntityId.Invalid;
        if (!stands && notices || _claimed.Contains(order.Target)) next = Next(entities, order, position);
        if (next.IsValid)
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, engineer);
            order = order with { Target = next, Place = entities.GetComponent<WorldTransform>(next).Position, StartedAtTick = default, Working = false };
            (stands, travels, begun) = (true, false, false);
        }
        else if (!stands && notices)
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, engineer);
            entities.RemoveComponent<RecoverWreckOrder>(engineer);
            return;
        }

        bool first = _claimed.Add(order.Target);
        AxisAlignedBounds bounds = stands ? WreckRecovery.BoundsOf(entities.GetComponent<WorldTransform>(order.Target)) : new(order.Place, order.Place);
        if (stands && FieldPlaces.DistanceSquared(bounds, position) <= FieldPlaces.WorkMeters * FieldPlaces.WorkMeters)
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, engineer);
            // Under fire the squad defends itself. What is done stays done.
            bool calm = FieldMedicineRules.IsCalm(entities, engineer);
            order = order with { Working = calm, StartedAtTick = begun ? order.StartedAtTick : context.Tick };
            if (calm && first) Dismantle(context, order);
        }
        else if (order.Working || !begun || !travels && context.Tick.Value >= order.StartedAtTick.Value + RetryTicks)
        {
            Vector3 meeting = FieldPlaces.Beside(navigation.World.Grid, terrain, bounds, position);
            VehicleDockingService.Put(entities, engineer, new MovementOrder(order.Issuer, meeting, order.SubmittedAtTick, context.Tick));
            order = order with { StartedAtTick = context.Tick, Meeting = meeting, Working = false };
        }
        entities.SetComponent(engineer, order);
    }

    private void Dismantle(SimulationContext context, in RecoverWreckOrder order)
    {
        EntityRegistry entities = context.Entities;
        EntityId wreck = order.Target;
        uint done = entities.TryGetComponent(wreck, out WreckSalvage before) ? before.DoneTicks : 0;
        // Squads of both sides at the same wreck do not count twice in one tick.
        if (done >= WreckRecovery.RequiredTicks || done > 0 && before.LastTick == context.Tick) return;
        VehicleDockingService.Put(entities, wreck, new WreckSalvage(++done, context.Tick));
        if (done < WreckRecovery.RequiredTicks) return;
        double steel = units.TryGet(entities.GetComponent<UnitWreckPresentationIdentity>(wreck).UnitId, out UnitDefinition? unit) ? WreckRecovery.SteelOf(unit!) : 0;
        if (steel > 0) Pile(entities, order.Issuer, entities.GetComponent<WorldTransform>(wreck).Position, steel);
        combat.QueueRemoval(wreck);
        _wrecks++;
        _steel += steel;
    }

    private void Pile(EntityRegistry entities, PlayerId owner, Vector3 place, double steel)
    {
        foreach (EntityId known in entities.Query<SalvagePile, SupplyCrate>(QueryIterationOrder.StableByEntityIndex))
        {
            SupplyCrate crate = entities.GetComponent<SupplyCrate>(known);
            if (crate.Owner != owner || AirSupplyRules.Distance(entities.GetComponent<WorldTransform>(known).Position, place) > SupplyCrate.MergeMeters ||
                inventories.GetAddableQuantity(crate.InventoryId, ResourceIds.Steel, steel) < steel) continue;
            inventories.Add(crate.InventoryId, ResourceIds.Steel, steel);
            return;
        }

        if (terrain.TrySampleHeight(place.X, place.Z, out float height)) place.Y = height;
        EntityId pile = AirSupplyRules.Create(entities, inventories, owner, place, steel);
        entities.AddComponent(pile, new SalvagePile(owner));
        inventories.Add(entities.GetComponent<SupplyCrate>(pile).InventoryId, ResourceIds.Steel, steel);
        Connect(pile, place);
    }

    // A dead end at the nearest road. No other route leads through it, so all trucks keep theirs.
    private void Connect(EntityId pile, Vector3 place)
    {
        LogisticsNodeId road = default;
        float shortest = float.PositiveInfinity;
        foreach (LogisticsNodeId candidate in roadNodes.Values.Order())
            if (network.TryGetNode(candidate, out LogisticsNode node) && node.Enabled && AirSupplyRules.Distance(node.WorldPosition, place) is var distance && distance < shortest)
                (road, shortest) = (candidate, distance);
        if (!road.IsSpecified) return;
        double meters = Math.Max(1, shortest);
        _nodes.Add(pile, network.AddDeadEnd(pile, place, LogisticsNodeKind.SupplyDepot, LogisticsNodeCapabilities.CargoSource | LogisticsNodeCapabilities.Storage, road, meters, Math.Max(.1, meters / 250), 120));
    }

    private void KeepPiles(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        _piles.Clear();
        foreach (EntityId pile in _nodes.Keys)
            if (!entities.IsAlive(pile)) _piles.Add(pile);
        foreach (EntityId pile in _piles)
        {
            network.RemoveNode(_nodes[pile]);
            _nodes.Remove(pile);
        }

        _piles.Clear();
        foreach (EntityId pile in entities.Query<SalvagePile, SupplyCrate>(QueryIterationOrder.StableByEntityIndex)) _piles.Add(pile);
        foreach (EntityId pile in _piles)
        {
            SupplyCrate crate = entities.GetComponent<SupplyCrate>(pile);
            if (entities.GetComponent<SalvagePile>(pile).Served != crate.Owner)
            {
                // The trucks of the former owner turn back.
                cargo.InvalidateBuilding(context, pile);
                distribution.InvalidateBuilding(context, pile);
                entities.SetComponent(pile, new SalvagePile(crate.Owner));
            }
            // The truck that has taken the last steel begins its way here.
            if (inventories.GetTotalQuantity(crate.InventoryId) <= SupplyCrateSystem.Empty && !IsStartOfTruck(entities, pile)) combat.QueueRemoval(pile);
        }
    }

    private bool IsStartOfTruck(EntityRegistry entities, EntityId pile)
    {
        if (!_nodes.TryGetValue(pile, out LogisticsNodeId node)) return false;
        foreach (EntityId truck in entities.Query<CargoTransportOrder, CargoTransportRuntimeState>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<CargoTransportOrder>(truck).Origin == node && entities.GetComponent<CargoTransportRuntimeState>(truck).AnchorNode == node) return true;
        return false;
    }

    private EntityId Next(EntityRegistry entities, in RecoverWreckOrder order, Vector3 position)
    {
        var faction = new FactionId(checked((uint)order.Issuer.Value));
        EntityId best = EntityId.Invalid;
        float shortest = WreckRecovery.NextMeters;
        foreach (EntityId wreck in entities.Query<UnitWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (_claimed.Contains(wreck) || !WreckRecovery.CanRecover(entities, wreck)) continue;
            Vector3 place = entities.GetComponent<WorldTransform>(wreck).Position;
            float distance = AirSupplyRules.Distance(place, position);
            if (distance >= shortest || AirSupplyRules.Distance(place, order.Origin) > WreckRecovery.AreaMeters ||
                intelligence.GetTerrainState(faction, intelligence.WorldToCell(place)) != IntelligenceState.Visible) continue;
            (shortest, best) = (distance, wreck);
        }
        return best;
    }
}
