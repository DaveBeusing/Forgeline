using System.Numerics;

namespace ForgeLine.Game;

/// <summary>The profiles that arrange cover, open ground and landmarks around the places of a map.</summary>
public static class MapCompositionProfiles
{
    /// <summary>Strongholds with covered approaches, open ground between them, old fighting positions and landmarks.</summary>
    public const string Strongholds = "composition.strongholds.v1";

    public static bool IsKnown(string? id) => id is null or Strongholds;
}

internal sealed partial class SettlementBuilder
{
    // Cover stands closer than the 40 m that the audit asks for, because soldiers stand beside it and not in it.
    private const int CoverStep = 26 * Meter, ApproachLength = 190 * Meter, LongestLink = 560 * Meter;
    private const int OpenGround = 110 * Meter, ApproachHalfWidth = 24 * Meter;
    private const int CoverCell = 32, CoverReach = 40, LongestCoverWay = 200 * Meter;
    private const SettlementUse Taken = Occupied | SettlementUse.Field;
    // Everybody finds his way when something high stands within this distance.
    private const long LandmarkDistance = 620L * Meter;

    private readonly record struct Stronghold(long X, long Z, long HalfX, long HalfZ, SettlementKind? Kind);

    /// <summary>Arranges the ground between the places. It never moves a building that already stands.</summary>
    private void Compose(bool desert)
    {
        Stronghold[] places = [.. _places.Where(p => p.Kind != SettlementKind.Farm).Select(p => new Stronghold(p.X, p.Z,
            Millimeters(p.Bounds.Maximum.X - p.Bounds.Minimum.X) / 2, Millimeters(p.Bounds.Maximum.Z - p.Bounds.Minimum.Z) / 2, p.Kind))];
        Stronghold[] contested = [.. _map.Sites.Select(s => new Stronghold(Millimeters((s.BuildArea.Minimum.X + s.BuildArea.Maximum.X) / 2),
            Millimeters((s.BuildArea.Minimum.Z + s.BuildArea.Maximum.Z) / 2), Millimeters(s.BuildArea.Maximum.X - s.BuildArea.Minimum.X) / 2,
            Millimeters(s.BuildArea.Maximum.Z - s.BuildArea.Minimum.Z) / 2, null))];
        Landmarks(places, contested, desert);
        for (int i = 0; i < contested.Length; i++) OldFight(contested[i], Draw(20, i));
        var ways = new List<SettlementFrame>();
        Stronghold[] all = [.. places, .. contested];
        for (int i = 0; i < all.Length; i++)
            for (int side = 0; side < 4; side++)
            {
                _cancellation.ThrowIfCancellationRequested();
                Approach(all[i], side, Draw(21, i * 4 + side), desert, ways);
            }
        Link(all, desert, ways);
        Repair(places, desert, ways);
        KeepOpen(all, ways);
        Balance(desert);
    }

    /// <summary>The way with the most room towards one side of a place gets cover at short distances.</summary>
    private void Approach(in Stronghold place, int side, SettlementDraw draw, bool desert, List<SettlementFrame> ways)
    {
        SettlementFrame? best = null;
        int most = 0;
        foreach (int turn in new[] { 0, 1, -1, 2, -2, 3, -3, 4, -4 })
        {
            // Axis V of the frame leads away from the place.
            var middle = new SettlementFrame(place.X, place.Z, side * QuarterTurn + turn);
            var frame = middle.At(0, Edge(place, middle));
            int free = 0;
            for (long v = 0; v <= ApproachLength; v += CoverStep) if (IsFree(frame.At(0, v))) free++;
            if (free > most) (most, best) = (free, frame);
        }
        if (best is not { } way) return;
        ways.Add(way.At(0, ApproachLength / 2));
        CoverLine(way, ApproachLength, draw, desert);
    }

