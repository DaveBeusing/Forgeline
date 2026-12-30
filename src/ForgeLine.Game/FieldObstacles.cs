using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>The mines of one segment, from the start of construction on.</summary>
/// <param name="Remaining">Mines that have not gone off yet.</param>
/// <param name="ReadyAtTick">Whoever follows closely gets past the hole of the last explosion.</param>
/// <param name="KnownBy">One bit for each other player who has found the mines.</param>
public readonly record struct Minefield(int Remaining, SimulationTick ReadyAtTick, uint KnownBy)
{
    public const int MinesPerSegment = 4;
    public const float SightMeters = 15, EngineerSightMeters = 40;
    public const double VehicleDamage = 130, InfantryDamage = 60;
    public const uint PauseTicks = 2 * FixedTickClock.DefaultTicksPerSecond;

    public bool IsKnownBy(PlayerId player) => (KnownBy & BitOf(player)) != 0;

    public Minefield FoundBy(PlayerId player) => this with { KnownBy = KnownBy | BitOf(player) };

    /// <summary>Everything that a player sees or does must treat such mines as if they were not there.</summary>
    public static bool IsHiddenFrom(EntityRegistry entities, EntityId entity, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(entity, out Minefield mines) &&
            entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner != player && !mines.IsKnownBy(player);
    }

    private static uint BitOf(PlayerId player) => 1u << (int)(player.Value & 31);
}

/// <summary>
/// An engineer walks to wire or mines of an enemy, removes them and goes on with what lies next to them. A squad with an
/// <see cref="AssaultKitState"/> blows up one obstacle of any kind instead.
/// </summary>
/// <param name="Target">The segment to remove next.</param>
/// <param name="Origin">The place of the first one. The engineer stays near it.</param>
/// <param name="StartedAtTick">When the way or the work began.</param>
/// <param name="Meeting">Where the current way ends. Any other way comes from the player.</param>
public readonly record struct ClearObstacleOrder(
    EntityId Target, Vector3 Origin, PlayerId Issuer, SimulationTick SubmittedAtTick, SimulationTick StartedAtTick, Vector3 Meeting, bool Working);

/// <summary>Where completed wire lies.</summary>
public sealed class FieldObstacleMap
{
    public const float WireSpeedScale = .3f;
    private const float CellMeters = 16;
    private readonly Dictionary<(int X, int Z), List<AxisAlignedBounds>> _cells = [];
    private readonly List<AxisAlignedBounds> _wire = [];

    public bool IsEmpty => _wire.Count == 0;

    public bool Contains(Vector3 position)
    {
        if (!_cells.TryGetValue((Cell(position.X), Cell(position.Z)), out List<AxisAlignedBounds>? wire)) return false;
        foreach (AxisAlignedBounds segment in wire)
            if (position.X >= segment.Minimum.X && position.X <= segment.Maximum.X && position.Z >= segment.Minimum.Z && position.Z <= segment.Maximum.Z) return true;
        return false;
    }

    /// <summary>Tracks roll over the wire.</summary>
    public static bool Flattens(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out NavigationAgent agent) && agent.MovementClass is NavigationMovementClass.Tracked or NavigationMovementClass.Heavy;
    }

    internal void Set(List<AxisAlignedBounds> wire)
    {
        if (_wire.SequenceEqual(wire)) return;
        _wire.Clear();
        _wire.AddRange(wire);
        _cells.Clear();
        foreach (AxisAlignedBounds segment in _wire)
            for (int z = Cell(segment.Minimum.Z); z <= Cell(segment.Maximum.Z); z++)
                for (int x = Cell(segment.Minimum.X); x <= Cell(segment.Maximum.X); x++)
                {
                    if (!_cells.TryGetValue((x, z), out List<AxisAlignedBounds>? here)) _cells.Add((x, z), here = []);
                    here.Add(segment);
                }
    }

    private static int Cell(float position) => (int)MathF.Floor(position / CellMeters);
}

