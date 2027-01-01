using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum FieldWorkKind : byte { Build, Repair, Camouflage }

/// <summary>A unit walks to a field defence, works on it and goes on with what lies next to it.</summary>
/// <param name="Origin">The place of the first one. The unit stays near it.</param>
/// <param name="StartedAtTick">When the current way began.</param>
/// <param name="Meeting">Where the current way ends. Any other way comes from the player.</param>
/// <param name="Unpaid">The Command Core has no Steel for the repair.</param>
/// <param name="OnItsOwn">Nobody sent the unit, so it only builds and stops when somebody shoots at it.</param>
public readonly record struct FieldWorkOrder(EntityId Target, FieldWorkKind Kind, Vector3 Origin, PlayerId Issuer,
    SimulationTick SubmittedAtTick, SimulationTick StartedAtTick, Vector3 Meeting, bool Working, bool OnItsOwn, bool Unpaid = false);

/// <summary>Who builds a field defence. Without anybody the work waits.</summary>
/// <param name="Workers">Units that work on it in this tick.</param>
/// <param name="Work">What they get done in this tick, in thirds of what one engineer does.</param>
/// <param name="Rest">Thirds of a tick that are left over from before.</param>
public readonly record struct SiteCrew(int Workers, int Work, int Rest);

/// <summary>Nets over a position, in thirds of the work of one engineer for one tick.</summary>
public readonly record struct CamouflageNets(int Done)
{
    public const int Required = 3 * 5 * FixedTickClock.DefaultTicksPerSecond;
    /// <summary>How far sensors see a position under nets and whoever is in it.</summary>
    public const float RangeFactor = .5f;
    /// <summary>Below this share of its health a position loses its nets.</summary>
    public const double MinimumHealth = .5;

    public bool Finished => Done >= Required;
    public float Progress => Math.Clamp(Done / (float)Required, 0, 1);

    public static bool Suits(FortificationKind kind) => kind is FortificationKind.Trench or FortificationKind.WeaponPosition or FortificationKind.Bunker or FortificationKind.AirDefencePosition;

    public static bool Covers(EntityRegistry entities, EntityId position)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.IsAlive(position) && entities.TryGetComponent(position, out CamouflageNets nets) && nets.Finished;
    }
}

/// <summary>The trenches under nets.</summary>
public sealed class CamouflageMap
{
    private readonly List<AxisAlignedBounds> _trenches = [];

    internal void Set(List<AxisAlignedBounds> trenches)
    {
        _trenches.Clear();
        _trenches.AddRange(trenches);
    }

    /// <summary>Whoever aims at somebody gives himself away.</summary>
    public bool Hides(EntityRegistry entities, EntityId candidate, Vector3 position)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (entities.TryGetComponent(candidate, out WeaponState weapon) && weapon.Target.IsValid) return false;
        if (CamouflageNets.Covers(entities, candidate)) return true;
        if (entities.TryGetComponent(candidate, out Garrison inside)) return !inside.Place.IsHouse && CamouflageNets.Covers(entities, inside.Place.Building);
        if (_trenches.Count == 0 || !GarrisonRules.IsInfantry(entities, candidate)) return false;
        foreach (AxisAlignedBounds trench in _trenches)
            if (position.X >= trench.Minimum.X && position.X <= trench.Maximum.X && position.Z >= trench.Minimum.Z && position.Z <= trench.Maximum.Z) return true;
        return false;
    }
}

public static class FieldWork
{
    /// <summary>Work for one tick in thirds.</summary>
    public const int EngineerWork = 3, SquadWork = 1;
    /// <summary>More units than this get in each other's way.</summary>
    public const int MaximumCrew = 3;
    /// <summary>Idle units this close to a site help without an order.</summary>
    public const float HelpMeters = 60;
    /// <summary>What a repair costs compared to the lost share of the price in Steel.</summary>
    public const double RepairPrice = .5;

    /// <summary>What a unit gets done in one tick, or zero if it cannot build.</summary>
    public static int WorkOf(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return !entities.TryGetComponent(unit, out UnitIdentity identity) ? 0 : identity.Roles.Has(UnitRole.Engineer) ? EngineerWork : identity.Roles.Has(UnitRole.LineInfantry) ? SquadWork : 0;
    }

    /// <summary>What this unit can do at a field defence of its player.</summary>
    public static bool TryFindWork(EntityRegistry entities, EntityId unit, EntityId place, PlayerId player, out FieldWorkKind kind)
    {
        kind = FieldWorkKind.Build;
        int work = WorkOf(entities, unit);
        if (work == 0 || !IsOwn(entities, place, player)) return false;
        if (entities.HasComponent<ConstructionSite>(place)) return true;
        if (work < EngineerWork) return false;
        kind = FieldWorkKind.Repair;
        return IsPossible(entities, place, kind);
    }

