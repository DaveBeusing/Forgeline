using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Gives every building of a settlement its own look and fills the yards. Both follow from the plan alone, so every match
/// on a map shows the same places. Nothing here is part of the map: navigation, cover and saves do not know it.
/// </summary>
internal static class SettlementYards
{
    /// <summary>Two equal houses this close to each other differ in their walls, their roof or their brightness.</summary>
    internal const float NeighborMeters = 60;
    private const int LargestStep = 700;
    private const float Gap = .35f;
    private const string Prefix = "yard_";

    // Models with the same size and other walls, roofs, windows and wear.
    private static readonly ushort[][] Families = CreateFamilies();
    private static readonly byte[] Brightness = [255, 236, 216];

    private enum Yard { None, House, Farm, Ruin, Block, Shop, Works, Compound }

    private readonly record struct Choice(string Name, int Weight, bool AtWall = false);

    // Things of one kind of yard. A larger weight makes one more frequent.
    private static readonly Choice[] House =
    [
        new("woodpile", 4, AtWall: true), new("laundry", 3), new("vegetable_bed", 5), new("greenhouse", 2), new("well", 2), new("dog_house", 2),
        new("coop", 2), new("lean_to", 2), new("bins", 3, AtWall: true), new("bench", 3, AtWall: true), new("barrels", 1, AtWall: true)
    ];
    private static readonly Choice[] Farm =
    [
        new("woodpile", 3, AtWall: true), new("cart", 4), new("trough", 4), new("coop", 3), new("well", 2), new("barrels", 2, AtWall: true),
        new("pallets", 2, AtWall: true), new("vegetable_bed", 2), new("scrap", 1), new("greenhouse", 1)
    ];
    private static readonly Choice[] HarvestHouse = [.. House, new("log_pile", 5), new("pumpkins", 6)];
    private static readonly Choice[] HarvestFarm = [.. Farm, new("log_pile", 6), new("pumpkins", 5)];
    private static readonly Choice[] Ruin = [new("scrap", 4), new("barrels", 1), new("pallets", 1), new("bins", 1)];
    private static readonly Choice[] Block =
    [
        new("bench", 5), new("dumpster", 3), new("carpet_rack", 3), new("laundry", 3), new("swing", 2), new("slide", 2), new("sandbox", 3),
        new("bins", 2, AtWall: true), new("transformer", 1)
    ];
    private static readonly Choice[] Shop =
    [
        new("dumpster", 4, AtWall: true), new("pallets", 4, AtWall: true), new("bins", 3, AtWall: true), new("barrels", 1, AtWall: true), new("cable_drum", 1)
    ];
    private static readonly Choice[] Works =
    [
        new("pallets", 4, AtWall: true), new("pipes", 3), new("cable_drum", 3), new("barrels", 4, AtWall: true), new("scrap", 3),
        new("dumpster", 2, AtWall: true), new("transformer", 1), new("antenna", 1)
    ];

    private static readonly Choice[] Compound =
    [
        new("woodpile", 3, AtWall: true), new("laundry", 4), new("cart", 3), new("trough", 2), new("barrels", 3, AtWall: true), new("bench", 3, AtWall: true),
        new("pallets", 1, AtWall: true)
    ];

    /// <summary>The objects of the plan in their final look, followed by the yard objects.</summary>
    /// <param name="harvest">Adds stacked wood, pumpkins on the fields and camps on harvested land.</param>
    internal static SettlementObject[] Create(SettlementPlan plan, ITerrainQuery? ground, bool harvest = false)
    {
        SettlementObject[] result = [.. plan.Objects];
        Vary(result);
        return ground is null || result.Length == 0 ? result : [.. result, .. Furnish(plan, ground, harvest)];
    }

