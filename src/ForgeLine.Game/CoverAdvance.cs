using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>How infantry goes to the destination of an attack move.</summary>
public enum AdvanceBehaviour : byte
{
    /// <summary>The formation stops for enemies. Squads in the open run to cover close by and fire from there.</summary>
    Balanced = 0,
    /// <summary>Straight to the destination, firing on the move.</summary>
    Fast = 1,
    /// <summary>Like balanced, but squads go farther for cover and lay smoke when they are fired at in the open.</summary>
    Careful = 2
}

/// <summary>Set by the player. Infantry without it is balanced.</summary>
public readonly record struct AdvanceStyle(AdvanceBehaviour Behaviour);

public enum CoverAdvanceStatus : byte
{
    /// <summary>Stays at the spot and fires.</summary>
    Firing = 0,
    Running = 1,
    /// <summary>Runs back to its last cover, because it was nearly pinned.</summary>
    FallingBack = 2,
    /// <summary>Got no farther for a minute, so it goes straight on until the next order.</summary>
    Straight = 3,
    /// <summary>Has nothing to shoot at and keeps its place in the formation.</summary>
    InFormation = 4
}

/// <summary>A squad that advances in short stages. It exists while enemies are near and stays part of its formation.</summary>
/// <param name="Spot">End of the stage under way, or where the squad fires from.</param>
/// <param name="LastCover">The cover that it left last. The same as the spot if there is none.</param>
/// <param name="ContactAt">When the group last knew an enemy in range or was shot at.</param>
/// <param name="Threat">Where the enemy is, as far as the group knows.</param>
/// <param name="Progress">Longest way along the route so far in metres.</param>
public readonly record struct CoverAdvance(Vector3 Spot, Vector3 LastCover, CoverAdvanceStatus Status, SimulationTick ChangedAt,
    SimulationTick ContactAt, Vector3 Threat, float Progress, SimulationTick ProgressAt, SimulationTick SmokeReadyAt)
{
    public bool Leads => Status is not CoverAdvanceStatus.Straight and not CoverAdvanceStatus.InFormation;
    public bool Moves => Status is CoverAdvanceStatus.Running or CoverAdvanceStatus.FallingBack;
}

public readonly record struct CoverAdvanceMetrics(int Squads, int Moving, int Searches, ulong TotalStages, ulong TotalRetreats);

