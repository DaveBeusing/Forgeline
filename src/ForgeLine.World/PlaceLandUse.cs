using System.Runtime.InteropServices;

namespace ForgeLine.World;

/// <summary>What covers a piece of a real place.</summary>
public enum PlaceGround : byte
{
    /// <summary>Nothing is known. The usual ground of the climate grows here.</summary>
    Open,
    Water,
    /// <summary>Short grass between houses and beside streets.</summary>
    Lawn,
    /// <summary>Grass with bushes and single trees.</summary>
    Park,
    Meadow,
    Field,
    /// <summary>Beds, hedges and small trees.</summary>
    Garden,
    Scrub,
    Wood,
    Paved,
    Gravel,
    Industrial,
    Sand,
    /// <summary>Bare earth, such as on a building site.</summary>
    Soil,
    Rock
}

/// <summary>Where the ground of a cell comes from.</summary>
public enum PlaceGroundOrigin : byte { Data, Rule, Gap }

/// <summary>
/// The land use of a real place as cells of four meters, for the map and its margin. The areas of the data overlap: a lawn lies in a park and
/// the park in a quarter. The more precise statement wins. What the data leaves out follows from the houses, streets and tracks beside it.
/// </summary>
public sealed class PlaceLandUse
{
    public const int CellMeters = 4;
    private const int Cell = CellMeters * 10;
    /// <summary>A wood needs this many cells of the <see cref="WoodMap"/>. A smaller group of trees hides nobody.</summary>
    private const int SmallestWood = 4;
    private const int HouseReach = 30, StreetReach = 30, RailReach = 40;

    // The later a layer, the more precise it is. Yards depend on what stands beside them.
    private enum Layer { Quarter, Green, Detail }
    private const PlaceGround Yard = (PlaceGround)255;

    private static readonly Dictionary<string, (PlaceGround Ground, Layer Layer)> s_classes = new(StringComparer.Ordinal)
    {
        ["residential"] = (Yard, Layer.Quarter), ["school"] = (Yard, Layer.Quarter), ["kindergarten"] = (Yard, Layer.Quarter), ["university"] = (Yard, Layer.Quarter),
        ["college"] = (Yard, Layer.Quarter), ["education"] = (Yard, Layer.Quarter), ["hospital"] = (Yard, Layer.Quarter), ["religious"] = (Yard, Layer.Quarter),
        ["farmyard"] = (Yard, Layer.Quarter), ["military"] = (Yard, Layer.Quarter), ["stadium"] = (Yard, Layer.Quarter), ["theme_park"] = (Yard, Layer.Quarter),
        ["water_park"] = (Yard, Layer.Quarter), ["marina"] = (Yard, Layer.Quarter),
        ["commercial"] = (PlaceGround.Paved, Layer.Quarter), ["retail"] = (PlaceGround.Paved, Layer.Quarter), ["industrial"] = (PlaceGround.Industrial, Layer.Quarter),
        ["railway"] = (PlaceGround.Gravel, Layer.Quarter), ["construction"] = (PlaceGround.Soil, Layer.Quarter), ["brownfield"] = (PlaceGround.Soil, Layer.Quarter),
        ["greenfield"] = (PlaceGround.Meadow, Layer.Quarter),
        ["park"] = (PlaceGround.Park, Layer.Green), ["zoo"] = (PlaceGround.Park, Layer.Green), ["cemetery"] = (PlaceGround.Park, Layer.Green), ["grave_yard"] = (PlaceGround.Park, Layer.Green),
        ["recreation_ground"] = (PlaceGround.Park, Layer.Green), ["village_green"] = (PlaceGround.Park, Layer.Green), ["dog_park"] = (PlaceGround.Lawn, Layer.Green),
        ["allotments"] = (PlaceGround.Garden, Layer.Green), ["farmland"] = (PlaceGround.Field, Layer.Green), ["orchard"] = (PlaceGround.Garden, Layer.Green),
        ["vineyard"] = (PlaceGround.Garden, Layer.Green), ["plant_nursery"] = (PlaceGround.Garden, Layer.Green), ["greenhouse_horticulture"] = (PlaceGround.Garden, Layer.Green),
        ["grass"] = (PlaceGround.Lawn, Layer.Detail), ["garden"] = (PlaceGround.Garden, Layer.Detail), ["flowerbed"] = (PlaceGround.Garden, Layer.Detail),
        ["shrubbery"] = (PlaceGround.Scrub, Layer.Detail), ["scrub"] = (PlaceGround.Scrub, Layer.Detail), ["heath"] = (PlaceGround.Scrub, Layer.Detail),
        ["meadow"] = (PlaceGround.Meadow, Layer.Detail), ["grassland"] = (PlaceGround.Meadow, Layer.Detail), ["wetland"] = (PlaceGround.Meadow, Layer.Detail),
        ["forest"] = (PlaceGround.Wood, Layer.Detail), ["wood"] = (PlaceGround.Wood, Layer.Detail), ["tree_row"] = (PlaceGround.Park, Layer.Detail),
        ["pitch"] = (PlaceGround.Lawn, Layer.Detail), ["track"] = (PlaceGround.Gravel, Layer.Detail), ["playground"] = (PlaceGround.Sand, Layer.Detail),
        ["sand"] = (PlaceGround.Sand, Layer.Detail), ["beach"] = (PlaceGround.Sand, Layer.Detail), ["shingle"] = (PlaceGround.Gravel, Layer.Detail), ["bare_rock"] = (PlaceGround.Rock, Layer.Detail),
        ["pedestrian"] = (PlaceGround.Paved, Layer.Detail), ["plaza"] = (PlaceGround.Paved, Layer.Detail), ["schoolyard"] = (PlaceGround.Paved, Layer.Detail),
        ["parking"] = (PlaceGround.Paved, Layer.Detail), ["platform"] = (PlaceGround.Paved, Layer.Detail), ["pier"] = (PlaceGround.Paved, Layer.Detail), ["substation"] = (PlaceGround.Gravel, Layer.Detail)
    };

