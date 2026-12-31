using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Finds the places beside an obstacle where a squad is protected.</summary>
public static class DerivedCover
{
    /// <summary>Distance between two squads along a wall.</summary>
    public const float SpacingMeters = 6;
    // Soldiers stand close to a wall, but never in it.
    private const float DistanceMeters = 1.8f, ShortestSideMeters = 2.4f, TreeRowMeters = 11, CraterDepthMeters = 1;
    private const int StepsAway = 5;

    /// <summary>One spot for every six meters of each side that is long enough for a squad.</summary>
    /// <param name="keepOut">Boxes that no unit may enter. They can be wider than the walls that are seen.</param>
    public static CoverSpot[] Around(in SolidBox box, CoverKind kind, ITerrainQuery terrain, SolidObstacleSet? blocked = null, ObstacleSquares? keepOut = null)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        var spots = new List<CoverSpot>();
        for (int side = 0; side < 4; side++)
        {
            Vector2 outward = side switch { 0 => box.Across, 1 => box.Ahead, 2 => -box.Across, _ => -box.Ahead };
            Vector2 along = new(-outward.Y, outward.X);
            (float deep, float half) = side % 2 == 0 ? (box.Half.X, box.Half.Y) : (box.Half.Y, box.Half.X);
            if (half * 2 < ShortestSideMeters) continue;
            int count = Math.Max(1, (int)MathF.Round(half * 2 / SpacingMeters));
            for (int i = 0; i < count; i++)
            {
                Vector2 place = box.Middle + outward * (deep + DistanceMeters) + along * (((i + .5f) / count * 2 - 1) * half);
                for (int step = 0; step < StepsAway && keepOut?.Contains(place) == true; step++) place += outward;
                Add(spots, place, -outward, kind, box.Top - box.Bottom, terrain, blocked);
            }
        }
        return [.. spots];
    }

    /// <summary>Both sides of a tree that belongs to a row.</summary>
    internal static CoverSpot[] BesideTree(Vector2 tree, Vector2 neighbour, float height, ITerrainQuery terrain, SolidObstacleSet? blocked)
    {
        Vector2 row = Vector2.Normalize(neighbour - tree), away = new(-row.Y, row.X);
        var spots = new List<CoverSpot>();
        foreach (int side in (ReadOnlySpan<int>)[1, -1]) Add(spots, tree + away * side * DistanceMeters, -away * side, CoverKind.Trees, height, terrain, blocked);
        return [.. spots];
    }

    internal static bool IsRow(Vector2 tree, Vector2 other) =>
        Vector2.DistanceSquared(tree, other) is > 1 and <= TreeRowMeters * TreeRowMeters;

    /// <summary>What kind of cover an object of a map gives, if it gives any.</summary>
    internal static bool TryKind(SettlementModel model, out CoverKind kind)
    {
        kind = model.Role switch
        {
            SettlementRole.Building => CoverKind.House,
            SettlementRole.Hedge => CoverKind.Hedge,
            SettlementRole.Tree => CoverKind.Trees,
            _ => model.Name switch
            {
                "car_burnt" => CoverKind.Wreck,
                "old_crater" => CoverKind.Crater,
                "old_trench" => CoverKind.Trench,
                _ => CoverKind.Fence
            }
        };
        return kind != CoverKind.Fence || model.Name is "fence_stone" or "fence_concrete";
    }

    /// <summary>Places inside a crater or an old trench, which protect to all sides.</summary>
    internal static CoverSpot[] InGround(in SolidBox box, CoverKind kind, ITerrainQuery terrain)
    {
        var spots = new List<CoverSpot>();
        bool alongAcross = box.Half.X >= box.Half.Y;
        float half = Math.Max(box.Half.X, box.Half.Y);
        int count = kind == CoverKind.Crater ? 1 : Math.Max(1, (int)MathF.Round(half * 2 / SpacingMeters));
        for (int i = 0; i < count; i++)
            Add(spots, box.Middle + (alongAcross ? box.Across : box.Ahead) * (((i + .5f) / count * 2 - 1) * half), Vector2.Zero, kind, CraterDepthMeters, terrain, null);
        return [.. spots];
    }

    // The trees of a row follow each other in the plan.
    internal static CoverSpot[] TreeSpots(IReadOnlyList<SettlementObject> objects, int index, Vector2 place, float height, ITerrainQuery terrain, SolidObstacleSet? blocked)
    {
        foreach (int other in (ReadOnlySpan<int>)[index - 1, index + 1])
        {
            if ((uint)other >= (uint)objects.Count || SettlementCatalog.Models[objects[other].Model].Role != SettlementRole.Tree) continue;
            var next = new Vector2(objects[other].X, objects[other].Z) * .001f;
            if (IsRow(place, next)) return BesideTree(place, next, height, terrain, blocked);
        }
        return [];
    }

    /// <summary>All cover of a map before the match has changed anything.</summary>
    internal static IEnumerable<CoverSpot> OfMap(BattlefieldDefinition map, ITerrainQuery terrain, SettlementBuildingState houses, SolidObstacleSet solid)
    {
        var keepOut = new ObstacleSquares(houses.StaticNavigationObstacles);
        foreach (BattlefieldWorldObjectDefinition item in map.WorldObjects)
            if (SolidObstacles.TryOf(item, terrain, out SolidBox box))
                foreach (CoverSpot spot in Around(box, SolidObstacles.IsRock(item.Visual) ? CoverKind.Rock : CoverKind.Wall, terrain, solid, keepOut)) yield return spot;
        for (int i = 0; i < map.Settlement.Objects.Count; i++)
        {
            SettlementObject item = map.Settlement.Objects[i];
            if (TryKind(SettlementCatalog.Models[item.Model], out CoverKind kind))
                foreach (CoverSpot spot in Of(map.Settlement.Objects, i, kind, terrain, solid, keepOut)) yield return spot;
        }
    }

    /// <summary>The cover beside or inside one object that is still whole.</summary>
    internal static CoverSpot[] Of(IReadOnlyList<SettlementObject> objects, int index, CoverKind kind, ITerrainQuery terrain, SolidObstacleSet? solid, ObstacleSquares? keepOut)
    {
        SolidBox box = SolidObstacles.Of(objects[index]);
        return kind switch
        {
            CoverKind.Trees => TreeSpots(objects, index, box.Middle, box.Top - box.Bottom, terrain, solid),
            CoverKind.Crater or CoverKind.Trench => InGround(box, kind, terrain),
            _ => Around(box, kind, terrain, solid, keepOut)
        };
    }

    internal static CoverSpot[] InCrater(Vector3 middle, ITerrainQuery terrain)
    {
        var spots = new List<CoverSpot>();
        Add(spots, new(middle.X, middle.Z), Vector2.Zero, CoverKind.Crater, CraterDepthMeters, terrain, null);
        return [.. spots];
    }

    private static void Add(List<CoverSpot> spots, Vector2 place, Vector2 facing, CoverKind kind, float height, ITerrainQuery terrain, SolidObstacleSet? blocked)
    {
        if (!terrain.TrySampleHeight(place.X, place.Y, out float ground) || blocked is not null && blocked.TryRoof(place.X, place.Y, out _)) return;
        spots.Add(new(new(place.X, ground, place.Y), facing, kind, height));
    }
}

