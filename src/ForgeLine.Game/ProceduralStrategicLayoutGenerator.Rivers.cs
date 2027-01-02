using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Version 3 of the layout: one or two rivers with bridges and fords, for every size.</summary>
public static partial class ProceduralStrategicLayoutGenerator
{
    public const string RiverGeographyProfile = "geography.strategic.two-player.river.v1";
    public const string TwoRiversGeographyProfile = "geography.strategic.two-player.two-rivers.v1";
    /// <summary>Bases in opposite corners instead of opposite sides, without a river, with one and with two.</summary>
    public const string CornerGeographyProfile = "geography.strategic.two-player.corners.v1";
    public const string CornerRiverGeographyProfile = "geography.strategic.two-player.corners-river.v1";
    public const string CornerTwoRiversGeographyProfile = "geography.strategic.two-player.corners-two-rivers.v1";
    /// <summary>Bases on opposite sides of a map of 2 km. The first layout never finds room for its deposits there.</summary>
    public const string SmallGeographyProfile = "geography.strategic.two-player.small.v1";
    /// <summary>Longest allowed way to the nearest crossing compared with the other side.</summary>
    public const float LargestCrossingRatio = 1.15f;
    private const ulong RiverStream = 3;
    /// <summary>Extractors may stand this far from the middle of a deposit, so the river stays outside.</summary>
    private const float DepositZone = 120;
    // A base needs its deposits close by, so they move at most 48 m.
    private static readonly (int X, int Z)[] CloseOffsets = [.. Offsets.Where(offset => offset.X * offset.X + offset.Z * offset.Z <= 48 * 48)];

    /// <summary>How many rivers a geography profile has.</summary>
    public static int RiversOf(string geographyProfileId) => geographyProfileId switch
    {
        RiverGeographyProfile or CornerRiverGeographyProfile => 1,
        TwoRiversGeographyProfile or CornerTwoRiversGeographyProfile => 2,
        _ => 0
    };

    /// <summary>Whether the bases stand in opposite corners.</summary>
    public static bool HasCornerStarts(string geographyProfileId) =>
        geographyProfileId is CornerGeographyProfile or CornerRiverGeographyProfile or CornerTwoRiversGeographyProfile;

    /// <summary>Small maps and maps with rivers or with bases in corners are the same after half a turn. The others keep the older layouts.</summary>
    internal static bool IsTurned(string geographyProfileId) => IsWatered(geographyProfileId) || HasCornerStarts(geographyProfileId) || geographyProfileId == SmallGeographyProfile;

