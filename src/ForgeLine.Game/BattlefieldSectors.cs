using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>A named part of a map. It is for orientation only and has no effect on the rules of a match.</summary>
public readonly record struct BattlefieldSector(string Key, string Name, Vector2 Center);

/// <summary>A straight piece of the border between two sectors.</summary>
public readonly record struct BattlefieldSectorBorder(int First, int Second, Vector2 Start, Vector2 End);

/// <summary>
/// Divides a map into named sectors. Every point belongs to the sector with the nearest center, so the sectors
/// cover the whole map without gaps. The sectors are not part of the map file and do not change its identity.
/// </summary>
public sealed class BattlefieldSectors
{
    public const int MaximumSectors = 24;
    private readonly BattlefieldSector[] _sectors;
    private readonly BattlefieldSectorBorder[] _borders;

    public BattlefieldSectors(IReadOnlyList<BattlefieldSector> sectors, in AxisAlignedBounds worldBounds)
    {
        ArgumentNullException.ThrowIfNull(sectors);
        if (sectors.Count is 0 or > MaximumSectors)
            throw new ArgumentException($"A map needs 1 to {MaximumSectors} sectors.", nameof(sectors));
        _sectors = [.. sectors];
        WorldBounds = worldBounds;
        for (int i = 0; i < _sectors.Length; i++)
        {
            BattlefieldSector sector = _sectors[i];
            if (string.IsNullOrWhiteSpace(sector.Key) || string.IsNullOrWhiteSpace(sector.Name))
                throw new ArgumentException("A sector needs a key and a name.", nameof(sectors));
            if (!(sector.Center.X >= worldBounds.Minimum.X && sector.Center.X <= worldBounds.Maximum.X &&
                  sector.Center.Y >= worldBounds.Minimum.Z && sector.Center.Y <= worldBounds.Maximum.Z))
                throw new ArgumentException($"The center of sector '{sector.Key}' lies outside the map.", nameof(sectors));
            for (int other = 0; other < i; other++)
                if (_sectors[other].Key == sector.Key || _sectors[other].Name == sector.Name || _sectors[other].Center == sector.Center)
                    throw new ArgumentException($"Sector '{sector.Key}' exists twice.", nameof(sectors));
        }
        _borders = CreateBorders();
    }

    public AxisAlignedBounds WorldBounds { get; }
    public ReadOnlySpan<BattlefieldSector> Sectors => _sectors;
    public ReadOnlySpan<BattlefieldSectorBorder> Borders => _borders;

    public static BattlefieldSectors Create(BattlefieldDefinition battlefield, in AxisAlignedBounds worldBounds)
    {
        ArgumentNullException.ThrowIfNull(battlefield);
        return new(WithFields(battlefield, battlefield.Metadata.Key switch
        {
            "prototype.vertical_slice" => CentralDivide(),
            SplitBasinBattlefield.MapKey => SplitBasin(),
            _ => Derive(battlefield, worldBounds)
        }), worldBounds);
    }

