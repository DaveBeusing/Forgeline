using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A building that squads can enter: a house of the map by its place in the plan, or the building of a player.</summary>
public readonly record struct GarrisonPlace(int House, EntityId Building)
{
    public static GarrisonPlace OfHouse(int objectIndex) => new(objectIndex, default);
    public static GarrisonPlace OfBuilding(EntityId building) => new(-1, building);
    public bool IsHouse => !Building.IsValid;
    public bool IsValid => IsHouse ? House >= 0 : House == -1;
}

/// <summary>A squad on its way into a building. The door is zero until the way has begun.</summary>
public readonly record struct GarrisonOrder(GarrisonPlace Place, PlayerId Issuer, SimulationTick SubmittedAtTick, Vector3 Door, SimulationTick StartedAtTick)
{
    /// <summary>Fights the enemies inside instead of stopping at the door.</summary>
    public bool Assault { get; init; }
    /// <summary>The door that it goes to, see <see cref="Stronghold.DoorOf"/>.</summary>
    public int Side { get; init; }
    /// <summary>When it goes in. Zero until it stands at the door.</summary>
    public SimulationTick BreachAtTick { get; init; }
}

/// <summary>A squad inside a building.</summary>
/// <param name="Slot">Its place inside, from 0 to the capacity.</param>
/// <param name="SightMeters">Its own sight, which it gets back when it leaves. Zero if it did not change.</param>
public readonly record struct Garrison(GarrisonPlace Place, int Slot, float SightMeters, SimulationTick EnteredAtTick);

/// <summary>What a squad needs to know about a building that it can enter.</summary>
/// <param name="Door">Middle of the door on the wall. Houses have it on the side that faces the street.</param>
/// <param name="Outward">Direction (x, z) out of the door.</param>
public readonly record struct Stronghold(SolidBox Walls, Vector2 Door, Vector2 Outward, int Storeys, int Capacity)
{
    public const float StoreyMeters = 2.9f;
    /// <summary>Every building has a door to the street and one on the opposite side.</summary>
    public const int Doors = 2;

    /// <summary>The door to the street is 0, the one on the opposite side is 1.</summary>
    public (Vector2 Door, Vector2 Outward) DoorOf(int side) => side == 0 ? (Door, Outward) : (2 * Walls.Middle - Door, -Outward);

    /// <summary>The floor of a place inside. The first squads take the highest one, because it has the best view.</summary>
    public int StoreyOf(int slot) => Storeys - 1 - slot % Storeys;
}

public static class GarrisonRules
{
    /// <summary>Walls and window sills keep off this share of direct fire.</summary>
    public const double DamageMultiplier = .4;
    /// <summary>Longer sight from an upper floor.</summary>
    public const float SightFactor = 1.2f;
    /// <summary>The share of the damage to the building that each squad inside takes.</summary>
    public const double SharedDamage = .25;
    /// <summary>What a collapse costs every squad inside, as a share of its full strength.</summary>
    public const double CollapseDamage = .6;
    public const int MaximumSquads = 6, BuildingSquads = 2;
    /// <summary>What a squad in a bunker takes of direct fire from the front, and through the door behind it.</summary>
    public const double BunkerFrontDamage = .15, BunkerRearDamage = .9;
    /// <summary>Weapons against tanks with at least this penetration also fight bunkers.</summary>
    public const double BunkerPenetration = 100;
    /// <summary>Half of the angle that the slits of a bunker cover, and from which they protect.</summary>
    public const float BunkerHalfArcRadians = 80 * MathF.PI / 180;
    private const float SquareMetersPerSquad = 300, SmallestSquareMeters = 60;

