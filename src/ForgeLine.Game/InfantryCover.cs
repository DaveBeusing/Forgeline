using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Set by the player on infantry that must not look for cover by itself.</summary>
public readonly record struct StayInPlace(SimulationTick Since);

public enum CoverReactionStatus : byte { Moving = 0, InCover = 1, NoCover = 2 }

/// <summary>
/// What an idle squad did when it came under fire. It stays until the next order, so the squad never moves
/// farther than <see cref="InfantryCoverSystem.RadiusMeters"/> from the place it was left at.
/// </summary>
public readonly record struct CoverReaction(
    Vector3 Anchor, Vector3 Spot, CoverReactionStatus Status, SimulationTick ChangedAt);

public readonly record struct InfantryCoverMetrics(int Evaluated, int Moving, int InCover, ulong TotalMoves);

/// <summary>
/// Moves infantry without an order into free cover nearby when it comes under fire. Every order and
/// <see cref="StayInPlace"/> win over it. Players and computer opponents follow the same rule.
/// </summary>
public sealed class InfantryCoverSystem(
    ITerrainQuery terrain, CoverMap cover, HierarchicalNavigationSystem navigation, SpatialGridIndex spatialIndex)
    : ISimulationSystem
{
    public const float RadiusMeters = 30;

    /// <summary>From this distance on squads hide from a ground-attack aircraft that comes towards them.</summary>
    public const float RaidMeters = 600;

    /// <summary>Distance between two spots, so that squads in the same cover do not stand on each other.</summary>
    public const float SpotSpacingMeters = 6;

    /// <summary>Squads that search in one tick. The others follow in the next ticks.</summary>
    public const int MaximumSearchesPerTick = 32;

    /// <summary>A squad does not run this far or farther toward the fire to reach cover.</summary>
    public const float MaximumAdvanceMeters = 5;

    private const int ReactionTicks = 2 * FixedTickClock.DefaultTicksPerSecond;
    private const int RetryTicks = 5 * FixedTickClock.DefaultTicksPerSecond;
    private const int MaximumTravelTicks = 30 * FixedTickClock.DefaultTicksPerSecond;
    private const ulong RaidTicks = 2 * FixedTickClock.DefaultTicksPerSecond;
    private const float EdgeMarginMeters = 2;
    private const float PathStepMeters = 4;
    private readonly List<EntityId> _units = [];
    private readonly List<(EntityId Unit, FactionId Side, Vector3 Place, Vector2 Velocity)> _raiders = [];
    private readonly HashSet<EntityId> _repairing = [];
    private readonly HashSet<(int X, int Z)> _taken = [];
    private readonly List<(float Distance, Vector3 Spot)> _spots = [];
    private readonly List<CoverSpot> _nearbyCover = [];
    private readonly SpatialQueryBuffer _nearby = new();
    private readonly bool _mapHasCover = cover.Areas.Areas.Any(area => area.InfantryDamageMultiplier < 1);
    private ulong _totalMoves;

    /// <summary>What a side knows about aircraft that attack ground targets. Without it nobody hides from them.</summary>
    internal FactionIntelligenceStore? Intelligence { get; init; }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public InfantryCoverMetrics Metrics { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_mapHasCover && cover.Built.Count == 0 && cover.SpotCount == 0 && context.Entities.GetComponentCount<CoverReaction>() == 0) return;
        EntityRegistry entities = context.Entities;
        int moving = 0, inCover = 0, evaluated = 0;
        _taken.Clear();
        _repairing.Clear();
        foreach (EntityId bridge in entities.Query<BridgeRepairWork>(QueryIterationOrder.StableByEntityIndex))
            _repairing.Add(entities.GetComponent<BridgeRepairWork>(bridge).Engineer);

        _units.Clear();
        foreach (EntityId unit in entities.Query<CoverReaction>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
        foreach (EntityId unit in _units)
        {
            if (Continue(context, unit) is not { } reaction) continue;
            if (reaction.Status == CoverReactionStatus.NoCover) continue;
            _taken.Add(Cell(reaction.Spot));
            if (reaction.Status == CoverReactionStatus.Moving) moving++; else inCover++;
        }

        _units.Clear();
        foreach (EntityId unit in entities.Query<SuppressionProfile, SuppressionState>(QueryIterationOrder.StableByEntityIndex))
        {
            SuppressionState state = entities.GetComponent<SuppressionState>(unit);
            if (state.LastImpactTick.Value > 0 && state.Level != SuppressionLevel.Pinned &&
                context.Tick.Value - state.LastImpactTick.Value <= ReactionTicks) _units.Add(unit);
        }
        AddRaided(context);
        foreach (EntityId unit in _units)
        {
            if (!MaySearch(context, unit, out CoverReaction? previous)) continue;
            if (evaluated++ == MaximumSearchesPerTick) break;
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position, anchor = previous?.Anchor ?? position;
            if (!TryFindSpot(entities, unit, position, anchor, out Vector3 spot))
            {
                Put(entities, unit, new(anchor, position, CoverReactionStatus.NoCover, context.Tick));
                continue;
            }
            // A finished attack move would pull the squad back to its destination.
            MoveEntitiesCommand.ClearCombatIntent(context, unit);
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.AddComponent(unit, new MovementOrder(entities.GetComponent<ControllableEntity>(unit).Owner, spot, context.Tick, context.Tick));
            Put(entities, unit, new(anchor, spot, CoverReactionStatus.Moving, context.Tick));
            _taken.Add(Cell(spot));
            _totalMoves++;
            moving++;
        }
        Metrics = new(Math.Min(evaluated, MaximumSearchesPerTick), moving, inCover, _totalMoves);
    }

    /// <summary>Squads that know of a ground-attack aircraft on its way to them do not wait for the first bomb.</summary>
    private void AddRaided(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        if (Intelligence is null || entities.GetComponentCount<AircraftPayload>() == 0) return;
        _raiders.Clear();
        foreach (EntityId raider in entities.Query<AircraftPayload, AirMovementState>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<AirMovementState>(raider) is { IsAirborne: true } flight && entities.TryGetComponent(raider, out Combatant side))
                _raiders.Add((raider, side.Faction, entities.GetComponent<WorldTransform>(raider).Position, Flat(flight.Velocity)));
        if (_raiders.Count == 0) return;
        foreach (EntityId unit in entities.Query<SuppressionProfile, SuppressionState>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(unit, out Combatant own) || !entities.TryGetComponent(unit, out WorldTransform pose) || entities.GetComponent<SuppressionState>(unit).Level == SuppressionLevel.Pinned) continue;
            foreach ((EntityId raider, FactionId side, Vector3 place, Vector2 velocity) in _raiders)
            {
                Vector2 way = Flat(pose.Position - place);
                if (side == own.Faction || way.LengthSquared() > RaidMeters * RaidMeters || Vector2.Dot(way, velocity) <= 0 ||
                    !Intelligence.TryGetContact(own.Faction, IntelligenceContactKey.FromEntity(raider), out IntelligenceContact contact) || context.Tick.Value > contact.LastSeenTick.Value + RaidTicks) continue;
                if (!_units.Contains(unit)) _units.Add(unit);
                break;
            }
        }
    }

    /// <summary>Ends a run into cover that is under way. Used when the player tells the unit to stay.</summary>
    internal static void Cancel(SimulationContext context, EntityId unit)
    {
        if (!context.Entities.TryGetComponent(unit, out CoverReaction reaction)) return;
        if (reaction.Status == CoverReactionStatus.Moving && IsOwnMove(context, unit, reaction))
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
        context.Entities.RemoveComponent<CoverReaction>(unit);
    }

    private CoverReaction? Continue(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        CoverReaction reaction = entities.GetComponent<CoverReaction>(unit);
        bool travels = reaction.Status == CoverReactionStatus.Moving && IsOwnMove(context, unit, reaction);
        if (HasOrder(context, unit, ignoreMovement: travels))
        {
            // The newer order already replaced the movement or the unit has to give it up now.
            if (travels) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<CoverReaction>(unit);
            return null;
        }
        if (reaction.Status != CoverReactionStatus.Moving) return reaction;
        if (travels && context.Tick.Value - reaction.ChangedAt.Value < MaximumTravelTicks) return reaction;
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        bool covered = cover.ProtectionAt(entities.GetComponent<WorldTransform>(unit).Position).DamageMultiplier < 1;
        reaction = reaction with { Status = covered ? CoverReactionStatus.InCover : CoverReactionStatus.NoCover, ChangedAt = context.Tick };
        entities.SetComponent(unit, reaction);
        return reaction;
    }

    private bool MaySearch(SimulationContext context, EntityId unit, out CoverReaction? previous)
    {
        EntityRegistry entities = context.Entities;
        previous = entities.TryGetComponent(unit, out CoverReaction reaction) ? reaction : null;
        if (previous is { } known && (known.Status == CoverReactionStatus.Moving ||
            context.Tick.Value - known.ChangedAt.Value < RetryTicks)) return false;
        if (!entities.TryGetComponent(unit, out WorldTransform pose) || !entities.HasComponent<GroundMovement>(unit) ||
            !entities.HasComponent<NavigationAgent>(unit) ||
            !entities.TryGetComponent(unit, out ControllableEntity control) || !control.IsControllable ||
            entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted ||
            HasOrder(context, unit, ignoreMovement: false)) return false;
        // A wall on the wrong side does not count, so a squad that is flanked looks for a better place.
        return IsCoverNear(pose.Position) &&
            cover.ProtectionAt(pose.Position, entities.GetComponent<SuppressionState>(unit).FireDirection).DamageMultiplier >= 1;
    }

    private bool HasOrder(SimulationContext context, EntityId unit, bool ignoreMovement)
    {
        EntityRegistry entities = context.Entities;
        if (entities.TryGetComponent(unit, out CombatOrderState order) && !IsDone(entities, unit, order.Kind)) return true;
        return entities.HasComponent<Garrison>(unit) || entities.HasComponent<Passenger>(unit) || entities.HasComponent<BoardOrder>(unit) || entities.HasComponent<ReinforceOrder>(unit) || entities.HasComponent<ClearObstacleOrder>(unit) || entities.HasComponent<RecoverWreckOrder>(unit) || entities.HasComponent<FieldWorkOrder>(unit) || entities.HasComponent<GarrisonOrder>(unit) || entities.HasComponent<StayInPlace>(unit) || entities.HasComponent<MovementGroupMember>(unit) ||
            entities.HasComponent<QueuedUnitOrders>(unit) || entities.HasComponent<ResupplyOrder>(unit) ||
            entities.HasComponent<RetreatRecoveryState>(unit) || _repairing.Contains(unit) ||
            !ignoreMovement && TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _);
    }

    // A stopped unit and one whose attack is over are idle. A place to hold or to retreat to stays an order.
    private static bool IsDone(EntityRegistry entities, EntityId unit, CombatOrderKind order) => order == CombatOrderKind.Stop ||
        order is CombatOrderKind.Attack or CombatOrderKind.AttackMove && entities.TryGetComponent(unit, out TacticalCombatState combat) &&
        combat.Status is CombatOrderStatus.Complete or CombatOrderStatus.Cancelled;

    private static bool IsOwnMove(SimulationContext context, EntityId unit, in CoverReaction reaction) =>
        TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder order) &&
        order.WorldTarget == reaction.Spot && order.AcceptedAtTick == reaction.ChangedAt;

    private bool IsCoverNear(Vector3 position)
    {
        foreach (TacticalAreaDefinition area in cover.Areas.Areas)
            if (area.InfantryDamageMultiplier < 1 && IsWithinRadius(area.Bounds, position)) return true;
        foreach (BuiltCover trench in cover.Built)
            if (IsWithinRadius(trench.Bounds, position)) return true;
        if (cover.Areas.Woods?.IsNear(position.X, position.Z, RadiusMeters) == true) return true;
        cover.FindSpots(position, RadiusMeters, _nearbyCover);
        return _nearbyCover.Count > 0;
    }

    private static bool IsWithinRadius(in AxisAlignedBounds bounds, Vector3 position)
    {
        float x = position.X - Math.Clamp(position.X, bounds.Minimum.X, bounds.Maximum.X);
        float z = position.Z - Math.Clamp(position.Z, bounds.Minimum.Z, bounds.Maximum.Z);
        return x * x + z * z <= RadiusMeters * RadiusMeters;
    }

    private bool TryFindSpot(EntityRegistry entities, EntityId unit, Vector3 position, Vector3 anchor, out Vector3 spot)
    {
        Vector3 fire = entities.GetComponent<SuppressionState>(unit).FireDirection;
        GroundMovement movement = entities.GetComponent<GroundMovement>(unit);
        NavigationCapabilities capabilities = entities.GetComponent<NavigationAgent>(unit).Capabilities;
        (int minimumX, int minimumZ) = Cell(anchor - new Vector3(RadiusMeters));
        (int maximumX, int maximumZ) = Cell(anchor + new Vector3(RadiusMeters));
        _spots.Clear();
        for (int z = minimumZ; z <= maximumZ; z++)
            for (int x = minimumX; x <= maximumX; x++)
            {
                Vector3 candidate = new(x * SpotSpacingMeters, position.Y, z * SpotSpacingMeters);
                if (Flat(candidate - anchor).LengthSquared() > RadiusMeters * RadiusMeters || _taken.Contains((x, z))) continue;
                Vector2 travel = Flat(candidate - position);
                float distance = travel.Length();
                if (distance < .01f || Vector2.Dot(travel, Flat(fire)) < -MaximumAdvanceMeters) continue;
                // The near edge must be covered too, because a unit stops a little before its target.
                Vector2 back = travel / distance * EdgeMarginMeters;
                if (cover.ProtectionAllAround(candidate).DamageMultiplier >= 1 ||
                    cover.ProtectionAllAround(candidate - new Vector3(back.X, 0, back.Y)).DamageMultiplier >= 1) continue;
                _spots.Add((distance, candidate));
            }
        AddTrenchSpots(position, anchor, fire);
        AddDerivedSpots(position, anchor, fire);
        _spots.Sort(static (left, right) => (left.Distance, left.Spot.X, left.Spot.Z).CompareTo((right.Distance, right.Spot.X, right.Spot.Z)));
        foreach ((float distance, Vector3 candidate) in _spots)
        {
            spot = candidate;
            if (!terrain.TrySampleHeight(spot.X, spot.Z, out spot.Y) || !IsDirect(navigation.World.Grid, position, spot, distance, capabilities) ||
                IsOccupied(entities, unit, spot, movement.SeparationRadius)) continue;
            return true;
        }
        spot = default;
        return false;
    }

    // Trenches are too narrow for the regular spots. Each segment has room for one squad at its centre.
    private void AddTrenchSpots(Vector3 position, Vector3 anchor, Vector3 fire)
    {
        foreach (BuiltCover trench in cover.Built)
        {
            Vector3 center = trench.Bounds.Center with { Y = position.Y };
            if (Flat(center - anchor).LengthSquared() > RadiusMeters * RadiusMeters || _taken.Contains(Cell(center))) continue;
            Vector2 travel = Flat(center - position);
            float distance = travel.Length();
            if (distance < .01f || Vector2.Dot(travel, Flat(fire)) < -MaximumAdvanceMeters) continue;
            _spots.Add((distance, center));
        }
    }

    // Beside walls, wrecks and trees and in craters, as long as they stand between the squad and the fire.
    private void AddDerivedSpots(Vector3 position, Vector3 anchor, Vector3 fire)
    {
        Vector2 flight = Flat(fire);
        bool known = flight.LengthSquared() > 1e-6f;
        if (known) flight = Vector2.Normalize(flight);
        cover.FindSpots(anchor, RadiusMeters, _nearbyCover);
        foreach (CoverSpot found in _nearbyCover)
        {
            Vector3 place = found.Position with { Y = position.Y };
            if (known && !found.Stops(flight) || _taken.Contains(Cell(place))) continue;
            Vector2 travel = Flat(place - position);
            float distance = travel.Length();
            if (distance < .01f || Vector2.Dot(travel, Flat(fire)) < -MaximumAdvanceMeters) continue;
            _spots.Add((distance, place));
        }
    }

    // A detour would leave the squad in the open for longer than cover is worth.
    internal static bool IsDirect(NavigationGrid grid, Vector3 start, Vector3 end, float distance, in NavigationCapabilities capabilities)
    {
        if (!grid.TryWorldToCell(start, out NavigationCellCoordinate previous)) return false;
        // Beside a house the cells are blocked, but there is room on foot.
        bool open = grid.IsOpenGround(end, capabilities) && grid.IsOpenLine(start, end);
        int steps = Math.Max(1, (int)MathF.Ceiling(distance / PathStepMeters));
        for (int step = 1; step <= steps; step++)
        {
            if (!grid.TryWorldToCell(Vector3.Lerp(start, end, step / (float)steps), out NavigationCellCoordinate cell) ||
                !(open ? grid.GetCell(cell).HasTerrain && grid.GetCell(cell).SlopeDegrees <= capabilities.MaximumSlopeDegrees
                    : grid.IsTraversable(cell, capabilities)) || !grid.CanCross(previous, cell, capabilities)) return false;
            previous = cell;
        }
        return true;
    }

    private bool IsOccupied(EntityRegistry entities, EntityId unit, Vector3 spot, float radius)
    {
        var reach = new Vector3(MathF.Max(radius, 1), 8, MathF.Max(radius, 1));
        spatialIndex.QueryAabb(new AxisAlignedBounds(spot - reach, spot + reach), _nearby, order: SpatialQueryOrder.StableEntityId);
        foreach (EntityId other in _nearby.Results)
            if (other != unit && entities.IsAlive(other) && entities.HasComponent<ControllableEntity>(other) &&
                Fortification.KindOf(entities, other) is not (FortificationKind.Trench or FortificationKind.Minefield)) return true;
        return false;
    }

    private static (int X, int Z) Cell(Vector3 position) =>
        ((int)MathF.Round(position.X / SpotSpacingMeters), (int)MathF.Round(position.Z / SpotSpacingMeters));

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    private static void Put(EntityRegistry entities, EntityId unit, in CoverReaction reaction)
    {
        if (entities.HasComponent<CoverReaction>(unit)) entities.SetComponent(unit, reaction);
        else entities.AddComponent(unit, reaction);
    }
}