/// <summary>
/// Leads infantry on an attack move into cover while enemies are near. The stages stay close to the shared route of the
/// group, so no stage needs a route of its own. Whoever has a target fires while the others go on in formation.
/// </summary>
public sealed class CoverAdvanceSystem(
    CoverMap cover, HierarchicalNavigationSystem navigation, ITerrainQuery terrain, WeaponCatalog weapons) : ISimulationSystem
{
    public const int MaximumSearchesPerTick = 32;
    /// <summary>Squads never leave the route farther than this.</summary>
    public const float CorridorMeters = 30;
    /// <summary>How far a squad runs for cover. One enemy squad needs about four seconds to destroy another one in the open, so longer ways cost more than cover saves.</summary>
    public const float BalancedStageMeters = 10, CarefulStageMeters = 15;
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private const int ContactTicks = 8 * Second, UnderFireTicks = 4 * Second, LongestRunTicks = 20 * Second;
    private const int GiveUpTicks = 60 * Second, SmokeTicks = 45 * Second;
    // Closer to the enemy than this nobody looks for the next cover.
    private const float ClosestMeters = 30, FinishMeters = 15, ArrivalMeters = 1.6f, SmokeMeters = 18;
    private const float SpotSpacingMeters = 6;
    // A squad is pinned at .75.
    private const double NearlyPinned = .6, CalmEnough = .45;

    private readonly Dictionary<EntityId, List<EntityId>> _groups = [];
    private readonly List<EntityId> _order = [], _ended = [], _alone = [];
    private readonly HashSet<(int, int)> _taken = [];
    private readonly List<CoverSpot> _spots = [];
    private readonly List<Vector3> _way = [];
    private float[] _along = new float[64];
    private ulong _stages, _retreats, _rotation;

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public CoverAdvanceMetrics Metrics { get; private set; }

    public static AdvanceBehaviour BehaviourOf(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.TryGetComponent(unit, out AdvanceStyle style) ? style.Behaviour : AdvanceBehaviour.Balanced;
    }

    /// <summary>The squad fires on the move instead of stopping: on its way into cover, or because the player wants it to be fast.</summary>
    internal static bool KeepsMoving(EntityRegistry entities, EntityId unit) =>
        entities.HasComponent<DrivingGun>(unit) || entities.TryGetComponent(unit, out CoverAdvance advance) && advance.Moves || entities.TryGetComponent(unit, out AdvanceStyle style) && style.Behaviour == AdvanceBehaviour.Fast;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        foreach (List<EntityId> members in _groups.Values) members.Clear();
        _order.Clear();
        _ended.Clear();
        _taken.Clear();
        foreach (EntityId unit in entities.Query<CoverAdvance>(QueryIterationOrder.StableByEntityIndex))
            if (Advances(entities, unit)) _taken.Add(Cell(entities.GetComponent<CoverAdvance>(unit).Spot));
            else _ended.Add(unit);
        foreach (EntityId unit in _ended) entities.RemoveComponent<CoverAdvance>(unit);
        RouteSingleSquads(context);
        foreach (EntityId unit in entities.Query<CombatOrderState, MovementGroupMember>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!Advances(entities, unit)) continue;
            EntityId group = entities.GetComponent<MovementGroupMember>(unit).Group;
            if (!_groups.TryGetValue(group, out List<EntityId>? members)) _groups.Add(group, members = []);
            if (members.Count == 0) _order.Add(group);
            members.Add(unit);
        }
        int squads = 0, moving = 0, searches = 0;
        // Another group is the first one in the next tick, so that everybody gets a search.
        for (int i = 0; i < _order.Count; i++)
            Lead(context, _groups[_order[(int)((_rotation + (ulong)i) % (ulong)_order.Count)]], ref squads, ref moving, ref searches);
        if (searches >= MaximumSearchesPerTick) _rotation++;
        if (_groups.Count > _order.Count * 2 + 16)
            foreach (EntityId group in _groups.Keys.Where(group => _groups[group].Count == 0).ToArray()) _groups.Remove(group);
        Metrics = new(squads, moving, Math.Min(searches, MaximumSearchesPerTick), _stages, _retreats);
    }

    /// <summary>A squad on its own walks without a shared route until it meets an enemy. Only its stages from cover to cover need one.</summary>
    private void RouteSingleSquads(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        _alone.Clear();
        foreach (EntityId unit in entities.Query<CombatOrderState, MovementOrder>(QueryIterationOrder.StableByEntityIndex))
            if (MayAdvance(entities, unit) && !entities.HasComponent<MovementGroupMember>(unit) && entities.HasComponent<NavigationAgent>(unit) &&
                entities.GetComponent<CombatOrderState>(unit) is var order && !entities.HasComponent<StalledUnitDetour>(unit) &&
                Vector2.Distance(Flat(entities.GetComponent<WorldTransform>(unit).Position), Flat(order.Destination)) >= FinishMeters &&
                (HasTarget(entities, unit) || IsUnderFire(context, unit, out _))) _alone.Add(unit);
        foreach (EntityId unit in _alone)
        {
            CombatOrderState order = entities.GetComponent<CombatOrderState>(unit);
            MoveEntitiesCommand.CreateMovementGroup(context, [unit], order.Destination, order.Issuer, order.Formation, order.SubmittedAtTick);
        }
    }

    private static bool Advances(EntityRegistry entities, EntityId unit) =>
        MayAdvance(entities, unit) && entities.TryGetComponent(unit, out MovementGroupMember member) && entities.IsAlive(member.Group) &&
        entities.HasComponent<MovementGroupRoute>(member.Group);

    private static bool MayAdvance(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind == CombatOrderKind.AttackMove &&
        !(entities.TryGetComponent(unit, out TacticalCombatState state) && state.Status is CombatOrderStatus.Complete or CombatOrderStatus.Cancelled) &&
        entities.HasComponent<SuppressionProfile>(unit) && entities.HasComponent<WeaponState>(unit) && entities.HasComponent<WorldTransform>(unit) &&
        // A crew with a weapon to set up covers the others from where it first sees an enemy.
        !entities.HasComponent<WeaponSetupState>(unit) && !entities.HasComponent<ResupplyOrder>(unit) && !entities.HasComponent<Garrison>(unit) &&
        !(entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) &&
        BehaviourOf(entities, unit) != AdvanceBehaviour.Fast;

    private void Lead(SimulationContext context, List<EntityId> members, ref int squads, ref int moving, ref int searches)
    {
        EntityRegistry entities = context.Entities;
        MovementGroupRoute route = entities.GetComponent<MovementGroupRoute>(entities.GetComponent<MovementGroupMember>(members[0]).Group);
        if (route.Path.Waypoints.Count == 0) return;
        bool contact = FindThreat(context, members, out Vector3 threat);
        if (!contact && !members.Exists(entities.HasComponent<CoverAdvance>)) return;
        // The waypoints begin after the place where the group started.
        List<Vector3> way = _way;
        way.Clear();
        if (route.Path.RefinedCells.Count > 0) way.Add(navigation.World.Grid.GetCellCenter(route.Path.RefinedCells[0]));
        way.AddRange(route.Path.Waypoints);
        if (_along.Length < way.Count) _along = new float[way.Count * 2];
        for (int i = 1; i < way.Count; i++) _along[i] = _along[i - 1] + Vector2.Distance(Flat(way[i - 1]), Flat(way[i]));

        ulong now = context.Tick.Value;
        foreach (EntityId unit in members)
        {
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            float along = AlongOf(way, position, out _);
            bool known = entities.TryGetComponent(unit, out CoverAdvance advance);
            if (!known)
            {
                if (!contact || _along[way.Count - 1] - along < FinishMeters) continue;
                advance = new(position, position, CoverAdvanceStatus.Firing, context.Tick, context.Tick, threat, along, context.Tick, context.Tick);
            }
            if (contact) advance = advance with { ContactAt = context.Tick, Threat = threat };
            // Without enemies, and for the last steps, the formation leads again.
            if (now - advance.ContactAt.Value > ContactTicks && !advance.Moves || _along[way.Count - 1] - along < FinishMeters)
            {
                if (known) entities.RemoveComponent<CoverAdvance>(unit);
                continue;
            }
            if (along > advance.Progress + 3) advance = advance with { Progress = along, ProgressAt = context.Tick };
            if (HasTarget(entities, unit)) advance = advance with { ProgressAt = context.Tick };
            else if (advance.Leads && now - advance.ProgressAt.Value > GiveUpTicks) advance = advance with { Status = CoverAdvanceStatus.Straight, ChangedAt = context.Tick };
            if (advance.Status != CoverAdvanceStatus.Straight)
            {
                Step(context, unit, ref advance, position, along, way, members.Exists(member => HasTarget(entities, member)), ref searches);
                squads++;
                if (advance.Moves) moving++;
            }
            if (known) entities.SetComponent(unit, advance); else entities.AddComponent(unit, advance);
        }
    }

    private void Step(SimulationContext context, EntityId unit, ref CoverAdvance advance, Vector3 position, float along, IReadOnlyList<Vector3> way,
        bool engaged, ref int searches)
    {
        EntityRegistry entities = context.Entities;
        ulong since = context.Tick.Value - advance.ChangedAt.Value;
        SuppressionState suppression = entities.TryGetComponent(unit, out SuppressionState state) ? state : default;
        Vector3 flight = Flight(position, advance.Threat);
        bool covered = cover.ProtectionAt(position, flight).DamageMultiplier < 1;
        if (covered) advance = advance with { LastCover = position };
        if (advance.Moves)
        {
            float left = Vector2.Distance(Flat(position), Flat(advance.Spot));
            bool stuck = entities.TryGetComponent(unit, out GroundMovementState movement) && movement.Status == GroundMovementStatus.Stuck && since > Second;
            if (left <= ArrivalMeters || stuck || since > LongestRunTicks)
                advance = advance with { Spot = position, Status = CoverAdvanceStatus.Firing, ChangedAt = context.Tick };
            else if (advance.Status == CoverAdvanceStatus.Running) FallBack(ref advance, left);
            return;
        }

        bool careful = BehaviourOf(entities, unit) == AdvanceBehaviour.Careful, shaken = suppression.Value >= CalmEnough;
        if (!HasTarget(entities, unit) && !(covered && shaken))
        {
            // Nobody to shoot at, so the squad comes up with its formation. Smoke hides it as long as nobody in the group sees who fires.
            if (advance.Leads) advance = advance with { Status = CoverAdvanceStatus.InFormation, Spot = position, ChangedAt = context.Tick };
            if (careful && !covered && !engaged && context.Tick == advance.ContactAt && suppression.Value > 0 && advance.SmokeReadyAt <= context.Tick)
            {
                SmokeSystem.Create(context, position - flight * SmokeMeters, SmokeLauncher.CloudRadiusMeters, SmokeLauncher.DurationTicks);
                advance = advance with { SmokeReadyAt = new(context.Tick.Value + SmokeTicks) };
            }
            return;
        }
        if (!advance.Leads) advance = advance with { Status = CoverAdvanceStatus.Firing, Spot = position, ChangedAt = context.Tick };
        if (covered || shaken || searches >= MaximumSearchesPerTick || since > 0 && since < Second) return;
        float range = weapons.TryGet(entities.GetComponent<WeaponState>(unit).WeaponId, out WeaponDefinition? weapon) && weapon is not null ? weapon.RangeMeters : 100;
        searches++;
        if (FindCover(way, position, along, advance.Threat, range, careful ? CarefulStageMeters : BalancedStageMeters, entities.GetComponent<NavigationAgent>(unit).Capabilities, out Vector3 spot))
        {
            _taken.Add(Cell(spot));
            advance = advance with { Spot = spot, Status = CoverAdvanceStatus.Running, ChangedAt = context.Tick };
            _stages++;
        }

        // Nearly pinned in the open, the squad returns to the cover that it came from.
        bool FallBack(ref CoverAdvance stage, float farthest)
        {
            float back = Vector2.Distance(Flat(position), Flat(stage.LastCover));
            if (suppression.Value < NearlyPinned || covered || back <= ArrivalMeters || back >= farthest ||
                !InfantryCoverSystem.IsDirect(navigation.World.Grid, position, stage.LastCover, back, entities.GetComponent<NavigationAgent>(unit).Capabilities)) return false;
            stage = stage with { Spot = stage.LastCover, Status = CoverAdvanceStatus.FallingBack, ChangedAt = context.Tick };
            _retreats++;
            return true;
        }
    }

    /// <summary>The nearest cover from which the squad still reaches the enemy.</summary>
    private bool FindCover(IReadOnlyList<Vector3> way, Vector3 position, float along, Vector3 threat, float range, float reach, in NavigationCapabilities feet, out Vector3 spot)
    {
        cover.FindSpots(position, reach, _spots);
        float best = float.MinValue;
        spot = default;
        foreach (CoverSpot found in _spots)
        {
            Vector3 place = found.Position;
            float distance = Vector2.Distance(Flat(place), Flat(position)), toThreat = Vector2.Distance(Flat(place), Flat(threat));
            if (distance is < 1 || distance > reach || toThreat < ClosestMeters || toThreat > range || _taken.Contains(Cell(place)) || !found.Stops(Flat(Flight(place, threat)))) continue;
            float gain = AlongOf(way, place, out float offset) - along;
            if (offset > CorridorMeters || gain < -10) continue;
            float score = gain * .3f - distance + (found.IsHeavy ? 8 : 0);
            if (score <= best || !terrain.TrySampleHeight(place.X, place.Z, out place.Y) ||
                !InfantryCoverSystem.IsDirect(navigation.World.Grid, position, place, distance, feet)) continue;
            (best, spot) = (score, place);
        }
        return best > float.MinValue;
    }

    private static bool FindThreat(SimulationContext context, List<EntityId> members, out Vector3 threat)
    {
        EntityRegistry entities = context.Entities;
        Vector3 sum = Vector3.Zero;
        int targets = 0, hits = 0;
        float closest = float.MaxValue;
        foreach (EntityId unit in members)
            if (entities.TryGetComponent(entities.GetComponent<WeaponState>(unit).Target, out WorldTransform enemy) &&
                Vector3.Distance(enemy.Position, entities.GetComponent<WorldTransform>(unit).Position) is var gap && gap < closest)
                (closest, sum, targets) = (gap, enemy.Position, 1);
        if (targets == 0)
            foreach (EntityId unit in members)
                if (IsUnderFire(context, unit, out SuppressionState fire))
                {
                    // Nobody knows how far away the shooter is.
                    sum += entities.GetComponent<WorldTransform>(unit).Position - Vector3.Normalize(fire.FireDirection) * 90;
                    hits++;
                }
        threat = targets + hits == 0 ? default : sum / (targets + hits);
        return targets + hits > 0;
    }

    private static bool IsUnderFire(SimulationContext context, EntityId unit, out SuppressionState fire) =>
        context.Entities.TryGetComponent(unit, out fire) && fire.LastImpactTick.Value > 0 &&
        context.Tick.Value - fire.LastImpactTick.Value <= UnderFireTicks && fire.FireDirection != Vector3.Zero;

    private static bool HasTarget(EntityRegistry entities, EntityId unit) =>
        entities.GetComponent<WeaponState>(unit).Target is { IsValid: true } target && entities.IsAlive(target);

    /// <summary>Metres along the route to the point next to a place.</summary>
    private float AlongOf(IReadOnlyList<Vector3> way, Vector3 place, out float offset)
    {
        Vector2 point = Flat(place);
        float along = 0;
        offset = Vector2.Distance(point, Flat(way[0]));
        for (int i = 1; i < way.Count; i++)
        {
            Vector2 from = Flat(way[i - 1]), leg = Flat(way[i]) - from;
            float share = leg == Vector2.Zero ? 0 : Math.Clamp(Vector2.Dot(point - from, leg) / leg.LengthSquared(), 0, 1), away = Vector2.Distance(point, from + leg * share);
            if (away > offset) continue;
            offset = away;
            along = _along[i - 1] + (_along[i] - _along[i - 1]) * share;
        }
        return along;
    }

    private static Vector3 Flight(Vector3 place, Vector3 threat)
    {
        Vector2 way = Flat(place - threat);
        way = way == Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(way);
        return new(way.X, 0, way.Y);
    }

    private static (int, int) Cell(Vector3 position) => ((int)MathF.Round(position.X / SpotSpacingMeters), (int)MathF.Round(position.Z / SpotSpacingMeters));

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
