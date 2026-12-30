namespace ForgeLine.Game;

/// <summary>
/// Desert places. All of them follow the navigation grid: a yard is three cells wide, its walls stand on the outer edge of the
/// ring of cells around the middle one, and one complete cell of this ring is the gate. Lanes between the yards are one cell wide.
/// </summary>
internal sealed partial class SettlementBuilder
{
    private const int Cell = SlopeCell * Meter, Yard = 3 * Cell, Pitch = Yard + Cell;

    private static readonly string[] DesertHouses = ["desert_house_small", "desert_house", "desert_house_wide", "desert_house_step", "desert_house_tall", "desert_house"];
    private static readonly string[] DesertCourts = ["desert_court_small", "desert_court_large"];
    private static readonly string[] DesertBlocks = ["desert_block_two", "desert_block_three", "desert_block_four", "desert_block_five", "desert_block_two", "desert_block_three"];
    private static readonly string[] DesertRuins = ["desert_ruin", "desert_ruin_low"];
    private static readonly string[] DesertTrees = ["tree_poplar"], DesertShrubs = ["tree_poplar", "tree_poplar", "tree_summer"];

    private enum DesertPlot { Yard, Court, Blocks, Market, Workshop, Garden }

    private void DesertVillage(SettlementDraw draw) => DesertPlace(SettlementKind.Village, draw, [(4, 3), (3, 3), (3, 2)], required: 72);
    private void DesertTown(SettlementDraw draw) => DesertPlace(SettlementKind.Town, draw, [(6, 5), (5, 4), (4, 4)], required: 78, central: _attempt < SettlementGenerator.MaximumAttempts / 2);
    /// <summary>One or two yards on their own.</summary>
    private void DesertFarm(SettlementDraw draw) => DesertPlace(SettlementKind.Farm, draw, [(2, 1), (1, 1)], required: 86);

    private void DesertPlace(SettlementKind kind, SettlementDraw draw, (int Columns, int Rows)[] sizes, int required, bool central = false)
    {
        foreach (var (columns, rows) in sizes)
        {
            // Half of the lane around the outer yards belongs to the place.
            long halfU = columns * Pitch / 2, halfV = rows * Pitch / 2;
            if (FindDesertPlace(draw, halfU, halfV, required, central, remote: kind == SettlementKind.Farm ? 3 : 1) is not { } frame) continue;
            Claim(kind, frame, halfU, halfV);
            Ground(SettlementGroundKind.Yard, frame, 0, 0, (int)halfU, (int)halfV);
            int ruins = RuinChance(frame), market = kind == SettlementKind.Farm ? -1 : (rows / 2 * columns) + (columns / 2);
            for (int index = 0; index < columns * rows; index++)
            {
                int column = index % columns, row = index / columns;
                bool inner = kind == SettlementKind.Town && column > 0 && column < columns - 1 && row > 0 && row < rows - 1;
                DesertPlot plot = index == market ? DesertPlot.Market : draw.Range(0, 99) switch
                {
                    < 60 when inner => DesertPlot.Blocks,
                    < 14 when kind == SettlementKind.Town => DesertPlot.Blocks,
                    < 26 when kind != SettlementKind.Farm => DesertPlot.Court,
                    < 34 when kind != SettlementKind.Farm => DesertPlot.Workshop,
                    < 42 when kind != SettlementKind.Farm => DesertPlot.Garden,
                    _ => DesertPlot.Yard
                };
                Fill(plot, frame.At((column * Pitch) - halfU + (Pitch / 2), (row * Pitch) - halfV + (Pitch / 2), draw.Range(0, 3) * QuarterTurn), draw, ruins);
            }
            Track(frame, 0, -halfV);
            if (kind != SettlementKind.Farm) return;
            Scatter(frame, halfU, halfV, DesertTrees, 6, draw, 2500);
            return;
        }
    }

    private void Fill(DesertPlot plot, SettlementFrame frame, SettlementDraw draw, int ruins)
    {
        switch (plot)
        {
            case DesertPlot.Blocks: DesertBlock(frame, draw, ruins); break;
            case DesertPlot.Market: DesertMarket(frame, draw); break;
            case DesertPlot.Workshop:
                Place("desert_workshop", frame, 0, -14 * Meter, 0, draw, 0);
                if (draw.Chance(50)) Place("desert_water_tower", frame, 19 * Meter, 18 * Meter, 0, draw, 0);
                for (int i = 0; i < 7; i++)
                    Place(draw.Pick(["lorry", "van", "car_burnt", "container", "car_wagon"]), frame, draw.Range(-19, 19) * Meter, draw.Range(-2, 19) * Meter, draw.Range(0, 3) * QuarterTurn, draw, 1000);
                break;
            case DesertPlot.Garden:
                // Palms shade the beds.
                for (int row = -1; row <= 1; row++)
                    for (int column = -2; column <= 2; column++)
                    {
                        if (row == 0 && column == 0) { Place("yard_well", frame, 0, 0, 0, draw, 0); continue; }
                        if (draw.Chance(88)) Place("desert_garden", frame, column * 9 * Meter, row * 13 * Meter, 0, draw, 0);
                    }
                for (int row = 0; row < 4; row++)
                    for (int column = 0; column < 5; column++)
                        if (draw.Chance(70)) Tree(frame, ((column * 9) - 18) * Meter, ((row * 13) - 19) * Meter, DesertTrees, draw);
                break;
            default: DesertYard(frame, plot == DesertPlot.Court, draw, ruins); break;
        }
    }

