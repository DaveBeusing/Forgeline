using System.Numerics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

public enum SettlementBuildingStage : byte { Intact, Damaged, Ruined, Rubble }
public enum SettlementMaterialClass : byte { Wood, Brick, Concrete, Metal }

/// <summary>Identity is the object's existing index in the immutable settlement plan, not an ECS entity.</summary>
public sealed record SettlementBuildingDefinition(int ObjectIndex, SettlementMaterialClass Material,
    int MaximumHealth, AxisAlignedBounds Bounds, bool RetainsCore, IReadOnlyList<AxisAlignedBounds> OriginalObstacles)
{
    /// <summary>The walls as they stop sight and shots.</summary>
    public SolidBox Walls { get; init; }
    /// <summary>The ground it covers, as high as the model. An obstacle for navigation may be higher.</summary>
    public AxisAlignedBounds Standing => new(Bounds.Minimum with { Y = Walls.Bottom }, Bounds.Maximum with { Y = Walls.Top });
}

public readonly record struct SettlementBuildingChange(int ObjectIndex, int Health)
{
    public ulong StageChangedAtTick { get; init; }
}
public readonly record struct SettlementBuildingCondition(int Health, int MaximumHealth, SettlementBuildingStage Stage);

/// <summary>Only changed health is stored. Map objects and unchanged/intact conditions remain implied.</summary>
public sealed class SettlementBuildingState
{
    private readonly Dictionary<int, SettlementBuildingDefinition> _byObject = new();
    private readonly SortedDictionary<int, int> _health = new();
    private readonly Dictionary<int, ulong> _stageTicks = new();
    private readonly AxisAlignedBounds[] _permanent;
    private readonly List<AxisAlignedBounds> _static = new();
    private readonly List<AxisAlignedBounds> _scenery = new();
    // The boxes of all standing houses as the map has them, and where those of each house begin.
    private readonly AxisAlignedBounds[] _original;
    private readonly int[] _firstPiece;
    private readonly ObstacleIndex _areas;
    // Numbers in Buildings, as of the last rebuild.
    private readonly HashSet<int> _rubble = [];
    private readonly List<int> _hit = [];
    private ObstacleIndex? _walls;
    private readonly WoodMap? _woods;
    private ulong _builtGeometry;
    private ulong _tick;

    public SettlementBuildingState(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        int permanentCount = map.StandingObstacles.Count - map.Settlement.Obstacles.Count;
        if (permanentCount < 0) throw new ArgumentException("Settlement obstacles must belong to the map.", nameof(map));
        _permanent = map.StandingObstacles.Take(permanentCount).ToArray();
        _original = [.. map.Settlement.Obstacles];
        _woods = map.TacticalAreas.Woods;
        var firstPiece = new List<int>();
        var buildings = new List<SettlementBuildingDefinition>();
        int obstacle = 0;
        for (int index = 0; index < map.Settlement.Objects.Count; index++)
        {
            SettlementObject item = map.Settlement.Objects[index];
            SettlementModel model = SettlementCatalog.Models[item.Model];
            if (model.Role != SettlementRole.Building) continue;
            long halfU = (long)model.Width * item.ScalePermille / 2000;
            long halfV = (long)model.Depth * item.ScalePermille / 2000;
            int count = map.Settlement.ExactObstacles ? SettlementFootprint.CountPieces(item) : item.YawCentidegrees % 9000 == 0 ? 1 : (int)((Math.Max(halfU, halfV) * 2 + 7999) / 8000);
            if (obstacle + count > map.Settlement.Obstacles.Count)
                throw new ArgumentException("Settlement building geometry does not match its stored plan.", nameof(map));
            AxisAlignedBounds[] pieces = _original[obstacle..(obstacle + count)];
            firstPiece.Add(obstacle);
            obstacle += count;
            Vector3 minimum = pieces[0].Minimum, maximum = pieces[0].Maximum;
            foreach (var piece in pieces) { minimum = Vector3.Min(minimum, piece.Minimum); maximum = Vector3.Max(maximum, piece.Maximum); }
            SettlementMaterialClass material = Material(model.Name);
            int basis = material switch { SettlementMaterialClass.Wood => 180, SettlementMaterialClass.Brick => 360,
                SettlementMaterialClass.Concrete => 720, _ => 420 };
            // A cathedral and a weir outlast everything else, but not a whole battle around them.
            int areaScale = model.Name is "cathedral" or "weir" ? 16 : (int)Math.Clamp((long)model.Width * model.Depth / 200_000_000, 1, 4);
            var definition = new SettlementBuildingDefinition(index, material, basis * areaScale,
                new(minimum, maximum), (long)model.Height * item.ScalePermille >= 18_000_000, Array.AsReadOnly(pieces)) { Walls = SolidObstacles.Of(item) };
            buildings.Add(definition); _byObject.Add(index, definition);
        }
        if (obstacle != map.Settlement.Obstacles.Count)
            throw new ArgumentException("Settlement geometry contains unowned building obstacles.", nameof(map));
        Buildings = buildings.AsReadOnly();
        _firstPiece = [.. firstPiece, obstacle];
        _areas = new([.. buildings.Select(static building => building.Bounds)]);
        RebuildGeometry();
    }

