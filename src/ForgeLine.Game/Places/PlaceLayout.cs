using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>What stands or lies around a spot of a real place. It decides what a side finds there.</summary>
public enum PlaceMeaning : byte { Quarter, Harbor, Station, RailYard, Works, PowerSupply, BuildingSite }

/// <summary>Spots that the author of a place chose, in meters on the map. The check stays the same.</summary>
/// <param name="Starts">Nothing, or the middle of both base areas.</param>
/// <param name="Sites">Nothing, or pairs of expansion sites, the one of the first start first.</param>
public sealed record PlacePins(IReadOnlyList<PlacePoint> Starts, IReadOnlyList<(PlacePoint First, PlacePoint Second)> Sites)
{
    public static PlacePins None { get; } = new([], []);

    /// <summary>What the description of the place says.</summary>
    public static PlacePins Of(PlaceSource source) => source is null ? throw new ArgumentNullException(nameof(source)) : new(source.Starts, source.Sites);
}

/// <summary>Where the two sides begin on a real place, and what they fight for.</summary>
/// <param name="Open">The areas that stay without houses and other scenery.</param>
public sealed record PlaceLayout(
    BattlefieldStartPosition[] Starts,
    BattlefieldResourceDepositDefinition[] Deposits,
    BattlefieldSiteDefinition[] Sites,
    AxisAlignedBounds[] Open)
{
    /// <summary>The same places at the heights of this ground.</summary>
    internal PlaceLayout On(PlaceTerrainOutput ground)
    {
        return this with
        {
            Starts = [.. Starts.Select(start => start with { Position = Set(start.Position), CommandCorePosition = Set(start.CommandCorePosition) })],
            Deposits = [.. Deposits.Select(deposit => deposit with { Center = Set(deposit.Center) })],
            Sites = [.. Sites.Select(site => site with { Position = Set(site.Position) })]
        };

        Vector3 Set(Vector3 point) => point with { Y = ground.Height(point.X, point.Z) };
    }
}

/// <summary>A layout that passed the check, with the houses around it.</summary>
public sealed record PlaceQualification(PlaceInfrastructure Place, PlaceLayout Layout, PlaceBuildings Houses, StrategicMapAuditReport Audit, IReadOnlyList<string> Rejected);

/// <summary>
/// Looks for two equal starts on a place that is never symmetrical. Only the ground of the bases and deposits is leveled. Starts lie on open ground beside a main road.
/// The ways to every pair of deposits and sites are measured on the real streets, and only pairs with equally long ways are taken.
/// </summary>
public static class PlaceLayoutFinder
{
    /// <summary>How much longer the way of one side may be. A real place cannot be mirrored, so this limit is closer than the one of the generator.</summary>
    public const float LargestDifference = 1.15f;
    public const int MaximumAttempts = 120;
    // The check measures every kind of unit around the finished houses. So the search first looks for smaller differences.
    private static readonly float[] s_differences = [1.03f, 1.06f, 1.1f, 1.14f];
    private const int Cell = PlaceBuildings.NavigationCellMeters, StartHalf = 128, LevelMeters = 144, DepositHalf = 48, SiteHalf = 64, Border = 24, Step = 2;
    /// <summary>Trucks drive around the buildings at the edge of a base and of a deposit. No house stands in their way there.</summary>
    private const int Lanes = 32;
    private const float LargestSlopeNormal = .9945219f;
    /// <summary>The lots of a field lie this close to its yard, and the yards of two fields at least this far apart.</summary>
    private const int FieldReach = 208, FieldsApart = 280, FieldVariants = 8, FieldSteps = 144;
    private const float FieldDifference = 1.12f;
    private const int StartCandidates = 40, Measured = 48, Apart = 48;
    private static readonly ResourceId[] s_vital = [ResourceIds.FerrousOre, ResourceIds.Volatiles, ResourceIds.Silicates];
    private static readonly double[] s_quantities = [5500, 3500, 4000], s_rates = [7.5, 5, 5.5];
    // Ore comes by rail, fuel by ship or from works, and sand from building sites and harbours.
    private static readonly PlaceMeaning[][] s_origins =
    [
        [PlaceMeaning.RailYard, PlaceMeaning.Works, PlaceMeaning.Station],
        [PlaceMeaning.Harbor, PlaceMeaning.Works, PlaceMeaning.PowerSupply],
        [PlaceMeaning.BuildingSite, PlaceMeaning.Harbor, PlaceMeaning.RailYard]
    ];
    private static readonly PlaceMeaning[] s_places = [PlaceMeaning.Harbor, PlaceMeaning.Station, PlaceMeaning.RailYard, PlaceMeaning.Works, PlaceMeaning.PowerSupply];
    private static readonly string[] s_names = ["Quarter", "Harbor", "Station", "Rail yard", "Works", "Power supply", "Building site"];
    private const float MeaningReach = 60;

    /// <summary>The rules of the check. Only the size of the cells and the largest difference are other ones than for a generated map.</summary>
    public static StrategicMapAuditRules Rules { get; } = new() { NavigationCellMeters = PlaceBuildings.NavigationCellMeters, AsymmetryWarningRatio = LargestDifference };

