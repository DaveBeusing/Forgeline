using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// What stands outside on a real place: single trees and avenues, hedges, walls and fences, lamps, benches, playgrounds, gardens, parked cars
/// and fields. Everything gives way to houses, streets, tracks, water and the start of a player, and nothing here stops a vehicle.
/// </summary>
public sealed class PlaceScenery
{
    /// <summary>A real place has more objects than the settlements of a generated map, half of them houses and tracks.</summary>
    public const int MaximumObjects = 49_152;
    // Most of the parking areas and gardens of the survey, without filling the map with them.
    private const int MostCars = 2400, MostGardenBeds = 700;
    private const double TreeSpacing = 9, TreeRowReach = 11, CropTile = 8, GateEvery = 6;
    private const int SmallestField = 2;

    private readonly PlaceSource _source;
    private readonly PlaceTerrainOutput _ground;
    private readonly int _edge;
    // One entry for each square meter.
    private readonly bool[] _taken;
    private readonly bool[] _houses;
    private readonly List<SettlementObject> _objects = [];
    private readonly List<SettlementGround> _fields = [];
    private readonly Dictionary<(int, int), List<(PlacePoint A, PlacePoint B, double Half)>> _roads = [];

    private PlaceScenery(PlaceSource source, PlaceInfrastructure place, PlaceBuildings? houses, AxisAlignedBounds[] open)
    {
        (_source, _ground, _edge) = (source, place.Ground, source.EdgeMeters);
        _taken = new bool[_edge * _edge];
        _houses = new bool[_edge * _edge];
        foreach (AxisAlignedBounds area in open) Take(area, false);
        foreach (AxisAlignedBounds wall in houses?.Obstacles ?? []) Take(wall, true);
        foreach (PlaceRoad road in PlaceRoadNetwork.Create(source).Roads)
            for (int i = 1; i < road.Points.Length; i++) AddRoad(road.Points[i - 1], road.Points[i], road.WidthMeters / 2);
        foreach (PlaceLine rail in source.Rails)
            if (!rail.Bridge && rail.Level >= 0) foreach ((PlacePoint a, PlacePoint b) in Pieces(rail.Points, false)) Take(a, b, 2.6);

        // The most important things come first, in case that the map has no room for all.
        AddFields();
        AddTrees();
        AddLines(source.StructureLines.Where(static line => line.Class == "hedge"), "hedge", true);
        AddLines(source.StructureLines.Where(static line => line.Class == "city_wall"), "fence_concrete", false);
        AddSpots("street_lamp", "street_lamp", 1);
        AddLines(source.StructureLines.Where(static line => line.Class == "wall"), "fence_stone", false);
        AddCars();
        AddLines(source.StructureLines.Where(static line => line.Class == "fence"), "fence_timber", false);
        AddPlaygrounds();
        AddGardens();
        AddSpots("bench", "yard_bench", .8);
        int room = MaximumObjects - place.Tracks.Length - (houses?.Objects.Length ?? 0);
        Omitted = Math.Max(0, _objects.Count - room);
        Objects = [.. _objects.Take(room)];
        Fields = [.. _fields];
    }

    public SettlementObject[] Objects { get; }
    public SettlementGround[] Fields { get; }
    /// <summary>Things that a map has no room for.</summary>
    public int Omitted { get; }

