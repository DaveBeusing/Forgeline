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
    /// <summary>Longest allowed way to the nearest crossing compared with the other side.</summary>
    public const float LargestCrossingRatio = 1.15f;
    private const ulong RiverStream = 3;

    /// <summary>How many rivers a geography profile has.</summary>
    public static int RiversOf(string geographyProfileId) => geographyProfileId switch
    {
        RiverGeographyProfile => 1,
        TwoRiversGeographyProfile => 2,
        _ => 0
    };

    /// <summary>The profile for a size and a number of rivers.</summary>
    public static string ProfileFor(int widthInChunks, int heightInChunks, int rivers) => rivers switch
    {
        0 => ProfileFor(widthInChunks, heightInChunks),
        1 => RiverGeographyProfile,
        2 => TwoRiversGeographyProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(rivers), "A map has at most two rivers.")
    };

    /// <summary>
    /// Everything on the east side is the west side after half a turn around the middle of the map, as far as the ground
    /// allows it. Rivers follow the same rule, so both sides need equal ways to the crossings.
    /// </summary>
    private static Placement PlaceBesideRivers(TerrainWorld terrain, WorldGenerationRandom random, RiverPlan plan, int attempt,
        CancellationToken cancellationToken)
    {
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z, middle = width * .5f;
        bool large = width > StandardSideInChunks * 256;
        float approach = large ? 675 + width * .1875f : width * .33f;
        var used = new List<AxisAlignedBounds>(plan.Blockers.Select(b => new AxisAlignedBounds(b.Minimum - new Vector3(12, 0, 0), b.Maximum + new Vector3(12, 0, 0))));
        // The road and the open ground in front of every crossing.
        foreach (var crossing in plan.Crossings)
            used.Add(new(new(crossing.X - 104, -64, crossing.Z - crossing.HalfPassage - 24), new(crossing.X + 104, 128, crossing.Z + crossing.HalfPassage + 24)));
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

        var home = Shift(4);
        for (int side = 0; side < 2; side++) PlaceStart(side, approach + home.X * (large ? 2 : .5f), home.Z);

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
        for (int side = 0; side < 2; side++)
            for (int i = 0; i < places.Length; i++)
            {
                var center = Position(side, places[i].West + shifts[i].X, height * places[i].Z + shifts[i].Z, 96, "strategic site");
                string key = Key("site", side, i);
                sites.Add(new(key, key, places[i].Kind, center, Bounds(center.X, center.Z, 96)));
            }

        if (large)
            for (int row = 0; row < 2; row++)
            {
                var shift = Shift(8);
                for (int side = 0; side < 2; side++)
                    for (int type = 0; type < 3; type++)
                        Deposit("reserve", side * 2 + row, type, Position(side, approach * 1.5f + shift.X + (1 - type) * 176, height * (row == 0 ? -.38f : .38f) + shift.Z, 48, "reserve"), 1, false);
            }

        // One river: the deposits lie on both banks, and each kind has a place on the own bank. Two rivers: between them.
        float[] rows = large ? [-.39f, -.14f] : [-.14f];
        for (int row = 0; row < rows.Length; row++)
        {
            var shift = Shift(2);
            for (int type = 0; type < 3; type++)
            {
                float z = height * rows[row] + shift.Z + (type - 1) * 112;
                float west = plan.Rivers.Length == 2 ? 0 : middle - plan.Rivers[0].At(height * .5f + z).X + ((type + row) % 2 == 0 ? 1 : -1) * 152;
                for (int side = 0; side < 2; side++)
                    Deposit("contested", side == 0 ? row : rows.Length * 2 - 1 - row, type, Position(side, west, z, 48, "contested resource"), 2, true);
            }
        }
        return new(starts, resources, sites, [(0, places.Length + 1), (2, places.Length + 2), (1, places.Length)]);

        void PlaceStart(int side, float west, float z)
        {
            foreach (var offset in WideOffsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int before = used.Count;
                int inward = side == 0 ? 1 : -1;
                if (TryPosition(side, west + offset.X, z + offset.Z, 128) is { } yard)
                {
                    // The deposits of a base keep the same order from south to north on both sides, as on maps without a river.
                    var deposits = new List<Vector3>();
                    for (int type = 0; type < 3; type++)
                        if (Nearest(side, inward * (middle - yard.X) - 224, inward * (yard.Z - height * .5f + (type - 1) * 160), 48, Offsets) is { } center) deposits.Add(center);
                    float coreX = yard.X + inward * 48;
                    if (deposits.Count == 3 && terrain.TrySampleHeight(coreX, yard.Z, out float coreY))
                    {
                        starts[side] = new(new PlayerId((ulong)side + 1), yard, new(coreX, coreY, yard.Z), Bounds(yard.X, yard.Z, 128));
                        for (int type = 0; type < 3; type++) Deposit("local", side, type, deposits[type], 1, false);
                        return;
                    }
                }
                used.RemoveRange(before, used.Count - before);
            }
            throw new LayoutRejectedException("PlacementExhausted", "start: no clear yard with three deposits.");
        }

        void Deposit(string kind, int row, int type, Vector3 center, int richness, bool contested) =>
            resources.Add(new(Key(kind, row, type), Vital[type], center, new(42, 4, 42),
                Quantities[type] * richness, contested ? Rates[type] * 1.3 : Rates[type], contested));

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
            float x = middle - inward * west, along = height * .5f + inward * z;
            float px = MathF.Floor(x / 16) * 16 + 8, pz = MathF.Floor(along / 16) * 16 + 8;
            var area = Bounds(px, pz, radius);
            if (area.Minimum.X < 16 || area.Minimum.Z < 16 || area.Maximum.X >= width - 16 || area.Maximum.Z >= height - 16 ||
                used.Any(b => Overlap(b, area)) || !IsSuitableConstructionFootprint(terrain, area) ||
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
        string side = crossing.Row switch { 0 => "South", 1 => "Middle", _ => "North" }, bank = rivers == 1 ? "" : crossing.River == 0 ? "West " : "East ";
        float y = RiverPlanner.HeightAt(terrain, crossing.X, crossing.Z);
        return new($"crossing.river{crossing.River}.{side.ToLowerInvariant()}_{(crossing.Bridge ? "bridge" : "ford")}",
            crossing.Bridge ? $"{bank}{side} Bridge" : $"{bank}Ford", new(crossing.X, y, crossing.Z),
            new(new(crossing.X - 48 + RiverPlanner.Inset, -64, crossing.Z - crossing.HalfPassage), new(crossing.X + 48 - RiverPlanner.Inset, 128, crossing.Z + crossing.HalfPassage)),
            EdgeKey(crossing), true, true, crossing.Bridge ? 80u : 120u);
    }

    private static string EdgeKey(RiverCrossing crossing) => $"river{crossing.River}.{(crossing.Bridge ? "bridge" : "ford")}.{crossing.Row}";
}