/// <summary>The boxes that units walk around, sorted into squares.</summary>
public sealed class ObstacleSquares
{
    private const float SquareMeters = 32, ClearanceMeters = .6f;
    private readonly Dictionary<(int X, int Z), List<AxisAlignedBounds>> _squares = [];

    public ObstacleSquares(IEnumerable<AxisAlignedBounds> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        foreach (AxisAlignedBounds box in boxes)
            for (int z = Square(box.Minimum.Z - ClearanceMeters); z <= Square(box.Maximum.Z + ClearanceMeters); z++)
                for (int x = Square(box.Minimum.X - ClearanceMeters); x <= Square(box.Maximum.X + ClearanceMeters); x++)
                {
                    if (!_squares.TryGetValue((x, z), out List<AxisAlignedBounds>? found)) _squares.Add((x, z), found = []);
                    found.Add(box);
                }
    }

    public bool Contains(Vector2 place)
    {
        if (!_squares.TryGetValue((Square(place.X), Square(place.Y)), out List<AxisAlignedBounds>? found)) return false;
        foreach (AxisAlignedBounds box in found)
            if (place.X > box.Minimum.X - ClearanceMeters && place.X < box.Maximum.X + ClearanceMeters &&
                place.Y > box.Minimum.Z - ClearanceMeters && place.Y < box.Maximum.Z + ClearanceMeters) return true;
        return false;
    }