    /// <summary>The best layout that passes the check.</summary>
    /// <param name="pins">Without a value the ones in the description of the place count.</param>
    /// <param name="plan">The amounts, and how many resource fields are wanted. Without a value the layout is the one of the first version.</param>
    /// <exception cref="InvalidOperationException">None of the first <see cref="MaximumAttempts"/> layouts is fair.</exception>
    public static PlaceQualification Create(PlaceSource source, PlacePins? pins = null, DepositPlan? plan = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        pins ??= PlacePins.Of(source);
        PlaceInfrastructure place = pins.Starts.Count > 0 ? Leveled([.. pins.Starts.Select(static pin => new Vector3((float)pin.X, 0, (float)pin.Z))], [], []) : PlaceInfrastructure.Create(source);
        var search = new Search(source, place, PlaceBuildings.Create(source, place), pins, plan);
        var rejected = new List<string>();
        var cut = new HashSet<(Vector3, Vector3)>();
        // The roads between two starts do not depend on the deposits, so a cut pair of starts needs no second attempt.
        foreach (PlaceLayout found in search.Run().Where(found => !cut.Contains(Pair(found))).Take(MaximumAttempts))
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaceInfrastructure ground = Leveled([.. found.Starts.Select(static start => start.Position)], found.Deposits, found.Sites);
            PlaceLayout layout = found.On(ground.Ground);
            PlaceBuildings houses = PlaceBuildings.Create(source, ground, layout.Open);
            BattlefieldDefinition map = ground.CreateMap(new("place." + source.Id, source.Id, source.EdgeMeters, source.EdgeMeters, 2), layout.Starts, layout.Deposits, layout.Sites, houses);
            StrategicMapAuditReport audit = StrategicMapAudit.Analyze(map, ground.Ground.Terrain, Rules, cancellationToken: cancellationToken);
            if (ProceduralStrategicLayoutGenerator.FindUnaccepted(map, plan is null ? audit : WithFieldRules(audit)) is not { } fault)
            {
                if (plan is not null && ProceduralStrategicLayoutGenerator.FindFieldFault(map, audit) is { } unfair) { rejected.Add(unfair); continue; }
                return new(ground, layout, houses, audit, rejected);
            }
            rejected.Add(fault.Id + ": " + fault.Message);
            if (fault.Code == "RoadCut") cut.Add(Pair(found));
        }
        throw new InvalidOperationException($"No fair layout for '{source.Id}'. Try another center or rotation of the place, or choose the starts in its description." + Environment.NewLine + string.Join(Environment.NewLine, rejected));

        static (Vector3, Vector3) Pair(PlaceLayout layout) => (layout.Starts[0].Position with { Y = 0 }, layout.Starts[1].Position with { Y = 0 });

        // Bases and mines need level ground. The real one has ditches and embankments that no truck gets across.
        PlaceInfrastructure Leveled(Vector3[] starts, BattlefieldResourceDepositDefinition[] deposits, BattlefieldSiteDefinition[] sites) => PlaceInfrastructure.Create(source,
            new() { StartAreas = [.. deposits.Select(static deposit => Area(deposit.Center, DepositHalf + Cell)), .. sites.Where(static site => ProceduralStrategicLayoutGenerator.IsField(site)).Select(static site => Area(site.Position, DepositHalf + Cell)), .. starts.Select(static start => Area(start, LevelMeters))] });