    /// <summary>How many squads fit into a house of the map. Zero for towers, tanks and sheds.</summary>
    public static int CapacityOf(SettlementModel model, int scalePermille, out int storeys)
    {
        ArgumentNullException.ThrowIfNull(model);
        float scale = scalePermille * 1e-6f, area = model.Width * scale * (model.Depth * scale);
        storeys = 1;
        if (model.Role != SettlementRole.Building || area < SmallestSquareMeters || model.Name is "silo" or "water_tower" or "smokestack" or "tank" or
            "blast_furnace" or "gas_holder" or "container_crane" or "container_stack" or "weir") return 0;
        bool oneRoom = model.Name.StartsWith("hall_", StringComparison.Ordinal) || model.Name.StartsWith("barn_", StringComparison.Ordinal) ||
            model.Name.StartsWith("garage_", StringComparison.Ordinal) || model.Name is "church" or "parish_church" or "cathedral" or "romanesque_church" or "station_hall";
        // The foundation and the roof are part of the height.
        if (!oneRoom) storeys = Math.Max(1, (int)((model.Height * scale - 3.4f) / Stronghold.StoreyMeters));
        return Math.Clamp(1 + (int)(area * storeys / SquareMetersPerSquad), 1, MaximumSquads);
    }

    /// <summary>Buildings of a player that squads can hold.</summary>
    public static bool CanHold(BuildingId building) => building == BuildingIds.CommandCore || building == BuildingIds.Barracks ||
        building == BuildingIds.SupplyDepot || building == BuildingIds.StorageDepot || building == BuildingIds.LogisticsHub || building == BuildingIds.Bunker;

    /// <summary>The bunker that the unit sits in.</summary>
    public static bool TryGetBunker(EntityRegistry entities, EntityId unit, out EntityId bunker)
    {
        ArgumentNullException.ThrowIfNull(entities);
        bunker = entities.TryGetComponent(unit, out Garrison garrison) && !garrison.Place.IsHouse ? garrison.Place.Building : EntityId.Invalid;
        return bunker.IsValid && Fortification.KindOf(entities, bunker) == FortificationKind.Bunker && entities.HasComponent<WorldTransform>(bunker);
    }

    /// <summary>Whether a direction from a bunker lies in front of its slits.</summary>
    public static bool IsInFront(in WorldTransform bunker, Vector3 direction)
    {
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, bunker.Rotation);
        Vector2 front = new(ahead.X, ahead.Z), way = new(direction.X, direction.Z);
        float length = front.Length() * way.Length();
        return length <= 0 || Vector2.Dot(front, way) >= MathF.Cos(BunkerHalfArcRadians) * length;
    }

    /// <summary>A squad in a bunker only fires through its slits.</summary>
    public static bool CanAim(EntityRegistry entities, EntityId unit, Vector3 target) => !TryGetBunker(entities, unit, out EntityId bunker) ||
        entities.GetComponent<WorldTransform>(bunker) is var place && IsInFront(place, target - place.Position);

    public static bool CanAim(EntityRegistry entities, EntityId unit, EntityId target) =>
        !entities.TryGetComponent(target, out WorldTransform place) || CanAim(entities, unit, place.Position);

    /// <summary>The share of direct fire that reaches a squad inside.</summary>
    public static double DamageShare(EntityRegistry entities, EntityId unit, Vector3 fireDirection) => !TryGetBunker(entities, unit, out EntityId bunker) ? DamageMultiplier
        : IsInFront(entities.GetComponent<WorldTransform>(bunker), -fireDirection) ? BunkerFrontDamage : BunkerRearDamage;

    /// <summary>
    /// Whether a weapon can fight this target. A squad inside a building can also be fought with a gun that only breaks walls,
    /// because the damage to the building reaches it. Whatever goes through tank armor also breaks a bunker.
    /// </summary>
    public static bool CanFight(EntityRegistry entities, in WeaponEffectiveness weapon, EntityId target, TargetClass targetClass) =>
        weapon.CanEngage(targetClass) || weapon.CanEngage(TargetClass.Structure) && entities.HasComponent<Garrison>(target) ||
        weapon.CanEngage(TargetClass.ArmoredVehicle) && weapon.Penetration >= BunkerPenetration &&
        (Fortification.KindOf(entities, target) == FortificationKind.Bunker || TryGetBunker(entities, target, out _));

    // A mortar cannot fire through a roof, so its crew stays outside.
    public static bool CanEnter(EntityRegistry entities, EntityId unit) => !entities.HasComponent<ArtilleryCapability>(unit) && IsInfantry(entities, unit);

    /// <summary>A squad on foot that can take part in the fight.</summary>
    internal static bool IsInfantry(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out NavigationAgent agent) && agent.MovementClass == NavigationMovementClass.Infantry &&
        entities.HasComponent<GroundMovement>(unit) && entities.HasComponent<Combatant>(unit) && entities.HasComponent<WorldTransform>(unit);
}