    // Roads, slopes and water interrupt some of the ways. Those places get another one beside it.
    private void Repair(Stronghold[] places, bool desert, List<SettlementFrame> ways)
    {
        for (int attempt = 0; attempt < 24; attempt++)
        {
            var open = MapComposition.FindUncovered(_map, _objects, _places, _terrain);
            if (open.Length == 0) return;
            for (int i = 0; i < open.Length; i++)
            {
                _cancellation.ThrowIfCancellationRequested();
                int side = Array.IndexOf(MapComposition.SideNames, open[i].Side);
                var place = places.MinBy(p => Length(p.X - Millimeters(open[i].X), p.Z - Millimeters(open[i].Z)));
                var draw = Draw(25 + attempt, i);
                var middle = new SettlementFrame(place.X, place.Z, side * QuarterTurn);
                // A way of its own, beside the middle and a little turned, with shorter steps.
                int width = (int)((side % 2 == 0 ? place.HalfX : place.HalfZ) / Meter) + 20;
                var way = middle.At(draw.Range(-width, width) * Meter, (side % 2 == 0 ? place.HalfZ : place.HalfX) - 8 * Meter, draw.Range(-4, 4));
                ways.Add(way.At(0, ApproachLength / 2));
                // On crowded ground the later attempts look closer and further aside.
                int[] shifts = attempt < 8 ? [draw.Range(-4, 4), 8, -8, 14, -14] : [draw.Range(-4, 4), 4, -4, 8, -8, 12, -12, 16, -16, 20, -20, 24, -24, 28, -28];
                for (long v = 0; v <= ApproachLength; v += attempt < 8 ? CoverStep * 3 / 4 : CoverStep / 2)
                    foreach (int shift in shifts)
                        if (CoverPiece(way.At(shift * Meter, v), draw, desert)) break;
            }
        }
    }

    private bool IsFree(SettlementFrame at) => !IsSteep(at.X, at.Z) && (_raster.At(at.X, at.Z) & Taken) == 0;

    /// <summary>The distance from the middle to the edge of the place along axis V.</summary>
    private static long Edge(in Stronghold place, SettlementFrame frame)
    {
        long x = Math.Abs(frame.Sine), z = Math.Abs(frame.Cosine);
        long alongX = x == 0 ? long.MaxValue : place.HalfX * 1_000_000 / x, alongZ = z == 0 ? long.MaxValue : place.HalfZ * 1_000_000 / z;
        return Math.Min(alongX, alongZ);
    }

    private void CoverLine(SettlementFrame way, long length, SettlementDraw draw, bool desert)
    {
        for (long v = 0; v <= length; v += CoverStep)
            foreach (int aside in new[] { draw.Range(-5, 5), 9, -9, 15, -15 })
                if (CoverPiece(way.At(aside * Meter, v), draw, desert)) break;
    }

    /// <summary>One piece that hides a squad from somebody ahead or behind along axis V.</summary>
    private bool CoverPiece(SettlementFrame at, SettlementDraw draw, bool desert)
    {
        int kind = draw.Range(0, 99), skew = draw.Range(-2, 2);
        if (kind < 16) return Place("old_trench", at, 0, 0, skew, draw, 300, Taken);
        if (kind < 34) return Place("old_crater", at, 0, 0, draw.Range(0, 47), draw, 0, Taken, draw.Range(850, 1200));
        if (kind < 40) return Place("car_burnt", at, 0, 0, QuarterTurn + skew, draw, 200, Taken);
        if (kind < 60 || desert)
        {
            string wall = desert || draw.Chance(60) ? "fence_stone" : "fence_concrete";
            bool first = Place(wall, at, -3200, 0, 0, draw, 0, Taken);
            return Place(wall, at, 3200, 0, 0, draw, 0, Taken) || first;
        }
        if (kind < 82) return Place("hedge", at, 0, 0, QuarterTurn + skew, draw, 0, Taken, draw.Range(850, 1100));
        // Neighbours in the plan belong to one row of trees.
        string tree = draw.Pick(AvenueTrees);
        bool stands = false;
        for (int i = -1; i <= 1; i++) stands |= Place(tree, at, i * 8 * Meter, 0, draw.Range(0, 47), draw, -3500, Taken, draw.Range(800, 1100));
        return stands;
    }