    private static void Vary(SettlementObject[] objects)
    {
        var chosen = new Dictionary<(int, int), List<int>>();
        for (int index = 0; index < objects.Length; index++)
        {
            SettlementObject item = objects[index];
            ushort[] family = Families[item.Model];
            if (family.Length == 0) continue;
            var random = new YardRandom(item.X, item.Z, 1);
            var (cellX, cellZ) = Cell(item.X, item.Z);
            int turn = random.Next(family.Length), shade = random.Next(Brightness.Length);
            (ushort Model, byte Tint) best = default;
            float bestScore = float.MaxValue;
            for (int option = 0; option < family.Length * Brightness.Length; option++)
            {
                ushort model = family[(turn + option) % family.Length];
                byte tint = Brightness[(shade + option / family.Length) % Brightness.Length];
                float score = 0;
                for (int z = -1; z <= 1; z++)
                    for (int x = -1; x <= 1; x++)
                        foreach (int other in chosen.GetValueOrDefault((cellX + x, cellZ + z)) ?? [])
                        {
                            float distance = Vector2.Distance(new(item.X, item.Z), new(objects[other].X, objects[other].Z)) / 1000;
                            if (distance > NeighborMeters || objects[other].Model != model) continue;
                            score += (objects[other].Tint == tint ? 100 : 1) + 1 - distance / NeighborMeters;
                        }
                if (score < bestScore) (bestScore, best) = (score, (model, tint));
            }
            objects[index] = item with { Model = best.Model, Tint = best.Tint };
            if (!chosen.TryGetValue((cellX, cellZ), out var list)) chosen.Add((cellX, cellZ), list = []);
            list.Add(index);
        }

        static (int, int) Cell(int x, int z) => (x / (int)(NeighborMeters * 1000), z / (int)(NeighborMeters * 1000));
    }

    private static List<SettlementObject> Furnish(SettlementPlan plan, ITerrainQuery ground, bool harvest)
    {
        var space = new YardSpace(plan);
        var result = new List<SettlementObject>();
        foreach (SettlementObject building in plan.Objects)
        {
            SettlementModel model = SettlementCatalog.Models[building.Model];
            if (model.Role != SettlementRole.Building) continue;
            Yard yard = Classify(model.Name);
            var (choices, count) = yard switch
            {
                Yard.House => (harvest ? HarvestHouse : House, harvest ? 8 : 6),
                Yard.Farm => (harvest ? HarvestFarm : Farm, harvest ? 8 : 6),
                Yard.Ruin => (Ruin, 3),
                Yard.Block => (Block, 9),
                Yard.Shop => (Shop, 4),
                Yard.Works => (Works, 8),
                Yard.Compound => (Compound, 6),
                _ => ([], 0)
            };
            var random = new YardRandom(building.X, building.Z, 2);
            count -= random.Next(3);
            Choice last = default;
            for (int i = 0; i < count; i++)
            {
                Choice choice = Pick(choices, random.Next(choices.Sum(c => c.Weight)));
                // Benches may stand in a row. Nobody needs two wells.
                if (choice == last && choice.Name is not ("bench" or "vegetable_bed")) continue;
                if (TryPlace(building, model, choice, yard, ref random, space, ground, out SettlementObject item)) { result.Add(item); last = choice; }
            }
        }
        foreach (SettlementStreet street in plan.Streets) FurnishStreet(street, space, ground, result);
        if (harvest) FurnishFields(plan, ground, result);
        return result;
    }