    private readonly PlaceGround[] _cells;
    private readonly PlaceGroundOrigin[] _origins;
    private readonly int _margin;

    private PlaceLandUse(PlaceGround[] cells, PlaceGroundOrigin[] origins, int side, int marginMeters, WoodMap woods) =>
        (_cells, _origins, CellsPerSide, _margin, Woods) = (cells, origins, side, marginMeters, woods);

    /// <summary>Cells in a row, with the margin on both sides.</summary>
    public int CellsPerSide { get; }
    /// <summary>The woods inside the map.</summary>
    public WoodMap Woods { get; }

    /// <summary>The ground that a class of the data means. Null for a class that says nothing about the ground, such as a bridge.</summary>
    /// <remarks>Quarters with houses have no ground of their own: it is paved beside houses and streets and lawn behind them.</remarks>
    public static PlaceGround? GroundOf(string name) => s_classes.TryGetValue(name, out var entry) ? entry.Ground == Yard ? PlaceGround.Lawn : entry.Ground : null;

    /// <summary>The ground at a point of the map or its margin. Points farther out are open.</summary>
    public PlaceGround At(float x, float z) => IndexOf(x, z) is >= 0 and var index ? _cells[index] : PlaceGround.Open;

    public PlaceGroundOrigin OriginAt(float x, float z) => IndexOf(x, z) is >= 0 and var index ? _origins[index] : PlaceGroundOrigin.Gap;

    private int IndexOf(float x, float z)
    {
        int column = (int)MathF.Floor((x + _margin) / CellMeters), row = (int)MathF.Floor((z + _margin) / CellMeters);
        return (uint)column < (uint)CellsPerSide && (uint)row < (uint)CellsPerSide ? row * CellsPerSide + column : -1;
    }

    internal void Write(BinaryWriter writer)
    {
        writer.Write(MemoryMarshal.AsBytes(_cells.AsSpan()));
        writer.Write(MemoryMarshal.AsBytes(_origins.AsSpan()));
        for (int cell = 0; cell < Woods.CellsPerSide * Woods.CellsPerSide; cell++) writer.Write(Woods.At(cell % Woods.CellsPerSide, cell / Woods.CellsPerSide));
    }

    internal static PlaceLandUse Read(BinaryReader reader, int edge, int margin)
    {
        int side = (edge + 2 * margin) / CellMeters, count = edge / WoodMap.CellMeters;
        var cells = new PlaceGround[side * side];
        var origins = new PlaceGroundOrigin[cells.Length];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(cells.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(origins.AsSpan()));
        var woods = new bool[count * count];
        for (int cell = 0; cell < woods.Length; cell++) woods[cell] = reader.ReadBoolean();
        return new(cells, origins, side, margin, new(count, woods));
    }