public static class ObstacleClearing
{
    /// <summary>Time for one segment.</summary>
    public const uint WireTicks = 3 * FixedTickClock.DefaultTicksPerSecond, MineTicks = 6 * FixedTickClock.DefaultTicksPerSecond;
    /// <summary>The engineer goes on with segments this close to the last one, and stays this close to the first one.</summary>
    public const float NextMeters = 24, LineMeters = 140;

    /// <summary>Wire or mines of another player that this player knows.</summary>
    public static bool CanClear(EntityRegistry entities, EntityId obstacle, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.IsAlive(obstacle) && Fortification.KindOf(entities, obstacle) is FortificationKind.Wire or FortificationKind.Minefield &&
            entities.TryGetComponent(obstacle, out ControllableEntity control) && control.Owner != player && !Minefield.IsHiddenFrom(entities, obstacle, player);
    }

    /// <summary>Walls, weapon positions and bunkers too, but only with a charge. Trenches stop nobody.</summary>
    public static bool CanBreach(EntityRegistry entities, EntityId obstacle, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return CanClear(entities, obstacle, player) || entities.IsAlive(obstacle) && IsSolid(Fortification.KindOf(entities, obstacle)) &&
            entities.TryGetComponent(obstacle, out ControllableEntity control) && control.Owner != player &&
            !(entities.TryGetComponent(obstacle, out HealthState health) && health.IsDepleted);
    }

    public static bool IsSolid(FortificationKind kind) =>
        kind is FortificationKind.Wall or FortificationKind.TankTrap or FortificationKind.WeaponPosition or FortificationKind.Bunker or FortificationKind.AirDefencePosition;

    /// <summary>Whether this unit can open this obstacle.</summary>
    public static bool CanOpen(EntityRegistry entities, EntityId unit, EntityId obstacle, PlayerId player) =>
        IsEngineer(entities, unit) ? CanClear(entities, obstacle, player)
        : entities.HasComponent<AssaultKitState>(unit) ? CanBreach(entities, obstacle, player)
        : entities.HasComponent<MineRoller>(unit) && CanBreach(entities, obstacle, player) &&
            (CanClear(entities, obstacle, player) || MineRoller.CanPush(Fortification.KindOf(entities, obstacle)));

    /// <summary>Time that the unit needs next to the obstacle.</summary>
    public static uint WorkTicks(EntityRegistry entities, EntityId unit, EntityId obstacle)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (entities.HasComponent<MineRoller>(unit)) return IsSolid(Fortification.KindOf(entities, obstacle)) ? MineRoller.WallTicks : MineRoller.MineTicks;
        return entities.TryGetComponent(unit, out AssaultKitState kit) ? kit.ChargeTicks : entities.HasComponent<Minefield>(obstacle) ? MineTicks : WireTicks;
    }

    public static bool IsEngineer(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out UnitIdentity identity) && identity.Roles.Has(UnitRole.Engineer);
    }

    internal static HashSet<EntityId> Order(SimulationContext context, PlayerId owner, ReadOnlySpan<EntityId> units, EntityId obstacle, SimulationTick submittedAt)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        if (!CanBreach(entities, obstacle, owner)) return taken;
        Vector3 origin = entities.GetComponent<WorldTransform>(obstacle).Position;
        foreach (EntityId unit in units)
        {
            if (!entities.IsAlive(unit) || !CanOpen(entities, unit, obstacle, owner) || entities.HasComponent<Passenger>(unit) ||
                !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != owner) continue;
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            VehicleDockingService.Put(entities, unit, new ClearObstacleOrder(obstacle, origin, owner, submittedAt, default, default, false));
            taken.Add(unit);
        }
        return taken;
    }
}

public readonly record struct FieldObstacleMetrics(int Explosions, int Flattened, int Cleared);