    public static bool CanRepair(EntityRegistry entities, EntityId place, PlayerId player) =>
        IsOwn(entities, place, player) && IsPossible(entities, place, FieldWorkKind.Repair);

    public static bool CanCamouflage(EntityRegistry entities, EntityId place, PlayerId player) =>
        IsOwn(entities, place, player) && IsPossible(entities, place, FieldWorkKind.Camouflage);

    internal static bool IsPossible(EntityRegistry entities, EntityId place, FieldWorkKind kind)
    {
        if (!entities.IsAlive(place)) return false;
        if (kind == FieldWorkKind.Build) return entities.HasComponent<ConstructionSite>(place);
        if (!entities.HasComponent<CompletedBuilding>(place) || !entities.TryGetComponent(place, out HealthState health) || health.IsDepleted) return false;
        return kind == FieldWorkKind.Repair ? health.Current < health.Maximum && !entities.HasComponent<Minefield>(place)
            : CamouflageNets.Suits(Fortification.KindOf(entities, place)) && !CamouflageNets.Covers(entities, place) && health.Current >= health.Maximum * CamouflageNets.MinimumHealth;
    }

    internal static bool IsOwn(EntityRegistry entities, EntityId place, PlayerId player) =>
        entities.IsAlive(place) && entities.HasComponent<Fortification>(place) && entities.TryGetComponent(place, out ControllableEntity control) && control.Owner == player;

    internal static HashSet<EntityId> Order(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, EntityId place, bool camouflage, SimulationTick submittedAt)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        if (!IsOwn(entities, place, owner)) return taken;
        Vector3 origin = entities.GetComponent<WorldTransform>(place).Position;
        foreach (EntityId unit in units)
        {
            if (!entities.IsAlive(unit) || entities.HasComponent<Passenger>(unit) || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != owner) continue;
            FieldWorkKind kind = FieldWorkKind.Camouflage;
            if (camouflage ? !ObstacleClearing.IsEngineer(entities, unit) || !CanCamouflage(entities, place, owner) : !TryFindWork(entities, unit, place, owner, out kind)) continue;
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            VehicleDockingService.Put(entities, unit, new FieldWorkOrder(place, kind, origin, owner, submittedAt, default, default, Working: false, OnItsOwn: false));
            taken.Add(unit);
        }
        return taken;
    }
}