    // Every resource field is a sector of its own. Other centers so close that the field would belong to both give way, except the bases.
    private static IReadOnlyList<BattlefieldSector> WithFields(BattlefieldDefinition battlefield, IReadOnlyList<BattlefieldSector> others)
    {
        BattlefieldSiteDefinition[] yards = [.. battlefield.Sites.Where(static site => ProceduralStrategicLayoutGenerator.IsField(site))];
        if (yards.Length == 0) return others;
        var fields = new List<BattlefieldSector>();
        foreach (BattlefieldSiteDefinition yard in yards)
        {
            string key = yard.Key[ProceduralStrategicLayoutGenerator.FieldPrefix.Length..];
            Vector2[] places = [Ground(yard.Position), .. battlefield.Resources.Where(r => r.Key.StartsWith(key + ".", StringComparison.Ordinal)).Select(r => Ground(r.Center))];
            Vector2 center = places.Aggregate(Vector2.Zero, static (sum, place) => sum + place) / places.Length;
            string height = center.Y < battlefield.Metadata.HeightMeters * .4f ? "North " : center.Y > battlefield.Metadata.HeightMeters * .6f ? "South " : "";
            string side = center.X < battlefield.Metadata.WidthMeters * .47f ? "West " : center.X > battlefield.Metadata.WidthMeters * .53f ? "East " : height.Length == 0 ? "Middle " : "";
            string name = height + side + (battlefield.Resources.Any(r => r.ResourceId == ForgeLine.Core.ResourceIds.RareElements && r.Key.StartsWith(key + ".", StringComparison.Ordinal)) ? "Rare Field" : "Field"), unique = name;
            for (int same = 2; fields.Exists(s => s.Name == unique); same++) unique = FormattableString.Invariant($"{name} {same}");
            fields.Add(new(unique.Replace(' ', '.').ToLowerInvariant(), unique, center));
        }
        BattlefieldSector[] kept = [.. others.Where(other => other.Name.EndsWith(" Base", StringComparison.Ordinal) && !other.Name.EndsWith("Forward Base", StringComparison.Ordinal) || !fields.Exists(field => Vector2.Distance(field.Center, other.Center) < FieldRoomMeters))];
        return [.. kept.Take(MaximumSectors - fields.Count), .. fields];
    }

    /// <summary>The farthest deposit of a field lies 91 m from its middle, so a center this far away never takes one.</summary>
    private const float FieldRoomMeters = 272;

    /// <summary>Index of the sector that contains the point. Points outside the map belong to the nearest sector.</summary>
    public int Find(float x, float z)
    {
        int nearest = 0;
        float distance = float.MaxValue;
        for (int i = 0; i < _sectors.Length; i++)
        {
            float candidate = Vector2.DistanceSquared(_sectors[i].Center, new(x, z));
            if (candidate >= distance) continue;
            distance = candidate;
            nearest = i;
        }
        return nearest;
    }

    // The names follow the ones the map already uses. "North" is therefore the side with small Z values.
    private static BattlefieldSector[] CentralDivide() =>
    [
        new("west.base", "West Base", new(470, 1536)),
        new("west.junction", "West Junction", new(1080, 1536)),
        new("northwest", "Northwest Expansion", new(900, 760)),
        new("west.mine", "West Mine", new(560, 440)),
        new("southwest", "Southwest Expansion", new(900, 2330)),
        new("center.ridge", "Central Ridge", new(1536, 1550)),
        new("north.bridge", "North Bridge", new(1536, 920)),
        new("north.ridge", "North Ridge", new(1536, 330)),
        new("south.ford", "South Ford", new(1536, 2200)),
        new("south.quarry", "South Quarry", new(1536, 2740)),
        new("northeast", "Northeast Expansion", new(2160, 760)),
        new("east.junction", "East Junction", new(1992, 1536)),
        new("east.mine", "East Mine", new(2510, 2640)),
        new("southeast", "Southeast Expansion", new(2160, 2330)),
        new("east.base", "East Base", new(2602, 1536))
    ];

    private static BattlefieldSector[] SplitBasin() =>
    [
        new("west.base", "West Base", new(370, 1024)),
        new("west.overlook", "West Overlook", new(650, 560)),
        new("west.outpost", "West Outpost", new(620, 1500)),
        new("west.staging", "West Staging", new(760, 1900)),
        new("north.ridge", "North Ridge", new(1024, 380)),
        new("basin.bridge", "Basin Bridge", new(1024, 1024)),
        new("outer.ford", "Outer Ford", new(1024, 1620)),
        new("east.overlook", "East Overlook", new(1398, 560)),
        new("east.outpost", "East Outpost", new(1428, 1500)),
        new("east.staging", "East Staging", new(1288, 1900)),
        new("east.base", "East Base", new(1678, 1024))
    ];