    /// <param name="source">The survey.</param>
    /// <param name="place">The ground, roads and tracks of the same place.</param>
    /// <param name="houses">The houses of the map, if it has any.</param>
    /// <param name="open">Areas that stay empty, such as the start of a player.</param>
    public static PlaceScenery Create(PlaceSource source, PlaceInfrastructure place, PlaceBuildings? houses = null, params AxisAlignedBounds[] open)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(open);
        return new(source, place, houses, open);
    }

    // ---------------------------------------------------------------- what is there already

    private void Take(in AxisAlignedBounds area, bool house)
    {
        for (int z = Math.Max(0, (int)MathF.Floor(area.Minimum.Z)); z < Math.Min(_edge, area.Maximum.Z); z++)
            for (int x = Math.Max(0, (int)MathF.Floor(area.Minimum.X)); x < Math.Min(_edge, area.Maximum.X); x++)
            {
                _taken[z * _edge + x] = true;
                if (house) _houses[z * _edge + x] = true;
            }
    }

    private void Take(PlacePoint a, PlacePoint b, double reach)
    {
        for (int z = Math.Max(0, (int)(Math.Min(a.Z, b.Z) - reach)); z <= Math.Min(_edge - 1, (int)(Math.Max(a.Z, b.Z) + reach)); z++)
            for (int x = Math.Max(0, (int)(Math.Min(a.X, b.X) - reach)); x <= Math.Min(_edge - 1, (int)(Math.Max(a.X, b.X) + reach)); x++)
                if (Away(a, b, new(x + .5, z + .5)).Distance <= reach) _taken[z * _edge + x] = true;
    }

    private const int Bucket = 32;

    private void AddRoad(PlacePoint a, PlacePoint b, double half)
    {
        Take(a, b, half);
        for (int z = BucketOf(Math.Min(a.Z, b.Z) - Bucket); z <= BucketOf(Math.Max(a.Z, b.Z) + Bucket); z++)
            for (int x = BucketOf(Math.Min(a.X, b.X) - Bucket); x <= BucketOf(Math.Max(a.X, b.X) + Bucket); x++)
            {
                if (!_roads.TryGetValue((x, z), out var list)) _roads.Add((x, z), list = []);
                list.Add((a, b, half));
            }
    }

    private static int BucketOf(double meters) => (int)Math.Floor(meters / Bucket);

    private bool IsFree(double x, double z) => x >= 1 && z >= 1 && x < _edge - 1 && z < _edge - 1 && !_taken[(int)z * _edge + (int)x] && _ground.WaterDepth((float)x, (float)z) <= 0;

    private static (double Distance, PlacePoint Nearest) Away(PlacePoint a, PlacePoint b, PlacePoint point)
    {
        double x = b.X - a.X, z = b.Z - a.Z, length = x * x + z * z, share = length == 0 ? 0 : Math.Clamp(((point.X - a.X) * x + (point.Z - a.Z) * z) / length, 0, 1);
        var nearest = new PlacePoint(a.X + x * share, a.Z + z * share);
        return (Distance(nearest, point), nearest);
    }

    private static double Distance(PlacePoint a, PlacePoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));

    /// <summary>The point of the nearest road, and half its width.</summary>
    private (PlacePoint At, double Half, double Distance)? NearestRoad(PlacePoint point)
    {
        (PlacePoint, double, double)? best = null;
        double least = Bucket;
        foreach ((PlacePoint a, PlacePoint b, double half) in _roads.GetValueOrDefault((BucketOf(point.X), BucketOf(point.Z))) ?? [])
        {
            (double distance, PlacePoint nearest) = Away(a, b, point);
            if (distance < least) (least, best) = (distance, (nearest, half, distance));
        }
        return best;
    }

    /// <summary>The roads of the game are wider than some real ones. What would stand in them moves to their side.</summary>
    private PlacePoint? BesideRoad(PlacePoint point, double margin)
    {
        if (NearestRoad(point) is { } road && road.Distance < road.Half + margin)
        {
            if (road.Distance < .1) return null;
            double far = (road.Half + margin) / road.Distance;
            point = new(road.At.X + (point.X - road.At.X) * far, road.At.Z + (point.Z - road.At.Z) * far);
        }
        return IsFree(point.X, point.Z) ? point : null;
    }

    // ---------------------------------------------------------------- how things are placed

    /// <summary>The same number between 0 and 1 for the same place on every system.</summary>
    private static double Pick(PlacePoint point, uint salt)
    {
        uint value = unchecked((uint)Math.Round(point.X * 10) * 73_856_093u ^ (uint)Math.Round(point.Z * 10) * 19_349_663u ^ salt * 83_492_791u);
        value = unchecked((value ^ value >> 16) * 0x45D9F3Bu);
        value = unchecked((value ^ value >> 16) * 0x45D9F3Bu);
        return (value ^ value >> 16) / 4294967296d;
    }

    /// <param name="point">The middle of the model.</param>
    /// <param name="yaw">The direction of its Z axis, in radians.</param>
    private void Add(string model, PlacePoint point, double yaw, double scale = 1)
    {
        int turn = (int)Math.Round(yaw * 18000 / Math.PI) % 36000;
        _objects.Add(new(SettlementCatalog.IndexOf(model), Millimeters(point.X), Millimeters(_ground.Height((float)point.X, (float)point.Z)), Millimeters(point.Z),
            (ushort)(turn < 0 ? turn + 36000 : turn), (ushort)Math.Round(scale * 1000), (byte)(215 + (int)(Pick(point, 1) * 40))));
    }

    private static int Millimeters(double meters) => (int)Math.Round(meters * 1000);

    private static IEnumerable<(PlacePoint A, PlacePoint B)> Pieces(int[] points, bool closed)
    {
        for (int i = 2; i < points.Length; i += 2) yield return (new(points[i - 2] / 10d, points[i - 1] / 10d), new(points[i] / 10d, points[i + 1] / 10d));
        if (closed) yield return (new(points[^2] / 10d, points[^1] / 10d), new(points[0] / 10d, points[1] / 10d));
    }

    /// <summary>Cuts a line into straight pieces of one length. A short rest at the end stays empty.</summary>
    private static IEnumerable<(PlacePoint A, PlacePoint B)> Divide(IEnumerable<(PlacePoint A, PlacePoint B)> line, double length)
    {
        PlacePoint? from = null;
        foreach ((PlacePoint a, PlacePoint b) in line)
        {
            PlacePoint start = from ?? a;
            while (Distance(start, b) >= length)
            {
                // The point on this side of the line that lies one length away from the start.
                double x = b.X - a.X, z = b.Z - a.Z, offX = a.X - start.X, offZ = a.Z - start.Z, square = x * x + z * z, half = offX * x + offZ * z;
                double root = half * half - square * (offX * offX + offZ * offZ - length * length), share = root < 0 || square == 0 ? 1 : (-half + Math.Sqrt(root)) / square;
                var end = new PlacePoint(a.X + x * share, a.Z + z * share);
                yield return (start, end);
                start = end;
                if (share >= 1) break;
            }
            from = start;
        }
    }

    // ---------------------------------------------------------------- the things

    private void AddTrees()
    {
        var places = new List<PlacePoint>();
        foreach (PlaceLine row in _source.TreeRows)
        {
            if (row.Class != "tree_row") continue;
            places.Add(new(row.Points[0] / 10d, row.Points[1] / 10d));
            places.AddRange(Divide(Pieces(row.Points, false), TreeSpacing).Select(static piece => piece.B));
        }
        places.AddRange(_source.Spots.Where(static spot => spot.Class == "tree").Select(static spot => new PlacePoint(spot.X / 10d, spot.Z / 10d)));

        var trees = new List<PlacePoint>();
        var cells = new Dictionary<(int, int), List<int>>();
        foreach (PlacePoint wish in places)
        {
            // The trees of a wood grow by themselves.
            if (_ground.LandUse.Woods.Contains((float)wish.X, (float)wish.Z) || BesideRoad(wish, 1.4) is not { } place || Near(place, 3).Any()) continue;
            (int, int) cell = CellOf(place);
            if (!cells.TryGetValue(cell, out List<int>? list)) cells.Add(cell, list = []);
            list.Add(trees.Count);
            trees.Add(place);
        }

        // The trees of a row have to follow each other, because only a row gives cover.
        var done = new bool[trees.Count];
        for (int first = 0; first < trees.Count; first++)
            for (int next = first; !done[next];)
            {
                done[next] = true;
                AddTree(trees[next]);
                next = Near(trees[next], TreeRowReach).Where(other => !done[other]).OrderBy(other => Distance(trees[other], trees[next])).ThenBy(static other => other).FirstOrDefault(next);
            }

        static (int, int) CellOf(PlacePoint point) => ((int)(point.X / TreeRowReach), (int)(point.Z / TreeRowReach));

        IEnumerable<int> Near(PlacePoint point, double reach)
        {
            (int x, int z) = CellOf(point);
            for (int row = z - 1; row <= z + 1; row++)
                for (int column = x - 1; column <= x + 1; column++)
                    foreach (int other in cells.GetValueOrDefault((column, row)) ?? [])
                        if (Distance(trees[other], point) <= reach) yield return other;
        }
    }

    private void AddTree(PlacePoint place)
    {
        const double crown = 5, smallest = 2.6;
        double room = crown;
        for (; room >= smallest; room -= .6)
        {
            bool free = true;
            for (int side = 0; side < 8 && free; side++)
            {
                (double z, double x) = Math.SinCos(side * Math.PI / 4);
                (x, z) = (place.X + x * room, place.Z + z * room);
                free = x < 0 || z < 0 || x >= _edge || z >= _edge || !_houses[(int)z * _edge + (int)x];
            }
            if (free) break;
        }
        if (room < smallest) return;
        // A slim poplar fits where a wide crown does not.
        bool slim = room < 3.6 || Pick(place, 2) < .08;
        double size = slim ? .55 + .3 * Pick(place, 3) : room / crown * (.8 + .25 * Pick(place, 3));
        Add(slim ? "tree_poplar" : "tree_summer", place, Pick(place, 4) * 2 * Math.PI, size);
        _taken[(int)place.Z * _edge + (int)place.X] = true;
    }

    /// <param name="alongZ">Whether the model is long in the direction of its Z axis.</param>
    private void AddLines(IEnumerable<PlaceLine> lines, string model, bool alongZ)
    {
        SettlementModel shape = SettlementCatalog.Models[SettlementCatalog.IndexOf(model)];
        double length = (alongZ ? shape.Depth : shape.Width) / 1000d;
        foreach (PlaceLine line in lines)
            foreach ((PlacePoint a, PlacePoint b) in Divide(Pieces(line.Points, false), length)) AddPiece(model, a, b, alongZ);
    }

    private void AddPiece(string model, PlacePoint a, PlacePoint b, bool alongZ)
    {
        const double steepest = 1.2;
        const int samples = 6;
        for (int i = 0; i <= samples; i++) if (!IsFree(a.X + (b.X - a.X) * i / samples, a.Z + (b.Z - a.Z) * i / samples)) return;
        if (Math.Abs(_ground.Height((float)a.X, (float)a.Z) - _ground.Height((float)b.X, (float)b.Z)) > steepest) return;
        var middle = new PlacePoint((a.X + b.X) / 2, (a.Z + b.Z) / 2);
        // Behind a factory or beside tracks stands no wooden fence.
        if (model == "fence_timber" && _ground.LandUse.At((float)middle.X, (float)middle.Z) is PlaceGround.Industrial or PlaceGround.Gravel) model = "fence_concrete";
        Add(model, middle, Math.Atan2(b.X - a.X, b.Z - a.Z) + (alongZ ? 0 : Math.PI / 2));
    }

    private void AddSpots(string kind, string model, double margin)
    {
        foreach (PlaceSpot spot in _source.Spots)
        {
            if (spot.Class != kind || BesideRoad(new(spot.X / 10d, spot.Z / 10d), margin) is not { } place) continue;
            // Lamps and benches face the road.
            Add(model, place, NearestRoad(place) is { } road ? Math.Atan2(road.At.X - place.X, road.At.Z - place.Z) : Pick(place, 5) * 2 * Math.PI);
            _taken[(int)place.Z * _edge + (int)place.X] = true;
        }
    }

    private void AddCars()
    {
        const double stall = 2.8, depth = 5.2, aisle = 6.2, narrow = 4.2;
        var cars = new List<(double Rank, PlacePoint Place, double Yaw)>();
        foreach (PlaceArea area in _source.StructureAreas)
        {
            if (area.Class != "parking") continue;
            var frame = new Frame(area);
            double wide = frame.HighV - frame.LowV;
            if (wide < narrow)
                for (double u = frame.LowU + 3.2; u + 2.6 < frame.HighU; u += 6.2) Park(frame, u, (frame.LowV + frame.HighV) / 2, Math.PI / 2, .3);
            else
            {
                bool first = true;
                for (double v = frame.LowV + depth / 2 + .2; v + depth / 2 < frame.HighV; v += first ? depth : depth + aisle, first = !first)
                    for (double u = frame.LowU + stall / 2; u + stall / 2 < frame.HighU; u += stall) Park(frame, u, v, 0, .9);
            }

            void Park(Frame frame, double u, double v, double turn, double inset)
            {
                PlacePoint place = frame.At(u, v);
                (double halfU, double halfV) = turn == 0 ? (.9, 2.2) : (2.2, .9);
                foreach ((int right, int down) in (ReadOnlySpan<(int, int)>)[(0, 0), (-1, -1), (1, -1), (-1, 1), (1, 1)])
                {
                    PlacePoint corner = frame.At(u + right * halfU, v + down * halfV), inner = frame.At(u + right * halfU * inset, v + down * halfV * inset);
                    if (!IsFree(corner.X, corner.Z) || !frame.Contains(inner)) return;
                }
                cars.Add((Pick(place, 6), place, frame.Yaw + turn + (Pick(place, 7) < .5 ? Math.PI : 0)));
            }
        }
        string[] models = ["car_sedan", "car_hatch", "car_wagon", "car_hatch", "car_sedan", "car_hatch", "car_sedan", "car_wagon", "car_sedan", "van"];
        // At most two of five places are used.
        foreach ((_, PlacePoint place, double yaw) in cars.OrderBy(static car => car.Rank).ThenBy(static car => car.Place.X).ThenBy(static car => car.Place.Z).Take(Math.Min(MostCars, cars.Count * 2 / 5)))
        {
            if (!IsFree(place.X, place.Z)) continue;
            Add(models[(int)(Pick(place, 8) * models.Length)], place, yaw);
            Take(place, place, 1.6);
        }
    }

    private void AddPlaygrounds()
    {
        foreach (PlaceArea area in _source.LandUse)
        {
            if (area.Class != "playground") continue;
            var frame = new Frame(area);
            double u = (frame.LowU + frame.HighU) / 2, v = (frame.LowV + frame.HighV) / 2;
            foreach ((string model, double right, double down) in (ReadOnlySpan<(string, double, double)>)[("yard_sandbox", 0, 0), ("yard_swing", 6, 2), ("yard_slide", -6, -1)])
                if (frame.At(u + right, v + down) is var place && frame.Contains(place) && IsFree(place.X, place.Z)) Add(model, place, frame.Yaw);
        }
    }

    private void AddGardens()
    {
        const double plot = 12;
        var beds = new List<(double Rank, PlacePoint Place, double Yaw)>();
        foreach (PlaceArea area in _source.LandUse)
        {
            if (area.Class != "allotments") continue;
            var frame = new Frame(area);
            for (double v = frame.LowV + plot / 2; v < frame.HighV; v += plot)
                for (double u = frame.LowU + plot / 2; u < frame.HighU; u += plot)
                {
                    // Nobody measures the beds of a garden.
                    PlacePoint middle = frame.At(u, v), place = frame.At(u + (Pick(middle, 12) - .5) * plot * .6, v + (Pick(middle, 13) - .5) * plot * .6);
                    if (frame.Contains(place) && IsFree(place.X, place.Z)) beds.Add((Pick(place, 9), place, frame.Yaw));
                }
        }
        foreach ((double rank, PlacePoint place, double yaw) in beds.OrderBy(static bed => bed.Rank).ThenBy(static bed => bed.Place.X).ThenBy(static bed => bed.Place.Z).Take(MostGardenBeds))
            Add(Pick(place, 10) < .2 ? "yard_greenhouse" : "yard_vegetable_bed", place, yaw);
    }

    /// <summary>Tilled land in rectangles along its longest side, with rows in one direction and hedges on the real border.</summary>
    private void AddFields()
    {
        const double inside = CropTile / 2 - .2;
        foreach (PlaceArea area in _source.LandUse)
        {
            if (area.Class != "farmland") continue;
            var frame = new Frame(area);
            int columns = (int)((frame.HighU - frame.LowU) / CropTile), rows = (int)((frame.HighV - frame.LowV) / CropTile);
            var free = new bool[Math.Max(0, columns * rows)];
            for (int index = 0; index < free.Length; index++)
            {
                (double u, double v) = TileAt(index % columns, index / columns);
                free[index] = true;
                foreach ((int right, int down) in (ReadOnlySpan<(int, int)>)[(0, 0), (-1, -1), (1, -1), (-1, 1), (1, 1), (0, 1), (1, 0), (0, -1), (-1, 0)])
                    if (free[index] && frame.At(u + right * inside, v + down * inside) is var corner) free[index] = IsFree(corner.X, corner.Z) && frame.Contains(corner);
            }
            while (Largest(free, columns, rows) is { } field)
            {
                PlacePoint middle = frame.At(frame.LowU + (field.Column + field.Columns / 2d) * CropTile, frame.LowV + (field.Row + field.Rows / 2d) * CropTile);
                // One field in three has been harvested.
                string? crop = Pick(middle, 11) switch { < .35 => "field_wheat", < .55 => "field_crop", < .67 => "field_furrow", _ => null };
                for (int row = field.Row; row < field.Row + field.Rows; row++)
                    for (int column = field.Column; column < field.Column + field.Columns; column++)
                    {
                        free[row * columns + column] = false;
                        (double u, double v) = TileAt(column, row);
                        if (crop is not null) Add(crop, frame.At(u, v), frame.Yaw);
                    }
                _fields.Add(new(SettlementGroundKind.Field, Millimeters(middle.X), Millimeters(middle.Z), Millimeters(field.Columns * CropTile / 2), Millimeters(field.Rows * CropTile / 2),
                    (ushort)(((int)Math.Round(frame.Yaw * 18000 / Math.PI) % 36000 + 36000) % 36000)));
            }
            int piece = 0;
            foreach ((PlacePoint a, PlacePoint b) in Divide(Pieces(area.Outline, true), SettlementCatalog.Models[SettlementCatalog.IndexOf("hedge")].Depth / 1000d))
                if (++piece % GateEvery != 0) AddPiece("hedge", a, b, true);

            (double U, double V) TileAt(int column, int row) => (frame.LowU + (column + .5) * CropTile, frame.LowV + (row + .5) * CropTile);
        }
    }

    /// <summary>The largest rectangle of free tiles. Null if only narrow strips are left.</summary>
    private static (int Column, int Row, int Columns, int Rows)? Largest(bool[] free, int columns, int rows)
    {
        (int, int, int, int)? best = null;
        int most = 0;
        var above = new int[columns];
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++) above[column] = free[row * columns + column] ? above[column] + 1 : 0;
            for (int from = 0; from < columns; from++)
            {
                int height = int.MaxValue;
                for (int to = from; to < columns && above[to] >= SmallestField; to++)
                {
                    height = Math.Min(height, above[to]);
                    int width = to - from + 1;
                    if (width >= SmallestField && width * height > most) (most, best) = (width * height, (from, row - height + 1, width, height));
                }
            }
        }
        return best;
    }

    /// <summary>An area as seen along its longest side. U runs along that side.</summary>
    private sealed class Frame
    {
        private readonly PlaceArea _area;
        private readonly double _x, _z;

        internal Frame(PlaceArea area)
        {
            _area = area;
            (PlacePoint a, PlacePoint b) = Pieces(area.Outline, true).MaxBy(static side => Distance(side.A, side.B));
            double length = Math.Max(Distance(a, b), .001);
            (_x, _z) = ((b.X - a.X) / length, (b.Z - a.Z) / length);
            (LowU, HighU, LowV, HighV) = (double.MaxValue, double.MinValue, double.MaxValue, double.MinValue);
            for (int i = 0; i < area.Outline.Length; i += 2)
            {
                double x = area.Outline[i] / 10d, z = area.Outline[i + 1] / 10d, u = x * _x + z * _z, v = z * _x - x * _z;
                (LowU, HighU, LowV, HighV) = (Math.Min(LowU, u), Math.Max(HighU, u), Math.Min(LowV, v), Math.Max(HighV, v));
            }
        }

        internal double LowU { get; }
        internal double HighU { get; }
        internal double LowV { get; }
        internal double HighV { get; }
        /// <summary>The turn of a model whose X axis runs along the side.</summary>
        internal double Yaw => Math.Atan2(-_z, _x);

        internal PlacePoint At(double u, double v) => new(u * _x - v * _z, u * _z + v * _x);

        internal bool Contains(PlacePoint point)
        {
            bool inside = false;
            double x = point.X * 10, z = point.Z * 10;
            foreach (int[] ring in (int[][])[_area.Outline, .. _area.Holes])
                for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
                    if (ring[i + 1] <= z != ring[j + 1] <= z && x < ring[i] + (z - ring[i + 1]) * (ring[j] - ring[i]) / ((double)ring[j + 1] - ring[i + 1])) inside = !inside;
            return inside;
        }
    }
}