/// <summary>Lets engineers and squads build, repair and camouflage field defences.</summary>
public sealed class FieldWorkSystem(InventoryStore inventories, BuildingDefinitionCatalog definitions, CamouflageMap camouflage,
    HierarchicalNavigationSystem navigation, ITerrainQuery terrain) : ISimulationSystem
{
    private const ulong LookTicks = 10, RetryTicks = 40;
    private readonly List<EntityId> _sites = [], _units = [];
    private readonly Dictionary<EntityId, int> _crews = [];
    private readonly Dictionary<EntityId, (int Workers, int Work)> _work = [];
    private readonly List<AxisAlignedBounds> _hidden = [];
    private readonly List<EntityId> _uncovered = [];

    internal PlayerCostPolicy CostPolicy { get; init; } = PlayerCostPolicy.Normal;

    // Right before the progress of the sites, so that the work of a tick counts in the same tick.
    public SimulationPhase Phase => SimulationPhase.Economy;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        UpdateNets(entities);
        _sites.Clear();
        _work.Clear();
        foreach (EntityId site in entities.Query<SiteCrew>(QueryIterationOrder.StableByEntityIndex)) _sites.Add(site);
        CountCrews(entities);
        if (_sites.Count > 0 && context.Tick.Value % LookTicks == 0) CallHelp(context);
        if (_units.Count == 0 && _sites.Count == 0) return;
        foreach (EntityId unit in _units) Work(context, unit);
        foreach (EntityId site in _sites)
        {
            (int workers, int work) = _work.GetValueOrDefault(site);
            SiteCrew crew = entities.GetComponent<SiteCrew>(site);
            if (crew.Workers != workers || crew.Work != work) entities.SetComponent(site, crew with { Workers = workers, Work = work });
        }
    }

    private void CountCrews(EntityRegistry entities)
    {
        _units.Clear();
        _crews.Clear();
        foreach (EntityId unit in entities.Query<FieldWorkOrder>(QueryIterationOrder.StableByEntityIndex))
        {
            _units.Add(unit);
            Join(entities.GetComponent<FieldWorkOrder>(unit).Target);
        }
    }

    private void Join(EntityId target) => _crews[target] = _crews.GetValueOrDefault(target) + 1;

    private void UpdateNets(EntityRegistry entities)
    {
        _hidden.Clear();
        _uncovered.Clear();
        foreach (EntityId position in entities.Query<CamouflageNets>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(position, out HealthState health) || health.Current < health.Maximum * CamouflageNets.MinimumHealth) _uncovered.Add(position);
            else if (Fortification.IsTrench(entities, position) && CamouflageNets.Covers(entities, position)) _hidden.Add(FieldPlaces.BoundsOf(entities, position));
        }
        foreach (EntityId position in _uncovered) entities.RemoveComponent<CamouflageNets>(position);
        camouflage.Set(_hidden);
    }

    // Engineers come first. Squads only help where no engineer is free, and every unit prefers a site where nobody works yet.
    private void CallHelp(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        var idle = new List<(EntityId Unit, PlayerId Owner, Vector3 Place, bool Engineer)>();
        foreach (EntityId unit in entities.Query<UnitIdentity, GroundMovement>(QueryIterationOrder.StableByEntityIndex))
            if (FieldWork.WorkOf(entities, unit) is > 0 and var work && IsIdle(context, unit))
                idle.Add((unit, entities.GetComponent<ControllableEntity>(unit).Owner, entities.GetComponent<WorldTransform>(unit).Position, work == FieldWork.EngineerWork));
        foreach (bool engineers in (ReadOnlySpan<bool>)[true, false])
            foreach (var helper in idle)
            {
                if (helper.Engineer != engineers) continue;
                EntityId best = EntityId.Invalid;
                float shortest = float.MaxValue;
                foreach (EntityId site in _sites)
                {
                    int crew = _crews.GetValueOrDefault(site);
                    if (crew >= FieldWork.MaximumCrew || !FieldWork.IsOwn(entities, site, helper.Owner)) continue;
                    if (!engineers && crew > 0) continue;
                    float distance = MathF.Sqrt(FieldPlaces.DistanceSquared(FieldPlaces.BoundsOf(entities, site), helper.Place));
                    if (distance > FieldWork.HelpMeters) continue;
                    distance += crew * FieldWork.HelpMeters;
                    if (distance < shortest) (shortest, best) = (distance, site);
                }
                if (!best.IsValid) continue;
                Join(best);
                _units.Add(helper.Unit);
                entities.AddComponent(helper.Unit, new FieldWorkOrder(best, FieldWorkKind.Build, entities.GetComponent<WorldTransform>(best).Position, helper.Owner,
                    context.Tick, default, default, Working: false, OnItsOwn: true));
            }
    }

    private static bool IsIdle(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        return entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner.IsSpecified && control.IsControllable &&
            entities.TryGetComponent(unit, out HealthState health) && !health.IsDepleted && !HasOtherOrder(entities, unit) &&
            !entities.HasComponent<FieldWorkOrder>(unit) && !entities.HasComponent<QueuedUnitOrders>(unit) &&
            (!entities.TryGetComponent(unit, out CoverReaction cover) || cover.Status != CoverReactionStatus.Moving) &&
            FieldMedicineRules.IsCalm(entities, unit) && !TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _);
    }

    private static bool HasOtherOrder(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<Passenger>(unit) || entities.HasComponent<Garrison>(unit) || entities.HasComponent<GarrisonOrder>(unit) || entities.HasComponent<BoardOrder>(unit) ||
        entities.HasComponent<ReinforceOrder>(unit) || entities.HasComponent<ClearObstacleOrder>(unit) || entities.HasComponent<RecoverWreckOrder>(unit) || entities.HasComponent<ResupplyOrder>(unit) || entities.HasComponent<RetreatRecoveryState>(unit) ||
        entities.HasComponent<MovementGroupMember>(unit) || entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind != CombatOrderKind.Stop;

    private void Work(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        FieldWorkOrder order = entities.GetComponent<FieldWorkOrder>(unit);
        bool begun = order.StartedAtTick != default, travels = TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder way);
        bool calm = FieldMedicineRules.IsCalm(entities, unit);
        // Every other order of the player goes first.
        if (HasOtherOrder(entities, unit) || travels && (!begun || way.WorldTarget != order.Meeting) || order.OnItsOwn && !calm)
        {
            if (travels && begun && way.WorldTarget == order.Meeting) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<FieldWorkOrder>(unit);
            return;
        }
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        if (!FieldWork.IsOwn(entities, order.Target, order.Issuer) || !FieldWork.IsPossible(entities, order.Target, order.Kind))
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            travels = begun = false;
            EntityId next = Next(entities, order, position);
            if (!next.IsValid)
            {
                entities.RemoveComponent<FieldWorkOrder>(unit);
                return;
            }
            Join(next);
            order = order with { Target = next, StartedAtTick = default, Working = false };
        }
        AxisAlignedBounds bounds = FieldPlaces.BoundsOf(entities, order.Target);
        if (FieldPlaces.DistanceSquared(bounds, position) <= FieldPlaces.WorkMeters * FieldPlaces.WorkMeters)
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            order = order with { Working = calm, Unpaid = false, StartedAtTick = begun ? order.StartedAtTick : context.Tick };
            (int workers, int work) = _work.GetValueOrDefault(order.Target);
            if (calm && workers < FieldWork.MaximumCrew)
            {
                int done = FieldWork.WorkOf(entities, unit);
                _work[order.Target] = (workers + 1, work + done);
                if (order.Kind == FieldWorkKind.Repair) order = order with { Unpaid = !Repair(entities, order, done) };
                else if (order.Kind == FieldWorkKind.Camouflage)
                {
                    int nets = entities.TryGetComponent(order.Target, out CamouflageNets before) ? before.Done : 0;
                    VehicleDockingService.Put(entities, order.Target, new CamouflageNets(Math.Min(nets + done, CamouflageNets.Required)));
                }
            }
        }
        else if (order.Working || !begun || !travels && context.Tick.Value >= order.StartedAtTick.Value + RetryTicks)
        {
            Vector3 meeting = FieldPlaces.Beside(navigation.World.Grid, terrain, bounds, position);
            VehicleDockingService.Put(entities, unit, new MovementOrder(order.Issuer, meeting, order.SubmittedAtTick, context.Tick));
            order = order with { StartedAtTick = context.Tick, Meeting = meeting, Working = false };
        }
        entities.SetComponent(unit, order);
    }

    // The whole repair takes as long as building the position. Every bit of it is paid first.
    private bool Repair(EntityRegistry entities, in FieldWorkOrder order, int done)
    {
        BuildingDefinition definition = definitions[entities.GetComponent<CompletedBuilding>(order.Target).BuildingId];
        HealthState health = entities.GetComponent<HealthState>(order.Target);
        double share = Math.Min(done / (double)(FieldWork.EngineerWork * definition.ConstructionTicks), 1 - health.Current / health.Maximum);
        double steel = CostPolicy.WaivesMaterials(order.Issuer) ? 0 : share * FieldWork.RepairPrice * definition.Costs.Where(static cost => cost.ResourceId == ResourceIds.Steel).Sum(static cost => cost.Quantity);
        if (steel > 0 && (!TryFindStock(entities, order.Issuer, entities.GetComponent<WorldTransform>(order.Target).Position, steel, out InventoryId stock) || !inventories.Remove(stock, ResourceIds.Steel, steel).Succeeded)) return false;
        entities.SetComponent(order.Target, new HealthState(Math.Min(health.Maximum, health.Current + share * health.Maximum), health.Maximum));
        return true;
    }

    private bool TryFindStock(EntityRegistry entities, PlayerId player, Vector3 place, double steel, out InventoryId stock)
    {
        if (AirSupplyRules.TryFindMaterial(entities, inventories, player, place, [(ResourceIds.Steel, steel)], out stock)) return true;
        foreach (EntityId core in entities.Query<CommandFacility, InventoryStorage>(QueryIterationOrder.StableByEntityIndex))
            if (entities.TryGetComponent(core, out ControllableEntity control) && control.Owner == player)
            {
                stock = entities.GetComponent<InventoryStorage>(core).InventoryId;
                if (inventories.Contains(stock) && inventories.GetAvailableQuantity(stock, ResourceIds.Steel) >= steel) return true;
            }
        stock = InventoryId.None;
        return false;
    }

    private EntityId Next(EntityRegistry entities, in FieldWorkOrder order, Vector3 position)
    {
        EntityId best = EntityId.Invalid;
        float shortest = float.MaxValue;
        foreach (EntityId place in entities.Query<Fortification, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            int crew = _crews.GetValueOrDefault(place);
            if (crew >= FieldWork.MaximumCrew || !FieldWork.IsOwn(entities, place, order.Issuer) || !FieldWork.IsPossible(entities, place, order.Kind) ||
                FieldPlaces.Flat(entities.GetComponent<WorldTransform>(place).Position - order.Origin).LengthSquared() > ObstacleClearing.LineMeters * ObstacleClearing.LineMeters) continue;
            float distance = MathF.Sqrt(FieldPlaces.DistanceSquared(FieldPlaces.BoundsOf(entities, place), position));
            if (distance > ObstacleClearing.NextMeters) continue;
            distance += crew * ObstacleClearing.NextMeters;
            if (distance < shortest) (shortest, best) = (distance, place);
        }
        return best;
    }
}