    /// <summary>Old positions around a place that both sides want: usable by everybody and too low to stop a vehicle.</summary>
    private void OldFight(in Stronghold place, SettlementDraw draw)
    {
        string[] remains = ["old_trench", "old_trench", "old_trench", "old_crater", "old_crater", "old_crater", "old_crater", "old_crater",
            "car_burnt", "car_burnt", "fence_concrete", "fence_concrete", "fence_concrete"];
        int start = draw.Range(0, SettlementFrame.Steps - 1);
        for (int i = 0; i < remains.Length; i++)
            for (int attempt = 0; attempt < 6; attempt++)
            {
                var middle = new SettlementFrame(place.X, place.Z, start + i * 11 + attempt * 5);
                var at = middle.At(draw.Range(-8, 8) * Meter, Edge(place, middle) + draw.Range(24, 70) * Meter);
                if (IsFree(at) && Place(remains[i], at, 0, 0, draw.Range(-2, 2), draw, 300, Taken)) break;
            }
    }

    /// <summary>Lines of cover between neighbouring places, so that infantry can cross the open ground.</summary>
    private void Link(Stronghold[] places, bool desert, List<SettlementFrame> ways)
    {
        var linked = new HashSet<(int, int)>();
        for (int i = 0; i < places.Length; i++)
        {
            int nearest = -1;
            long shortest = LongestLink;
            for (int k = 0; k < places.Length; k++)
            {
                if (k == i || linked.Contains((Math.Min(i, k), Math.Max(i, k)))) continue;
                long distance = Length(places[k].X - places[i].X, places[k].Z - places[i].Z);
                if (distance < shortest) (shortest, nearest) = (distance, k);
            }
            if (nearest < 0) continue;
            linked.Add((Math.Min(i, nearest), Math.Max(i, nearest)));
            // Axis V has to point at the neighbour, and Along turns axis U there.
            var way = new SettlementFrame(places[i].X, places[i].Z, SettlementFrame.Along(places[nearest].X - places[i].X, places[nearest].Z - places[i].Z) + QuarterTurn);
            if (way.ToLocal(places[nearest].X, places[nearest].Z).V < 0) way = way.At(0, 0, HalfTurn);
            CoverLine(way, shortest, Draw(22, i), desert);
            ways.Add(way.At(0, shortest / 2));
        }
    }

    /// <summary>Nothing high grows wild on the ground in front of a place, except along the covered ways.</summary>
    private void KeepOpen(Stronghold[] places, List<SettlementFrame> ways)
    {
        const int cell = 8 * Meter;
        foreach (var place in places)
        {
            for (long z = place.Z - place.HalfZ - OpenGround; z <= place.Z + place.HalfZ + OpenGround; z += cell)
                for (long x = place.X - place.HalfX - OpenGround; x <= place.X + place.HalfX + OpenGround; x += cell)
                {
                    bool covered = false;
                    foreach (var way in ways)
                    {
                        var (u, v) = way.ToLocal(x, z);
                        covered |= Math.Abs(u) <= ApproachHalfWidth && Math.Abs(v) <= ApproachLength / 2;
                    }
                    if (!covered) _raster.Fill(new(x, z, 0), cell / 2, cell / 2, SettlementUse.Place);
                }
        }
    }

    private void Landmarks(Stronghold[] places, Stronghold[] contested, bool desert)
    {
        var high = new List<(long X, long Z)>(_objects.Where(o => MapComposition.IsLandmark(o)).Select(o => ((long)o.X, (long)o.Z)));
        Stronghold[] all = [.. places, .. contested];
        for (int i = 0; i < all.Length; i++)
        {
            var place = all[i];
            if (high.Any(h => Length(h.X - place.X, h.Z - place.Z) < LandmarkDistance)) continue;
            var draw = Draw(23, i);
            string[] choice = desert ? ["desert_water_tower"] : place.Kind == SettlementKind.Village ? ["church", "water_tower", "silo"] : ["water_tower", "smokestack", "silo"];
            for (int attempt = 0; attempt < 24; attempt++)
            {
                var middle = new SettlementFrame(place.X, place.Z, draw.Range(0, SettlementFrame.Steps - 1));
                var at = middle.At(0, Edge(place, middle) + draw.Range(10, 60) * Meter);
                string name = choice[Math.Min(attempt / 8, choice.Length - 1)];
                if (IsSteep(at.X, at.Z) || !Place(name, at, 0, 0, HalfTurn, draw, 2000)) continue;
                high.Add((at.X, at.Z));
                break;
            }
        }
    }

