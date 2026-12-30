using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A gun that fires while its vehicle drives. The vehicle does not stop for targets on its way and takes the order to hunt.</summary>
/// <param name="FireShare">How much of its rate of fire is left while it drives.</param>
public readonly record struct DrivingGun(float FireShare);

public enum HuntStatus : byte
{
    /// <summary>On its way to the area.</summary>
    Driving = 0,
    /// <summary>Stands in the area and knows no target.</summary>
    Watching = 1,
    Chasing = 2,
    /// <summary>A stronger enemy is near, so it drives out of its reach.</summary>
    Evading = 3,
    Returning = 4
}

/// <summary>The unit looks for light targets around a place until it gets another order.</summary>
/// <param name="Area">Middle of the area.</param>
/// <param name="Post">Where this unit waits for targets.</param>
/// <param name="Quarry">What it follows. Only meaningful while it chases.</param>
/// <param name="Goal">Where the last order of the hunt sent it.</param>
/// <param name="Lost">A target that it cannot reach without leaving the area.</param>
public readonly record struct HuntOrder(PlayerId Owner, Vector3 Area, Vector3 Post, HuntStatus Status = HuntStatus.Driving,
    IntelligenceContactKey Quarry = default, Vector3 Goal = default, IntelligenceContactKey Lost = default, SimulationTick LostAt = default);

