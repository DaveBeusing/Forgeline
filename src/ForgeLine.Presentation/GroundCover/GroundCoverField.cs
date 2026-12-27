using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Decides what grows where. It follows the drawn ground materials and the fields, streets and buildings of the map.
/// The result depends only on the map, so every match on it shows the same cover. Safe to use from several threads.
/// </summary>
internal sealed class GroundCoverField
{
    private const uint Seed = 0x47524153;
    private const float StreetMarginMeters = .4f, BuildingMarginMeters = .5f;

    private readonly record struct Crop(GroundFootprint Footprint, GroundCoverKind? Kind);
    private sealed class Occupied { internal readonly List<Crop> Crops = []; internal readonly List<GroundFootprint> Bare = []; }

    private readonly TerrainWorld _terrain;
    private readonly TerrainPresentationProfile _materials;
    private readonly Dictionary<(int X, int Z), Occupied> _occupied = [];

    internal GroundCoverField(TerrainWorld terrain, TerrainPresentationProfile materials, SettlementPlan settlement)
    {
        _terrain = terrain;
        _materials = materials;
        var tiles = new Dictionary<(int, int), List<Vector2>>();
        foreach (SettlementObject item in settlement.Objects)
        {
            SettlementModel model = SettlementCatalog.Models[item.Model];
            float scale = item.ScalePermille / 1_000_000f;
            var footprint = new GroundFootprint(new(item.X / 1000f, item.Z / 1000f), model.Width * scale * .5f, model.Depth * scale * .5f, Radians(item.YawCentidegrees));
            if (model.Role == SettlementRole.Crop)
            {
                GroundCoverKind? kind = model.Name switch { "field_wheat" => GroundCoverKind.Wheat, "field_crop" => GroundCoverKind.LowCrop, _ => null };
                // Neighboring tiles touch, so nothing may grow in a gap between them.
                Add(footprint with { HalfWidth = 4.01f, HalfDepth = 4.01f }, (cell, f) => cell.Crops.Add(new(f, kind)));
                (int, int) key = Key(footprint.Center);
                if (!tiles.TryGetValue(key, out var centers)) tiles.Add(key, centers = []);
                centers.Add(footprint.Center);
            }
            else if (model.Role == SettlementRole.Building)
                Add(footprint with { HalfWidth = footprint.HalfWidth + BuildingMarginMeters, HalfDepth = footprint.HalfDepth + BuildingMarginMeters }, (cell, f) => cell.Bare.Add(f));
        }
        foreach (SettlementStreet street in settlement.Streets)
        {
            Vector2 along = street.End - street.Start;
            Add(new((street.Start + street.End) / 2, street.WidthMeters / 2 + StreetMarginMeters, along.Length() / 2 + StreetMarginMeters, MathF.Atan2(along.X, along.Y)),
                (cell, f) => cell.Bare.Add(f));
        }
        foreach (SettlementGround ground in settlement.Grounds)
        {
            var footprint = new GroundFootprint(new(ground.X / 1000f, ground.Z / 1000f), ground.HalfWidth / 1000f, ground.HalfDepth / 1000f, Radians(ground.YawCentidegrees));
            if (ground.Kind == SettlementGroundKind.Track) Add(footprint, (cell, f) => cell.Bare.Add(f));
            // A field without crop tiles has been harvested.
            else if (ground.Kind == SettlementGroundKind.Field && !Around(footprint).Any(key => tiles.TryGetValue(key, out var centers) && centers.Any(footprint.Contains)))
                Add(footprint, (cell, f) => cell.Crops.Add(new(f, GroundCoverKind.Stubble)));
        }

        static float Radians(ushort centidegrees) => centidegrees * MathF.PI / 18000;
    }