    /// <summary>The side with the longer ways to cover gets more, until both sides are nearly equal.</summary>
    private void Balance(bool desert)
    {
        if (_map.Starts.Count != 2) return;
        int columns = _widthMeters / CoverCell, rows = _heightMeters / CoverCell;
        var way = new int[columns * rows];
        var side = new byte[columns * rows];
        long[] total = new long[2], open = new long[2], sum = new long[2];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                var middle = new Vector2((column + .5f) * CoverCell, (row + .5f) * CoverCell);
                int nearest = Vector2.DistanceSquared(middle, new(_map.Starts[0].Position.X, _map.Starts[0].Position.Z)) <=
                    Vector2.DistanceSquared(middle, new(_map.Starts[1].Position.X, _map.Starts[1].Position.Z)) ? 0 : 1;
                side[row * columns + column] = (byte)nearest;
                way[row * columns + column] = LongestCoverWay;
                total[nearest]++; open[nearest]++; sum[nearest] += LongestCoverWay;
            }
        foreach (var item in _objects) if (MapComposition.GivesCover(item)) Mark(item.X, item.Z);
        var draw = Draw(24, 0);
        for (int attempt = 0; attempt < 6000; attempt++)
        {
            double ways = Difference(sum), share = Difference(open);
            if (Math.Abs(ways) <= .03 && Math.Abs(share) <= .04) return;
            // The longer ways count first. Of a few places on that side the one without any cover nearby is the best.
            int poor = Math.Abs(ways) > .03 ? ways > 0 ? 0 : 1 : share > 0 ? 0 : 1, best = -1;
            for (int i = 0; i < 12; i++)
            {
                int cell = draw.Range(0, way.Length - 1);
                if (side[cell] == poor && way[cell] > CoverReach * Meter && (best < 0 || way[cell] > way[best])) best = cell;
            }
            if (best < 0) continue;
            var at = new SettlementFrame((best % columns * CoverCell + CoverCell / 2) * (long)Meter, (best / columns * CoverCell + CoverCell / 2) * (long)Meter, draw.Range(0, 47));
            if (IsFree(at) && CoverPiece(at, draw, desert)) Mark(at.X, at.Z);
        }

        double Difference(long[] values)
        {
            double a = values[0] / (double)total[0], b = values[1] / (double)total[1];
            return (a - b) / Math.Max(1e-9, Math.Max(a, b));
        }

        void Mark(long x, long z)
        {
            const int reach = LongestCoverWay / (CoverCell * Meter) + 1;
            int middleColumn = (int)(x / (CoverCell * Meter)), middleRow = (int)(z / (CoverCell * Meter));
            for (int row = Math.Max(0, middleRow - reach); row <= Math.Min(rows - 1, middleRow + reach); row++)
                for (int column = Math.Max(0, middleColumn - reach); column <= Math.Min(columns - 1, middleColumn + reach); column++)
                {
                    int cell = row * columns + column;
                    int distance = (int)Length((column * CoverCell + CoverCell / 2) * (long)Meter - x, (row * CoverCell + CoverCell / 2) * (long)Meter - z);
                    if (distance >= way[cell]) continue;
                    if (way[cell] > CoverReach * Meter && distance <= CoverReach * Meter) open[side[cell]]--;
                    sum[side[cell]] -= way[cell] - distance;
                    way[cell] = distance;
                }
        }
    }
}
