using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Maps with a sea along one border. Both sides mirror each other, so the bay lies equally far from both.</summary>
public static partial class ProceduralStrategicLayoutGenerator
{
    public const string CoastGeographyProfile = "geography.strategic.two-player.coast.v1";
    /// <summary>Longest allowed way to the nearest beach and harbour place compared with the other side.</summary>
    public const float LargestCoastRatio = 1.15f;
    /// <summary>A strip between the deepest point of the bay and the rest of the map.</summary>
    private const float CoastStrip = 64;

    public static bool HasCoast(string geographyProfileId) => geographyProfileId == CoastGeographyProfile;

    private static bool IsWatered(string geographyProfileId) => RiversOf(geographyProfileId) > 0 || HasCoast(geographyProfileId);

    /// <summary>The profile for a size and everything that divides or borders the land. A map with a coast has no rivers, and its bases never stand in corners.</summary>
    public static string ProfileFor(int widthInChunks, int heightInChunks, int rivers, bool cornerStarts, bool coast) =>
        coast ? CoastGeographyProfile : ProfileFor(widthInChunks, heightInChunks, rivers, cornerStarts);

    /// <summary>The middle and the height of the part of the map that is land from west to east.</summary>
    private static (float Center, float Height) Country(RiverPlan? water, float height)
    {
        if (water?.Coast is not { } coast) return (height * .5f, height);
        float sea = coast.ReachAt(coast.WidthMeters / 2) + CoastStrip;
        return (coast.ToZ((sea + height) / 2), height - sea);
    }

    private static IEnumerable<AxisAlignedBounds> HarbourGround(RiverPlan? water)
    {
        if (water?.Coast is not { } coast) yield break;
        foreach (CoastPlace place in coast.Places)
        {
            if (place.Shore != CoastShore.Harbour) continue;
            float a = coast.ToZ(coast.ReachAt(place.Position.X)), b = coast.ToZ(coast.ReachAt(place.Position.X) + MapCoast.HarbourGroundMeters);
            yield return new(new(place.Position.X - 96, -64, MathF.Min(a, b)), new(place.Position.X + 96, 128, MathF.Max(a, b)));
        }
    }

    /// <summary>Both sides need nearly equal ways to a beach and to a harbour place, and every harbour place needs a way over land.</summary>
    internal static string? FindCoastFault(BattlefieldDefinition map, TerrainWorld terrain)
    {
        if (map.Coast is not { } coast) return null;
        var world = NavigationWorld.Build(terrain, map.CreateNavigationObstacles(), new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f },
            new NavigationSectorSettings { SectorSizeCells = 8, SplitSectors = map.HasSplitSectors });
        var finder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: world.Grid.CellCount);
        foreach (var movement in Movements)
            foreach (CoastShore shore in (ReadOnlySpan<CoastShore>)[CoastShore.Beach, CoastShore.Harbour])
            {
                var nearest = new float[map.Starts.Count];
                for (int i = 0; i < nearest.Length; i++)
                {
                    nearest[i] = float.PositiveInfinity;
                    foreach (CoastPlace place in coast.Places)
                    {
                        if (place.Shore != shore) continue;
                        Vector3 inland = place.Position with { Z = coast.ToZ(coast.ReachAt(place.Position.X) + 40) };
                        var way = finder.FindPath(map.Starts[i].Position, inland, NavigationCapabilities.For(movement), projectBlockedEndpoints: false);
                        if (way.Succeeded) nearest[i] = MathF.Min(nearest[i], way.Path!.Diagnostics.RouteLengthMeters);
                        else return FormattableString.Invariant($"{movement}: no way from base {i + 1} to the {shore} at {place.Position.X:0}, {inland.Z:0}.");
                    }
                }
                if (!(nearest.Max() <= nearest.Min() * LargestCoastRatio))
                    return FormattableString.Invariant($"{movement}: the nearest {shore} is {nearest[0]:0} m away for one side and {nearest[1]:0} m for the other.");
            }
        return null;
    }
}