    /// <summary>The profile for a size, a number of rivers and the place of the bases.</summary>
    public static string ProfileFor(int widthInChunks, int heightInChunks, int rivers, bool cornerStarts = false) => rivers switch
    {
        0 => cornerStarts ? CornerGeographyProfile : ProfileFor(widthInChunks, heightInChunks),
        1 => cornerStarts ? CornerRiverGeographyProfile : RiverGeographyProfile,
        2 => cornerStarts ? CornerTwoRiversGeographyProfile : TwoRiversGeographyProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(rivers), "A map has at most two rivers.")
    };

    /// <summary>
    /// Everything on the east side is the west side after half a turn around the middle of the map, as far as the ground
    /// allows it. Rivers follow the same rule, so both sides need equal ways to the crossings.
    /// </summary>
    /// <remarks>At a coast the east side is the mirrored west side instead, in the country behind the bay.</remarks>
    private static Placement PlaceTurned(TerrainWorld terrain, WorldGenerationRandom random, DepositPlan? deposits, RiverPlan plan, bool corners, int attempt,
        CancellationToken cancellationToken)
    {
        float width = terrain.WorldBounds.Maximum.X, border = terrain.WorldBounds.Maximum.Z, middle = width * .5f;
        var (center, height) = Country(plan, border);
        bool mirrored = plan.Coast is not null, large = width > StandardSideInChunks * 256;
        float approach = large ? 675 + width * .1875f : width * .33f;
        var used = new List<AxisAlignedBounds>();
        // The road and the open ground in front of every crossing.
        foreach (var crossing in plan.Crossings)
            used.Add(new(new(crossing.X - 104, -64, crossing.Z - crossing.HalfPassage - 24), new(crossing.X + 104, 128, crossing.Z + crossing.HalfPassage + 24)));
        used.AddRange(HarbourGround(plan));
        var starts = new BattlefieldStartPosition[2];
        var resources = new List<BattlefieldResourceDepositDefinition>();
        var sites = new List<BattlefieldSiteDefinition>();
        int slot = 0;
        (float X, float Z) Shift(int cells)
        {
            ulong draw = random.At(WorldGenerationDomain.Geography, new(slot++, 0), (ulong)attempt, RiverStream);
            ulong span = (ulong)(2 * cells + 1);
            return (((int)(draw % span) - cells) * 16, ((int)(draw / span % span) - cells) * 16);
        }

        // The search for a way works in squares of eight cells. Every try puts the bases at another place in them.
        var home = Shift(4);
        // The seed says in which pair of corners the bases stand.
        float corner = !corners ? 0 : MathF.Floor(height * .27f / 128) * ((random.At(WorldGenerationDomain.Geography, new(0, 1), 0, RiverStream) & 1) == 0 ? -128 : 128);
        PlaceStarts(approach + home.X * (large ? 2 : .5f), corner + ((home.Z / 16 + 4 + attempt) % 8 - 4) * 16);

        (float West, float Z, BattlefieldSiteKind Kind)[] places =
        [
            (large ? approach * .58f : width * .2f, -.25f, BattlefieldSiteKind.Expansion),
            (large ? approach * .58f : width * .2f, .25f, BattlefieldSiteKind.MiningOutpost),
            (large ? approach * .58f : width * .2f, 0, BattlefieldSiteKind.ForwardOperatingBase),
            .. large ? [(approach * 1.5f, -.2f, BattlefieldSiteKind.MiningOutpost), (approach * 1.5f, .2f, BattlefieldSiteKind.Expansion)]
                : Array.Empty<(float, float, BattlefieldSiteKind)>()
        ];
        var shifts = new (float X, float Z)[places.Length];
        for (int i = 0; i < places.Length; i++) shifts[i] = Shift(large ? 8 : 3);
        Vector3[][] centers = [.. places.Select((place, i) => Pair(place.West + shifts[i].X, height * place.Z + shifts[i].Z, 96, "strategic site"))];
        for (int side = 0; side < 2; side++)
            for (int i = 0; i < places.Length; i++)
            {
                var yard = centers[i][side];
                string key = Key("site", side, i);
                sites.Add(new(key, key, places[i].Kind, yard, Bounds(yard.X, yard.Z, 96)));
            }

        if (large)
            for (int row = 0; row < 2; row++)
            {
                var shift = Shift(8);
                for (int type = 0; type < 3; type++)
                {
                    var pair = Pair(approach * 1.5f + shift.X + (1 - type) * 176, height * (row == 0 ? -.38f : .38f) + shift.Z, 48, "reserve");
                    for (int side = 0; side < 2; side++) Deposit("reserve", side * 2 + row, type, pair[side], 1, false);
                }
            }

        // One river: the deposits lie on both banks, and each kind has a place on the own bank. Two rivers: between them.
        float[] rows = deposits is not null ? [] : large ? [-.39f, -.14f] : plan.Rivers.Length == 0 ? [-.2f] : [-.14f];
        for (int row = 0; row < rows.Length; row++)
        {
            var shift = Shift(2);
            for (int type = 0; type < 3; type++)
            {
                float z = height * rows[row] + shift.Z + (type - 1) * 112;
                float west = plan.Rivers.Length != 1 ? 0 : middle - plan.Rivers[0].At(height * .5f + z).X + ((type + row) % 2 == 0 ? 1 : -1) * 184;
                var pair = Pair(west, z, 48, "contested resource");
                for (int side = 0; side < 2; side++) Deposit("contested", side == 0 ? row : rows.Length * 2 - 1 - row, type, pair[side], 2, true);
            }
        }
        if (mirrored) return new(starts, resources, sites, [(0, places.Length), (1, places.Length + 1)]);
        (int, int) south = (0, places.Length + 1), between = (2, places.Length + 2), north = (1, places.Length);
        // Without crossings that keep them apart, only large maps have room for a third road through the middle.
        return new(starts, resources, sites, plan.Rivers.Length == 0 && !large ? [south, north] : [south, between, north]);

        int Down(int side) => mirrored || side == 0 ? 1 : -1;

        void PlaceStarts(float west, float z)
        {
            // Both yards first look for one place that suits them after half a turn, then each for its own.
            foreach (var offset in WideOffsets)
            {
                int before = used.Count;
                if (TryStart(0, west + offset.X, z + offset.Z) is { } first && TryStart(1, west + offset.X, z + offset.Z) is { } second)
                {
                    AddStart(0, first);
                    AddStart(1, second);
                    return;
                }
                used.RemoveRange(before, used.Count - before);
            }
            for (int side = 0; side < 2; side++)
            {
                (Vector3, List<Vector3>)? found = null;
                foreach (var offset in WideOffsets)
                    if ((found = TryStart(side, west + offset.X, z + offset.Z)) is not null) break;
                AddStart(side, found ?? throw new LayoutRejectedException("PlacementExhausted", "start: no clear yard with three deposits."));
            }
        }

        (Vector3 Yard, List<Vector3> Deposits)? TryStart(int side, float west, float z)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int before = used.Count, inward = side == 0 ? 1 : -1, down = Down(side);
            if (TryPosition(side, west, z, 128) is { } yard)
            {
                // The deposits of a base keep the same order from north to south on both sides, as on maps without a river.
                var deposits = new List<Vector3>();
                for (int type = 0; type < 3; type++)
                    if (Nearest(side, inward * (middle - yard.X) - 224, down * (yard.Z - center + (type - 1) * 160), 48, CloseOffsets) is { } deposit) deposits.Add(deposit);
                if (deposits.Count == 3) return (yard, deposits);
            }
            used.RemoveRange(before, used.Count - before);
            return null;
        }

        void AddStart(int side, (Vector3 Yard, List<Vector3> Deposits) place)
        {
            float coreX = place.Yard.X + (side == 0 ? 48 : -48), coreY = RiverPlanner.HeightAt(terrain, coreX, place.Yard.Z);
            starts[side] = new(new PlayerId((ulong)side + 1), place.Yard, new(coreX, coreY, place.Yard.Z), Bounds(place.Yard.X, place.Yard.Z, 128));
            for (int type = 0; type < 3; type++) Deposit("local", side, type, place.Deposits[type], 1, false);
        }

        // The same place on both sides, or the nearest one for each where the ground does not allow that.
        Vector3[] Pair(float west, float z, float radius, string label)
        {
            foreach (var offset in Offsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int before = used.Count;
                if (TryPosition(0, west + offset.X, z + offset.Z, radius) is { } first && TryPosition(1, west + offset.X, z + offset.Z, radius) is { } second) return [first, second];
                used.RemoveRange(before, used.Count - before);
            }
            return [Position(0, west, z, radius, label), Position(1, west, z, radius, label)];
        }

        void Deposit(string kind, int row, int type, Vector3 at, int richness, bool contested) =>
            resources.Add(new(Key(kind, row, type), Vital[type], at, new(42, 4, 42),
                deposits?.Quantity(type, kind == "reserve" ? DepositPlan.ReserveShare : large ? DepositPlan.BaseShareWithReserves : 1) ?? Quantities[type] * richness, contested ? Rates[type] * 1.3 : Rates[type], contested));

        // "west" counts from the middle toward the own border, "z" from the middle along the river.
        Vector3 Position(int side, float west, float z, float radius, string label) => Nearest(side, west, z, radius, WideOffsets) ??
            throw new LayoutRejectedException("PlacementExhausted", label + ": no clear low-slope footprint within 384 m.");

        Vector3? Nearest(int side, float west, float z, float radius, (int X, int Z)[] offsets)
        {
            foreach (var offset in offsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryPosition(side, west + offset.X, z + offset.Z, radius) is { } found) return found;
            }
            return null;
        }

        Vector3? TryPosition(int side, float west, float z, float radius)
        {
            int inward = side == 0 ? 1 : -1;
            float x = middle - inward * west, along = center + Down(side) * z;
            float px = MathF.Floor(x / 16) * 16 + 8, pz = MathF.Floor(along / 16) * 16 + 8;
            var area = Bounds(px, pz, radius);
            if (area.Minimum.X < 16 || area.Minimum.Z < 16 || area.Maximum.X >= width - 16 || area.Maximum.Z >= border - 16 ||
                used.Any(b => Overlap(b, area)) || Array.Exists(plan.Blockers, b => Overlap(b, Bounds(px, pz, radius == 48 ? DepositZone : radius + 12))) || !IsSuitableConstructionFootprint(terrain, area) ||
                !terrain.TrySampleHeight(px, pz, out float y)) return null;
            used.Add(area);
            return new(px, y, pz);
        }
    }

    /// <summary>
    /// Every place must stay reachable while any single crossing is destroyed, and both sides need nearly equal ways to
    /// their nearest crossing. Without all crossings a river divides the map; that is the purpose of a river.
    /// </summary>
    internal static string? FindRiverFault(BattlefieldDefinition map, TerrainWorld terrain, StrategicMapAuditReport audit)
    {
        if (map.Rivers.Count == 0) return null;
        foreach (var route in audit.Routes)
            if (route.State.StartsWith("Closed:", StringComparison.Ordinal) && route.AccessibleDistanceMeters is null)
                return $"{route.State}: player {route.Player} does not reach {route.Target} ({route.Movement}).";
        var world = NavigationWorld.Build(terrain, map.CreateNavigationObstacles(), new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f });
        var finder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: world.Grid.CellCount);
        foreach (var movement in Movements)
        {
            float[] nearest = [.. map.Starts.Select(start => map.Crossings
                .Select(crossing => finder.FindPath(start.Position, world.Grid.GetCellCenter(CellOf(crossing.Position)), NavigationCapabilities.For(movement), projectBlockedEndpoints: false))
                .Min(result => result.Succeeded ? result.Path!.Diagnostics.RouteLengthMeters : float.PositiveInfinity))];
            if (!(nearest.Max() <= nearest.Min() * LargestCrossingRatio))
                return FormattableString.Invariant($"{movement}: the nearest crossing is {nearest[0]:0} m away for one side and {nearest[1]:0} m for the other.");
        }
        return null;

        NavigationCellCoordinate CellOf(Vector3 point) => world.Grid.TryWorldToCell(point, out var cell) ? cell : throw new InvalidOperationException("A crossing lies outside of the map.");
    }

    /// <summary>The first finding that a generated map must not have.</summary>
    internal static StrategicMapDiagnostic? FindUnaccepted(BattlefieldDefinition map, StrategicMapAuditReport audit) =>
        audit.Diagnostics.FirstOrDefault(d => d.Severity == "Error" || d.Severity == "Warning" && d.AcceptedReason is null &&
            !(map.Rivers.Count > 0 && d.State == "AllCrossingsClosed"));

    private static BattlefieldCrossingDefinition ToDefinition(RiverCrossing crossing, TerrainWorld terrain, int rivers)
    {
        string side = crossing.Row switch { 0 => "North", 1 => "Middle", _ => "South" }, bank = rivers == 1 ? "" : crossing.River == 0 ? "West " : "East ";
        float y = RiverPlanner.HeightAt(terrain, crossing.X, crossing.Z);
        return new($"crossing.river{crossing.River}.{side.ToLowerInvariant()}_{(crossing.Bridge ? "bridge" : "ford")}",
            crossing.Bridge ? $"{bank}{side} Bridge" : $"{bank}Ford", new(crossing.X, y, crossing.Z),
            new(new(crossing.X - 48 + RiverPlanner.Inset, -64, crossing.Z - crossing.HalfPassage), new(crossing.X + 48 - RiverPlanner.Inset, 128, crossing.Z + crossing.HalfPassage)),
            EdgeKey(crossing), true, true, crossing.Bridge ? 80u : 120u);
    }

    private static string EdgeKey(RiverCrossing crossing) => $"river{crossing.River}.{(crossing.Bridge ? "bridge" : "ford")}.{crossing.Row}";
}