        static PlaceLevelArea Area(Vector3 middle, int radius) => new((int)middle.X, (int)middle.Z, radius);
    }

    // The yard of a field is as fair as everything else. Its deposits lie around it, so for them the limit of a generated map counts.
    private static StrategicMapAuditReport WithFieldRules(StrategicMapAuditReport audit) => audit with
    {
        Diagnostics = [.. audit.Diagnostics.Where(found => found.Code != "ExpansionDistance" ||
            audit.ExpansionChoices.Where(choice => choice.Movement == found.Movement && found.Target == $"resource:{choice.Resource}").Select(static choice => choice.AccessibleDistanceMeters ?? float.PositiveInfinity).ToArray() is var ways &&
            !(ways.Max() <= ways.Min() * new StrategicMapAuditRules().AsymmetryWarningRatio))]
    };

    private readonly record struct Spot(int X, int Z, int Half, int Taken)
    {
        public Vector3 Center => new(X, 0, Z);
    }

    private sealed class Search
    {
        private readonly PlaceInfrastructure _place;
        private readonly PlaceSource _source;
        private readonly PlacePins _pins;
        private readonly DepositPlan? _plan;
        private Spot[] _lots = [];
        private readonly Dictionary<PlaceMeaning, List<(float X, float Z)>> _meanings = [];
        private readonly Dictionary<Spot, PlaceMeaning> _known = [];
        private readonly Dictionary<(Spot, Spot), Streets> _streets = [];
        private readonly int _cells, _edge;
        private readonly AxisAlignedBounds[] _walls;
        private readonly int[] _houses, _rough, _roads, _landmarks;

        public Search(PlaceSource source, PlaceInfrastructure place, PlaceBuildings houses, PlacePins pins, DepositPlan? plan)
        {
            (_source, _place, _pins, _plan, _edge, _cells) = (source, place, pins, plan, source.EdgeMeters, source.EdgeMeters / Cell);
            TerrainWorld terrain = place.Ground.Terrain;
            _walls = houses.Obstacles;
            bool[] built = new bool[_cells * _cells], rough = new bool[_cells * _cells], road = new bool[_cells * _cells], landmark = new bool[_cells * _cells];
            foreach (AxisAlignedBounds house in houses.Obstacles) Mark(built, house);
            // A landmark never makes room for a base.
            foreach (SettlementFootprint walls in PlaceLandmarks.Walls(source, place.Ground))
                foreach (AxisAlignedBounds wall in walls.Pieces()) Mark(landmark, wall);
            foreach (AxisAlignedBounds water in place.WaterBlockers) Mark(rough, water);
            for (int row = 0; row < _cells; row++)
                for (int column = 0; column < _cells; column++)
                {
                    float x = column * Cell + Cell / 2, z = row * Cell + Cell / 2;
                    if (place.Ground.WaterDepth(x, z) > 0 || !terrain.TrySampleNormal(x, z, out Vector3 normal) || normal.Y < LargestSlopeNormal) rough[row * _cells + column] = true;
                }
            var nodes = place.RoadNodes.ToDictionary(static node => node.Key, static node => node.Position, StringComparer.Ordinal);
            foreach (BattlefieldRoadEdgeDefinition edge in place.RoadEdges)
            {
                Vector3 from = nodes[edge.SourceNodeKey], to = nodes[edge.DestinationNodeKey];
                int steps = Math.Max(1, (int)(Vector3.Distance(from, to) / (Cell / 2)));
                for (int step = 0; step <= steps; step++)
                {
                    Vector3 point = Vector3.Lerp(from, to, (float)step / steps);
                    int column = (int)(point.X / Cell), row = (int)(point.Z / Cell);
                    if (column >= 0 && row >= 0 && column < _cells && row < _cells) road[row * _cells + column] = true;
                }
            }
            (_houses, _rough, _roads, _landmarks) = (Sums(built), Sums(rough), Sums(road), Sums(landmark));
            AddMeanings();
        }

        public IEnumerable<PlaceLayout> Run()
        {
            Spot[] starts = _pins.Starts.Count == 0 ? [.. Spots(StartHalf, .18, .1, true).Take(StartCandidates)] : [.. _pins.Starts.Select(static pin => At(pin, StartHalf))];
            var city = new Streets(_place, _walls, []);
            float[][] ways = [.. starts.Select(start => city.Ways(start.Center))];
            Spot[] deposits = [.. Spots(DepositHalf, .08, .06, false)], sites = [.. Spots(SiteHalf, .12, .06, false)];
            // A field needs four lots beside each other, so more houses make room for it.
            _lots = _plan is null ? [] : [.. Spots(DepositHalf, .2, .06, false)];
            var pairs = new List<(double Score, int A, int B)>();
            for (int a = 0; a < starts.Length; a++)
                for (int b = 0; b < starts.Length; b++)
                {
                    if (_pins.Starts.Count > 0 ? a != 0 || b != 1 : starts[a].X >= starts[b].X) continue;
                    float way = At(ways[a], starts[b].Center);
                    if (float.IsFinite(way) && way >= _edge * .5f) pairs.Add((starts[a].Taken + starts[b].Taken - way / 100, a, b));
                }
            pairs.Sort();
            foreach (float difference in s_differences)
                foreach ((_, int a, int b) in pairs)
                {
                    bool any = false;
                    for (int variant = 0; variant < (_plan is null ? 1 : any || variant < 2 ? FieldVariants : 0); variant++)
                        if (Fill(starts[a], starts[b], deposits, sites, difference, variant) is { } layout)
                        {
                            any = true;
                            yield return layout;
                        }
                }
        }

        private static Spot At(PlacePoint pin, int half) => new((int)pin.X, (int)pin.Z, half, 0);

        private PlaceLayout? Fill(Spot west, Spot east, Spot[] deposits, Spot[] sites, float difference, int variant)
        {
            // The houses in both base areas go away.
            if (!_streets.TryGetValue((west, east), out Streets? streets))
                _streets.Add((west, east), streets = new(_place, _walls, [Around(west.X, west.Z, StartHalf + Lanes), Around(east.X, east.Z, StartHalf + Lanes)]));
            float[] fromWest = streets.Ways(west.Center), fromEast = streets.Ways(east.Center);
            var used = new List<Spot> { west, east };
            var resources = new List<BattlefieldResourceDepositDefinition>();
            var places = new List<BattlefieldSiteDefinition>();
            // The deposits at home. Trucks drive to them all the time, so the shortest pairs come first.
            for (int type = 0; type < s_vital.Length; type++)
            {
                // The check also measures the way of soldiers between the fields. Later variants therefore begin with other deposits at home.
                Spot[] free = deposits;
                (Spot West, Spot East)? home = Pair(free, 200, 450, 16, s_origins[type]);
                for (int skipped = variant / 2; skipped > 0 && home is { } found; skipped--)
                {
                    free = [.. free.Where(spot => !IsNear(spot, found.West) && !IsNear(spot, found.East))];
                    home = Pair(free, 200, 450, 16, s_origins[type]) ?? home;
                }
                if (home is not { } pair) return null;
                AddPair("local", 0, type, pair, 1, false);
            }
            if (_plan is not null)
            {
                // The author of the place chose some of the sites. They come first.
                foreach ((PlacePoint first, PlacePoint second) in _pins.Sites) used.AddRange([At(first, SiteHalf), At(second, SiteHalf)]);
                if (!AddFields()) return null;
            }
            for (int kind = 0; kind < 3; kind++)
            {
                (Spot West, Spot East)? pinned = kind < _pins.Sites.Count ? (At(_pins.Sites[kind].First, SiteHalf), At(_pins.Sites[kind].Second, SiteHalf)) : null;
                if ((pinned ?? Pair(sites, 450, 2000, 96, s_places)) is not { } pair)
                {
                    // Without two equal sites, one that both sides reach equally fast does as well.
                    if (Middle(sites, 0, s_places) is not { } shared)
                    {
                        // The yards of the fields are room to expand as well.
                        if (_plan is null) return null;
                        continue;
                    }
                    AddSite(2, kind, shared);
                    continue;
                }
                AddSite(0, kind, pair.West);
                AddSite(1, kind, pair.East);
            }
            // Deposits that both sides reach equally fast.
            for (int row = 0; row < (_plan is null ? 2 : 0); row++)
                for (int type = 0; type < s_vital.Length; type++)
                {
                    if (Middle(deposits, type == 0 ? 500 : 0, s_origins[type]) is not { } spot)
                    {
                        // One of each kind is needed. The second is a gift of a place with enough open ground.
                        if (row == 0) return null;
                        continue;
                    }
                    used.Add(spot);
                    resources.Add(Deposit("contested", row, type, spot, 2, true));
                }
            BattlefieldStartPosition[] starts = [Start(1, west, east), Start(2, east, west)];
            return new(starts, [.. resources], [.. places],
                [.. starts.Select(static start => Around(start.Position.X, start.Position.Z, StartHalf + Lanes)), .. resources.Select(static deposit => Around(deposit.Center.X, deposit.Center.Z, DepositHalf + Lanes)), .. places.Select(static site => site.BuildArea)]);

            static bool IsNear(Spot spot, Spot other) => Math.Max(Math.Abs(spot.X - other.X), Math.Abs(spot.Z - other.Z)) < Apart;

            bool IsFree(Spot spot, float space) => used.TrueForAll(other =>
                Math.Max(Math.Abs(other.X - spot.X), Math.Abs(other.Z - spot.Z)) >= other.Half + spot.Half + space);

            (Spot West, Spot East)? Pair(Spot[] from, float shortest, float longest, float space, PlaceMeaning[] wanted) =>
                Shortest([.. from.Where(spot => wanted.Contains(MeaningOf(spot)))], shortest, longest, space) ?? Shortest(from, shortest, longest, space);

            (Spot West, Spot East)? Shortest(Spot[] from, float shortest, float longest, float space)
            {
                (Spot Spot, float Way)[] atWest = Own(fromWest, fromEast), atEast = Own(fromEast, fromWest);
                (float Way, Spot West, Spot East)? best = null;
                foreach ((Spot first, _) in atWest)
                    foreach ((Spot second, _) in atEast)
                        if (streets.FairWay(west, first, east, second, difference) is { } way && way <= longest && !(way >= best?.Way)) best = (way, first, second);
                return best is { } found ? (found.West, found.East) : null;

                (Spot, float)[] Own(float[] own, float[] other) => Thin([.. from.Where(spot => IsFree(spot, space))
                    .Select(spot => (Spot: spot, Way: At(own, spot.Center), Other: At(other, spot.Center)))
                    .Where(item => item.Way >= shortest && item.Way <= longest && item.Other > item.Way * 1.5f)
                    .OrderBy(static item => item.Way).ThenBy(static item => item.Spot.Z).ThenBy(static item => item.Spot.X).Select(static item => (item.Spot, item.Way))]);
            }

            // Spots beside each other have nearly the same way.
            static (Spot, float)[] Thin((Spot Spot, float Way)[] all)
            {
                var kept = new List<(Spot Spot, float)>();
                foreach (var item in all)
                {
                    if (kept.Count == Measured) break;
                    if (!kept.Exists(other => Math.Abs(other.Spot.X - item.Spot.X) < Apart && Math.Abs(other.Spot.Z - item.Spot.Z) < Apart)) kept.Add(item);
                }
                return [.. kept];
            }

            Spot? Middle(Spot[] from, float apart, PlaceMeaning[] wanted) => Nearest([.. from.Where(spot => wanted.Contains(MeaningOf(spot)))], apart) ?? Nearest(from, apart);

            Spot? Nearest(Spot[] from, float apart)
            {
                var found = new List<(Spot Spot, float Way)>();
                foreach (Spot spot in from)
                {
                    float a = At(fromWest, spot.Center), b = At(fromEast, spot.Center), way = MathF.Max(a, b);
                    if (!float.IsFinite(way) || way > MathF.Min(a, b) * LargestDifference || !IsFree(spot, 32)) continue;
                    if (apart > 0 && resources.Exists(other => other.Contested && Vector3.Distance(other.Center with { Y = 0 }, spot.Center) < apart)) continue;
                    found.Add((spot, way));
                }
                foreach ((Spot spot, _) in Thin([.. found.OrderBy(static item => item.Way)]))
                    if (streets.FairWay(west, spot, east, spot, difference) is not null) return spot;
                return null;
            }

            // One contested field and one with Rare Elements are needed. More follow as long as there is fair ground.
            bool AddFields()
            {
                int contested = 0, rare = 0;
                while (contested < _plan!.ContestedFields || rare < _plan.RareFields)
                {
                    bool isRare = rare < _plan.RareFields && (contested == _plan.ContestedFields || rare * _plan.ContestedFields < contested * _plan.RareFields || variant % 2 == 1 && rare + contested == 0);
                    int count = isRare ? _plan.RareFields - rare : _plan.ContestedFields - contested;
                    if (SharedField(isRare) is { } shared) AddField(shared);
                    else if (EqualFields(isRare) is { } pair)
                    {
                        // A last pair shares the amount of one field.
                        double share = count > 1 ? 1 : .5;
                        AddField(pair.West, share);
                        AddField(pair.East, share);
                    }
                    // No more ground for this kind. The other kind may still find some.
                    else if ((isRare ? rare : contested) == 0) return false;
                    else if (isRare) rare = _plan.RareFields;
                    else contested = _plan.ContestedFields;

                    void AddField(Spot[] lots, double share = 1)
                    {
                        used.AddRange(lots);
                        string kind = isRare ? "rare" : "contested";
                        int row = isRare ? rare++ : contested++;
                        for (int type = 1; type < lots.Length; type++)
                            resources.Add(isRare
                                ? new(Key(kind, row, 0), ResourceIds.RareElements, OnGround(lots[1].X, lots[1].Z), new(42, 4, 42), Math.Round(DepositPlan.RareAmount * share / 100) * 100, DepositPlan.RareRate, true)
                                : Deposit(kind, row, type - 1, lots[type], DepositPlan.ContestedAmount * share, true));
                        places.Add(new(string.Create(CultureInfo.InvariantCulture, $"{ProceduralStrategicLayoutGenerator.FieldPrefix}{kind}.{row}"), s_names[(int)MeaningOf(lots[0])], BattlefieldSiteKind.MiningOutpost,
                            OnGround(lots[0].X, lots[0].Z), Around(lots[0].X, lots[0].Z, DepositHalf)));
                    }
                }
                return true;
            }

            bool IsApart(Spot yard) => !places.Exists(other => ProceduralStrategicLayoutGenerator.IsField(other) && Vector3.Distance(other.Position with { Y = 0 }, yard.Center) < FieldsApart);

            Spot[]? SharedField(bool isRare)
            {
                var found = new List<(Spot Spot, float Way)>();
                foreach (Spot spot in _lots)
                {
                    float a = At(fromWest, spot.Center), b = At(fromEast, spot.Center), way = MathF.Max(a, b);
                    if (float.IsFinite(way) && way <= MathF.Min(a, b) * LargestDifference && IsFree(spot, 32) && IsApart(spot)) found.Add((spot, way));
                }
                // Every variant begins with another yard, so that a layout that fails the check is not tried again and again.
                int skipped = isRare ? 0 : variant / 2;
                foreach ((Spot spot, _) in Thin([.. found.OrderBy(static item => item.Way)]))
                    if (Lots(spot, isRare, shared: true) is { } lots && streets.FairWay(west, spot, east, spot, FieldDifference) is not null && skipped-- <= 0) return lots;
                return null;
            }

            // Two fields, each nearer to another side.
            (Spot[] West, Spot[] East)? EqualFields(bool isRare)
            {
                (float Way, Spot[] Lots)[] atWest = Own(fromWest, fromEast), atEast = Own(fromEast, fromWest);
                foreach ((float way, Spot[] first) in atWest)
                    foreach ((float other, Spot[] second) in atEast)
                        if (Ratio(way, other) <= FieldDifference && Ratio(At(fromEast, first[0].Center), At(fromWest, second[0].Center)) <= FieldDifference && Vector3.Distance(first[0].Center, second[0].Center) >= FieldsApart && Matched(first, second) is { } matched &&
                            streets.FairWay(west, first[0], east, second[0], FieldDifference) is not null && streets.FairWay(east, first[0], west, second[0], FieldDifference) is not null) return (first, matched);
                return null;

                // Only spots with room for a whole field count, and those about as far from both sides come first.
                (float, Spot[])[] Own(float[] own, float[] other)
                {
                    var kept = new List<(float, Spot[] Lots)>();
                    foreach ((Spot spot, float way) in _lots.Select(spot => (Spot: spot, Way: At(own, spot.Center), Other: At(other, spot.Center)))
                        .Where(item => float.IsFinite(item.Way) && item.Way >= 700 && item.Other > item.Way && item.Other <= item.Way * 3.5f)
                        .OrderByDescending(static item => item.Way / item.Other).ThenBy(static item => item.Spot.Z).ThenBy(static item => item.Spot.X).Select(static item => (item.Spot, item.Way)))
                    {
                        if (kept.Count == Measured) break;
                        if (kept.Exists(item => Math.Abs(item.Lots[0].X - spot.X) < FieldSteps && Math.Abs(item.Lots[0].Z - spot.Z) < FieldSteps) || !IsFree(spot, 32) || !IsApart(spot) || Lots(spot, isRare) is not { } lots) continue;
                        kept.Add((way, lots));
                    }
                    return [.. kept];
                }
            }

            // The second field holds each kind about as far from its side as the first one from the other.
            Spot[]? Matched(Spot[] first, Spot[] second)
            {
                int[][] orders = second.Length == 2 ? [[1]] : [[1, 2, 3], [1, 3, 2], [2, 1, 3], [2, 3, 1], [3, 1, 2], [3, 2, 1]];
                int[] best = orders.MinBy(Lead)!;
                return Lead(best) <= LargestDifference ? [second[0], .. best.Select(index => second[index])] : null;

                float Lead(int[] order) => Enumerable.Range(1, order.Length).Max(type => Ratio(At(fromWest, first[type].Center), At(fromEast, second[order[type - 1]].Center)));
            }

            static float Ratio(float a, float b) => MathF.Max(a, b) / MathF.Min(a, b);

            // The yard, then the nearest free lots around it: ore, fuel and sand where they fit best.
            Spot[]? Lots(Spot yard, bool isRare, bool shared = false)
            {
                int count = isRare ? 1 : 3;
                float way = At(fromWest, yard.Center);
                var lots = new List<Spot>();
                foreach (Spot spot in _lots.Where(spot => Math.Max(Math.Abs(spot.X - yard.X), Math.Abs(spot.Z - yard.Z)) <= FieldReach)
                    .OrderBy(spot => Vector3.DistanceSquared(spot.Center, yard.Center)).ThenBy(static spot => spot.Z).ThenBy(static spot => spot.X))
                {
                    if (!IsFree(spot, 32) || !Beside(spot, yard) || !lots.TrueForAll(other => Beside(spot, other)) || !(MathF.Abs(At(fromWest, spot.Center) - way) <= 2 * FieldReach)) continue;
                    if (shared && !(Ratio(At(fromWest, spot.Center), At(fromEast, spot.Center)) <= LargestDifference)) continue;
                    lots.Add(spot);
                    if (lots.Count == count) break;
                }
                if (lots.Count < count) return null;
                if (isRare) return [yard, lots[0]];
                int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
                int[] best = orders.MaxBy(order => Enumerable.Range(0, 3).Count(type => s_origins[type].Contains(MeaningOf(lots[order[type]]))))!;
                return [yard, .. best.Select(index => lots[index])];

                static bool Beside(Spot a, Spot b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Z - b.Z)) >= 2 * DepositHalf + 24;
            }

            void AddPair(string kind, int row, int type, (Spot West, Spot East) pair, double amount, bool contested)
            {
                used.Add(pair.West);
                used.Add(pair.East);
                resources.Add(Deposit(kind, row * 2, type, pair.West, amount, contested));
                resources.Add(Deposit(kind, row * 2 + 1, type, pair.East, amount, contested));
            }

            void AddSite(int side, int kind, Spot spot)
            {
                used.Add(spot);
                string key = Key("site", side, kind);
                places.Add(new(key, s_names[(int)MeaningOf(spot)], (BattlefieldSiteKind)(kind + 1), OnGround(spot.X, spot.Z), Around(spot.X, spot.Z, spot.Half)));
            }
        }

        /// <summary>The first meaning in the order of the enumeration that lies within reach. A quarter is everything else.</summary>
        private PlaceMeaning MeaningOf(Spot spot)
        {
            if (_known.TryGetValue(spot, out PlaceMeaning known)) return known;
            foreach ((PlaceMeaning meaning, List<(float X, float Z)> points) in _meanings.OrderBy(static item => item.Key))
                if (points.Exists(point => Math.Max(Math.Abs(point.X - spot.X), Math.Abs(point.Z - spot.Z)) <= spot.Half + MeaningReach)) return _known[spot] = meaning;
            return _known[spot] = PlaceMeaning.Quarter;
        }

        private void AddMeanings()
        {
            foreach (PlaceArea area in _source.LandUse)
                if (area.Class switch { "marina" => PlaceMeaning.Harbor, "railway" => PlaceMeaning.RailYard, "industrial" => PlaceMeaning.Works, "construction" or "brownfield" => PlaceMeaning.BuildingSite, _ => PlaceMeaning.Quarter } is var meaning) Add(meaning, area.Outline);
            foreach (PlaceArea area in _source.StructureAreas)
                if (area.Class switch { "pier" => PlaceMeaning.Harbor, "platform" => PlaceMeaning.Station, "substation" => PlaceMeaning.PowerSupply, _ => PlaceMeaning.Quarter } is var meaning) Add(meaning, area.Outline);
            foreach (PlaceBuilding building in _source.Buildings)
                if (building.Use switch { "train_station" => PlaceMeaning.Station, "industrial" or "warehouse" or "manufacture" => PlaceMeaning.Works, "storage_tank" => PlaceMeaning.PowerSupply, _ => PlaceMeaning.Quarter } is var meaning) Add(meaning, building.Outline);

            void Add(PlaceMeaning meaning, int[] outline)
            {
                if (meaning == PlaceMeaning.Quarter) return;
                if (!_meanings.TryGetValue(meaning, out var points)) _meanings.Add(meaning, points = []);
                for (int i = 0; i + 1 < outline.Length; i += 2) points.Add((outline[i] / 10f, outline[i + 1] / 10f));
            }
        }

        private BattlefieldResourceDepositDefinition Deposit(string kind, int row, int type, Spot spot, double amount, bool contested) =>
            new(Key(kind, row, type), s_vital[type], OnGround(spot.X, spot.Z), new(42, 4, 42), _plan?.Quantity(type, amount) ?? s_quantities[type] * amount, s_rates[type] * (contested ? 1.3 : 1), contested);

        private BattlefieldStartPosition Start(ulong player, Spot spot, Spot enemy) =>
            new(new(player), OnGround(spot.X, spot.Z), OnGround(spot.X + (enemy.X > spot.X ? 48 : -48), spot.Z), Around(spot.X, spot.Z, StartHalf));

        private Vector3 OnGround(float x, float z) => new(x, _place.Ground.Height(x, z), z);

        /// <summary>Free squares, the emptiest first. Neighbours that overlap by more than half are left out.</summary>
        private List<Spot> Spots(int half, double houses, double rough, bool yard)
        {
            int side = half * 2 / Cell, border = Border / Cell, lanes = Lanes / Cell;
            var all = new List<Spot>();
            for (int row = border; row + side + border < _cells; row += Step)
                for (int column = border; column + side + border < _cells; column += Step)
                {
                    int built = Count(_houses, column, row, side), steep = Count(_rough, column, row, side), road = Count(_roads, column, row, side);
                    if (built > houses * side * side || steep > rough * side * side) continue;
                    int left = Math.Max(0, column - lanes), top = Math.Max(0, row - lanes);
                    if (Count(_landmarks, left, top, Math.Min(side + 2 * lanes, _cells - Math.Max(left, top))) > 0) continue;
                    if (yard ? !IsNearRoad(column, row, side) : road > 0) continue;
                    all.Add(new(column * Cell + half, row * Cell + half, half, built + steep * 2 + (yard ? road : 0)));
                }
            if (!yard) return all;
            var kept = new List<Spot>();
            foreach (Spot spot in all.OrderBy(static spot => spot.Taken).ThenBy(static spot => spot.Z).ThenBy(static spot => spot.X))
                if (!kept.Exists(other => Math.Abs(other.X - spot.X) < half && Math.Abs(other.Z - spot.Z) < half)) kept.Add(spot);
            return kept;
        }

        private bool IsNearRoad(int column, int row, int side)
        {
            const int reach = 200 / Cell;
            int left = Math.Max(0, column - reach), top = Math.Max(0, row - reach), size = side + 2 * reach;
            return Count(_roads, Math.Min(left, _cells - size), Math.Min(top, _cells - size), size) > 0;
        }

        private float At(float[] ways, Vector3 point) => ways[(int)(point.Z / Cell) * _cells + (int)(point.X / Cell)];

        private void Mark(bool[] cells, AxisAlignedBounds area)
        {
            for (int row = Math.Max(0, (int)(area.Minimum.Z / Cell)); row <= Math.Min(_cells - 1, (int)(area.Maximum.Z / Cell)); row++)
                for (int column = Math.Max(0, (int)(area.Minimum.X / Cell)); column <= Math.Min(_cells - 1, (int)(area.Maximum.X / Cell)); column++) cells[row * _cells + column] = true;
        }

        private int[] Sums(bool[] cells)
        {
            var sums = new int[(_cells + 1) * (_cells + 1)];
            for (int row = 0; row < _cells; row++)
                for (int column = 0; column < _cells; column++)
                    sums[(row + 1) * (_cells + 1) + column + 1] = sums[row * (_cells + 1) + column + 1] + sums[(row + 1) * (_cells + 1) + column] - sums[row * (_cells + 1) + column] + (cells[row * _cells + column] ? 1 : 0);
            return sums;
        }

        private int Count(int[] sums, int column, int row, int side) =>
            sums[(row + side) * (_cells + 1) + column + side] - sums[row * (_cells + 1) + column + side] - sums[(row + side) * (_cells + 1) + column] + sums[row * (_cells + 1) + column];

        private static string Key(string kind, int row, int number) => string.Create(CultureInfo.InvariantCulture, $"{kind}.{row}.{number}");
        private static AxisAlignedBounds Around(float x, float z, float half) => new(new(x - half, -64, z - half), new(x + half, 128, z + half));
    }

    /// <summary>The ways between the houses, without those that stand in a base area.</summary>
    private sealed class Streets
    {
        private static readonly NavigationMovementClass[] s_movements = [NavigationMovementClass.Infantry, NavigationMovementClass.Wheeled, NavigationMovementClass.Tracked];
        private readonly HierarchicalPathfinder _finder;
        private readonly bool[] _open;
        private readonly int _width;
        private readonly Dictionary<(Spot, Spot, NavigationMovementClass), float> _lengths = [];

        public Streets(PlaceInfrastructure place, AxisAlignedBounds[] walls, AxisAlignedBounds[] yards)
        {
            // The same grid and sectors as in the check.
            NavigationWorld world = NavigationWorld.Build(place.Ground.Terrain,
                [.. place.WaterBlockers, .. walls.Where(wall => !Array.Exists(yards, yard => wall.Minimum.X <= yard.Maximum.X && wall.Maximum.X >= yard.Minimum.X && wall.Minimum.Z <= yard.Maximum.Z && wall.Maximum.Z >= yard.Minimum.Z))],
                new NavigationGridSettings { CellSizeMeters = Cell, StaticObstacleClearanceMeters = .5f, SteepestSpotCounts = true }, new NavigationSectorSettings { SectorSizeCells = 8, SplitSectors = true });
            _finder = new(world, maximumFallbackExpandedNodes: world.Grid.CellCount);
            _width = world.Grid.Width;
            var wheeled = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
            _open = [.. Enumerable.Range(0, world.Grid.CellCount).Select(index => world.Grid.IsTraversable(world.Grid.GetCoordinate(index), wheeled))];
        }

        /// <summary>The longer of two ways, if they are about equally long for every kind of unit.</summary>
        public float? FairWay(Spot firstStart, Spot first, Spot secondStart, Spot second, float difference)
        {
            float longest = 0;
            foreach (NavigationMovementClass movement in s_movements)
            {
                float a = Length(firstStart, first, movement), b = Length(secondStart, second, movement);
                if (!(MathF.Max(a, b) <= MathF.Min(a, b) * difference)) return null;
                longest = MathF.Max(longest, MathF.Max(a, b));
            }
            return longest;
        }

        private float Length(Spot from, Spot to, NavigationMovementClass movement)
        {
            if (_lengths.TryGetValue((from, to, movement), out float known)) return known;
            NavigationSearchResult result = _finder.FindPath(from.Center, to.Half == DepositHalf ? Edge(from, to) : to.Center, NavigationCapabilities.For(movement), projectBlockedEndpoints: false);
            return _lengths[(from, to, movement)] = result.Succeeded ? result.Path!.Diagnostics.RouteLengthMeters : float.NaN;
        }

        /// <summary>Units stop beside a deposit, in the check as well: in the middle of the open side that is closest to the start.</summary>
        private Vector3 Edge(Spot from, Spot deposit)
        {
            const int beside = DepositHalf + Cell / 2;
            Vector3[] sides = [.. new Vector3[] { new(beside, 0, 0), new(-beside, 0, 0), new(0, 0, beside), new(0, 0, -beside) }.Select(side => deposit.Center + side)];
            return sides.Where(side => _open[(int)(side.Z / Cell) * _width + (int)(side.X / Cell)]).DefaultIfEmpty(deposit.Center).MinBy(side => Vector3.DistanceSquared(side, from.Center));
        }

        /// <summary>The length of the way from a start to every cell.</summary>
        public float[] Ways(Vector3 start)
        {
            var ways = new float[_open.Length];
            Array.Fill(ways, float.PositiveInfinity);
            var next = new PriorityQueue<int, float>();
            int first = (int)start.Z / Cell * _width + (int)start.X / Cell;
            if (!_open[first]) return ways;
            ways[first] = 0;
            next.Enqueue(first, 0);
            while (next.TryDequeue(out int cell, out float way))
            {
                if (way > ways[cell]) continue;
                int x = cell % _width, z = cell / _width;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if ((dx | dz) == 0 || x + dx < 0 || z + dz < 0 || x + dx >= _width || (z + dz) * _width >= _open.Length) continue;
                        int other = cell + dz * _width + dx;
                        if (!_open[other] || !_open[cell + dx] || !_open[cell + dz * _width]) continue;
                        float length = way + (dx != 0 && dz != 0 ? Cell * 1.41421356f : Cell);
                        if (length >= ways[other]) continue;
                        ways[other] = length;
                        next.Enqueue(other, length);
                    }
            }
            return ways;
        }
    }
}
