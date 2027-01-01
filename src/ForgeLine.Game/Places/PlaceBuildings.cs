using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What a real building is in the game.</summary>
public enum PlaceBuildingClass : byte
{
    /// <summary>A house of one or two storeys.</summary>
    House,
    /// <summary>A house of a closed row in a street.</summary>
    Town,
    /// <summary>A long block of flats.</summary>
    Slab,
    Tower,
    /// <summary>Offices, hotels and hospitals.</summary>
    Office,
    /// <summary>Schools and other public buildings.</summary>
    Civic,
    /// <summary>Works, stores, markets and car parks.</summary>
    Hall,
    Church,
    /// <summary>Garages and sheds.</summary>
    Shed
}

/// <summary>
/// Fills the outlines of real buildings with models of the settlement kit. Outlines that touch and stand at the same angle become one shape.
/// The largest rectangle in it takes a row of models, then the largest one in the rest. Every street keeps a way of free navigation cells.
/// </summary>
public sealed class PlaceBuildings
{
    /// <summary>Matches on a real place need cells of this size. A street between two fronts is often narrower than the cells of the other maps.</summary>
    public const int NavigationCellMeters = 8;
    private const float Clearance = .5f;
    private const double SmallestOutline = 25, SmallestAlone = 40, SameAngle = .15,  OverlapSlack = .25, OverhangMeters = 2.4;
    private const int NarrowestMeters = 5, SmallestRoom = 50;
    private const double SmallestShare = .3;
    private const int SmallestScale = 760, LargestScale = 1250, HighestStep = 4, GapMeters = 2, GrowMeters = 2,
        HighestMeters = (int)AirMovement.MinimumClearanceMeters - 1;

    private readonly PlaceSource _source;
    private readonly PlaceTerrainOutput _ground;
    private readonly int _edge, _cells;
    // One meter per entry: the number of the outline plus one, and what has to stay free.
    private readonly int[] _outlines;
    private readonly bool[] _taken;
    private readonly bool[] _streetCells;
    private readonly List<(PlacePoint A, PlacePoint B, double Half)>[] _streets;
    private readonly List<int>[] _near;
    private readonly List<SettlementObject> _objects = [];
    private readonly List<PlaceBuildingClass> _classes = [];
    private readonly int[] _storeys;
    // The number of the shape of every outline.
    private readonly int[] _shapes;
    private readonly bool[] _counted;
    private double _covered;

    private PlaceBuildings(PlaceSource source, PlaceInfrastructure place, PlaceRoadNetwork network, AxisAlignedBounds[] open)
    {
        (_source, _ground, _edge, _cells) = (source, place.Ground, source.EdgeMeters, source.EdgeMeters / NavigationCellMeters);
        _outlines = new int[_edge * _edge];
        _shapes = new int[source.Buildings.Count + 1];
        _taken = new bool[_edge * _edge];
        _counted = new bool[_edge * _edge];
        _streetCells = new bool[_cells * _cells];
        int buckets = _edge / Bucket;
        _streets = [.. Enumerable.Range(0, buckets * buckets).Select(static _ => new List<(PlacePoint, PlacePoint, double)>())];
        _near = [.. Enumerable.Range(0, buckets * buckets).Select(static _ => new List<int>())];
        DrawOutlines();
        KeepWaterAndRailsFree();
        SettlementObject[] landmarks = PlaceLandmarks.Create(source, _ground);
        foreach (AxisAlignedBounds area in open)
            for (int z = Math.Max(0, (int)area.Minimum.Z); z < Math.Min(_edge, area.Maximum.Z); z++)
                for (int x = Math.Max(0, (int)area.Minimum.X); x < Math.Min(_edge, area.Maximum.X); x++) _taken[z * _edge + x] = true;
        KeepStreetsFree(place, network, landmarks);
        BlockStreetCells();
        _storeys = FindStoreys();
        List<Shape> shapes = FindShapes();
        foreach (SettlementObject landmark in landmarks)
            Add(landmark, new(landmark), Classify(SettlementCatalog.Models[landmark.Model]));
        foreach (Shape shape in shapes) Fill(shape, OverhangMeters, false);
        // What did not fit in the first round gets smaller buildings in the rest.
        foreach (double overhang in (ReadOnlySpan<double>)[0, 1]) foreach (Shape shape in shapes) Fill(shape, overhang, true);
        Objects = [.. _objects];
        Classes = [.. _classes];
        Obstacles = [.. Objects.SelectMany(static house => new SettlementFootprint(house).Pieces())];
    }

    public SettlementObject[] Objects { get; }
    /// <summary>The class of every object.</summary>
    public PlaceBuildingClass[] Classes { get; }
    /// <summary>The obstacles of all objects in their order.</summary>
    public AxisAlignedBounds[] Obstacles { get; }
    /// <summary>The real outlines inside the map, without water, roads and small sheds.</summary>
    public double OutlineSquareMeters { get; private set; }
    /// <summary>The part of them below a model.</summary>
    public double CoveredShare => _covered / OutlineSquareMeters;
    /// <summary>Cells that no building touches, as rows of the map.</summary>
    internal IReadOnlyList<bool> StreetCells => _streetCells;