/// <summary>
/// Leads squads into buildings and out again. A squad inside stays the same unit at a place inside the walls, so supply, healing,
/// selection and targeting go on as before. Any movement makes it leave.
/// </summary>
public sealed class GarrisonSystem : ISimulationSystem
{
    private const float ArrivalMeters = 5, CrowdedArrivalMeters = 14, FloorMeters = 1.6f, DoorMeters = 2.2f, FleeMeters = 30, FireLanePenalty = 60;
    // Attackers have no places of their own until they have won.
    private const int AttackerSlot = 100;
    private readonly BattlefieldDefinition _map;
    private readonly SettlementBuildingState _houses;
    private readonly HierarchicalNavigationSystem _navigation;
    private readonly ITerrainQuery _terrain;
    private readonly CombatRuntime _combat;
    private readonly HashSet<int> _known;
    private readonly List<EntityId> _units = [];
    private readonly List<Vector2> _exits = [];
    private readonly Dictionary<GarrisonPlace, List<EntityId>> _inside = [];
    private readonly Dictionary<GarrisonPlace, List<EntityId>> _fights = [];
    private readonly List<GarrisonPlace> _finished = [];
    // How sound the occupied buildings were in the tick before.
    private readonly Dictionary<GarrisonPlace, double> _health = [];