    /// <summary>A house against the back wall, a yard with a garden, and a gate in the front.</summary>
    private void DesertYard(SettlementFrame frame, bool court, SettlementDraw draw, int ruins)
    {
        string name = draw.Chance(ruins) ? draw.Pick(DesertRuins) : draw.Pick(court ? DesertCourts : DesertHouses);
        var model = SettlementCatalog.Models[SettlementCatalog.IndexOf(name)];
        // Navigation keeps half a meter free around every obstacle. Up to here a wall closes only its own cells.
        const long edge = (Yard / 2) - 950, piece = 15_600;
        long side = court ? 0 : draw.Range(-1, 1) * 8 * Meter;
        if (!Place(name, frame, side, -edge + 700 + (model.Depth / 2), 0, draw, 0)) return;
        // The walls touch each other at the corners.
        const SettlementUse joined = Occupied & ~SettlementUse.Building;
        string wall = draw.Chance(65) ? "desert_wall_clay" : "desert_wall_stone";
        for (int i = -1; i <= 1; i++)
        {
            // Fights open the walls of some yards.
            if (!draw.Chance(ruins / 2)) Place(wall, frame, i * piece, -edge, 0, draw, 0, joined);
            if (!draw.Chance(ruins / 2)) Place(wall, frame, -edge, i * piece, QuarterTurn, draw, 0, joined);
            if (!draw.Chance(ruins / 2)) Place(wall, frame, edge, i * piece, QuarterTurn, draw, 0, joined);
            if (i != 0 && !draw.Chance(ruins / 2)) Place(wall, frame, i * Cell, edge, 0, draw, 0, joined, 955);
        }
        Place("desert_gate", frame, 0, edge, 0, draw, -700);
        int garden = draw.Chance(50) ? 1 : -1;
        if (draw.Chance(75))
        {
            Place("desert_garden", frame, garden * 16 * Meter, 17 * Meter, QuarterTurn, draw, 0);
            Tree(frame, garden * 11500, 12 * Meter, DesertTrees, draw);
        }
        Tree(frame, garden * 19500, 7 * Meter, DesertTrees, draw);
        if (draw.Chance(60)) Place("yard_well", frame, -garden * 15 * Meter, 15 * Meter, 0, draw, 0);
        if (draw.Chance(45)) Place("yard_coop", frame, -garden * 19 * Meter, 19 * Meter, garden * QuarterTurn, draw, 0);
        if (draw.Chance(45)) Place(draw.Chance(ruins) ? "car_burnt" : draw.Pick(Cars), frame, -garden * 13 * Meter, 8 * Meter, draw.Range(0, 1) * HalfTurn, draw, 500);
        for (int i = 0; i < 2; i++) Tree(frame, draw.Range(-20, 20) * Meter, draw.Range(-2, 20) * Meter, DesertTrees, draw);
    }

    /// <summary>Four houses with shops around a passage that is one cell wide.</summary>
    private void DesertBlock(SettlementFrame frame, SettlementDraw draw, int ruins)
    {
        foreach (int turn in new[] { 0, HalfTurn })
            foreach (int side in new[] { -1, 1 })
                Place(draw.Chance(ruins) ? "desert_ruin" : draw.Pick(DesertBlocks), frame.At(0, 0, turn), side * 12 * Meter, 16 * Meter, 0, draw, 0);
        for (int i = 0; i < 3; i++)
            Place(draw.Pick(Cars), frame, draw.Range(-21, 21) * Meter, draw.Range(-5, 5) * Meter, QuarterTurn, draw, 400);
    }

    private void DesertMarket(SettlementFrame frame, SettlementDraw draw)
    {
        Place(draw.Chance(60) ? "desert_dome" : "desert_market", frame, 0, -14 * Meter, 0, draw, 0);
        for (int row = 0; row < 3; row++)
            foreach (int side in new[] { -1, 1 })
                if (draw.Chance(85)) Place("desert_stalls", frame, side * 14 * Meter, ((row * 7) + 4) * Meter, row % 2 * HalfTurn, draw, 0);
        Place("yard_well", frame, 0, 8 * Meter, 0, draw, 0);
        foreach (int side in new[] { -1, 1 })
            for (int i = 0; i < 2; i++) Tree(frame, side * 21 * Meter, (-22 + (i * 11)) * Meter, DesertTrees, draw);
    }