    /// <param name="source">The outlines.</param>
    /// <param name="place">The ground and the roads of the same place.</param>
    /// <param name="open">Areas without houses, such as the start of a player.</param>
    public static PlaceBuildings Create(PlaceSource source, PlaceInfrastructure place, params AxisAlignedBounds[] open)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(open);
        return new(source, place, PlaceRoadNetwork.Create(source), open);
    }

    // ---------------------------------------------------------------- the ground

    private void DrawOutlines()
    {
        var sides = new List<double>();
        for (int building = 0; building < _source.Buildings.Count; building++)
        {
            PlaceBuilding item = _source.Buildings[building];
            if (Area(item.Outline) < SmallestOutline || item.Use == "roof") continue;
            int[][] rings = [item.Outline, .. item.Holes];
            int low = int.MaxValue, high = int.MinValue;
            for (int i = 1; i < item.Outline.Length; i += 2) (low, high) = (Math.Min(low, item.Outline[i]), Math.Max(high, item.Outline[i]));
            for (int row = Math.Max(0, low / 10); row <= Math.Min(_edge - 1, high / 10); row++)
            {
                double z = row * 10 + 5;
                sides.Clear();
                foreach (int[] ring in rings)
                    for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
                        if (ring[i + 1] <= z != ring[j + 1] <= z) sides.Add((ring[i] + (z - ring[i + 1]) * (ring[j] - ring[i]) / ((double)ring[j + 1] - ring[i + 1])) / 10);
                sides.Sort();
                for (int pair = 0; pair + 1 < sides.Count; pair += 2)
                    for (int column = Math.Max(0, (int)Math.Ceiling(sides[pair] - .5)); column < _edge && column + .5 < sides[pair + 1]; column++)
                        _outlines[row * _edge + column] = building + 1;
            }
        }
    }

    private void KeepWaterAndRailsFree()
    {
        const int border = 2;
        for (int z = 0; z < _edge; z++)
            for (int x = 0; x < _edge; x++)
                if (x < border || z < border || x >= _edge - border || z >= _edge - border || _outlines[z * _edge + x] > 0 && _ground.WaterDepth(x + .5f, z + .5f) > 0)
                    _taken[z * _edge + x] = true;
        foreach (PlaceLine rail in _source.Rails)
        {
            if (rail.Bridge || rail.Level < 0) continue;
            for (int i = 2; i < rail.Points.Length; i += 2)
                Take(new(rail.Points[i - 2] / 10d, rail.Points[i - 1] / 10d), new(rail.Points[i] / 10d, rail.Points[i + 1] / 10d), 2.5);
        }
    }

    private void KeepStreetsFree(PlaceInfrastructure place, PlaceRoadNetwork network, SettlementObject[] landmarks)
    {
        // Streets lead around the famous buildings, which stay where they are.
        NavigationGrid grid = NavigationWorld.Build(_ground.Terrain, [.. place.WaterBlockers, .. landmarks.SelectMany(static landmark => new SettlementFootprint(landmark).Pieces())], new NavigationGridSettings { CellSizeMeters = NavigationCellMeters, StaticObstacleClearanceMeters = Clearance }).Grid;
        NavigationCapabilities[] units = [.. Enum.GetValues<NavigationMovementClass>().Select(static movement => NavigationCapabilities.For(movement))];
        bool[] closed = [.. Enumerable.Range(0, _cells * _cells).Select(cell => Array.Exists(units, unit => !grid.IsTraversable(new(cell % _cells, cell / _cells), unit)))];
        var built = new int[_cells * _cells];
        for (int z = 0; z < _edge; z++)
            for (int x = 0; x < _edge; x++) if (_outlines[z * _edge + x] > 0) built[z / NavigationCellMeters * _cells + x / NavigationCellMeters]++;
        foreach (PlaceRoad road in network.Roads)
        {
            for (int i = 1; i < road.Points.Length; i++)
            {
                PlacePoint a = road.Points[i - 1], b = road.Points[i];
                Take(a, b, road.WidthMeters / 2 + .3);
                for (int z = BucketOf(Math.Min(a.Z, b.Z) - Bucket); z <= BucketOf(Math.Max(a.Z, b.Z) + Bucket); z++)
                    for (int x = BucketOf(Math.Min(a.X, b.X) - Bucket); x <= BucketOf(Math.Max(a.X, b.X) + Bucket); x++) _streets[z * (_edge / Bucket) + x].Add((a, b, road.WidthMeters / 2));
            }
            // Main roads come first and later streets like to use their cells.
            KeepRoad(road.Points, CellNear(road.Points[0]), CellNear(road.Points[^1]));
        }

        // A way that cuts a bend or a loop is no way along the road. Then both halves get their own.
        void KeepRoad(PlacePoint[] points, int from, int to)
        {
            double shortest = 64;
            List<int> way = FindWay(points, from, to, Price);
            if (Length(points) > shortest && LeavesTheRoad(points, way))
            {
                (PlacePoint[] first, PlacePoint[] second) = Halves(points);
                int middle = CellNear(second[0]);
                KeepRoad(first, from, middle);
                KeepRoad(second, middle, to);
                return;
            }
            foreach (int cell in way) _streetCells[cell] = true;
        }

        double Price(int cell) => (_streetCells[cell] ? .2 : 3 + built[cell]) + (closed[cell] ? 1000 : 0);

        // The way passes close to every point, but not through the house beside it.
        int CellNear(PlacePoint point)
        {
            const double near = 7;
            int best = CellOf(point.Z) * _cells + CellOf(point.X);
            double least = Price(best);
            for (int z = CellOf(point.Z - near); z <= CellOf(point.Z + near); z++)
                for (int x = CellOf(point.X - near); x <= CellOf(point.X + near); x++)
                {
                    double away = Math.Max(Math.Abs((x + .5) * NavigationCellMeters - point.X), Math.Abs((z + .5) * NavigationCellMeters - point.Z)), price = Price(z * _cells + x) + away * .1;
                    if (away <= near && price < least) (best, least) = (z * _cells + x, price);
                }
            return best;
        }
    }

    private void BlockStreetCells()
    {
        const double reach = Clearance + .05;
        for (int cell = 0; cell < _streetCells.Length; cell++)
        {
            if (!_streetCells[cell]) continue;
            double left = cell % _cells * NavigationCellMeters, top = cell / _cells * NavigationCellMeters;
            for (int z = Math.Max(0, (int)Math.Floor(top - reach)); z < Math.Min(_edge, top + NavigationCellMeters + reach); z++)
                for (int x = Math.Max(0, (int)Math.Floor(left - reach)); x < Math.Min(_edge, left + NavigationCellMeters + reach); x++) _taken[z * _edge + x] = true;
        }
    }

    private static double Length(PlacePoint[] points) => points.Zip(points.Skip(1), Distance).Sum();

    private static double Distance(PlacePoint a, PlacePoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));

    private static (PlacePoint[] First, PlacePoint[] Second) Halves(PlacePoint[] points)
    {
        double left = Length(points) / 2;
        int next = 1;
        while (next < points.Length - 1 && Distance(points[next - 1], points[next]) < left) left -= Distance(points[next - 1], points[next++]);
        double share = Math.Clamp(left / Distance(points[next - 1], points[next]), 0, 1);
        var middle = new PlacePoint(points[next - 1].X + (points[next].X - points[next - 1].X) * share, points[next - 1].Z + (points[next].Z - points[next - 1].Z) * share);
        return ([.. points[..next], middle], [middle, .. points[next..]]);
    }

    private bool LeavesTheRoad(PlacePoint[] points, List<int> way)
    {
        double step = 8, farthest = 20;
        for (int i = 1; i < points.Length; i++)
        {
            (PlacePoint a, PlacePoint b) = (points[i - 1], points[i]);
            int steps = Math.Max(1, (int)(Distance(a, b) / step));
            for (int j = 0; j <= steps; j++)
            {
                double x = a.X + (b.X - a.X) * j / steps, z = a.Z + (b.Z - a.Z) * j / steps;
                if (!way.Exists(cell => Math.Abs((cell % _cells + .5) * NavigationCellMeters - x) < farthest && Math.Abs((cell / _cells + .5) * NavigationCellMeters - z) < farthest)) return true;
            }
        }
        return false;
    }

    /// <summary>The way of neighbouring cells along a road that costs the fewest square meters of houses.</summary>
    private List<int> FindWay(PlacePoint[] points, int start, int end, Func<int, double> price)
    {
        const double reach = 18;
        var away = new Dictionary<int, double>();
        for (int i = 1; i < points.Length; i++)
        {
            PlacePoint a = points[i - 1], b = points[i];
            for (int z = CellOf(Math.Min(a.Z, b.Z) - reach); z <= CellOf(Math.Max(a.Z, b.Z) + reach); z++)
                for (int x = CellOf(Math.Min(a.X, b.X) - reach); x <= CellOf(Math.Max(a.X, b.X) + reach); x++)
                {
                    double distance = Distance(a, b, (x + .5) * NavigationCellMeters, (z + .5) * NavigationCellMeters);
                    int cell = z * _cells + x;
                    if (distance <= reach && (!away.TryGetValue(cell, out double before) || distance < before)) away[cell] = distance;
                }
        }
        var cost = new Dictionary<int, (double Sum, int From)> { [start] = (0, start) };
        var open = new PriorityQueue<int, (double, int)>();
        open.Enqueue(start, (0, start));
        while (open.TryDequeue(out int cell, out (double Cost, int) rank) && cell != end)
        {
            if (rank.Cost > cost[cell].Sum) continue;
            for (int down = -1; down <= 1; down++)
                for (int right = -1; right <= 1; right++)
                {
                    int x = cell % _cells + right, z = cell / _cells + down;
                    if (right == 0 && down == 0 || x < 0 || z < 0 || x >= _cells || z >= _cells || Price(z * _cells + x) is not { } step) continue;
                    if (right != 0 && down != 0)
                    {
                        // Nobody drives across a corner.
                        if (Price(cell + right) is not { } first || Price(cell + down * _cells) is not { } second) continue;
                        step += first + second;
                    }
                    int next = z * _cells + x;
                    double sum = rank.Cost + step;
                    if (cost.TryGetValue(next, out (double Sum, int) known) && known.Sum <= sum) continue;
                    cost[next] = (sum, cell);
                    open.Enqueue(next, (sum, next));
                }
        }
        var way = new List<int> { end };
        if (!cost.ContainsKey(end)) return way;
        for (int cell = end; cell != start; cell = cost[cell].From)
        {
            int before = cost[cell].From;
            way.Add(before);
            if (cell % _cells == before % _cells || cell / _cells == before / _cells) continue;
            way.Add(cell / _cells * _cells + before % _cells);
            way.Add(before / _cells * _cells + cell % _cells);
        }
        return way;

        double? Price(int cell) => cell == start || cell == end ? price(cell) : away.TryGetValue(cell, out double distance) ? price(cell) + (_streetCells[cell] ? 0 : distance * .1) : null;
    }

    private void Take(PlacePoint a, PlacePoint b, double reach)
    {
        for (int z = Math.Max(0, (int)(Math.Min(a.Z, b.Z) - reach)); z <= Math.Min(_edge - 1, (int)(Math.Max(a.Z, b.Z) + reach)); z++)
            for (int x = Math.Max(0, (int)(Math.Min(a.X, b.X) - reach)); x <= Math.Min(_edge - 1, (int)(Math.Max(a.X, b.X) + reach)); x++)
                if (Distance(a, b, x + .5, z + .5) <= reach) _taken[z * _edge + x] = true;
    }

    // ---------------------------------------------------------------- the shapes

    /// <summary>About half of the buildings have no number of storeys. They take the middle one of the known buildings around them.</summary>
    private int[] FindStoreys()
    {
        const int size = 128, usual = 3;
        int side = (_edge + 2 * _source.MarginMeters) / size + 1;
        var known = new Dictionary<int, List<int>>();
        var storeys = new int[_source.Buildings.Count];
        for (int building = 0; building < storeys.Length; building++)
        {
            PlaceBuilding item = _source.Buildings[building];
            storeys[building] = item.Floors > 0 ? item.Floors : item.HeightDecimeters > 0 ? Math.Max(1, (item.HeightDecimeters - 20) / 32) : 0;
            // Single storeys are mostly garages and extensions in the yards.
            if (storeys[building] < 2) continue;
            if (!known.TryGetValue(Place(item, 0, 0), out List<int>? list)) known.Add(Place(item, 0, 0), list = []);
            list.Add(storeys[building]);
        }
        for (int building = 0; building < storeys.Length; building++)
        {
            if (storeys[building] > 0) continue;
            var around = new List<int>();
            for (int z = -1; z <= 1; z++) for (int x = -1; x <= 1; x++) if (known.TryGetValue(Place(_source.Buildings[building], x, z), out List<int>? list)) around.AddRange(list);
            around.Sort();
            storeys[building] = Area(_source.Buildings[building].Outline) < 60 ? 1 : around.Count >= 3 ? Math.Min(around[around.Count / 2], 6) : usual;
        }
        return storeys;

        int Place(PlaceBuilding item, int right, int down) => ((item.Outline[1] / 10 + _source.MarginMeters) / size + down + 1) * (side + 2) + (item.Outline[0] / 10 + _source.MarginMeters) / size + right + 1;
    }

    /// <summary>Buildings that touch, stand at the same angle and are of the same kind.</summary>
    private sealed record Shape(PlaceBuildingClass Class, bool Office, int Storeys, double AlongX, double AlongZ, int Number, int Left, int Top, int Right, int Bottom);

    private List<Shape> FindShapes()
    {
        int count = _source.Buildings.Count;
        var parents = Enumerable.Range(0, count).ToArray();
        var size = new int[count];
        var bounds = new (int Left, int Top, int Right, int Bottom)[count];
        Array.Fill(bounds, (int.MaxValue, int.MaxValue, int.MinValue, int.MinValue));
        var along = new (double X, double Z)[count];
        var classes = new PlaceBuildingClass[count];
        for (int z = 0; z < _edge; z++)
            for (int x = 0; x < _edge; x++)
            {
                if (_outlines[z * _edge + x] - 1 is not (>= 0 and var building)) continue;
                OutlineSquareMeters++;
                if (size[building]++ == 0) (along[building], classes[building]) = (Direction(_source.Buildings[building].Outline), Classify(building));
                ref var box = ref bounds[building];
                box = (Math.Min(box.Left, x), Math.Min(box.Top, z), Math.Max(box.Right, x), Math.Max(box.Bottom, z));
            }
        for (int z = 0; z < _edge - 2; z++)
            for (int x = 0; x < _edge - 2; x++)
            {
                if (_outlines[z * _edge + x] - 1 is not (>= 0 and var building)) continue;
                foreach (int next in (ReadOnlySpan<int>)[1, 2, _edge, _edge * 2])
                    if (_outlines[z * _edge + x + next] - 1 is >= 0 and var other && other != building && Fits(building, other)) parents[Root(Math.Max(Root(building), Root(other)))] = Math.Min(Root(building), Root(other));
            }
        var groups = new SortedDictionary<int, List<int>>();
        for (int building = 0; building < count; building++)
        {
            if (size[building] == 0) continue;
            if (!groups.TryGetValue(Root(building), out List<int>? list)) groups.Add(Root(building), list = []);
            list.Add(building);
        }
        var shapes = new List<(int Size, Shape Shape)>();
        foreach (List<int> group in groups.Values)
        {
            int total = group.Sum(building => size[building]);
            if (total < SmallestAlone) continue;
            int largest = group.MaxBy(building => size[building]);
            // The storeys of the whole row, weighted by its houses.
            int storeys = (int)Math.Round(group.Sum(building => (double)_storeys[building] * size[building]) / total);
            foreach (int building in group) _shapes[building + 1] = shapes.Count + 1;
            shapes.Add((total, new(classes[largest], IsOffice(_source.Buildings[largest].Use), storeys, along[largest].X, along[largest].Z, shapes.Count + 1,
                group.Min(building => bounds[building].Left), group.Min(building => bounds[building].Top), group.Max(building => bounds[building].Right), group.Max(building => bounds[building].Bottom))));
        }
        return [.. shapes.OrderByDescending(static item => item.Size).Select(static item => item.Shape)];

        int Root(int building)
        {
            while (parents[building] != building) building = parents[building] = parents[parents[building]];
            return building;
        }

        bool Fits(int a, int b) => (classes[a] == classes[b] || size[a] < 60 || size[b] < 60) && Math.Abs(_storeys[a] - _storeys[b]) <= 2 &&
            Math.Min(Math.Abs(along[a].X * along[b].Z - along[a].Z * along[b].X), Math.Abs(along[a].X * along[b].X + along[a].Z * along[b].Z)) < SameAngle;
    }

    private PlaceBuildingClass Classify(int building)
    {
        PlaceBuilding item = _source.Buildings[building];
        double area = Area(item.Outline);
        int storeys = _storeys[building];
        return item.Use switch
        {
            "church" or "cathedral" or "monastery" or "chapel" when area > 250 => PlaceBuildingClass.Church,
            "industrial" or "warehouse" or "parking" or "sports_hall" or "sports_centre" or "grandstand" or "train_station" or "hangar" or "greenhouse" when area > 250 => PlaceBuildingClass.Hall,
            "retail" or "entertainment" when area > 900 => PlaceBuildingClass.Hall,
            "garage" or "garages" or "shed" or "service" or "allotment_house" or "farm_auxiliary" => PlaceBuildingClass.Shed,
            "school" or "public" or "civic" or "education" or "library" or "fire_station" or "kindergarten" or "college" or "religious" or "mosque" when area > 250 => PlaceBuildingClass.Civic,
            _ when storeys >= 9 => PlaceBuildingClass.Tower,
            _ when IsOffice(item.Use) && area > 300 => PlaceBuildingClass.Office,
            "house" or "detached" or "semidetached_house" or "terrace" when storeys <= 2 => PlaceBuildingClass.House,
            _ when area > 2500 && storeys <= 3 => PlaceBuildingClass.Hall,
            _ when area < 60 => PlaceBuildingClass.Shed,
            _ when area < 160 && storeys <= 2 => PlaceBuildingClass.House,
            "apartments" or "residential" or "dormitory" when area > 500 && storeys >= 4 => PlaceBuildingClass.Slab,
            _ => PlaceBuildingClass.Town
        };
    }

    private static bool IsOffice(string use) => use is "office" or "commercial" or "hotel" or "hospital" or "government" or "university" or "medical";

    /// <summary>The direction of most walls.</summary>
    private static (double X, double Z) Direction(int[] outline)
    {
        double most = -1;
        (double X, double Z) best = (1, 0);
        for (int i = 0, j = outline.Length - 2; i < outline.Length; j = i, i += 2)
        {
            double x = outline[i] - outline[j], z = outline[i + 1] - outline[j + 1], length = Math.Sqrt(x * x + z * z);
            if (length < 20) continue;
            (x, z) = (x / length, z / length);
            double sum = 0;
            for (int k = 0, l = outline.Length - 2; k < outline.Length; l = k, k += 2)
            {
                double u = outline[k] - outline[l], v = outline[k + 1] - outline[l + 1], other = Math.Sqrt(u * u + v * v);
                if (Math.Min(Math.Abs(u * x + v * z), Math.Abs(u * z - v * x)) < other * .05) sum += other;
            }
            if (sum <= most) continue;
            (most, best) = (sum, (x, z));
        }
        return best;
    }

    // ---------------------------------------------------------------- the models

    private void Fill(Shape shape, double overhang, bool rest)
    {
        // The frame lies at the middle of the shape, with one meter per field.
        double middleX = (shape.Left + shape.Right + 1) / 2d, middleZ = (shape.Top + shape.Bottom + 1) / 2d, width = shape.Right - shape.Left + 1, height = shape.Bottom - shape.Top + 1;
        int columns = (int)Math.Ceiling(width * Math.Abs(shape.AlongX) + height * Math.Abs(shape.AlongZ)) + 2 + 2 * (GapMeters + GrowMeters), rows = (int)Math.Ceiling(width * Math.Abs(shape.AlongZ) + height * Math.Abs(shape.AlongX)) + 2 + 2 * (GapMeters + GrowMeters);
        var free = new bool[columns * rows];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                (double x, double z) = World(column + .5, row + .5);
                int index = x >= 0 && z >= 0 && x < _edge && z < _edge ? (int)z * _edge + (int)x : -1;
                free[row * columns + column] = index >= 0 && _shapes[_outlines[index]] == shape.Number;
            }
        // Light wells, recesses and thin gaps between two houses vanish.
        Spread(true, GapMeters + GrowMeters);
        Spread(false, GapMeters);
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                if (!free[row * columns + column]) continue;
                (double x, double z) = World(column + .5, row + .5);
                int index = x >= 0 && z >= 0 && x < _edge && z < _edge ? (int)z * _edge + (int)x : -1;
                free[row * columns + column] = index >= 0 && !_taken[index] && (_outlines[index] == 0 || _shapes[_outlines[index]] == shape.Number);
            }
        var rooms = new Rooms(free, columns);
        while (rooms.Largest() is { } room)
        {
            Plan? plan = Choose(shape, room.Width, room.Height, overhang, rest);
            if (plan is null)
            {
                rooms.Clear(room.Left, room.Top, room.Width, room.Height);
                continue;
            }
            double wide = plan.Value.Columns * plan.Value.Wide, deep = plan.Value.Rows * plan.Value.Deep, spareX = room.Width - wide, spareZ = room.Height - deep;
            // The rest stays in one piece and away from the street, where it takes a smaller building.
            double left = room.Left + (spareX <= 0 ? spareX / 2 : NearStreet(room.Left, room.Top + room.Height / 2d, room.Left + room.Width, room.Top + room.Height / 2d) ? 0 : spareX),
                top = room.Top + (spareZ <= 0 ? spareZ / 2 : NearStreet(room.Left + room.Width / 2d, room.Top, room.Left + room.Width / 2d, room.Top + room.Height) ? 0 : spareZ);
            for (int row = 0; row < plan.Value.Rows; row++)
                for (int column = 0; column < plan.Value.Columns; column++)
                    Place(shape, plan.Value, World(left + (column + .5) * plan.Value.Wide, top + (row + .5) * plan.Value.Deep));
            rooms.Clear((int)Math.Round(left), (int)Math.Round(top), Math.Max(1, (int)Math.Round(left + wide) - (int)Math.Round(left)), Math.Max(1, (int)Math.Round(top + deep) - (int)Math.Round(top)));
        }

        bool NearStreet(double u, double v, double otherU, double otherV)
        {
            (double X, double Z) a = World(u, v), b = World(otherU, otherV);
            return StreetDistance(a.X, a.Z) <= StreetDistance(b.X, b.Z);
        }

        (double X, double Z) World(double u, double v)
        {
            (u, v) = (u - columns / 2d, v - rows / 2d);
            return (middleX + u * shape.AlongX - v * shape.AlongZ, middleZ + u * shape.AlongZ + v * shape.AlongX);
        }

        // Grows or shrinks the shape on all sides, first along the rows and then along the columns.
        void Spread(bool grow, int reach)
        {
            foreach (int step in (ReadOnlySpan<int>)[1, columns])
            {
                bool[] before = [.. free];
                for (int index = 0; index < free.Length; index++)
                {
                    int place = step == 1 ? index % columns : index / columns, count = step == 1 ? columns : rows;
                    for (int away = Math.Max(-reach, -place); away <= Math.Min(reach, count - 1 - place) && free[index] != grow; away++)
                        if (before[index + away * step] == grow) free[index] = grow;
                }
            }
        }
    }

    /// <summary>Finds the largest free rectangle again and again while rectangles are taken away. Rows that did not change keep their answer.</summary>
    private sealed class Rooms
    {
        private readonly bool[] _free;
        private readonly int _columns, _rows;
        // How many free fields lie above every field, with the field itself, and the largest rectangle that ends in every row.
        private readonly int[] _heights;
        private readonly (int Left, int Top, int Width, int Height)[] _best;
        private readonly int[] _stack;

        internal Rooms(bool[] free, int columns)
        {
            (_free, _columns, _rows, _heights, _best, _stack) = (free, columns, free.Length / columns, new int[free.Length], new (int, int, int, int)[free.Length / columns], new int[columns + 1]);
            for (int row = 0; row < _rows; row++) Read(row);
        }

        /// <summary>Null if the rest is too small for a building.</summary>
        internal (int Left, int Top, int Width, int Height)? Largest()
        {
            (int Left, int Top, int Width, int Height) most = default;
            foreach (var room in _best) if (room.Width * room.Height > most.Width * most.Height) most = room;
            return most.Width > 0 ? most : null;
        }

        internal void Clear(int left, int top, int wide, int deep)
        {
            (left, int right) = (Math.Max(0, left), Math.Min(_columns, left + wide));
            top = Math.Max(0, top);
            int bottom = Math.Min(_rows, top + deep);
            for (int row = top; row < bottom; row++) Array.Clear(_free, row * _columns + left, right - left);
            for (int row = top; row < _rows; row++) if (!Read(row) && row >= bottom) return;
        }

        /// <summary>Whether anything changed in the row.</summary>
        private bool Read(int row)
        {
            Span<int> heights = _heights.AsSpan(row * _columns, _columns);
            bool changed = false;
            for (int column = 0; column < _columns; column++)
            {
                int height = _free[row * _columns + column] ? row > 0 ? _heights[(row - 1) * _columns + column] + 1 : 1 : 0;
                changed |= heights[column] != height;
                heights[column] = height;
            }
            if (!changed) return false;
            int most = SmallestRoom - 1, depth = 0;
            _best[row] = default;
            for (int column = 0; column <= _columns; column++)
            {
                int next = column < _columns ? heights[column] : 0;
                while (depth > 0 && heights[_stack[depth - 1]] >= next)
                {
                    int height = heights[_stack[--depth]], left = depth > 0 ? _stack[depth - 1] + 1 : 0, width = column - left;
                    if (height < NarrowestMeters || width < NarrowestMeters || height * width <= most) continue;
                    (most, _best[row]) = (height * width, (left, row - height + 1, width, height));
                }
                if (column < _columns) _stack[depth++] = column;
            }
            return true;
        }
    }

    /// <summary>Models side by side in a rectangle.</summary>
    /// <param name="Turned">The front stands along the short side of the frame.</param>
    private readonly record struct Plan(int Model, int Scale, bool Turned, int Columns, int Rows, double Wide, double Deep);

    private static readonly Dictionary<PlaceBuildingClass, int[]> s_models = new()
    {
        [PlaceBuildingClass.House] = Models("house_cottage", "house_village", "house_villa", "house_row", "town_row_low", "town_rear"),
        [PlaceBuildingClass.Town] = Models("town_narrow", "town_house", "town_shop", "town_plain", "town_row", "town_row_long", "town_row_low", "town_row_flat", "town_corner", "shop_plaster", "shop_corner", "shop_long", "apartment_brick", "house_village", "office_low", "court_block", "town_rear", "town_store"),
        [PlaceBuildingClass.Slab] = Models("apartment_long", "apartment_mid", "apartment_brick", "town_row_flat", "town_row_long", "town_plain", "town_shop", "town_narrow", "town_rear"),
        [PlaceBuildingClass.Tower] = Models("apartment_tower", "office_tall", "town_row_flat", "town_row_low", "town_rear", "town_narrow", "house_village"),
        [PlaceBuildingClass.Office] = Models("office", "office_wide", "office_low", "town_plain", "town_row_flat", "shop_plaster", "shop_corner", "town_narrow", "town_rear", "town_store"),
        [PlaceBuildingClass.Civic] = Models("civic", "town_row_flat", "office_low", "town_house", "town_row", "town_narrow", "house_village", "shop_long", "town_rear", "town_store"),
        [PlaceBuildingClass.Hall] = Models("hall_large", "hall_works", "hall_store", "hall_saw", "office_low", "shop_long", "garage_row", "shop_corner", "town_rear", "town_store", "house_village"),
        [PlaceBuildingClass.Church] = Models("parish_church", "church", "town_rear", "house_village"),
        [PlaceBuildingClass.Shed] = Models("garage_row", "house_cottage")
    };

    private static readonly int[] s_rest = Models("town_rear", "town_narrow", "town_plain", "town_row_low", "house_village", "house_cottage", "garage_row");

    private static int[] Models(params string[] names) => [.. names.Select(static name => (int)SettlementCatalog.IndexOf(name))];

    private static Plan? Choose(Shape shape, double width, double height, double overhang, bool rest)
    {
        Plan? best = null;
        double most = double.NegativeInfinity, wanted = shape.Storeys * 3.1 + 5, tallness = shape.Class == PlaceBuildingClass.Tower ? 1 : .2;
        foreach (int index in rest ? s_rest : s_models[shape.Class])
        {
            SettlementModel model = SettlementCatalog.Models[index];
            // Aircraft expect every building below their lowest flight.
            int largest = Math.Min(LargestScale, (int)(1e6 * HighestMeters / model.Height));
            foreach (bool turned in (ReadOnlySpan<bool>)[false, true])
            {
                double wide = (turned ? model.Depth : model.Width) / 1000d, deep = (turned ? model.Width : model.Depth) / 1000d;
                int fewestColumns = Math.Max(1, (int)(width / (wide * 1.25))), fewestRows = Math.Max(1, (int)(height / (deep * 1.25)));
                for (int columns = fewestColumns; columns <= fewestColumns + 2; columns++)
                    for (int rows = fewestRows; rows <= fewestRows + 2; rows++)
                    {
                        foreach (double over in (ReadOnlySpan<double>)[0, overhang])
                        {
                            int scale = Math.Min(largest, (int)(1000 * Math.Min((width + over) / (columns * wide), (height + over) / (rows * deep))));
                            if (scale < SmallestScale) continue;
                            double share = Math.Min(1, columns * wide * scale / 1000 / width) * Math.Min(1, rows * deep * scale / 1000 / height), tall = model.Height * scale / 1e6;
                            // Doors and windows look right near the real size, and large models keep the number of buildings low.
                            double score = share * share - tallness * Math.Abs(tall - wanted) / Math.Max(tall, wanted) - .1 * Math.Abs(scale - 1000) / 1000 - .2 * Math.Min(columns * rows, 12);
                            if (score > most && share > SmallestShare) (most, best) = (score, new(index, scale, turned, columns, rows, wide * scale / 1000, deep * scale / 1000));
                        }
                    }
            }
        }
        return best;
    }

    private void Place(Shape shape, in Plan plan, (double X, double Z) middle)
    {
        // The front looks along (-z, x) of its width.
        (double x, double z) = plan.Turned ? (-shape.AlongZ, shape.AlongX) : (shape.AlongX, shape.AlongZ);
        double deep = SettlementCatalog.Models[plan.Model].Depth * plan.Scale / 2e6 + 4;
        if (StreetDistance(middle.X + z * deep, middle.Z - x * deep) < StreetDistance(middle.X - z * deep, middle.Z + x * deep)) (x, z) = (-x, -z);
        int yaw = ((int)Math.Round(Math.Atan2(-z, x) * 18000 / Math.PI) + 36000) % 36000, model = Vary(plan.Model, middle);
        for (int step = 0; step <= HighestStep; step++)
        {
            int scale = plan.Scale * (100 - 3 * step) / 100;
            if (scale < SmallestScale * .9) return;
            foreach ((double right, double ahead) in s_nudges)
            {
                var house = new SettlementObject((ushort)model, Millimeters(middle.X + right * x - ahead * z), 0, Millimeters(middle.Z + right * z + ahead * x), (ushort)yaw, (ushort)scale, Tint(middle));
                if (!TryStand(ref house, out SettlementFootprint walls)) continue;
                Add(house, walls, shape.Class);
                return;
            }
        }
    }

    private void Add(in SettlementObject house, in SettlementFootprint walls, PlaceBuildingClass kind)
    {
        // Later houses look for others up to 48 m beyond their own size, so a larger building has to be found in more places.
        double reach = Math.Max(0, walls.Radius - 48);
        for (int z = BucketOf(house.Z / 1000d - reach); z <= BucketOf(house.Z / 1000d + reach); z++)
            for (int x = BucketOf(house.X / 1000d - reach); x <= BucketOf(house.X / 1000d + reach); x++) _near[z * (_edge / Bucket) + x].Add(_objects.Count);
        _objects.Add(house);
        _classes.Add(kind);
        Count(walls);
        Stamp(walls, true);
    }

    private static PlaceBuildingClass Classify(SettlementModel landmark) => landmark.Name.Contains("hall", StringComparison.Ordinal) ? PlaceBuildingClass.Hall
        : landmark.Name.Contains("tower", StringComparison.Ordinal) ? PlaceBuildingClass.Tower : PlaceBuildingClass.Church;

    private static readonly (double, double)[] s_nudges = [(0, 0), (.6, 0), (-.6, 0), (0, .6), (0, -.6), (1.2, 0), (-1.2, 0), (0, 1.2), (0, -1.2), (.8, .8), (-.8, .8), (.8, -.8), (-.8, -.8)];

    /// <summary>Models with the same outline stand in for each other, so that a street does not repeat one house.</summary>
    private static int Vary(int model, (double X, double Z) middle)
    {
        string[]? names = SettlementCatalog.Models[model].Name switch
        {
            "town_house" or "town_shop" => ["town_house", "town_shop", "town_house_b", "town_shop_b"],
            "town_narrow" => ["town_narrow", "town_narrow_b"],
            "town_row" => ["town_row", "town_row_b"],
            "town_row_long" => ["town_row_long", "town_row_long_b"],
            "town_corner" => ["town_corner", "town_corner_b"],
            "hall_works" => ["hall_works", "hall_works_b"],
            "hall_store" => ["hall_store", "hall_store_b"],
            _ => null
        };
        return names is null ? model : SettlementCatalog.IndexOf(names[Mix(middle) % names.Length]);
    }

    private static int Mix((double X, double Z) place)
    {
        uint hash = (uint)Millimeters(place.X) * 73_856_093u ^ (uint)Millimeters(place.Z) * 19_349_663u;
        return (int)((hash ^ hash >> 15) * 2_654_435_761u >> 8);
    }

    private static byte Tint((double X, double Z) place) => (byte)(214 + Mix((place.Z, place.X)) % 40);

    private bool TryStand(ref SettlementObject house, out SettlementFootprint walls)
    {
        const float foundation = 1.3f, steepest = 4;
        walls = new(house);
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        for (double row = -1; row <= 1; row += .25)
            for (double column = -1; column <= 1; column += .25)
            {
                (double x, double z) = walls.At(column, row);
                if (x < 1 || z < 1 || x > _edge - 1 || z > _edge - 1 || _ground.WaterDepth((float)x, (float)z) > 0) return false;
                float height = _ground.Height((float)x, (float)z);
                (low, high) = (Math.Min(low, height), Math.Max(high, height));
            }
        if (high - low > steepest) return false;
        house = house with { Y = (int)MathF.Round(MathF.Min(high, low + foundation) * 1000) };
        walls = new(house);
        foreach (AxisAlignedBounds piece in walls.Pieces())
            for (int z = CellOf(piece.Minimum.Z - Clearance); z <= CellOf(piece.Maximum.Z + Clearance); z++)
                for (int x = CellOf(piece.Minimum.X - Clearance); x <= CellOf(piece.Maximum.X + Clearance); x++) if (_streetCells[z * _cells + x]) return false;
        if (!Stamp(walls, false) || StandsOnStreet(walls)) return false;
        double middleX = house.X / 1000d, middleZ = house.Z / 1000d, reach = walls.Radius + 48;
        for (int z = BucketOf(middleZ - reach); z <= BucketOf(middleZ + reach); z++)
            for (int x = BucketOf(middleX - reach); x <= BucketOf(middleX + reach); x++)
                foreach (int other in _near[z * (_edge / Bucket) + x]) if (walls.Overlaps(new(_objects[other]), OverlapSlack)) return false;
        return true;
    }

    private bool StandsOnStreet(in SettlementFootprint walls)
    {
        int steps = Math.Max(2, (int)Math.Ceiling(walls.Radius * 2));
        for (int step = 0; step <= steps; step++)
        {
            double share = step * 2d / steps - 1;
            foreach ((double u, double v) in (ReadOnlySpan<(double, double)>)[(share, -1), (share, 1), (-1, share), (1, share)])
            {
                (double x, double z) = walls.At(u, v);
                foreach ((PlacePoint a, PlacePoint b, double half) in _streets[BucketOf(z) * (_edge / Bucket) + BucketOf(x)]) if (Distance(a, b, x, z) < half) return true;
            }
        }
        return false;
    }

    /// <summary>Takes the fields below a building, or tells whether none of them is taken.</summary>
    private bool Stamp(in SettlementFootprint walls, bool take)
    {
        const double edge = 1.2;
        double steps = Math.Ceiling(walls.Radius * 2);
        double step = 2 / steps, inside = take ? 1 : 1 - edge / walls.Radius;
        for (double v = -1 + step / 2; v < 1; v += step)
            for (double u = -1 + step / 2; u < 1; u += step)
            {
                (double x, double z) = walls.At(u * inside, v * inside);
                ref bool field = ref _taken[(int)z * _edge + (int)x];
                if (take) field = true;
                else if (field) return false;
            }
        return true;
    }

    /// <summary>Adds the fields of the real outlines with their middle below the building.</summary>
    private void Count(in SettlementFootprint walls)
    {
        ((double X, double Z) middle, double radius) = (walls.At(0, 0), walls.Radius);
        for (int z = Math.Max(0, (int)(middle.Z - radius)); z < Math.Min(_edge, middle.Z + radius); z++)
            for (int x = Math.Max(0, (int)(middle.X - radius)); x < Math.Min(_edge, middle.X + radius); x++)
            {
                if (_outlines[z * _edge + x] == 0 || _counted[z * _edge + x] || !walls.Holds(x + .5, z + .5)) continue;
                (_counted[z * _edge + x], _covered) = (true, _covered + 1);
            }
    }

    // ---------------------------------------------------------------- helpers

    private const int Bucket = 32;
    private int BucketOf(double meters) => Math.Clamp((int)Math.Floor(meters / Bucket), 0, _edge / Bucket - 1);
    private int CellOf(double meters) => Math.Clamp((int)Math.Floor(meters / NavigationCellMeters), 0, _cells - 1);
    private static int Millimeters(double meters) => (int)Math.Round(meters * 1000);

    private double StreetDistance(double x, double z)
    {
        double nearest = double.PositiveInfinity;
        foreach ((PlacePoint a, PlacePoint b, _) in _streets[BucketOf(z) * (_edge / Bucket) + BucketOf(x)]) nearest = Math.Min(nearest, Distance(a, b, x, z));
        return nearest;
    }

    private static double Distance(PlacePoint a, PlacePoint b, double x, double z)
    {
        double alongX = b.X - a.X, alongZ = b.Z - a.Z, share = Math.Clamp(((x - a.X) * alongX + (z - a.Z) * alongZ) / Math.Max(1e-6, alongX * alongX + alongZ * alongZ), 0, 1);
        double offX = x - a.X - alongX * share, offZ = z - a.Z - alongZ * share;
        return Math.Sqrt(offX * offX + offZ * offZ);
    }

    private static double Area(int[] outline)
    {
        double size = 0;
        for (int i = 0, j = outline.Length - 2; i < outline.Length; j = i, i += 2) size += (double)outline[j] * outline[i + 1] - (double)outline[i] * outline[j + 1];
        return Math.Abs(size) / 200;
    }
}