/// <summary>Finds mines, sets them off, flattens wire under tracks and lets engineers clear both.</summary>
public sealed class FieldObstacleSystem(
    FieldObstacleMap map, SpatialGridIndex spatialIndex, CombatRuntime combat, HierarchicalNavigationSystem navigation, ITerrainQuery terrain,
    InventoryStore inventories) : ISimulationSystem
{
    private const ulong SightTicks = 10, StepTicks = 2, RetryTicks = 40;
    private const float MinimumSpeed = .5f;
    private readonly List<EntityId> _segments = [], _engineers = [];
    private readonly List<AxisAlignedBounds> _wire = [];
    private readonly HashSet<EntityId> _claimed = [];
    private readonly SpatialQueryBuffer _near = new(64);
    private int _explosions, _flattened, _cleared;

    // After the movement of this tick, so that nobody jumps over a segment.
    public SimulationPhase Phase => SimulationPhase.Movement;

    public FieldObstacleMetrics Metrics => new(_explosions, _flattened, _cleared);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        _segments.Clear();
        _wire.Clear();
        foreach (EntityId entity in entities.Query<Fortification, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            FortificationKind kind = entities.GetComponent<Fortification>(entity).Kind;
            if (kind is not (FortificationKind.Wire or FortificationKind.Minefield)) continue;
            _segments.Add(entity);
            if (kind == FortificationKind.Wire && entities.HasComponent<CompletedBuilding>(entity)) _wire.Add(FieldPlaces.BoundsOf(entities, entity));
        }
        map.Set(_wire);
        if (_segments.Count == 0 && entities.GetComponentCount<ClearObstacleOrder>() == 0) return;

        foreach (EntityId segment in _segments)
        {
            ulong turn = context.Tick.Value + segment.Index;
            bool mines = entities.TryGetComponent(segment, out Minefield field);
            // The player may also find a minefield that is still being laid.
            if (mines && turn % SightTicks == 0) field = LookForMines(entities, segment, field);
            if (turn % StepTicks != 0 || !entities.HasComponent<CompletedBuilding>(segment)) continue;
            if (mines) SetOff(context, segment, field);
            else Flatten(context, segment);
        }

        _engineers.Clear();
        _claimed.Clear();
        foreach (EntityId engineer in entities.Query<ClearObstacleOrder>(QueryIterationOrder.StableByEntityIndex))
        {
            _engineers.Add(engineer);
            _claimed.Add(entities.GetComponent<ClearObstacleOrder>(engineer).Target);
        }
        foreach (EntityId engineer in _engineers) Clear(context, engineer);
    }

    private static bool IsOnGround(EntityRegistry entities, EntityId unit, out PlayerId owner)
    {
        owner = default;
        if (!entities.IsAlive(unit) || entities.HasComponent<Passenger>(unit) || !entities.HasComponent<GroundMovement>(unit) ||
            !entities.TryGetComponent(unit, out ControllableEntity control) || !control.Owner.IsSpecified ||
            !entities.TryGetComponent(unit, out HealthState health) || health.IsDepleted) return false;
        owner = control.Owner;
        return true;
    }

    private Minefield LookForMines(EntityRegistry entities, EntityId segment, Minefield field)
    {
        PlayerId owner = entities.GetComponent<ControllableEntity>(segment).Owner;
        AxisAlignedBounds bounds = FieldPlaces.BoundsOf(entities, segment);
        Minefield before = field;
        spatialIndex.QueryRadius(bounds.Center, Minefield.EngineerSightMeters + 8, _near, new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        foreach (EntityId unit in _near.Results)
        {
            if (!IsOnGround(entities, unit, out PlayerId side) || side == owner || field.IsKnownBy(side)) continue;
            float sight = ObstacleClearing.IsEngineer(entities, unit) ? Minefield.EngineerSightMeters : Minefield.SightMeters;
            if (FieldPlaces.DistanceSquared(bounds, entities.GetComponent<WorldTransform>(unit).Position) <= sight * sight) field = field.FoundBy(side);
        }
        if (field != before) entities.SetComponent(segment, field);
        return field;
    }

    private void SetOff(SimulationContext context, EntityId segment, Minefield field)
    {
        if (field.Remaining <= 0 || context.Tick < field.ReadyAtTick) return;
        EntityRegistry entities = context.Entities;
        PlayerId owner = entities.GetComponent<ControllableEntity>(segment).Owner;
        AxisAlignedBounds bounds = FieldPlaces.BoundsOf(entities, segment);
        if (RollOver(context, segment, field, bounds, owner)) return;
        spatialIndex.QueryAabb(bounds, _near, new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        foreach (EntityId unit in _near.Results)
        {
            // Engineers know where to step, and nobody sets off a mine without moving.
            if (!IsOnGround(entities, unit, out PlayerId side) || side == owner || ObstacleClearing.IsEngineer(entities, unit) || entities.HasComponent<MineRoller>(unit) ||
                !entities.TryGetComponent(unit, out GroundMovementState motion) || motion.Velocity.LengthSquared() < MinimumSpeed * MinimumSpeed) continue;
            bool foot = entities.TryGetComponent(unit, out NavigationAgent agent) && agent.MovementClass == NavigationMovementClass.Infantry;
            Vector3 place = entities.GetComponent<WorldTransform>(unit).Position;
            // Without a source nobody learns who laid the mines, and nobody shoots back at them.
            combat.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, WeaponId.None, place, Vector3.UnitY,
                new DamagePayload(foot ? Minefield.InfantryDamage : Minefield.VehicleDamage));
            _explosions++;
            field = field.FoundBy(side) with { Remaining = field.Remaining - 1, ReadyAtTick = new(context.Tick.Value + Minefield.PauseTicks) };
            entities.SetComponent(segment, field);
            if (field.Remaining == 0) combat.QueueRemoval(segment);
            return;
        }
    }

    /// <summary>The rollers of a tank set off one mine after the other. Whoever follows it finds the segment empty.</summary>
    private bool RollOver(SimulationContext context, EntityId segment, Minefield field, in AxisAlignedBounds bounds, PlayerId owner)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<MineRoller>() == 0) return false;
        float reach = 8 + MineRoller.ReachMeters;
        spatialIndex.QueryAabb(new(bounds.Minimum - new Vector3(reach, 0, reach), bounds.Maximum + new Vector3(reach, 0, reach)), _near,
            new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        foreach (EntityId unit in _near.Results)
        {
            if (!IsOnGround(entities, unit, out PlayerId side) || side == owner || !entities.HasComponent<MineRoller>(unit) ||
                !entities.TryGetComponent(unit, out GroundMovementState motion) || motion.Velocity.LengthSquared() < MinimumSpeed * MinimumSpeed) continue;
            WorldTransform hull = entities.GetComponent<WorldTransform>(unit);
            Vector3 ahead = Vector3.Transform(Vector3.UnitZ, hull.Rotation) * (hull.Scale.Z * .5f + MineRoller.ReachMeters);
            Vector3 place = hull.Position;
            bool rolls = false;
            // From the hull to the rollers, so that no mine is left between them.
            for (int step = 0; step <= 4 && !rolls; step++) rolls = FieldPlaces.DistanceSquared(bounds, place + ahead * (step * .25f)) <= 1;
            if (!rolls) continue;
            combat.RecordImpact(EntityId.Invalid, EntityId.Invalid, EntityId.Invalid, WeaponId.None, bounds.Center);
            _explosions++;
            field = field.FoundBy(side) with { Remaining = field.Remaining - 1, ReadyAtTick = new(context.Tick.Value + MineRoller.PauseTicks) };
            entities.SetComponent(segment, field);
            if (field.Remaining == 0) combat.QueueRemoval(segment);
            return true;
        }
        return false;
    }

    private void Flatten(SimulationContext context, EntityId segment)
    {
        EntityRegistry entities = context.Entities;
        AxisAlignedBounds bounds = FieldPlaces.BoundsOf(entities, segment);
        spatialIndex.QueryAabb(bounds, _near, new SpatialQueryFilter(Mobility: SpatialMobility.Mobile), SpatialQueryOrder.StableEntityId);
        foreach (EntityId unit in _near.Results)
            if (IsOnGround(entities, unit, out _) && FieldObstacleMap.Flattens(entities, unit) &&
                FieldPlaces.DistanceSquared(bounds, entities.GetComponent<WorldTransform>(unit).Position) <= 1)
            {
                combat.QueueRemoval(segment);
                _flattened++;
                return;
            }
    }

    private void Clear(SimulationContext context, EntityId engineer)
    {
        EntityRegistry entities = context.Entities;
        ClearObstacleOrder order = entities.GetComponent<ClearObstacleOrder>(engineer);
        bool begun = order.StartedAtTick != default, travels = TacticalCommandUtilities.TryGetMovementIntent(context, engineer, out MovementOrder way);
        // Every other order of the player goes first.
        if (entities.HasComponent<Passenger>(engineer) || entities.HasComponent<CombatOrderState>(engineer) || entities.HasComponent<MovementGroupMember>(engineer) ||
            travels && (!begun || way.WorldTarget != order.Meeting))
        {
            entities.RemoveComponent<ClearObstacleOrder>(engineer);
            return;
        }
        Vector3 position = entities.GetComponent<WorldTransform>(engineer).Position;
        if (!ObstacleClearing.CanOpen(entities, engineer, order.Target, order.Issuer))
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, engineer);
            travels = false;
            EntityId next = ObstacleClearing.IsEngineer(entities, engineer) ? Next(entities, order, position) : EntityId.Invalid;
            if (!next.IsValid)
            {
                entities.RemoveComponent<ClearObstacleOrder>(engineer);
                return;
            }
            _claimed.Add(next);
            order = order with { Target = next, StartedAtTick = default, Working = false };
            begun = false;
        }
        AxisAlignedBounds bounds = FieldPlaces.BoundsOf(entities, order.Target);
        if (FieldPlaces.DistanceSquared(bounds, position) <= FieldPlaces.WorkMeters * FieldPlaces.WorkMeters)
        {
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, engineer);
            if (!order.Working) order = order with { Working = true, StartedAtTick = context.Tick };
            if (context.Tick.Value >= order.StartedAtTick.Value + ObstacleClearing.WorkTicks(entities, engineer, order.Target))
            {
                if (entities.TryGetComponent(engineer, out AssaultKitState kit))
                {
                    entities.RemoveComponent<ClearObstacleOrder>(engineer);
                    if (!SetOffCharge(entities, engineer, kit, order.Target, bounds.Center)) return;
                    UnitExperienceRules.RecordSupport(entities, engineer, engineer, UnitExperienceRules.ClearingPoints, context.Tick);
                    _cleared++;
                    return;
                }
                bool pushes = entities.HasComponent<MineRoller>(engineer);
                if (pushes && ObstacleClearing.IsSolid(Fortification.KindOf(entities, order.Target)))
                    combat.QueueDamage(engineer, order.Target, EntityId.Invalid, WeaponId.None, bounds.Center, Vector3.UnitY,
                        new DamagePayload(entities.GetComponent<HealthState>(order.Target).Maximum));
                else combat.QueueRemoval(order.Target);
                // It opens one lane and does not go on along the line.
                if (pushes) entities.RemoveComponent<ClearObstacleOrder>(engineer);
                UnitExperienceRules.RecordSupport(entities, engineer, engineer, UnitExperienceRules.ClearingPoints, context.Tick);
                _cleared++;
                if (pushes) return;
            }
        }
        else if (order.Working || !begun || !travels && context.Tick.Value >= order.StartedAtTick.Value + RetryTicks)
        {
            Vector3 meeting = FieldPlaces.Beside(navigation.World.Grid, terrain, bounds, position);
            VehicleDockingService.Put(entities, engineer, new MovementOrder(order.Issuer, meeting, order.SubmittedAtTick, context.Tick));
            order = order with { StartedAtTick = context.Tick, Meeting = meeting, Working = false };
        }
        entities.SetComponent(engineer, order);
    }

    private bool SetOffCharge(EntityRegistry entities, EntityId unit, in AssaultKitState kit, EntityId obstacle, Vector3 place)
    {
        if (kit.ChargeAmmunition > 0 && (!entities.TryGetComponent(unit, out AmmunitionState ammunition) ||
            !AmmunitionConsumption.TryConsume(inventories, ammunition, kit.ChargeAmmunition))) return false;
        // The burst looks and sounds like that of a grenade.
        combat.RecordImpact(unit, EntityId.Invalid, EntityId.Invalid, kit.Grenade, place);
        if (ObstacleClearing.IsSolid(Fortification.KindOf(entities, obstacle)))
            combat.QueueDamage(unit, obstacle, EntityId.Invalid, WeaponId.None, place, Vector3.UnitY, new DamagePayload(kit.ChargeDamage));
        else combat.QueueRemoval(obstacle);
        return true;
    }

    private EntityId Next(EntityRegistry entities, in ClearObstacleOrder order, Vector3 position)
    {
        EntityId best = EntityId.Invalid;
        float shortest = ObstacleClearing.NextMeters * ObstacleClearing.NextMeters;
        foreach (EntityId segment in _segments)
        {
            if (_claimed.Contains(segment) || !ObstacleClearing.CanClear(entities, segment, order.Issuer) ||
                FieldPlaces.Flat(entities.GetComponent<WorldTransform>(segment).Position - order.Origin).LengthSquared() > ObstacleClearing.LineMeters * ObstacleClearing.LineMeters) continue;
            float distance = FieldPlaces.DistanceSquared(FieldPlaces.BoundsOf(entities, segment), position);
            if (distance < shortest) (shortest, best) = (distance, segment);
        }
        return best;
    }
}