    public IReadOnlyList<SettlementBuildingDefinition> Buildings { get; }
    public IReadOnlyList<AxisAlignedBounds> StaticNavigationObstacles => _static;
    public IReadOnlyList<AxisAlignedBounds> SceneryObstacles => _scenery;
    /// <summary>Finds the <see cref="StaticNavigationObstacles"/> near a place. It is a new one after every collapse.</summary>
    public ObstacleIndex Walls => _walls ??= new([.. _static]);
    public int ChangedCount => _health.Count;
    public ulong GeometryVersion { get; private set; }

    public SettlementBuildingDefinition GetBuilding(int objectIndex) => _byObject.TryGetValue(objectIndex, out var item) ? item :
        throw new ArgumentOutOfRangeException(nameof(objectIndex));

    public SettlementBuildingCondition GetCondition(int objectIndex)
    {
        var definition = GetBuilding(objectIndex);
        int health = _health.GetValueOrDefault(objectIndex, definition.MaximumHealth);
        SettlementBuildingStage stage = health == definition.MaximumHealth ? SettlementBuildingStage.Intact : health == 0 ?
            SettlementBuildingStage.Rubble : health * 100L <= definition.MaximumHealth * 35L ?
                SettlementBuildingStage.Ruined : SettlementBuildingStage.Damaged;
        return new(health, definition.MaximumHealth, stage);
    }

    public SettlementBuildingChange[] CaptureChanges() => _health.Select(pair => new SettlementBuildingChange(pair.Key, pair.Value)
        { StageChangedAtTick = _stageTicks.GetValueOrDefault(pair.Key) }).ToArray();

    internal bool IsRubble(int objectIndex) => _health.Count > 0 && _health.TryGetValue(objectIndex, out int health) && health == 0;
    internal void BeginDamageTick(SimulationTick tick) => _tick = tick.Value;
    internal ulong StageChangedAtTick(int objectIndex) => _stageTicks.GetValueOrDefault(objectIndex);