    private static int Square(float value) => (int)MathF.Floor(value / SquareMeters);
}

/// <summary>
/// Keeps the cover beside houses, walls, rocks, trees, wrecks and craters up to date. The cover of the map is made once.
/// Later only the surroundings of what has changed are done again.
/// </summary>
public sealed class DerivedCoverSystem : ISimulationSystem
{
    /// <summary>Craters that give cover at once. The oldest one is forgotten first.</summary>
    public const int MaximumCraters = 256;
    private const int MapObject = 1, MapRock = 2, Structure = 3, Wreck = 4, Crater = 5, Vehicle = 6;
    private const float RubbleMeters = 1.5f, NeighbourMeters = 40, CraterSpacingMeters = 4, RoofMeters = 3;

    private readonly CoverMap _cover;
    private readonly BattlefieldDefinition _map;
    private readonly ITerrainQuery _terrain;
    private readonly SettlementBuildingState _houses;
    private readonly CombatRuntime _combat;
    private readonly ArtilleryWeaponCatalog _artillery;
    private readonly UnitDefinitionCatalog _units;
    private readonly SolidObstacleSet _solid = new();
    private ObstacleSquares _keepOut;
    private readonly Dictionary<EntityId, SolidBox> _structures = [];
    private readonly HashSet<EntityId> _standing = [];
    private readonly List<EntityId> _gone = [];
    private readonly HashSet<EntityId> _wrecks = [];
    private readonly Dictionary<EntityId, SolidBox> _vehicles = [];
    private readonly Queue<(uint Number, Vector3 Position)> _craters = new();
    private readonly HashSet<int> _collapsed = [];
    // Which hedges, fences, trees and cars stand on a place, so that nobody has to look through all of them.
    private readonly Dictionary<(ChunkCoordinate Chunk, int Cell), List<int>> _breakable = [];
    private uint _nextCrater;
    private ulong _houseVersion;

    public DerivedCoverSystem(CoverMap cover, BattlefieldDefinition map, ITerrainQuery terrain, SettlementBuildingState houses,
        CombatRuntime combat, ArtilleryWeaponCatalog artillery, UnitDefinitionCatalog units)
    {
        _cover = cover ?? throw new ArgumentNullException(nameof(cover));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _houses = houses ?? throw new ArgumentNullException(nameof(houses));
        _combat = combat ?? throw new ArgumentNullException(nameof(combat));
        _artillery = artillery ?? throw new ArgumentNullException(nameof(artillery));
        _units = units ?? throw new ArgumentNullException(nameof(units));
        _solid.SetFixed(SolidObstacles.OfMap(map, terrain, houses));
        _keepOut = new(houses.StaticNavigationObstacles);
        for (int i = 0; i < map.WorldObjects.Count; i++)
            if (SolidObstacles.TryOf(map.WorldObjects[i], terrain, out SolidBox box))
                cover.SetSpots((MapRock, (uint)i), DerivedCover.Around(box, SolidObstacles.IsRock(map.WorldObjects[i].Visual) ? CoverKind.Rock : CoverKind.Wall, terrain, _solid, _keepOut));
        AddMapObjects(null);
    }

