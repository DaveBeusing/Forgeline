using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Turns houses, rocks and buildings into the boxes that stop sight and shots.</summary>
public static class SolidObstacles
{
    // The simulation leaves this share of a tall house standing, in every direction.
    private const float CoreShare = .4f;
    // Rocks get narrower towards the top.
    private const float RockShare = .8f;

    /// <summary>Maps without settlements keep the rule that only terrain stops sight and shots.</summary>
    public static bool AppliesTo(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.Settlement.Objects.Count > 0;
    }

    /// <summary>The houses that still stand and the large rocks and barriers of a map.</summary>
    public static SolidBox[] OfMap(BattlefieldDefinition map, ITerrainQuery terrain, SettlementBuildingState houses)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(houses);
        var boxes = new List<SolidBox>();
        foreach (SettlementBuildingDefinition house in houses.Buildings)
        {
            SolidBox walls = Of(map.Settlement.Objects[house.ObjectIndex]);
            if (houses.GetCondition(house.ObjectIndex).Stage != SettlementBuildingStage.Rubble) boxes.Add(walls);
            else if (TryCore(walls, houses, house.ObjectIndex, out SolidBox core)) boxes.Add(core);
        }
        foreach (BattlefieldWorldObjectDefinition item in map.WorldObjects)
            if (TryOf(item, terrain, out SolidBox box)) boxes.Add(box);
        return [.. boxes];
    }

    internal static bool IsRock(WorldVisualId visual) => visual is WorldVisualId.PropRock or WorldVisualId.PropRockSlab or WorldVisualId.PropRockSpire;

    /// <summary>The large rocks and the barriers that belong to a map.</summary>
    internal static bool TryOf(in BattlefieldWorldObjectDefinition item, ITerrainQuery terrain, out SolidBox box)
    {
        box = default;
        bool rock = IsRock(item.Visual);
        if (!rock && item.Visual is not (WorldVisualId.PropBarrier or WorldVisualId.PropBarrierModule) ||
            !terrain.TrySampleHeight(item.Position.X, item.Position.Z, out float ground)) return false;
        Vector2 half = new Vector2(item.Scale.X, item.Scale.Z) * (rock ? .5f * RockShare : .5f);
        box = new(new(item.Position.X, item.Position.Z), Across(item.RotationDegrees * (MathF.PI / 180)), half, ground, ground + item.Scale.Y);
        return true;
    }

    /// <summary>What is left of a tall house after its collapse.</summary>
    internal static bool TryCore(in SolidBox walls, SettlementBuildingState houses, int house, out SolidBox core)
    {
        core = walls with { Half = walls.Half * CoreShare, Top = walls.Bottom + (walls.Top - walls.Bottom) * CoreShare };
        return houses.Buildings.First(item => item.ObjectIndex == house).RetainsCore;
    }

    /// <summary>The walls of a house, which stand at any angle to the axes of the map.</summary>
    public static SolidBox Of(in SettlementObject house)
    {
        SettlementModel model = SettlementCatalog.Models[house.Model];
        // The catalog and the map count in thousandths, and so does the scale of an object.
        float scale = house.ScalePermille * 1e-6f, bottom = house.Y * .001f;
        return new(new(house.X * .001f, house.Z * .001f), Across(house.YawCentidegrees * (MathF.PI / 18000)),
            new Vector2(model.Width, model.Depth) * (scale * .5f), bottom, bottom + model.Height * scale);
    }

    /// <summary>A building of a player. Its place is its middle and its scale is its size.</summary>
    public static SolidBox OfBuilding(Vector3 place, Quaternion rotation, Vector3 size)
    {
        Vector3 across = Vector3.Transform(Vector3.UnitX, rotation);
        return new(new(place.X, place.Z), Vector2.Normalize(new(across.X, across.Z)), new Vector2(size.X, size.Z) * .5f,
            place.Y - size.Y * .5f, place.Y + size.Y * .5f);
    }

    private static Vector2 Across(float yaw)
    {
        (float sine, float cosine) = MathF.SinCos(yaw);
        return new(cosine, -sine);
    }
}

/// <summary>How far infantry under fire ducks. It only matters at walls and other obstacles, never for terrain or smoke.</summary>
public static class InfantryEyes
{
    public const float KneelingMeters = 1, LyingMeters = 1.8f;

    public static float Lowered(EntityRegistry entities, EntityId unit)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out SuppressionState fire) || fire.Level == SuppressionLevel.Normal ||
            !entities.TryGetComponent(unit, out Targetable target) || target.Class != TargetClass.Infantry) return 0;
        return fire.Level == SuppressionLevel.Pinned ? LyingMeters : KneelingMeters;
    }
}

/// <summary>Follows collapsed houses and finished or lost buildings before anything looks or shoots in the same tick.</summary>
public sealed class SolidObstacleSystem : ISimulationSystem
{
    private readonly SolidObstacleSet _obstacles;
    private readonly BattlefieldDefinition _map;
    private readonly ITerrainQuery _terrain;
    private readonly SettlementBuildingState _houses;
    private readonly List<SolidBox> _built = [];
    private readonly bool _applies;
    private ulong _version;

    public SolidObstacleSystem(SolidObstacleSet obstacles, BattlefieldDefinition map, ITerrainQuery terrain, SettlementBuildingState houses)
    {
        _obstacles = obstacles ?? throw new ArgumentNullException(nameof(obstacles));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        _houses = houses ?? throw new ArgumentNullException(nameof(houses));
        _applies = SolidObstacles.AppliesTo(map);
        if (_applies) UpdateHouses();
    }

    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_applies) return;
        if (_version != _houses.GeometryVersion) UpdateHouses();
        EntityRegistry entities = context.Entities;
        _built.Clear();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (Fortification.IsTrench(entities, entity)) continue;
            WorldTransform place = entities.GetComponent<WorldTransform>(entity);
            _built.Add(SolidObstacles.OfBuilding(place.Position, place.Rotation, place.Scale));
        }
        _obstacles.SetBuilt(_built);
    }

    private void UpdateHouses()
    {
        _version = _houses.GeometryVersion;
        _obstacles.SetFixed(SolidObstacles.OfMap(_map, _terrain, _houses));
    }
}