    public GarrisonSystem(BattlefieldDefinition map, SettlementBuildingState houses, HierarchicalNavigationSystem navigation,
        ITerrainQuery terrain, CombatRuntime combat)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _houses = houses ?? throw new ArgumentNullException(nameof(houses));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _combat = combat ?? throw new ArgumentNullException(nameof(combat));
        _known = [.. houses.Buildings.Select(static house => house.ObjectIndex)];
    }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    /// <summary>The houses of the map by their place in the plan. Some of them are too small for a squad.</summary>
    public IEnumerable<int> Houses => _known;

    /// <summary>The building as it stands now. False if it has fallen or if this player cannot enter it.</summary>
    public bool TryGet(EntityRegistry entities, GarrisonPlace place, PlayerId visitor, out Stronghold stronghold)
    {
        stronghold = default;
        if (place.IsHouse ? !_known.Contains(place.House) || _houses.GetCondition(place.House).Stage == SettlementBuildingStage.Rubble
            : !entities.IsAlive(place.Building) || !entities.TryGetComponent(place.Building, out ControllableEntity control) || control.Owner != visitor) return false;
        return TryDescribe(entities, place, out stronghold);
    }

    /// <summary>
    /// The building without a look at the condition of houses. It only reads the map and the entities, so it may run beside the simulation
    /// on a copy of them.
    /// </summary>
    public bool TryDescribe(EntityRegistry entities, GarrisonPlace place, out Stronghold stronghold)
    {
        ArgumentNullException.ThrowIfNull(entities);
        stronghold = default;
        SolidBox walls;
        int storeys = 1, capacity = GarrisonRules.BuildingSquads;
        if (place.IsHouse)
        {
            if (!_known.Contains(place.House)) return false;
            SettlementObject item = _map.Settlement.Objects[place.House];
            capacity = GarrisonRules.CapacityOf(SettlementCatalog.Models[item.Model], item.ScalePermille, out storeys);
            walls = SolidObstacles.Of(item);
        }
        else
        {
            if (!entities.IsAlive(place.Building) || !entities.TryGetComponent(place.Building, out CompletedBuilding building) || !GarrisonRules.CanHold(building.BuildingId) ||
                entities.TryGetComponent(place.Building, out HealthState health) && health.IsDepleted) return false;
            WorldTransform pose = entities.GetComponent<WorldTransform>(place.Building);
            walls = SolidObstacles.OfBuilding(pose.Position, pose.Rotation, pose.Scale);
            if (building.BuildingId == BuildingIds.Bunker)
            {
                // The slits are in front, so the door is behind.
                stronghold = new(walls, walls.Middle - walls.Ahead * walls.Half.Y, -walls.Ahead, 1, 1);
                return true;
            }
        }
        stronghold = new(walls, walls.Middle + walls.Ahead * walls.Half.Y, walls.Ahead, storeys, capacity);
        return capacity > 0;
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<GarrisonOrder>() + entities.GetComponentCount<Garrison>() == 0) { _health.Clear(); return; }
        _exits.Clear();
        _inside.Clear();
        _fights.Clear();
        Collect<Garrison>(entities);
        foreach (EntityId unit in _units)
        {
            Garrison garrison = entities.GetComponent<Garrison>(unit);
            if (entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted) continue;
            if (!TryGet(entities, garrison.Place, Owner(entities, unit), out Stronghold home)) { ThrowOut(context, unit, garrison); continue; }
            if (entities.HasComponent<CloseCombat>(unit))
            {
                // Nobody gets out before the fight is over.
                Stay(context, unit);
                if (!_fights.TryGetValue(garrison.Place, out List<EntityId>? fighters)) _fights.Add(garrison.Place, fighters = []);
                fighters.Add(unit);
            }
            else if (entities.TryGetComponent(unit, out GarrisonOrder transfer) && transfer.StartedAtTick == default && transfer.Place != garrison.Place ||
                TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _) || entities.HasComponent<MovementGroupMember>(unit))
            {
                Leave(entities, unit, garrison, home);
                continue;
            }
            if (!_inside.TryGetValue(garrison.Place, out List<EntityId>? squads)) _inside.Add(garrison.Place, squads = []);
            squads.Add(unit);
            StandFast(context, unit);
        }
        foreach ((GarrisonPlace place, List<EntityId> fighters) in _fights) Fight(context, place, fighters);
        foreach (GarrisonPlace place in _finished) _fights.Remove(place);
        _finished.Clear();
        ShareDamage(entities);
        Collect<GarrisonOrder>(entities);
        foreach (EntityId unit in _units) Approach(context, unit);
        foreach (GarrisonPlace place in _health.Keys.Except(_inside.Keys).ToArray()) _health.Remove(place);
    }

    private void Collect<T>(EntityRegistry entities) where T : unmanaged
    {
        _units.Clear();
        foreach (EntityId unit in entities.Query<T>(QueryIterationOrder.StableByEntityIndex)) _units.Add(unit);
    }

    private static PlayerId Owner(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out ControllableEntity control) ? control.Owner : default;

    private void Approach(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        GarrisonOrder order = entities.GetComponent<GarrisonOrder>(unit);
        bool begun = order.StartedAtTick != default;
        if (!TryGet(entities, order.Place, order.Issuer, out Stronghold target) || entities.HasComponent<CombatOrderState>(unit) || begun && Superseded(context, unit, order))
        {
            // Without this the squad would go on to the door of a building that is gone.
            if (begun && !Superseded(context, unit, order)) TacticalCommandUtilities.ClearMovementIntent(context, unit);
            entities.RemoveComponent<GarrisonOrder>(unit);
            return;
        }
        if (entities.TryGetComponent(unit, out Garrison already) && already.Place == order.Place) { entities.RemoveComponent<GarrisonOrder>(unit); return; }
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        if (!begun)
        {
            if (order.Assault) order = order with { Side = FindSide(entities, order, target, position) };
            Vector3 door = FindExit(target, order.Side);
            entities.AddComponent(unit, new MovementOrder(order.Issuer, door, order.SubmittedAtTick, context.Tick));
            entities.SetComponent(unit, order with { Door = door, StartedAtTick = context.Tick });
            return;
        }
        float distance = Vector2.Distance(new(position.X, position.Z), new(order.Door.X, order.Door.Z));
        // Others who wait at the door may keep a squad from reaching it exactly.
        bool travels = TacticalCommandUtilities.TryGetMovementIntent(context, unit, out _);
        if (distance > ArrivalMeters && (travels || distance > CrowdedArrivalMeters))
        {
            if (!travels) entities.RemoveComponent<GarrisonOrder>(unit);
            return;
        }
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        if (!_inside.TryGetValue(order.Place, out List<EntityId>? squads)) _inside.Add(order.Place, squads = []);
        PlayerId owner = Owner(entities, unit);
        bool fight = _fights.ContainsKey(order.Place);
        if (order.Assault && squads.Exists(other => Owner(entities, other) != owner))
        {
            if (order.BreachAtTick == default)
                entities.SetComponent(unit, order with { BreachAtTick = new(context.Tick.Value + (ulong)Ticks(context, CloseCombatRules.BreachSeconds)) });
            // The others wait until there is room or the fight is over.
            else if (context.Tick >= order.BreachAtTick && squads.Count(other => Owner(entities, other) == owner) < target.Capacity)
                Breach(context, unit, order, target, squads, fight);
            return;
        }
        // Friends of the defenders cannot get through either while there is a fight.
        if (fight) return;
        entities.RemoveComponent<GarrisonOrder>(unit);
        if (squads.Count >= target.Capacity || squads.Exists(other => Owner(entities, other) != owner)) return;
        int slot = 0;
        while (squads.Exists(other => entities.GetComponent<Garrison>(other).Slot == slot)) slot++;
        Enter(context, unit, order.Place, target, slot);
        squads.Add(unit);
    }

    /// <summary>The nearest door. A door that the defenders fire out of only counts if the other one is much farther.</summary>
    private int FindSide(EntityRegistry entities, in GarrisonOrder order, in Stronghold target, Vector3 position)
    {
        Vector2 fire = Vector2.Zero, from = new(position.X, position.Z);
        if (_inside.TryGetValue(order.Place, out List<EntityId>? squads))
            foreach (EntityId squad in squads)
                if (Owner(entities, squad) != order.Issuer && entities.TryGetComponent(squad, out WeaponState weapon) && entities.IsAlive(weapon.Target) &&
                    entities.TryGetComponent(weapon.Target, out WorldTransform aim))
                {
                    Vector2 way = new Vector2(aim.Position.X, aim.Position.Z) - target.Walls.Middle;
                    if (way != Vector2.Zero) fire += Vector2.Normalize(way);
                }
        int best = 0;
        float shortest = float.MaxValue;
        for (int side = 0; side < Stronghold.Doors; side++)
        {
            (Vector2 door, Vector2 outward) = target.DoorOf(side);
            // The way around the corner of the house counts too.
            float way = Vector2.Distance(door, from) + (Vector2.Dot(from - door, outward) < 0 ? MathF.Min(target.Walls.Half.X, target.Walls.Half.Y) : 0);
            if (fire != Vector2.Zero && Vector2.Dot(Vector2.Normalize(fire), outward) > .5f) way += FireLanePenalty;
            if (way < shortest) (shortest, best) = (way, side);
        }
        return best;
    }

    private static int Ticks(SimulationContext context, int seconds) => (int)Math.Round(seconds / context.TickDuration.TotalSeconds);

    private static double ReadinessOf(EntityRegistry entities, EntityId unit) =>
        CloseCombatRules.ReadinessOf(entities.TryGetComponent(unit, out SuppressionState suppression) ? suppression.Level : SuppressionLevel.Normal);

    /// <summary>A squad in the rules of a fight. Its suppression counts as it was when the fight began.</summary>
    public static CloseCombatant DescribeFighter(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        HealthState health = entities.TryGetComponent(unit, out HealthState state) ? state : default;
        double readiness = entities.TryGetComponent(unit, out CloseCombat fight) ? fight.Readiness : ReadinessOf(entities, unit);
        if (entities.TryGetComponent(unit, out AssaultKitState kit)) return new(health.Current, health.Maximum, kit.Skill, readiness) { Grenades = kit.StormDamage };
        return new(health.Current, health.Maximum, entities.TryGetComponent(unit, out UnitIdentity identity) ? CloseCombatRules.SkillOf(identity.Roles) : 1, readiness);
    }

    // Grenades go in first, then the squad.
    private void Breach(SimulationContext context, EntityId unit, in GarrisonOrder order, in Stronghold target, List<EntityId> squads, bool fight)
    {
        EntityRegistry entities = context.Entities;
        PlayerId owner = Owner(entities, unit);
        SimulationTick start = context.Tick;
        EntityId[] defenders = [.. squads.Where(other => Owner(entities, other) != owner)];
        if (fight) start = entities.GetComponent<CloseCombat>(defenders[0]).StartedAtTick;
        else
        {
            foreach (EntityId defender in defenders) entities.AddComponent(defender, new CloseCombat(false, 1 - order.Side, ReadinessOf(entities, defender), start));
            _fights.Add(order.Place, [.. defenders]);
        }
        double grenades = DescribeFighter(entities, unit).Grenades / defenders.Length;
        foreach (EntityId defender in defenders) Hurt(entities, unit, defender, grenades);
        entities.RemoveComponent<GarrisonOrder>(unit);
        int slot = AttackerSlot;
        while (squads.Exists(other => entities.GetComponent<Garrison>(other).Slot == slot)) slot++;
        Enter(context, unit, order.Place, target, slot);
        entities.AddComponent(unit, new CloseCombat(true, order.Side, ReadinessOf(entities, unit), start));
        squads.Add(unit);
        _fights[order.Place].Add(unit);
    }

    private void Hurt(EntityRegistry entities, EntityId source, EntityId target, double damage)
    {
        if (damage > 0) _combat.QueueDamage(source, target, EntityId.Invalid,
            default, entities.GetComponent<WorldTransform>(target).Position, Vector3.UnitZ, new DamagePayload(damage));
    }

    // One tick of a fight. The damage falls once in a second.
    private void Fight(SimulationContext context, GarrisonPlace place, List<EntityId> fighters)
    {
        EntityRegistry entities = context.Entities;
        TryGet(entities, place, default, out Stronghold home);
        for (int i = fighters.Count - 1; i >= 0; i--) if (!DescribeFighter(entities, fighters[i]).Fights) GiveUp(i);
        (EntityId[] attackers, EntityId[] defenders) = Sides();
        ulong elapsed = context.Tick.Value - (fighters.Count == 0 ? context.Tick : entities.GetComponent<CloseCombat>(fighters[0]).StartedAtTick).Value;
        ulong second = (ulong)Ticks(context, 1);
        if (attackers.Length > 0 && defenders.Length > 0 && elapsed > CloseCombatRules.Rounds * second)
        {
            bool won = CloseCombatRules.AttackersAreStronger(Describe(attackers), Describe(defenders));
            for (int i = fighters.Count - 1; i >= 0; i--) if (entities.GetComponent<CloseCombat>(fighters[i]).Attacks != won) GiveUp(i);
            (attackers, defenders) = Sides();
        }
        if (attackers.Length == 0 || defenders.Length == 0)
        {
            // The winners take over the building.
            int slot = 0;
            foreach (EntityId winner in fighters)
            {
                entities.RemoveComponent<CloseCombat>(winner);
                if (attackers.Length == 0) continue;
                entities.RemoveComponent<Garrison>(winner);
                Enter(context, winner, place, home, slot++);
            }
            fighters.Clear();
            _finished.Add(place);
            return;
        }
        if (elapsed == 0 || elapsed % second != 0) return;
        (double toAttackers, double toDefenders) = CloseCombatRules.Fight(Describe(attackers), Describe(defenders), context.Random);
        for (int i = 0; i < attackers.Length; i++) Hurt(entities, defenders[i % defenders.Length], attackers[i], toAttackers);
        for (int i = 0; i < defenders.Length; i++) Hurt(entities, attackers[i % attackers.Length], defenders[i], toDefenders);

        CloseCombatant[] Describe(EntityId[] side) => [.. side.Select(unit => DescribeFighter(entities, unit))];

        (EntityId[] Attackers, EntityId[] Defenders) Sides() =>
            ([.. fighters.Where(unit => entities.GetComponent<CloseCombat>(unit).Attacks)], [.. fighters.Where(unit => !entities.GetComponent<CloseCombat>(unit).Attacks)]);

        void GiveUp(int index)
        {
            EntityId unit = fighters[index];
            int side = entities.GetComponent<CloseCombat>(unit).Side;
            fighters.RemoveAt(index);
            _inside[place].Remove(unit);
            entities.RemoveComponent<CloseCombat>(unit);
            MoveOut(entities, unit, entities.GetComponent<Garrison>(unit), FindExit(home, side));
            if (entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind == CombatOrderKind.HoldPosition) entities.RemoveComponent<CombatOrderState>(unit);
            (Vector2 door, Vector2 outward) = home.DoorOf(side);
            Vector2 away = door + outward * FleeMeters;
            if (_terrain.TrySampleHeight(away.X, away.Y, out float height))
                entities.AddComponent(unit, new MovementOrder(Owner(entities, unit), new(away.X, height, away.Y), context.Tick, context.Tick));
        }
    }

    private static void Stay(SimulationContext context, EntityId unit)
    {
        TacticalCommandUtilities.ClearMovementIntent(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<MovementGroupMember>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<FormationMovementConstraint>(context, unit);
        TacticalCommandUtilities.RemoveIfPresent<GarrisonOrder>(context, unit);
    }

    private static bool Superseded(SimulationContext context, EntityId unit, in GarrisonOrder order) =>
        context.Entities.HasComponent<MovementGroupMember>(unit) ||
        TacticalCommandUtilities.TryGetMovementIntent(context, unit, out MovementOrder travel) &&
            (travel.SubmittedAtTick != order.SubmittedAtTick || travel.WorldTarget != order.Door);

    private void Enter(SimulationContext context, EntityId unit, GarrisonPlace place, in Stronghold home, int slot)
    {
        EntityRegistry entities = context.Entities;
        // The squads of one floor stand next to each other along the longer side.
        bool attacks = slot >= AttackerSlot;
        int storey = attacks ? 0 : home.StoreyOf(slot), row = attacks ? slot - AttackerSlot : slot / home.Storeys, rows = Math.Max(1, (home.Capacity + home.Storeys - 1) / home.Storeys);
        bool wide = home.Walls.Half.X >= home.Walls.Half.Y;
        float along = ((row % rows + .5f) / rows * 2 - 1) * (wide ? home.Walls.Half.X : home.Walls.Half.Y) * .8f;
        Vector2 spot = home.Walls.Middle + (wide ? home.Walls.Across : home.Walls.Ahead) * along;
        WorldTransform pose = entities.GetComponent<WorldTransform>(unit);
        float height = entities.GetComponent<GroundMovement>(unit).HeightOffset;
        entities.SetComponent(unit, pose with { Position = new(spot.X, home.Walls.Bottom + FloorMeters + storey * Stronghold.StoreyMeters + height, spot.Y) });
        float sight = 0;
        if (storey > 0 && entities.TryGetComponent(unit, out VisualSensorState sensor))
        {
            sight = sensor.RangeMeters;
            entities.SetComponent(unit, new VisualSensorState(sensor.Faction, sight * GarrisonRules.SightFactor, sensor.UpdateIntervalTicks));
        }
        entities.AddComponent(unit, new Garrison(place, slot, sight, context.Tick));
        if (entities.HasComponent<CoverReaction>(unit)) entities.RemoveComponent<CoverReaction>(unit);
        if (!_health.ContainsKey(place)) _health.Add(place, Health(entities, place));
        StandFast(context, unit);
    }

    // A squad inside fires at what it sees but never runs after it. A queued order goes on by itself.
    private static void StandFast(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (entities.HasComponent<QueuedUnitOrders>(unit) || entities.HasComponent<ResupplyOrder>(unit) || entities.HasComponent<GarrisonOrder>(unit) ||
            entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind != CombatOrderKind.Stop) return;
        Vector3 place = entities.GetComponent<WorldTransform>(unit).Position;
        TacticalCommandUtilities.SetOrder(context, unit, new CombatOrderState(CombatOrderKind.HoldPosition, Owner(entities, unit), EntityId.Invalid,
            place, hasDestination: false, place, pursuitLeashMeters: 0, FormationTemplate.Compact, context.Tick, context.Tick));
    }

    private void Leave(EntityRegistry entities, EntityId unit, in Garrison garrison, in Stronghold home)
    {
        MoveOut(entities, unit, garrison, FindExit(home, 0));
    }

    // The walls are gone, so the squad lies in the rubble. It gets up next to it.
    private void ThrowOut(SimulationContext context, EntityId unit, in Garrison garrison)
    {
        EntityRegistry entities = context.Entities;
        SolidBox walls;
        if (garrison.Place.IsHouse) walls = SolidObstacles.Of(_map.Settlement.Objects[garrison.Place.House]);
        else
        {
            Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
            walls = new(new(position.X, position.Z), Vector2.UnitX, new(4), position.Y - 4, position.Y + 4);
        }
        var ruin = new Stronghold(walls, walls.Middle + walls.Ahead * walls.Half.Y, walls.Ahead, 1, 1);
        MoveOut(entities, unit, garrison, FindExit(ruin, 0));
        if (entities.TryGetComponent(unit, out HealthState health))
            _combat.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, default, entities.GetComponent<WorldTransform>(unit).Position,
                -Vector3.UnitY, new DamagePayload(health.Maximum * GarrisonRules.CollapseDamage));
        if (entities.TryGetComponent(unit, out SuppressionState suppression) && suppression.Level != SuppressionLevel.Pinned)
            entities.SetComponent(unit, new SuppressionState(1, SuppressionLevel.Pinned, context.Tick, context.Tick));
        if (entities.TryGetComponent(unit, out CombatOrderState order) && order.Kind == CombatOrderKind.HoldPosition) entities.RemoveComponent<CombatOrderState>(unit);
    }

    private void MoveOut(EntityRegistry entities, EntityId unit, in Garrison garrison, Vector3 exit)
    {
        exit.Y += entities.GetComponent<GroundMovement>(unit).HeightOffset;
        entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Position = exit });
        if (garrison.SightMeters > 0 && entities.TryGetComponent(unit, out VisualSensorState sensor))
            entities.SetComponent(unit, new VisualSensorState(sensor.Faction, garrison.SightMeters, sensor.UpdateIntervalTicks));
        entities.RemoveComponent<Garrison>(unit);
        if (entities.HasComponent<CloseCombat>(unit)) entities.RemoveComponent<CloseCombat>(unit);
        _exits.Add(new(exit.X, exit.Z));
    }

    /// <summary>The place nearest to the door from which a squad can walk on. Several squads that leave at once spread out.</summary>
    private Vector3 FindExit(in Stronghold home, int side)
    {
        (Vector2 door, Vector2 outward) = home.DoorOf(side);
        door += outward * DoorMeters;
        if (ExitSearch.TryFind(_navigation.World.Grid, _terrain, door, outward, home.Walls, _exits, out Vector3 exit)) return exit;
        _terrain.TrySampleHeight(door.X, door.Y, out float ground);
        return new(door.X, ground, door.Y);
    }

    private double Health(EntityRegistry entities, GarrisonPlace place) => place.IsHouse ? _houses.GetCondition(place.House).Health
        : entities.TryGetComponent(place.Building, out HealthState health) ? health.Current : 0;

    // What hits the walls also reaches the people behind them.
    private void ShareDamage(EntityRegistry entities)
    {
        foreach ((GarrisonPlace place, List<EntityId> squads) in _inside)
        {
            double now = Health(entities, place), lost = _health.GetValueOrDefault(place, now) - now;
            _health[place] = now;
            if (lost <= 0) continue;
            foreach (EntityId unit in squads)
                _combat.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, default, entities.GetComponent<WorldTransform>(unit).Position,
                    -Vector3.UnitY, new DamagePayload(lost * GarrisonRules.SharedDamage));
        }
    }
}