    private static bool TryPlace(in SettlementObject building, SettlementModel model, Choice choice, Yard yard, ref YardRandom random,
        YardSpace space, ITerrainQuery ground, out SettlementObject item)
    {
        ushort index = SettlementCatalog.IndexOf(Prefix + choice.Name);
        SettlementModel thing = SettlementCatalog.Models[index];
        float scale = building.ScalePermille / 1_000_000f, yaw = Radians(building.YawCentidegrees);
        float halfWidth = model.Width * scale / 2, halfDepth = model.Depth * scale / 2, halfThing = thing.Depth / 2000f;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            // Most things stand behind a building or beside it. Its front stays free for the way in.
            int side = yard == Yard.Block && random.Next(3) == 0 ? 0 : 1 + random.Next(yard is Yard.House or Yard.Shop ? 4 : 3);
            float wall = side is 0 or 1 or 4 ? halfDepth : halfWidth, along = side is 0 or 1 or 4 ? halfWidth : halfDepth;
            float reach = choice.AtWall ? .45f : 2 + random.Unit() * (yard == Yard.House ? 9 : 8);
            float distance = wall + reach + halfThing, across = (random.Unit() * 2 - 1) * (along + (choice.AtWall ? 0 : 2) - thing.Width / 2000f);
            // 0 is the front, 1 and 4 the back, 2 and 3 the sides. A thing at a wall turns its back to it.
            var (u, v, turn) = side switch
            {
                0 => (across, distance, 0f),
                2 => (distance, across, MathF.PI / 2),
                3 => (-distance, across, -MathF.PI / 2),
                _ => (across, -distance, MathF.PI)
            };
            float direction = yaw + turn + (choice.AtWall ? 0 : (random.Next(4) - 1) * MathF.PI / 2 + (random.Unit() - .5f) * .3f);
            var center = new Vector2(building.X, building.Z) / 1000 + Turn(new(u, v), yaw);
            if (space.TryUse(index, center, direction, random.Next(3), ground, out item)) return true;
        }
        item = default;
        return false;
    }

    /// <summary>A stop, a kiosk and benches on the pavement of a street.</summary>
    private static void FurnishStreet(in SettlementStreet street, YardSpace space, ITerrainQuery ground, List<SettlementObject> result)
    {
        Vector2 along = street.End - street.Start;
        float length = along.Length();
        if (length < 30) return;
        along /= length;
        var across = new Vector2(along.Y, -along.X);
        var random = new YardRandom(street.StartX, street.StartZ, 3);
        ReadOnlySpan<string> things = ["bench", "bins", "kiosk", "bench", "bus_stop", "bench"];
        for (float at = 14 + random.Unit() * 12; at < length - 14; at += 22 + random.Unit() * 26)
        {
            string name = things[random.Next(things.Length)];
            ushort index = SettlementCatalog.IndexOf(Prefix + name);
            int side = random.Next(2) * 2 - 1;
            float distance = street.WidthMeters / 2 + 1.4f + SettlementCatalog.Models[index].Depth / 2000f;
            // The entrance faces the street.
            Vector2 center = street.Start + along * at + across * side * distance, facing = across * -side;
            if (space.TryUse(index, center, MathF.Atan2(facing.X, facing.Y), random.Next(3), ground, out SettlementObject item)) result.Add(item);
        }
    }

    /// <summary>Pumpkins between the plants of most crop fields, and a camp on a part of the harvested ones.</summary>
    private static void FurnishFields(SettlementPlan plan, ITerrainQuery ground, List<SettlementObject> result)
    {
        ushort pumpkins = SettlementCatalog.IndexOf(Prefix + "pumpkins"), camp = SettlementCatalog.IndexOf(Prefix + "field_camp");
        ushort crop = SettlementCatalog.IndexOf("field_crop"), wheat = SettlementCatalog.IndexOf("field_wheat");
        var tall = new YardSpace(plan, objectsOnly: true);
        var free = new YardSpace(SettlementPlan.Empty);
        foreach (SettlementGround field in plan.Grounds.Where(g => g.Kind == SettlementGroundKind.Field))
        {
            var random = new YardRandom(field.X, field.Z, 4);
            var footprint = new GroundFootprint(new Vector2(field.X, field.Z) / 1000, field.HalfWidth / 1000f, field.HalfDepth / 1000f, Radians(field.YawCentidegrees));
            SettlementObject[] plants = [.. plan.Objects.Where(o => (o.Model == crop || o.Model == wheat) && footprint.Contains(new Vector2(o.X, o.Z) / 1000))];
            if (plants.Length == 0)
            {
                if (random.Next(2) != 0) continue;
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    Vector2 place = footprint.Center + Turn(new((random.Unit() * 1.4f - .7f) * footprint.HalfWidth, (random.Unit() * 1.4f - .7f) * footprint.HalfDepth), footprint.Yaw);
                    if (!tall.TryUse(camp, place, random.Unit() * MathF.Tau, random.Next(3), ground, out SettlementObject tent)) continue;
                    result.Add(tent);
                    break;
                }
            }
            else if (plants[0].Model == crop && random.Next(3) != 0)
                foreach (SettlementObject plant in plants)
                    if (free.TryUse(pumpkins, new Vector2(plant.X, plant.Z) / 1000 + new Vector2(random.Unit() - .5f, random.Unit() - .5f) * 3,
                        random.Unit() * MathF.Tau, random.Next(3), ground, out SettlementObject item)) result.Add(item);
        }
    }

    private static Yard Classify(string name) => name switch
    {
        "house_farm" or "barn_red" or "barn_dark" => Yard.Farm,
        "house_shell" or "house_shell_low" or "apartment_hit" or "hall_hit" or "desert_ruin" or "desert_ruin_low" => Yard.Ruin,
        "desert_workshop" => Yard.Works,
        _ when name.StartsWith("desert_block_", StringComparison.Ordinal) || name == "desert_market" => Yard.Shop,
        _ when name.StartsWith("desert_house", StringComparison.Ordinal) || name.StartsWith("desert_court_", StringComparison.Ordinal) => Yard.Compound,
        _ when name.StartsWith("house_", StringComparison.Ordinal) => Yard.House,
        _ when name.StartsWith("apartment_", StringComparison.Ordinal) => Yard.Block,
        _ when name.StartsWith("shop_", StringComparison.Ordinal) || name.StartsWith("town_", StringComparison.Ordinal) || name.StartsWith("office", StringComparison.Ordinal) || name == "civic" => Yard.Shop,
        _ when name.StartsWith("hall_", StringComparison.Ordinal) || name == "tank" => Yard.Works,
        _ => Yard.None
    };

    private static Choice Pick(Choice[] choices, int draw)
    {
        foreach (Choice choice in choices)
            if ((draw -= choice.Weight) < 0) return choice;
        return choices[^1];
    }

    private static ushort[][] CreateFamilies()
    {
        var models = SettlementCatalog.Models;
        var result = new ushort[models.Count][];
        Array.Fill(result, []);
        for (ushort index = 0; index < models.Count; index++)
            if (models[index].Role == SettlementRole.Building && !IsVariant(models[index].Name))
                result[index] = [.. Enumerable.Range(0, models.Count).Where(i => i == index ||
                    IsVariant(models[i].Name) && models[i].Name[..^2] == models[index].Name).Select(i => (ushort)i)];
        return result;

        static bool IsVariant(string name) => name.EndsWith("_b", StringComparison.Ordinal) || name.EndsWith("_c", StringComparison.Ordinal);
    }

    private static float Radians(ushort centidegrees) => centidegrees * MathF.PI / 18000;

    /// <summary>From the axes of a building to those of the map.</summary>
    private static Vector2 Turn(Vector2 local, float yaw)
    {
        var (sine, cosine) = MathF.SinCos(yaw);
        return new(local.X * cosine + local.Y * sine, local.Y * cosine - local.X * sine);
    }

    /// <summary>The same small sequence for the same place.</summary>
    private struct YardRandom(int x, int z, uint stream)
    {
        private uint _state = (uint)x * 73_856_093u ^ (uint)z * 19_349_663u ^ stream * 0x9E37_79B9u | 1;

        internal int Next(int count)
        {
            _state ^= _state << 13; _state ^= _state >> 17; _state ^= _state << 5;
            return (int)((_state >> 8) % (uint)count);
        }

        internal float Unit() => Next(4096) / 4096f;
    }

    /// <summary>Ground that is already taken by the plan or by a yard object.</summary>
    private sealed class YardSpace
    {
        private const float CellMeters = 32;
        private readonly Dictionary<(int, int), List<GroundFootprint>> _taken = [];

        /// <param name="objectsOnly">Fields and tracks count as free ground.</param>
        internal YardSpace(SettlementPlan plan, bool objectsOnly = false)
        {
            foreach (SettlementObject item in plan.Objects) Add(Footprint(item.Model, new Vector2(item.X, item.Z) / 1000, Radians(item.YawCentidegrees), item.ScalePermille / 1000f));
            foreach (SettlementStreet street in plan.Streets)
            {
                Vector2 along = street.End - street.Start;
                Add(new((street.Start + street.End) / 2, street.WidthMeters / 2 + .3f, along.Length() / 2 + street.WidthMeters / 2, MathF.Atan2(along.X, along.Y)));
            }
            // The way into a farm stays open.
            foreach (SettlementGround ground in plan.Grounds.Where(g => g.Kind == SettlementGroundKind.Track || g.Kind == SettlementGroundKind.Field && !objectsOnly))
                Add(new(new Vector2(ground.X, ground.Z) / 1000, ground.HalfWidth / 1000f, ground.HalfDepth / 1000f, Radians(ground.YawCentidegrees)));
        }

        internal bool TryUse(ushort model, Vector2 center, float yaw, int shade, ITerrainQuery ground, out SettlementObject item)
        {
            item = default;
            yaw = (yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
            GroundFootprint footprint = Footprint(model, center, yaw, 1);
            var wide = footprint with { HalfWidth = footprint.HalfWidth + Gap, HalfDepth = footprint.HalfDepth + Gap };
            foreach (var cell in Cells(wide))
                if (_taken.TryGetValue(cell, out var others) && others.Any(o => Overlaps(o, wide))) return false;
            int lowest = int.MaxValue, highest = int.MinValue;
            foreach (var (u, v) in new[] { (0, 0), (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                Vector2 point = center + Turn(new(u * footprint.HalfWidth, v * footprint.HalfDepth), yaw);
                if (!ground.TrySampleHeight(point.X, point.Y, out float height)) return false;
                int value = (int)MathF.Round(height * 1000);
                (lowest, highest) = (Math.Min(lowest, value), Math.Max(highest, value));
            }
            if (highest - lowest > LargestStep) return false;
            Add(footprint);
            item = new(model, (int)MathF.Round(center.X * 1000), lowest + (highest - lowest) / 3, (int)MathF.Round(center.Y * 1000),
                (ushort)Math.Min(35_999, (int)(yaw * 18000 / MathF.PI)), 1000, Brightness[shade]);
            return true;
        }

        private static GroundFootprint Footprint(ushort model, Vector2 center, float yaw, float scale)
        {
            SettlementModel size = SettlementCatalog.Models[model];
            return new(center, size.Width * scale / 2000, size.Depth * scale / 2000, yaw);
        }

        private void Add(GroundFootprint footprint)
        {
            foreach (var cell in Cells(footprint))
            {
                if (!_taken.TryGetValue(cell, out var list)) _taken.Add(cell, list = []);
                list.Add(footprint);
            }
        }

        private static IEnumerable<(int, int)> Cells(GroundFootprint footprint)
        {
            Vector2 low = (footprint.Center - footprint.Extent) / CellMeters, high = (footprint.Center + footprint.Extent) / CellMeters;
            for (int z = (int)MathF.Floor(low.Y); z <= (int)MathF.Floor(high.Y); z++)
                for (int x = (int)MathF.Floor(low.X); x <= (int)MathF.Floor(high.X); x++)
                    yield return (x, z);
        }
    }

    /// <summary>Two rectangles overlap unless one of their four axes separates them.</summary>
    internal static bool Overlaps(in GroundFootprint a, in GroundFootprint b)
    {
        Vector2 offset = b.Center - a.Center;
        foreach (float yaw in (ReadOnlySpan<float>)[a.Yaw, b.Yaw])
            for (int axis = 0; axis < 2; axis++)
            {
                Vector2 direction = Turn(axis == 0 ? Vector2.UnitX : Vector2.UnitY, yaw);
                if (MathF.Abs(Vector2.Dot(offset, direction)) >= Reach(a, direction) + Reach(b, direction)) return false;
            }
        return true;

        static float Reach(in GroundFootprint f, Vector2 direction) =>
            f.HalfWidth * MathF.Abs(Vector2.Dot(Turn(Vector2.UnitX, f.Yaw), direction)) + f.HalfDepth * MathF.Abs(Vector2.Dot(Turn(Vector2.UnitY, f.Yaw), direction));
    }
}