    internal bool ApplyDamage(int objectIndex, int damage)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(damage);
        SettlementBuildingCondition before = GetCondition(objectIndex);
        int after = Math.Max(0, before.Health - damage);
        if (after == before.Health) return false;
        _health[objectIndex] = after;
        if (GetCondition(objectIndex).Stage != before.Stage) _stageTicks[objectIndex] = _tick;
        if (after == 0) GeometryVersion++;
        return true;
    }

    internal int ApplyBlast(Vector3 position, float radius, double damage, double minimumFraction = .25)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
            !float.IsFinite(radius) || radius <= 0 || !double.IsFinite(damage) || damage <= 0 ||
            !double.IsFinite(minimumFraction) || minimumFraction < 0 || minimumFraction > 1)
            throw new ArgumentOutOfRangeException(nameof(damage), "Building damage needs a finite bounded blast.");
        int changed = 0;
        _hit.Clear();
        foreach (int number in _areas.Near(position.X - radius, position.Z - radius, position.X + radius, position.Z + radius))
            if (!_hit.Contains(number)) _hit.Add(number);
        _hit.Sort();
        foreach (int number in _hit)
        {
            var building = Buildings[number];
            if (_health.GetValueOrDefault(building.ObjectIndex, building.MaximumHealth) == 0) continue;
            float x = Math.Clamp(position.X, building.Bounds.Minimum.X, building.Bounds.Maximum.X);
            float z = Math.Clamp(position.Z, building.Bounds.Minimum.Z, building.Bounds.Maximum.Z);
            double distance = Math.Sqrt((double)(x - position.X) * (x - position.X) + (double)(z - position.Z) * (z - position.Z));
            if (distance > radius) continue;
            double fraction = 1 - distance / radius * (1 - minimumFraction);
            int amount = (int)Math.Clamp(Math.Floor(damage * fraction + .5), 0, int.MaxValue);
            if (ApplyDamage(building.ObjectIndex, amount)) changed++;
        }
        return changed;
    }

    internal void FlushGeometry()
    {
        if (_builtGeometry != GeometryVersion) RebuildGeometry();
    }

    /// <summary>Rubble slows vehicles, and the real woods of a place slow everybody.</summary>
    public float MaximumSpeedScale(Vector3 position, NavigationMovementClass movementClass)
    {
        if (_woods?.Contains(position.X, position.Z) == true) return movementClass switch { NavigationMovementClass.Infantry => .85f, NavigationMovementClass.Wheeled => .5f, _ => .65f };
        if (movementClass == NavigationMovementClass.Infantry) return 1;
        if (_rubble.Count == 0) return 1;
        foreach (int number in _areas.Near(position.X, position.Z, position.X, position.Z))
        {
            ref readonly AxisAlignedBounds area = ref _areas.Boxes[number];
            if (position.X >= area.Minimum.X && position.X <= area.Maximum.X &&
                position.Z >= area.Minimum.Z && position.Z <= area.Maximum.Z && _rubble.Contains(number))
                return movementClass == NavigationMovementClass.Wheeled ? .55f : .7f;
        }
        return 1;
    }

    private void RebuildGeometry()
    {
        _static.Clear(); _static.AddRange(_permanent); _scenery.Clear(); _rubble.Clear(); _walls = null;
        int copied = 0;
        for (int number = 0; number < Buildings.Count && _health.Count > 0; number++)
        {
            SettlementBuildingDefinition building = Buildings[number];
            if (!_health.TryGetValue(building.ObjectIndex, out int health) || health != 0) continue;
            _scenery.AddRange(_original.AsSpan(copied.._firstPiece[number]));
            copied = _firstPiece[number + 1];
            _rubble.Add(number);
            if (!building.RetainsCore) continue;
            Vector3 middle = (building.Bounds.Minimum + building.Bounds.Maximum) * .5f;
            Vector3 half = (building.Bounds.Maximum - building.Bounds.Minimum) * .2f;
            _scenery.Add(new(new(middle.X - half.X, building.Bounds.Minimum.Y, middle.Z - half.Z),
                new(middle.X + half.X, building.Bounds.Minimum.Y + half.Y * 2, middle.Z + half.Z)));
        }
        _scenery.AddRange(_original.AsSpan(copied..));
        _static.AddRange(_scenery); _builtGeometry = GeometryVersion;
    }

    private static SettlementMaterialClass Material(string name) =>
        name.StartsWith("house_log", StringComparison.Ordinal) || name.StartsWith("barn_", StringComparison.Ordinal) ||
        name is "shed_wood" or "hall_saw" ? SettlementMaterialClass.Wood :
        name.StartsWith("apartment_", StringComparison.Ordinal) || name.StartsWith("office", StringComparison.Ordinal) || name == "weir" ? SettlementMaterialClass.Concrete :
        name.StartsWith("hall_", StringComparison.Ordinal) || name.StartsWith("garage_", StringComparison.Ordinal) ||
        name is "silo" or "water_tower" or "smokestack" or "tank" or "station_hall" or "blast_furnace" or "gas_holder" or "container_crane" or "container_stack" ? SettlementMaterialClass.Metal : SettlementMaterialClass.Brick;
}
