using System.Numerics;
using ForgeLine.Core;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Version 2 of the layout: three fronts, reserves behind both starts and more contested deposits, for 6,144 and 8,192 m.</summary>
public static partial class ProceduralStrategicLayoutGenerator
{
    public const string LargeGeographyProfile = "geography.strategic.two-player.v2";
    /// <summary>Largest side of version 1 in chunks of 256 m. Larger maps use version 2.</summary>
    public const int StandardSideInChunks = 16;
    public const int LargeSideInChunks = 32;
    public const int SmallSideInChunks = 8;
    /// <summary>One node per navigation cell of a road.</summary>
    public const int MaximumLargeRoadNodes = 4096;
    private const ulong LargeStream = 2;
    private static readonly (int X, int Z)[] WideOffsets =
        [.. from z in Enumerable.Range(-24, 49) from x in Enumerable.Range(-24, 49)
            orderby x * x + z * z, z, x select (x * 16, z * 16)];

    /// <summary>The profile for a size. Every size keeps the profile with which its older maps were made.</summary>
    public static string ProfileFor(int widthInChunks, int heightInChunks) =>
        widthInChunks > StandardSideInChunks && heightInChunks > StandardSideInChunks ? LargeGeographyProfile :
        widthInChunks <= SmallSideInChunks && heightInChunks <= SmallSideInChunks ? SmallGeographyProfile : GeographyProfile;

    private static Placement PlaceLarge(TerrainWorld terrain, WorldGenerationRandom random, DepositPlan? plan, int attempt, CancellationToken cancellationToken)
    {
        float width = terrain.WorldBounds.Maximum.X, height = terrain.WorldBounds.Maximum.Z, middle = width * .5f;
        // The way between the starts grows slower than the map. The room behind them holds reserves and flanks.
        float approach = 675 + width * .1875f;
        var used = new List<AxisAlignedBounds>();
        var starts = new BattlefieldStartPosition[2];
        var resources = new List<BattlefieldResourceDepositDefinition>();
        var sites = new List<BattlefieldSiteDefinition>();
        // Both sides share every shift, so that no side gets the better places.
        int slot = 0;
        (float X, float Z) Shift(int cells)
        {
            ulong draw = random.At(WorldGenerationDomain.Geography, new(slot++, 0), (ulong)attempt, LargeStream);
            ulong span = (ulong)(2 * cells + 1);
            return (((int)(draw % span) - cells) * 16, ((int)(draw / span % span) - cells) * 16);
        }

        var home = Shift(12);
        for (int side = 0; side < 2; side++) PlaceStart(side, middle - Sign(side) * (approach + home.X), height * .5f + home.Z);

        // Three fronts, then two sites behind each start.
        ReadOnlySpan<(float Inward, float Z, BattlefieldSiteKind Kind)> places =
        [
            (.42f, .2f, BattlefieldSiteKind.Expansion), (.42f, .8f, BattlefieldSiteKind.MiningOutpost),
            (.42f, .5f, BattlefieldSiteKind.ForwardOperatingBase),
            (-.5f, .3f, BattlefieldSiteKind.MiningOutpost), (-.5f, .7f, BattlefieldSiteKind.Expansion)
        ];
        var shifts = new (float X, float Z)[places.Length];
        for (int i = 0; i < places.Length; i++) shifts[i] = Shift(8);
        for (int side = 0; side < 2; side++)
            for (int i = 0; i < places.Length; i++)
            {
                var center = Position(middle - Sign(side) * (approach * (1 - places[i].Inward) + shifts[i].X), height * places[i].Z + shifts[i].Z, 96, "strategic site");
                string key = Key("site", side, i);
                sites.Add(new(key, key, places[i].Kind, center, Bounds(center.X, center.Z, 96)));
            }

        for (int row = 0; row < 2; row++)
        {
            var shift = Shift(8);
            for (int side = 0; side < 2; side++)
                Triple("reserve", side * 2 + row, middle - Sign(side) * (approach * 1.5f + shift.X), height * (row == 0 ? .12f : .88f) + shift.Z, 1, false, side == 1);
        }
        int rows = plan is not null ? 0 : width >= 7168 ? 4 : 3;
        for (int row = 0; row < rows; row++)
        {
            var shift = Shift(6);
            // Rows change their order, so that each side has the shorter way to some of the kinds.
            Triple("contested", row, middle, height * (.2f + .6f * row / (rows - 1)) + shift.Z, 2, true, row % 2 == 1);
        }
        return new(starts, resources, sites, [(0, 5), (1, 6), (2, 7)]);

        static int Sign(int side) => side == 0 ? 1 : -1;

        void PlaceStart(int side, float x, float z)
        {
            foreach (var offset in WideOffsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int before = used.Count;
                if (TryPosition(x + offset.X, z + offset.Z, 128) is { } yard)
                {
                    var deposits = new List<Vector3>();
                    for (int type = 0; type < 3; type++)
                        if (Nearest(yard.X + Sign(side) * 224, yard.Z + (type - 1) * 160, 48, Offsets) is { } center) deposits.Add(center);
                    float coreX = yard.X + Sign(side) * 48;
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

        void Triple(string kind, int row, float x, float z, int richness, bool contested, bool mirrored)
        {
            for (int type = 0; type < 3; type++)
                Deposit(kind, row, type, Position(x + (mirrored ? 1 - type : type - 1) * 176, z, 48, kind + " resource"), richness, contested);
        }

        void Deposit(string kind, int row, int type, Vector3 center, int richness, bool contested) =>
            resources.Add(new(Key(kind, row, type), Vital[type], center, new(42, 4, 42),
                plan?.Quantity(type, kind == "reserve" ? DepositPlan.ReserveShare : DepositPlan.BaseShareWithReserves) ?? Quantities[type] * richness, contested ? Rates[type] * 1.3 : Rates[type], contested));

        Vector3 Position(float x, float z, float radius, string label) => Nearest(x, z, radius, WideOffsets) ??
            throw new LayoutRejectedException("PlacementExhausted", label + ": no clear low-slope footprint within 384 m.");

        Vector3? Nearest(float x, float z, float radius, (int X, int Z)[] offsets)
        {
            foreach (var offset in offsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryPosition(x + offset.X, z + offset.Z, radius) is { } found) return found;
            }
            return null;
        }

        Vector3? TryPosition(float x, float z, float radius)
        {
            float px = MathF.Floor(x / 16) * 16 + 8, pz = MathF.Floor(z / 16) * 16 + 8;
            var area = Bounds(px, pz, radius);
            if (area.Minimum.X < 16 || area.Minimum.Z < 16 || area.Maximum.X >= width - 16 || area.Maximum.Z >= height - 16 ||
                used.Any(b => Overlap(b, area)) || !IsSuitableConstructionFootprint(terrain, area) ||
                !terrain.TrySampleHeight(px, pz, out float y)) return null;
            used.Add(area);
            return new(px, y, pz);
        }
    }
}