/// <summary>Where units stand while they work on a field defence.</summary>
internal static class FieldPlaces
{
    public const float WorkMeters = 4;

    public static AxisAlignedBounds BoundsOf(EntityRegistry entities, EntityId entity) =>
        entities.GetComponent<SpatialPresence>(entity).CreateEntry(entity, entities.GetComponent<WorldTransform>(entity)).Bounds;

    /// <summary>The nearest free ground at the edge of the segment.</summary>
    public static Vector3 Beside(NavigationGrid grid, ITerrainQuery terrain, in AxisAlignedBounds bounds, Vector3 from)
    {
        const float gap = 2.5f;
        Vector3 near = Vector3.Clamp(from, bounds.Minimum, bounds.Maximum), center = bounds.Center;
        bool alongX = bounds.Maximum.X - bounds.Minimum.X >= bounds.Maximum.Z - bounds.Minimum.Z;
        Vector3 across = alongX ? new(0, 0, (bounds.Maximum.Z - bounds.Minimum.Z) * .5f + gap) : new((bounds.Maximum.X - bounds.Minimum.X) * .5f + gap, 0, 0);
        if (Vector3.Dot(from - center, across) < 0) across = -across;
        Vector3 along = alongX ? new(near.X, 0, center.Z) : new(center.X, 0, near.Z), middle = new(center.X, 0, center.Z);
        foreach (Vector3 place in (ReadOnlySpan<Vector3>)[along + across, middle + across, along - across, middle - across])
            if (terrain.TrySampleHeight(place.X, place.Z, out float height) &&
                grid.IsOpenGround(place with { Y = height }, NavigationCapabilities.For(NavigationMovementClass.Infantry))) return place with { Y = height };
        return center;
    }

    public static float DistanceSquared(in AxisAlignedBounds bounds, Vector3 position) => Flat(position - Vector3.Clamp(position, bounds.Minimum, bounds.Maximum)).LengthSquared();

    public static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