    // Generated maps have starts, sites and contested resources, but no names a player could read.
    private static List<BattlefieldSector> Derive(BattlefieldDefinition battlefield, in AxisAlignedBounds bounds)
    {
        var middle = new Vector2((bounds.Minimum.X + bounds.Maximum.X) * .5f, (bounds.Minimum.Z + bounds.Maximum.Z) * .5f);
        AxisAlignedBounds area = bounds;
        var sectors = new List<BattlefieldSector>();
        void Add(string name, Vector2 center)
        {
            center = Vector2.Clamp(center, new(area.Minimum.X, area.Minimum.Z), new(area.Maximum.X, area.Maximum.Z));
            // Centers close together would only give slivers.
            if (sectors.Count == MaximumSectors || sectors.Any(s => Vector2.Distance(s.Center, center) < 96)) return;
            int same = 1;
            string unique = name;
            while (sectors.Any(s => s.Name == unique)) unique = FormattableString.Invariant($"{name} {++same}");
            sectors.Add(new(unique.Replace(' ', '.').ToLowerInvariant(), unique, center));
        }
        string Side(float x) => x < middle.X ? "West" : "East";
        foreach (BattlefieldStartPosition start in battlefield.Starts)
            Add(Side(start.CommandCorePosition.X) + " Base", Ground(start.CommandCorePosition));
        foreach (BattlefieldSiteDefinition site in battlefield.Sites)
            if (!ProceduralStrategicLayoutGenerator.IsField(site)) Add($"{Side(site.Position.X)} {site.Kind switch
            {
                BattlefieldSiteKind.Expansion => "Expansion",
                BattlefieldSiteKind.MiningOutpost => "Mine",
                _ => "Forward Base"
            }}", Ground(site.Position));
        if (!battlefield.Sites.Any(static site => ProceduralStrategicLayoutGenerator.IsField(site)))
        foreach (bool south in new[] { false, true })
        {
            Vector2[] fields = [.. battlefield.Resources.Where(r => r.Contested && r.Center.Z >= middle.Y == south).Select(r => Ground(r.Center))];
            if (fields.Length > 0)
                Add(south ? "South Fields" : "North Fields", fields.Aggregate(Vector2.Zero, (sum, field) => sum + field) / fields.Length);
        }
        Add("Center", middle);
        return sectors;
    }

    private static Vector2 Ground(Vector3 position) => new(position.X, position.Z);

    // The border of two sectors is the part of their perpendicular bisector that no third center is closer to.
    private BattlefieldSectorBorder[] CreateBorders()
    {
        var borders = new List<BattlefieldSectorBorder>();
        for (int first = 0; first < _sectors.Length; first++)
            for (int second = first + 1; second < _sectors.Length; second++)
            {
                Vector2 a = _sectors[first].Center, b = _sectors[second].Center;
                Vector2 origin = (a + b) * .5f, towards = b - a;
                Vector2 direction = Vector2.Normalize(new(-towards.Y, towards.X));
                float from = -1e6f, to = 1e6f;
                // Keeps the part of the line where dot(normal, point) <= limit.
                void Clip(Vector2 normal, float limit)
                {
                    float slope = Vector2.Dot(normal, direction), rest = limit - Vector2.Dot(normal, origin);
                    if (MathF.Abs(slope) < 1e-6f) { if (rest < 0) to = from; }
                    else if (slope > 0) to = MathF.Min(to, rest / slope);
                    else from = MathF.Max(from, rest / slope);
                }
                Clip(-Vector2.UnitX, -WorldBounds.Minimum.X);
                Clip(Vector2.UnitX, WorldBounds.Maximum.X);
                Clip(-Vector2.UnitY, -WorldBounds.Minimum.Z);
                Clip(Vector2.UnitY, WorldBounds.Maximum.Z);
                for (int other = 0; other < _sectors.Length && to > from; other++)
                {
                    if (other == first || other == second) continue;
                    Vector2 c = _sectors[other].Center;
                    Clip((c - a) * 2, c.LengthSquared() - a.LengthSquared());
                }
                if (to - from > 1) borders.Add(new(first, second, origin + direction * from, origin + direction * to));
            }
        return [.. borders];
    }
}