/// <summary>
/// Leads units that hunt. They follow identified enemies that their gun beats and that are weaker than a tank, and fire while they
/// drive. As soon as an identified enemy is near that destroys them from the front, they leave its reach. They never go farther
/// than <see cref="AreaMeters"/> from the middle of the area once they are there.
/// </summary>
public sealed class HuntSystem(WeaponCatalog weapons, ArmorCatalog armor, UnitDefinitionCatalog units, FactionIntelligenceStore intelligence,
    HierarchicalNavigationSystem navigation, ITerrainQuery terrain, TerrainLineOfFirePolicy sight) : ISimulationSystem
{
    public const float AreaMeters = 250;
    // Goals stay well inside, because a vehicle needs room to stop and to turn.
    private const float GoalMeters = 210, TurnBackMeters = 235, NearMeters = 110, CloseEnoughMeters = 150, NewGoalMeters = 15, SafetyMeters = 25, PostMeters = 14;
    private const int EveryTicks = 5, KnownTicks = 6 * FixedTickClock.DefaultTicksPerSecond, FearedTicks = 25 * FixedTickClock.DefaultTicksPerSecond,
        LostTicks = 15 * FixedTickClock.DefaultTicksPerSecond;
    private static readonly float[] Sides = [0, 25, -25, 50, -50, 80, -80], RefugeMeters = [GoalMeters, 140, 70];
    private const int RefugeDirections = 16;
    private readonly Dictionary<FactionId, IntelligenceContact[]> _contacts = [];
    private readonly List<(Vector3 Position, float Reach)> _strong = [];

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public static bool CanHunt(EntityRegistry entities, EntityId unit) => entities.HasComponent<DrivingGun>(unit) && entities.HasComponent<NavigationAgent>(unit);

    /// <summary>Units of one order wait side by side in rows of four.</summary>
    public static Vector3 PostOf(Vector3 area, int index) => area + new Vector3((index % 4 - 1.5f) * PostMeters, 0, index / 4 * PostMeters);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _contacts.Clear();
        EntityId[] hunters = [.. context.Entities.Query<HuntOrder, WorldTransform>(QueryIterationOrder.StableByEntityIndex)];
        foreach (EntityId unit in hunters)
        {
            HuntOrder before = context.Entities.GetComponent<HuntOrder>(unit), order = Hunt(context, unit, before);
            if (order != before) context.Entities.SetComponent(unit, order);
        }
    }

    private HuntOrder Hunt(SimulationContext context, EntityId unit, HuntOrder order)
    {
        EntityRegistry entities = context.Entities;
        // Supply comes first. The unit returns to its area afterwards.
        if (entities.HasComponent<ResupplyOrder>(unit)) return order with { Status = HuntStatus.Driving, Goal = order.Post };
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        bool drives = ProtectRules.TryGetDestination(entities, unit, out _);
        float away = Distance(position, order.Area);
        if (order.Status is HuntStatus.Chasing or HuntStatus.Evading or HuntStatus.Returning && away <= TurnBackMeters && entities.TryGetComponent(unit, out NavigationRouteState route) &&
            LeavesArea(route, order.Area))
        {
            // Somewhere on the way there is a river or a wood, and the way round it leads out of the area.
            TacticalCommandUtilities.ClearMovementIntent(context, unit);
            return order with { Status = HuntStatus.Watching, Goal = position, Quarry = default, Lost = order.Quarry, LostAt = context.Tick };
        }
        bool triesAgain = order.LostAt == default || order.LostAt.Value + LostTicks <= context.Tick.Value;
        if ((context.Tick.Value + unit.Index) % EveryTicks != 0) return order;
        if (order.Status == HuntStatus.Driving && away > GoalMeters)
        {
            if (!drives) Drive(context, unit, order.Owner, order.Post);
            return order;
        }
        if (order.Status == HuntStatus.Returning && away > GoalMeters && drives) return order;

        UnitDefinition definition = units[entities.GetComponent<UnitIdentity>(unit).UnitId];
        IntelligenceContact[] contacts = ContactsOf(entities.GetComponent<Combatant>(unit).Faction);
        double front = armor.GetRequired(definition.ArmorProfileId).Front;
        WeaponDefinition gun = weapons.GetRequired(definition.WeaponId);
        _strong.Clear();
        foreach (IntelligenceContact contact in contacts)
            if (contact.LastSeenTick.Value + FearedTicks >= context.Tick.Value && ReachOfStronger(contact, front) is { } reach) _strong.Add((contact.LastKnownPosition, reach + SafetyMeters));

        if (IsEndangered(position))
        {
            if (order.Status == HuntStatus.Evading && drives && !IsEndangered(order.Goal)) return order;
            if (!triesAgain && order.Lost == default || !TryFindRefuge(entities, unit, order.Area, position, out Vector3 refuge)) return order;
            if (Distance(refuge, order.Goal) > NewGoalMeters || !drives) Drive(context, unit, order.Owner, refuge);
            return order with { Status = HuntStatus.Evading, Goal = refuge, Quarry = default };
        }
        if (order.Status == HuntStatus.Evading && drives) return order;

        if (TryFindQuarry(entities, unit, order, contacts, gun, position, context.Tick, out IntelligenceContact quarry, out Vector3 goal))
        {
            Vector3 there = quarry.LastKnownPosition;
            if (Distance(position, there) <= CloseEnoughMeters && quarry.IsCurrent && sight.HasLineOfFire(position, there) && Distance(position, goal) < CloseEnoughMeters - NearMeters + NewGoalMeters)
            {
                if (drives) TacticalCommandUtilities.ClearMovementIntent(context, unit);
                return order with { Status = HuntStatus.Chasing, Quarry = quarry.ContactKey, Goal = position };
            }
            bool same = order.Status == HuntStatus.Chasing && order.Quarry == quarry.ContactKey && drives && Distance(goal, order.Goal) <= NewGoalMeters;
            if (!same) Drive(context, unit, order.Owner, goal);
            return order with { Status = HuntStatus.Chasing, Quarry = quarry.ContactKey, Goal = same ? order.Goal : goal };
        }

        if (order.Status is HuntStatus.Driving && drives) return order;
        // It does not go back to where a stronger enemy waits for it.
        if (Distance(position, order.Post) <= PostMeters || !triesAgain || IsEndangered(order.Post))
        {
            if (drives && order.Status == HuntStatus.Chasing) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            return drives && order.Status == HuntStatus.Returning ? order : order with { Status = HuntStatus.Watching, Quarry = default, Goal = position };
        }
        if (order.Status == HuntStatus.Returning && drives) return order;
        Drive(context, unit, order.Owner, order.Post);
        return order with { Status = HuntStatus.Returning, Quarry = default, Goal = order.Post };
    }

    private static bool LeavesArea(in NavigationRouteState route, Vector3 area)
    {
        for (int i = Math.Max(0, route.NextWaypointIndex - 1); i < route.Path.Waypoints.Count; i++)
            if (Distance(route.Path.Waypoints[i], area) > TurnBackMeters) return true;
        return false;
    }

    private IntelligenceContact[] ContactsOf(FactionId faction)
    {
        if (!_contacts.TryGetValue(faction, out IntelligenceContact[]? contacts))
            _contacts.Add(faction, contacts = [.. intelligence.CaptureContacts(faction).Where(static contact => contact.IsIdentified && !contact.IsAir)]);
        return contacts;
    }

    /// <summary>How far an enemy fires that destroys the unit from the front and is not a light vehicle itself. Null for all others.</summary>
    private float? ReachOfStronger(in IntelligenceContact contact, double front)
    {
        if (contact.IdentityKey == BattlefieldContactIdentity.WeaponPosition) return null;
        if (!units.TryGet(new(contact.IdentityKey), out UnitDefinition? enemy) || !enemy!.HasDirectWeapon || enemy.TargetClass == TargetClass.LightVehicle) return null;
        WeaponDefinition weapon = weapons.GetRequired(enemy.WeaponId);
        return weapon.Effectiveness.CanEngage(TargetClass.ArmoredVehicle) && weapon.Effectiveness.Penetration >= front ? weapon.RangeMeters : null;
    }

    private bool IsEndangered(Vector3 place)
    {
        foreach ((Vector3 enemy, float reach) in _strong)
            if (Distance(enemy, place) <= reach && sight.HasLineOfFire(enemy, place)) return true;
        return false;
    }

    private bool TryFindQuarry(EntityRegistry entities, EntityId unit, in HuntOrder order, IntelligenceContact[] contacts, WeaponDefinition gun, Vector3 position,
        SimulationTick now, out IntelligenceContact quarry, out Vector3 goal)
    {
        (quarry, goal) = (default, default);
        float nearest = float.PositiveInfinity;
        foreach (IntelligenceContact contact in contacts)
        {
            if (contact.LastSeenTick.Value + KnownTicks < now.Value || contact.ContactKey == order.Lost && order.LostAt.Value + LostTicks > now.Value ||
                !units.TryGet(new(contact.IdentityKey), out UnitDefinition? enemy) || !gun.Effectiveness.CanEngage(enemy!.TargetClass) ||
                armor.GetRequired(enemy.ArmorProfileId).Front > gun.Effectiveness.Penetration || Distance(contact.LastKnownPosition, order.Area) > AreaMeters + NearMeters) continue;
            // It stays with its target as long as no other one is much closer.
            float distance = Distance(position, contact.LastKnownPosition) - (contact.ContactKey == order.Quarry ? 40 : 0);
            if (distance >= nearest || !TryFindFiringPlace(entities, unit, order.Area, position, contact.LastKnownPosition, out Vector3 place)) continue;
            (nearest, quarry, goal) = (distance, contact, place);
        }
        return float.IsFinite(nearest);
    }

    private bool TryFindFiringPlace(EntityRegistry entities, EntityId unit, Vector3 area, Vector3 position, Vector3 target, out Vector3 place)
    {
        Vector2 back = Flat(position) - Flat(target);
        float distance = MathF.Min(back.Length(), NearMeters);
        back = back.LengthSquared() > 1 ? Vector2.Normalize(back) : Vector2.UnitY;
        foreach (float side in Sides)
            if (TryStandAt(entities, unit, area, Flat(target) + Turned(back, side) * distance, out place) && !IsEndangered(place)) return true;
        place = default;
        return false;
    }

    /// <summary>The nearest place in the area that no stronger enemy reaches, and else the one that is farthest from all of them.</summary>
    private bool TryFindRefuge(EntityRegistry entities, EntityId unit, Vector3 area, Vector3 position, out Vector3 refuge)
    {
        refuge = default;
        float best = float.NegativeInfinity;
        Vector3 enemy = _strong.MinBy(strong => Distance(strong.Position, position)).Position;
        Vector2 away = Vector2.Normalize(Flat(position) - Flat(enemy) + new Vector2(.01f, 0));
        foreach (float length in RefugeMeters)
            for (int direction = 0; direction < RefugeDirections; direction++)
            {
                if (!TryStandAt(entities, unit, area, Flat(area) + Turned(Vector2.UnitY, direction * 360f / RefugeDirections) * length, out Vector3 place)) continue;
                Vector2 way = Flat(place) - Flat(position);
                // Never past the enemy.
                if (way.LengthSquared() < 400 || Vector2.Dot(Vector2.Normalize(way), away) < -.2f) continue;
                float score = (IsEndangered(place) ? -1000 : 0) + Distance(place, enemy) - .6f * way.Length();
                if (score <= best) continue;
                (best, refuge) = (score, place);
            }
        return float.IsFinite(best);
    }

    private bool TryStandAt(EntityRegistry entities, EntityId unit, Vector3 area, Vector2 at, out Vector3 place)
    {
        Vector2 offset = at - Flat(area);
        if (offset.Length() > GoalMeters) at = Flat(area) + Vector2.Normalize(offset) * GoalMeters;
        place = default;
        if (!terrain.TrySampleHeight(at.X, at.Y, out float height)) return false;
        place = new(at.X, height, at.Y);
        NavigationGrid grid = navigation.World.Grid;
        return grid.TryWorldToCell(new(at.X, 0, at.Y), out NavigationCellCoordinate cell) && grid.IsTraversable(cell, entities.GetComponent<NavigationAgent>(unit).Capabilities);
    }

    private static void Drive(SimulationContext context, EntityId unit, PlayerId owner, Vector3 target)
    {
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        context.Entities.AddComponent(unit, new MovementOrder(owner, target, context.Tick, context.Tick));
    }

    private static Vector2 Turned(Vector2 way, float degrees)
    {
        (float sine, float cosine) = MathF.SinCos(degrees * MathF.PI / 180);
        return new(way.X * cosine - way.Y * sine, way.X * sine + way.Y * cosine);
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    private static float Distance(Vector3 a, Vector3 b) => ProtectRules.HorizontalDistance(a, b);
}