    public static PlaceLandUse Create(PlaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int side = (source.EdgeMeters + 2 * source.MarginMeters) / CellMeters;
        var raster = new Raster(side, source.MarginMeters * 10);
        var cells = new PlaceGround[side * side];
        var origins = new PlaceGroundOrigin[cells.Length];
        Array.Fill(origins, PlaceGroundOrigin.Gap);

        // Inside a layer the smaller area is the more precise one.
        foreach (PlaceArea area in source.LandUse.Concat(source.StructureAreas).Where(static area => s_classes.ContainsKey(area.Class))
            .OrderBy(static area => s_classes[area.Class].Layer).ThenByDescending(static area => Math.Abs(DoubleArea(area.Outline))))
            raster.Fill(area, index => (cells[index], origins[index]) = (s_classes[area.Class].Ground, PlaceGroundOrigin.Data));

        var built = new bool[cells.Length];
        var tracks = new bool[cells.Length];
        var closed = new bool[cells.Length];
        foreach (PlaceBuilding house in source.Buildings)
        {
            raster.Fill(new("", house.Outline, house.Holes), index => built[index] = closed[index] = true);
            raster.Stroke([.. house.Outline, house.Outline[0], house.Outline[1]], HouseReach, index => built[index] = true);
        }
        foreach (PlaceLine road in source.Roads)
        {
            if (road.Bridge || road.Level < 0) continue;
            int half = PlaceTerrainFactory.RoadWidth(road) / 2;
            raster.Stroke(road.Points, half + StreetReach, index => built[index] = true);
            // Paths run below the trees.
            if (road.Class is not ("track" or "pedestrian")) raster.Stroke(road.Points, half + Cell / 2, index => closed[index] = true);
        }
        foreach (PlaceLine rail in source.Rails)
            if (!rail.Bridge && rail.Level >= 0) raster.Stroke(rail.Points, RailReach, index => tracks[index] = closed[index] = true);

        for (int index = 0; index < cells.Length; index++)
        {
            if (cells[index] == Yard) cells[index] = built[index] ? PlaceGround.Paved : PlaceGround.Lawn;
            else if (origins[index] == PlaceGroundOrigin.Gap && (built[index] || tracks[index]))
                (cells[index], origins[index]) = (tracks[index] ? PlaceGround.Gravel : PlaceGround.Paved, PlaceGroundOrigin.Rule);
        }
        CloseGaps(cells, origins, side);
        foreach (PlaceArea water in source.Waters) raster.Fill(water, index => (cells[index], origins[index], closed[index]) = (PlaceGround.Water, PlaceGroundOrigin.Data, true));
        return new(cells, origins, side, source.MarginMeters, FindWoods(cells, closed, side, source));
    }

    /// <summary>A gap between known ground is mostly a green strip that nobody drew. Its nearest neighbour decides how it looks.</summary>
    private static void CloseGaps(PlaceGround[] cells, PlaceGroundOrigin[] origins, int side)
    {
        const int reach = 8;
        var edge = new List<int>();
        for (int index = 0; index < cells.Length; index++) if (origins[index] != PlaceGroundOrigin.Gap) edge.Add(index);
        for (int step = 0; step < reach; step++)
        {
            var next = new List<int>();
            foreach (int index in edge)
            {
                int column = index % side, row = index / side;
                foreach ((int x, int z) in (ReadOnlySpan<(int, int)>)[(-1, 0), (1, 0), (0, -1), (0, 1)])
                {
                    if ((uint)(column + x) >= (uint)side || (uint)(row + z) >= (uint)side) continue;
                    int other = (row + z) * side + column + x;
                    if (origins[other] != PlaceGroundOrigin.Gap) continue;
                    (cells[other], origins[other]) = (cells[index] switch
                    {
                        PlaceGround.Park or PlaceGround.Meadow or PlaceGround.Scrub or PlaceGround.Soil => cells[index],
                        PlaceGround.Wood => PlaceGround.Scrub,
                        PlaceGround.Industrial => PlaceGround.Industrial,
                        PlaceGround.Gravel => PlaceGround.Scrub,
                        _ => PlaceGround.Lawn
                    }, PlaceGroundOrigin.Rule);
                    next.Add(other);
                }
            }
            edge = next;
        }
    }