    /// <summary>Null when the cell lies outside of the map.</summary>
    internal GroundCoverCell? Build(int cellX, int cellZ)
    {
        const int side = GroundCoverCell.Side, corners = side + 1, squares = GroundCoverPatch.Squares;
        Vector2 origin = new(cellX * GroundCoverCell.SizeMeters, cellZ * GroundCoverCell.SizeMeters);
        AxisAlignedBounds map = _terrain.WorldBounds;
        if (origin.X < map.Minimum.X || origin.Y < map.Minimum.Z || origin.X >= map.Maximum.X || origin.Y >= map.Maximum.Z) return null;
        // The far border itself no longer belongs to any terrain chunk.
        Vector2 end = new Vector2(map.Maximum.X, map.Maximum.Z) - new Vector2(.01f);
        Span<Corner> ground = stackalloc Corner[corners * corners];
        float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
        for (int z = 0; z < corners; z++)
        for (int x = 0; x < corners; x++)
        {
            Vector2 point = Vector2.Min(origin + new Vector2(x, z) * GroundCoverPatch.SizeMeters, end);
            if (!TrySample(point, out Corner corner)) return null;
            ground[z * corners + x] = corner;
            lowest = MathF.Min(lowest, corner.Height);
            highest = MathF.Max(highest, corner.Height);
        }
        _occupied.TryGetValue((cellX, cellZ), out Occupied? occupied);
        var patches = new List<GroundCoverPatch>(side * side + side);
        Span<ulong> present = stackalloc ulong[6];
        for (int pz = 0; pz < side; pz++)
        for (int px = 0; px < side; px++)
        {
            ref readonly Corner c0 = ref ground[pz * corners + px], c1 = ref ground[pz * corners + px + 1];
            ref readonly Corner c2 = ref ground[(pz + 1) * corners + px], c3 = ref ground[(pz + 1) * corners + px + 1];
            present.Clear();
            float row = 0;
            Vector2 patch = origin + new Vector2(px, pz) * GroundCoverPatch.SizeMeters;
            for (int sz = 0; sz < squares; sz++)
            for (int sx = 0; sx < squares; sx++)
            {
                Vector2 share = new((sx + .5f) / squares, (sz + .5f) / squares);
                Vector2 point = patch + share * GroundCoverPatch.SizeMeters;
                if (occupied is not null && occupied.Bare.Exists(f => f.Contains(point))) continue;
                GroundCoverKind? kind;
                int crop = occupied is null ? -1 : occupied.Crops.FindIndex(c => c.Footprint.Contains(point));
                if (crop >= 0) { kind = occupied!.Crops[crop].Kind; row = occupied.Crops[crop].Footprint.Yaw; }
                else
                {
                    Vector3 growth = Vector3.Lerp(Vector3.Lerp(c0.Growth, c1.Growth, share.X), Vector3.Lerp(c2.Growth, c3.Growth, share.X), share.Y);
                    // Half of the choice is noise of a few meters, so that plants stand in clumps instead of evenly mixed.
                    int gx = (int)MathF.Floor(point.X / GroundCoverPatch.SquareMeters), gz = (int)MathF.Floor(point.Y / GroundCoverPatch.SquareMeters);
                    float draw = .45f * Hash(gx, gz, 1) + .55f * Noise(point / 5, 2);
                    kind = draw < growth.X ? GroundCoverKind.MeadowGrass : draw < growth.X + growth.Y ? GroundCoverKind.DryGrass :
                        draw < growth.X + growth.Y + growth.Z ? GroundCoverKind.Reeds : null;
                }
                if (kind is { } grown) present[(int)grown] |= 1UL << sz * squares + sx;
            }
            for (int kind = 0; kind < present.Length; kind++)
            {
                if (present[kind] == 0) continue;
                patches.Add(new()
                {
                    Origin = patch, RowYaw = row, Shift = Hash((int)(patch.X / 4), (int)(patch.Y / 4), 3 + (uint)kind),
                    Heights = new(c0.Height, c1.Height, c2.Height, c3.Height), Present = present[kind],
                    Color0 = c0.Color | (uint)kind << 24, Color1 = c1.Color, Color2 = c2.Color, Color3 = c3.Color
                });
            }
        }
        return new(cellX, cellZ, [.. patches], lowest, highest);
    }

    private readonly record struct Corner(float Height, Vector3 Growth, uint Color);

    private bool TrySample(Vector2 point, out Corner corner)
    {
        corner = default;
        if (!_terrain.TrySampleHeight(point.X, point.Y, out float height) || !_terrain.TrySampleNormal(point.X, point.Y, out Vector3 normal)) return false;
        var position = new Vector3(point.X, height, point.Y);
        Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
        _materials.CalculateMaterialWeights(position, normal, weights);
        Vector4 color = _materials.SampleBaseColor(position, normal);
        corner = new(height, Growth(weights), GroundCoverPatch.Pack(new(color.X, color.Y, color.Z)));
        return true;
    }

    /// <summary>Shares of meadow grass, dry grass and reeds on a mixture of ground materials.</summary>
    internal static Vector3 Growth(ReadOnlySpan<float> weights)
    {
        float built = weights[(int)TerrainMaterialSlot.IndustrialGround] + weights[(int)TerrainMaterialSlot.Concrete] +
            weights[(int)TerrainMaterialSlot.Scorched] + weights[(int)TerrainMaterialSlot.Gravel];
        float open = (1 - Smooth(.08f, .4f, built)) * (1 - Smooth(.2f, .6f, weights[(int)TerrainMaterialSlot.Rock]));
        return new Vector3(Smooth(.1f, .5f, weights[(int)TerrainMaterialSlot.GrassGround]),
            .45f * Smooth(.25f, .6f, weights[(int)TerrainMaterialSlot.Dirt]), .35f * Smooth(.35f, .75f, weights[(int)TerrainMaterialSlot.Mud])) * open;
    }

    private static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private void Add(GroundFootprint footprint, Action<Occupied, GroundFootprint> add)
    {
        foreach ((int, int) key in Around(footprint))
        {
            if (!_occupied.TryGetValue(key, out Occupied? cell)) _occupied.Add(key, cell = new());
            add(cell, footprint);
        }
    }

    private static (int X, int Z) Key(Vector2 point) =>
        ((int)MathF.Floor(point.X / GroundCoverCell.SizeMeters), (int)MathF.Floor(point.Y / GroundCoverCell.SizeMeters));

    private static IEnumerable<(int X, int Z)> Around(GroundFootprint footprint)
    {
        var (minX, minZ) = Key(footprint.Center - footprint.Extent);
        var (maxX, maxZ) = Key(footprint.Center + footprint.Extent);
        for (int z = minZ; z <= maxZ; z++) for (int x = minX; x <= maxX; x++) yield return (x, z);
    }

    private static float Noise(Vector2 point, uint channel)
    {
        int x = (int)MathF.Floor(point.X), z = (int)MathF.Floor(point.Y);
        float u = point.X - x, v = point.Y - z;
        u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
        return float.Lerp(float.Lerp(Hash(x, z, channel), Hash(x + 1, z, channel), u), float.Lerp(Hash(x, z + 1, channel), Hash(x + 1, z + 1, channel), u), v);
    }

    private static float Hash(int x, int z, uint channel)
    {
        uint hash = unchecked((uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ (channel + Seed) * 0xC2B2AE3Du);
        hash ^= hash >> 15; hash = unchecked(hash * 0x2C1B3C6Du);
        hash ^= hash >> 12; hash = unchecked(hash * 0x297A2D39u);
        hash ^= hash >> 15;
        return (hash >> 8) / 16777216f;
    }
}