    /// <summary>Irrigated land with palms close to a village.</summary>
    private void DesertGrove(SettlementDraw draw)
    {
        for (int candidate = 0; candidate < 24 && _farmland.Count > 0; candidate++)
        {
            int columns = draw.Range(3, 7), rows = draw.Range(2, 5);
            var frame = draw.Pick(_farmland).At(draw.Range(-260, 260) * Meter, draw.Range(-240, 240) * Meter);
            long halfU = columns * 9 * Meter / 2, halfV = rows * 13 * Meter / 2;
            if (Score(frame, halfU + (4 * Meter), halfV + (4 * Meter), onRoad: false) < 94) continue;
            for (int row = 0; row < rows; row++)
                for (int column = 0; column < columns; column++)
                {
                    long u = (((column * 2) + 1 - columns) * 9 * Meter) / 2, v = (((row * 2) + 1 - rows) * 13 * Meter) / 2;
                    if (draw.Chance(85)) Place("desert_garden", frame, u, v, 0, draw, 0);
                    if (draw.Chance(75)) Tree(frame, u + draw.Range(-1500, 1500), v + (6500 + draw.Range(-800, 800)), DesertTrees, draw);
                }
            _raster.Fill(frame, halfU, halfV, SettlementUse.Field);
            return;
        }
    }

    private void DesertRocks(SettlementDraw draw)
    {
        const SettlementUse open = Occupied | SettlementUse.Field | SettlementUse.Place | SettlementUse.Roadside;
        long x = draw.Range(0, _widthMeters) * (long)Meter, z = draw.Range(0, _heightMeters) * (long)Meter;
        var frame = new SettlementFrame(x, z, 0);
        for (int i = draw.Range(2, 7); i > 0; i--)
            Place("desert_boulders", frame, draw.Range(-22, 22) * Meter, draw.Range(-22, 22) * Meter, draw.Range(0, SettlementFrame.Steps - 1), draw, 0, open, draw.Range(500, 1900));
        for (int i = draw.Range(0, 3); i > 0; i--)
            Place(draw.Pick(DesertShrubs), frame, draw.Range(-26, 26) * Meter, draw.Range(-26, 26) * Meter, draw.Range(0, SettlementFrame.Steps - 1), draw, 0, open, draw.Range(700, 1100));
    }

    private void Tree(SettlementFrame frame, long u, long v, string[] kinds, SettlementDraw draw) =>
        Place(draw.Pick(kinds), frame, u, v, draw.Range(0, SettlementFrame.Steps - 1), draw, -1300, scale: draw.Range(750, 1100));

    /// <summary>The best of several places on the navigation grid. Its negative V side faces the road from which it was found.</summary>
    private SettlementFrame? FindDesertPlace(SettlementDraw draw, long halfU, long halfV, int required, bool central, int remote)
    {
        SettlementFrame? best = null;
        int bestScore = required - 1;
        bool crossing = _bridgeRoads.Length > 0 && remote == 1 && (central || draw.Chance(65));
        for (int candidate = 0; candidate < 96 && (central || bestScore < 98); candidate++)
        {
            var road = draw.Pick(crossing && candidate < 72 ? _bridgeRoads : _roadPoints);
            int step = (road.Step + (QuarterTurn / 2)) / QuarterTurn * QuarterTurn + (draw.Chance(50) ? HalfTurn : 0);
            var near = new SettlementFrame(road.X, road.Z, step);
            var place = candidate % 5 < remote && !(crossing && candidate < 72)
                ? new(draw.Range(0, _widthMeters) * (long)Meter, draw.Range(0, _heightMeters) * (long)Meter, step)
                : near.At(0, halfV + (draw.Range(30, 130) * Meter));
            var (extentX, extentZ) = place.Extent(halfU, halfV);
            // The lanes begin half a cell outside the yards.
            var frame = new SettlementFrame(Snap(place.X - extentX) + extentX, Snap(place.Z - extentZ) + extentZ, step);
            int score = Score(frame, halfU, halfV, onRoad: false);
            if (score < required) continue;
            if (central) score += (int)(60 - (Length(frame.X - (_widthMeters * 500L), frame.Z - Front(frame.Z)) * 60 / (_widthMeters * 700L)));
            if (central && crossing && candidate < 72) score += BridgeBonus;
            if (score > bestScore) (bestScore, best) = (score, frame);
        }
        return best;

        static long Snap(long edge) => ((long)Math.Floor((edge + (Cell / 2)) / (double)Cell) * Cell) + (Cell / 2);
    }
}