    /// <summary>What vehicles and shells have broken. Without it the cover of the map stays for the whole match.</summary>
    public SceneryDamage? Scenery { get; init; }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    /// <summary>The craters are the only part that does not follow from something that is saved already.</summary>
    public Vector3[] CaptureCraters() => [.. _craters.Select(static crater => crater.Position)];

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_houseVersion != _houses.GeometryVersion) FollowHouses();
        FollowScenery();
        FollowStructures(context.Entities);
        FollowWrecks(context.Entities);
        FollowVehicles(context);
        AddCraters();
    }

    // The breaks are those of the tick before, because this runs ahead of the fighting.
    private void FollowScenery()
    {
        if (Scenery is null) return;
        foreach ((ChunkCoordinate chunk, int cell, _) in Scenery.Latest)
        {
            if (!_breakable.TryGetValue((chunk, cell), out List<int>? items)) continue;
            foreach (int item in items)
                if (SceneryFates.Of(_map.Settlement.Objects[item], Scenery.At).Fate != SceneryFate.Stands) _cover.SetSpots((MapObject, (uint)item), []);
        }
    }

    private void Remember(int number, in SettlementObject item)
    {
        if (!SceneryFates.CanBreak(item)) return;
        Span<Vector2> places = stackalloc Vector2[3];
        foreach (Vector2 place in places[..SceneryFates.Places(item, places)])
        {
            (ChunkCoordinate, int) key = SceneryBreakChunk.At(place);
            if (!_breakable.TryGetValue(key, out List<int>? items)) _breakable.Add(key, items = []);
            if (!items.Contains(number)) items.Add(number);
        }
    }

    private void FollowHouses()
    {
        _houseVersion = _houses.GeometryVersion;
        _solid.SetFixed(SolidObstacles.OfMap(_map, _terrain, _houses));
        _keepOut = new(_houses.StaticNavigationObstacles);
        var changed = new List<Vector2>();
        foreach (SettlementBuildingDefinition house in _houses.Buildings)
            if (_houses.GetCondition(house.ObjectIndex).Stage == SettlementBuildingStage.Rubble && _collapsed.Add(house.ObjectIndex))
                changed.Add(SolidObstacles.Of(_map.Settlement.Objects[house.ObjectIndex]).Middle);
        AddMapObjects(changed);
    }

    /// <param name="near">Only objects near one of these places, or all of them.</param>
    private void AddMapObjects(List<Vector2>? near)
    {
        IReadOnlyList<SettlementObject> objects = _map.Settlement.Objects;
        for (int i = 0; i < objects.Count; i++)
        {
            SettlementObject item = objects[i];
            SettlementModel model = SettlementCatalog.Models[item.Model];
            if (!DerivedCover.TryKind(model, out CoverKind kind)) continue;
            if (near is null) Remember(i, item);
            else if (Scenery is not null && SceneryFates.Of(item, Scenery.At).Fate != SceneryFate.Stands) continue;
            var place = new Vector2(item.X, item.Z) * .001f;
            if (near is not null && !near.Exists(change => Vector2.DistanceSquared(change, place) <= NeighbourMeters * NeighbourMeters)) continue;
            SolidBox box = SolidObstacles.Of(item);
            CoverSpot[] spots;
            if (kind == CoverKind.House && _collapsed.Contains(i))
            {
                spots = DerivedCover.Around(box with { Top = box.Bottom + RubbleMeters }, CoverKind.Rubble, _terrain, _solid, _keepOut);
                if (SolidObstacles.TryCore(box, _houses, i, out SolidBox core)) spots = [.. spots, .. DerivedCover.Around(core, CoverKind.House, _terrain, _solid, _keepOut)];
            }
            else spots = DerivedCover.Of(objects, i, kind, _terrain, _solid, _keepOut);
            _cover.SetSpots((MapObject, (uint)i), spots);
        }
    }

    private void FollowStructures(EntityRegistry entities)
    {
        _standing.Clear();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (Fortification.IsLow(entities, entity)) continue;
            _standing.Add(entity);
            WorldTransform place = entities.GetComponent<WorldTransform>(entity);
            SolidBox box = SolidObstacles.OfBuilding(place.Position, place.Rotation, place.Scale);
            if (_structures.TryGetValue(entity, out SolidBox known) && known == box) continue;
            _structures[entity] = box;
            bool wall = entities.TryGetComponent(entity, out Fortification fortification) && fortification.Kind == FortificationKind.Wall;
            _cover.SetSpots((Structure, entity.Index), DerivedCover.Around(box, wall ? CoverKind.Wall : CoverKind.Building, _terrain, _solid, _keepOut));
        }
        if (_standing.Count == _structures.Count) return;
        _gone.Clear();
        foreach (EntityId entity in _structures.Keys) if (!_standing.Contains(entity)) _gone.Add(entity);
        foreach (EntityId entity in _gone)
        {
            _structures.Remove(entity);
            // The index may already belong to a new building.
            if (!_standing.Any(other => other.Index == entity.Index)) _cover.SetSpots((Structure, entity.Index), []);
        }
    }

    // Wrecks stay for the rest of the match.
    private void FollowWrecks(EntityRegistry entities)
    {
        if (entities.GetComponentCount<UnitWreckPresentationIdentity>() == _wrecks.Count) return;
        foreach (EntityId entity in entities.Query<UnitWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!_wrecks.Add(entity) || !_units.TryGet(entities.GetComponent<UnitWreckPresentationIdentity>(entity).UnitId, out UnitDefinition? unit) ||
                unit!.MovementClass == NavigationMovementClass.Infantry) continue;
            WorldTransform place = entities.GetComponent<WorldTransform>(entity);
            _cover.SetSpots((Wreck, entity.Index), DerivedCover.Around(SolidObstacles.OfBuilding(place.Position, place.Rotation, place.Scale), CoverKind.Wreck, _terrain, _solid, _keepOut));
        }
    }

    // Only while they stand. A squad that walks beside a vehicle finds nothing to hide behind.
    private void FollowVehicles(SimulationContext context)
    {
        EntityRegistry entities = context.Entities;
        if (_vehicles.Count == 0 && entities.GetComponentCount<TroopCarrier>() == 0) return;
        _standing.Clear();
        foreach (EntityId vehicle in entities.Query<TroopCarrier, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.GetComponent<TroopCarrier>(vehicle).SideDoors || !entities.TryGetComponent(vehicle, out GroundMovementState state) ||
                state.Velocity != Vector3.Zero || TacticalCommandUtilities.TryGetMovementIntent(context, vehicle, out _)) continue;
            _standing.Add(vehicle);
            WorldTransform place = entities.GetComponent<WorldTransform>(vehicle);
            SolidBox box = SolidObstacles.OfBuilding(place.Position, place.Rotation, place.Scale);
            if (_vehicles.TryGetValue(vehicle, out SolidBox known) && known == box) continue;
            _vehicles[vehicle] = box;
            _cover.SetSpots((Vehicle, vehicle.Index), DerivedCover.Around(box, CoverKind.Vehicle, _terrain, _solid, _keepOut));
        }
        if (_standing.Count == _vehicles.Count) return;
        _gone.Clear();
        foreach (EntityId vehicle in _vehicles.Keys) if (!_standing.Contains(vehicle)) _gone.Add(vehicle);
        foreach (EntityId vehicle in _gone)
        {
            _vehicles.Remove(vehicle);
            if (!_standing.Any(other => other.Index == vehicle.Index)) _cover.SetSpots((Vehicle, vehicle.Index), []);
        }
    }

    // The events are those of the tick before, because this runs ahead of the fighting.
    private void AddCraters()
    {
        foreach (CombatEvent item in _combat.Events)
        {
            if (item.Type != CombatEventType.Impact || !_artillery.TryGet(item.Weapon, out ArtilleryWeaponDefinition? shell) || shell!.ReachesBehindCover || shell.LeavesNoHole ||
                !_terrain.TrySampleHeight(item.Position.X, item.Position.Z, out float ground) || item.Position.Y > ground + RoofMeters ||
                _craters.Any(crater => Vector2.DistanceSquared(new(crater.Position.X, crater.Position.Z), new(item.Position.X, item.Position.Z)) <
                    CraterSpacingMeters * CraterSpacingMeters)) continue;
            if (_craters.Count == MaximumCraters) _cover.SetSpots((Crater, _craters.Dequeue().Number), []);
            uint number = _nextCrater++;
            _craters.Enqueue((number, item.Position with { Y = ground }));
            _cover.SetSpots((Crater, number), DerivedCover.InCrater(item.Position, _terrain));
        }
    }
}