    private static WoodMap FindWoods(PlaceGround[] cells, bool[] closed, int side, PlaceSource source)
    {
        const int part = WoodMap.CellMeters / CellMeters;
        int count = source.EdgeMeters / WoodMap.CellMeters, first = source.MarginMeters / CellMeters;
        var woods = new bool[count * count];
        for (int row = 0; row < count; row++)
            for (int column = 0; column < count; column++)
            {
                int trees = 0;
                bool free = true;
                for (int z = 0; z < part; z++)
                    for (int x = 0; x < part; x++)
                    {
                        int index = (first + row * part + z) * side + first + column * part + x;
                        if (cells[index] == PlaceGround.Wood) trees++;
                        free &= !closed[index];
                    }
                woods[row * count + column] = free && trees >= part * part / 2;
            }

        var seen = new bool[woods.Length];
        var group = new List<int>();
        for (int start = 0; start < woods.Length; start++)
        {
            if (!woods[start] || seen[start]) continue;
            group.Clear();
            group.Add(start);
            seen[start] = true;
            for (int next = 0; next < group.Count; next++)
            {
                int column = group[next] % count, row = group[next] / count;
                foreach ((int x, int z) in (ReadOnlySpan<(int, int)>)[(-1, 0), (1, 0), (0, -1), (0, 1)])
                {
                    if ((uint)(column + x) >= (uint)count || (uint)(row + z) >= (uint)count) continue;
                    int other = (row + z) * count + column + x;
                    if (!woods[other] || seen[other]) continue;
                    seen[other] = true;
                    group.Add(other);
                }
            }
            if (group.Count < SmallestWood) foreach (int cell in group) woods[cell] = false;
        }
        return new(count, woods);
    }

    private static long DoubleArea(int[] ring)
    {
        long area = 0;
        for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2) area += (long)ring[j] * ring[i + 1] - (long)ring[i] * ring[j + 1];
        return area;
    }

    /// <summary>Finds the cells of areas and lines. A cell belongs to an area if its middle does.</summary>
    private sealed class Raster(int side, int margin)
    {
        public void Fill(PlaceArea area, Action<int> visit)
        {
            int low = int.MaxValue, high = int.MinValue;
            for (int i = 1; i < area.Outline.Length; i += 2) (low, high) = (Math.Min(low, area.Outline[i]), Math.Max(high, area.Outline[i]));
            var sides = new List<double>();
            for (int row = Math.Max(0, (low + margin) / Cell); row <= Math.Min(side - 1, (high + margin) / Cell); row++)
            {
                double z = row * Cell + Cell / 2 - margin;
                sides.Clear();
                foreach (int[] ring in (int[][])[area.Outline, .. area.Holes])
                    for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
                        if (ring[i + 1] <= z != ring[j + 1] <= z) sides.Add(ring[i] + (z - ring[i + 1]) * (ring[j] - ring[i]) / ((double)ring[j + 1] - ring[i + 1]));
                sides.Sort();
                for (int pair = 0; pair + 1 < sides.Count; pair += 2)
                    for (int column = Math.Max(0, (int)Math.Ceiling((sides[pair] + margin) / Cell - .5)); column < side && column * Cell + Cell / 2 - margin < sides[pair + 1]; column++)
                        visit(row * side + column);
            }
        }

        public void Stroke(int[] points, int reach, Action<int> visit)
        {
            for (int i = 2; i < points.Length; i += 2)
            {
                double fromX = points[i - 2] + margin, fromZ = points[i - 1] + margin, x = points[i] + margin - fromX, z = points[i + 1] + margin - fromZ, length = x * x + z * z;
                for (int row = Math.Max(0, (int)((fromZ + Math.Min(z, 0) - reach) / Cell)); row <= Math.Min(side - 1, (int)((fromZ + Math.Max(z, 0) + reach) / Cell)); row++)
                    for (int column = Math.Max(0, (int)((fromX + Math.Min(x, 0) - reach) / Cell)); column <= Math.Min(side - 1, (int)((fromX + Math.Max(x, 0) + reach) / Cell)); column++)
                    {
                        double offX = column * Cell + Cell / 2 - fromX, offZ = row * Cell + Cell / 2 - fromZ;
                        double share = length == 0 ? 0 : Math.Clamp((offX * x + offZ * z) / length, 0, 1);
                        offX -= x * share;
                        offZ -= z * share;
                        if (offX * offX + offZ * offZ <= (double)reach * reach) visit(row * side + column);
                    }
            }
        }
    }
}
