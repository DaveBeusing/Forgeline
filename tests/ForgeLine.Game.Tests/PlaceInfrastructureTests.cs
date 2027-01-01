using System.Numerics;
using ForgeLine.Navigation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class PlaceInfrastructureTests(ITestOutputHelper output)
{
    internal static readonly NavigationMovementClass[] s_vehicles = [NavigationMovementClass.Wheeled, NavigationMovementClass.Tracked, NavigationMovementClass.Heavy];
    internal static readonly Lazy<PlaceInfrastructure> Cologne = new(static () => PlaceInfrastructure.Create(PlaceSource.Load(Path.Combine(Root(), "assets/source/maps/cologne"))));

    [Fact]
    public void EveryRoadOfTheMapIsConnectedForSupplyAndForVehicles()
    {
        PlaceInfrastructure place = Cologne.Value;
        output.WriteLine($"{place.RoadNodes.Length} nodes, {place.RoadEdges.Length} edges, {place.Streets.Length} streets, {place.Crossings.Length} crossings, {place.WaterBlockers.Length} blockers, {place.Waters.Length} waters; {place.Ground.Diagnostics}");
        Assert.Equal(place.RoadNodes.Length, Linked(place, null).Count);
        NavigationGrid grid = Grid(place, []);
        foreach (NavigationMovementClass movement in s_vehicles)
        {
            HashSet<NavigationCellCoordinate> reached = Reach(place, grid, movement);
            Vector2[] roads = [.. Roads(place)];
            Vector2[] lost = [.. roads.Where(point => !Near(grid, reached, point))];
            output.WriteLine($"{movement}: {reached.Count} of {grid.CellCount} cells, {lost.Length} of {roads.Length} road points lost: {string.Join(' ', lost.Take(12))}");
            Assert.Empty(lost);
        }
    }

    [Fact]
    public void BothBanksReachEverythingAfterAnyBridgeFalls()
    {
        PlaceInfrastructure place = Cologne.Value;
        var bridges = place.Crossings.GroupBy(static crossing => crossing.Key[..crossing.Key.LastIndexOf('.')]).ToArray();
        MapRiver river = Assert.Single(place.Rivers);
        Assert.True(bridges.Count(bridge => bridge.Any(section => section.Position.X > river.At(section.Position.Z).X) && bridge.Any(section => section.Position.X < river.At(section.Position.Z).X)) >= 2);
        foreach (var bridge in bridges)
        {
            BattlefieldCrossingDefinition fallen = bridge.ElementAt(bridge.Count() / 2);
            Assert.Equal(place.RoadNodes.Length, Linked(place, fallen.LogisticsEdgeKey).Count);
            NavigationGrid grid = Grid(place, [fallen.PassageBounds]);
            foreach (NavigationMovementClass movement in s_vehicles)
            {
                HashSet<NavigationCellCoordinate> reached = Reach(place, grid, movement);
                Vector2[] lost = [.. Roads(place).Where(point => !Near(grid, reached, point) && !Inside(fallen.PassageBounds, point, 16))];
                output.WriteLine($"without {fallen.Key}: {movement} loses {lost.Length} points");
                Assert.Empty(lost);
            }
        }
        // Without any bridge the Rhine divides the map.
        HashSet<NavigationCellCoordinate> bank = Reach(place, Grid(place, [.. place.Crossings.Select(static crossing => crossing.PassageBounds)]), NavigationMovementClass.Infantry);
        int east = bank.Count(cell => cell.X * 16 + 8 > river.At(cell.Z * 16 + 8).X);
        output.WriteLine($"without any bridge: {bank.Count - east} cells on the west bank, {east} on the east bank");
        Assert.Equal(0, Math.Min(east, bank.Count - east));
    }

    [Fact]
    public void WaterBlockersAndBridgesAgree()
    {
        PlaceInfrastructure place = Cologne.Value;
        int deep = 0, open = 0;
        for (float z = 2; z < 4096; z += 4)
            for (float x = 2; x < 4096; x += 4)
            {
                if (place.Ground.WaterDepth(x, z) <= 2) continue;
                deep++;
                if (!Array.Exists(place.WaterBlockers, box => Inside(box, new(x, z), 1)) && !Array.Exists(place.Crossings, crossing => Inside(crossing.PassageBounds, new(x, z), 1))) open++;
            }
        output.WriteLine($"{open} of {deep} deep samples are open");
        Assert.InRange(open, 0, deep / 200);
        foreach (BattlefieldCrossingDefinition crossing in place.Crossings)
        {
            Assert.InRange(crossing.Position.Y - place.Rivers[0].LevelMeters!.Value, 5.9f, 30);
            Assert.Contains(place.RoadEdges, edge => edge.Key == crossing.LogisticsEdgeKey);
        }
    }

    [Fact]
    public void TracksLieOnTheGroundAndStopNobody()
    {
        PlaceInfrastructure place = Cologne.Value;
        float highest = float.NegativeInfinity, lowest = float.PositiveInfinity;
        foreach (SettlementObject track in place.Tracks.Where(static item => SettlementCatalog.Models[item.Model].Name != PlaceRailways.ArchModel))
        {
            Assert.Equal("rail_track", SettlementCatalog.Models[track.Model].Name);
            float x = track.X / 1000f, z = track.Z / 1000f, bed = track.Y / 1000f + .9f - place.Ground.Height(x, z);
            (lowest, highest) = (MathF.Min(lowest, bed), MathF.Max(highest, bed));
            Assert.False(place.Ground.WaterDepth(x, z) > 0);
        }
        output.WriteLine($"{place.Tracks.Length} pieces of track, {lowest:0.00} to {highest:0.00} m above the ground");
        Assert.InRange(place.Tracks.Length, 5_000, SettlementPlan.MaximumObjects);
        Assert.InRange(lowest, -.17f, 0);
        Assert.InRange(highest, 0, .13f);
        Assert.Empty(place.CreateMap(new("test", "Test", 4096, 4096, 2), [], [], []).Settlement.Obstacles);
    }

    [Fact]
    public void ThreeArchesStandOnTheRailwayBridge()
    {
        PlaceInfrastructure place = Cologne.Value;
        SettlementObject[] arches = [.. place.Tracks.Where(static item => SettlementCatalog.Models[item.Model].Name == PlaceRailways.ArchModel)];
        Assert.Equal(3, arches.Length);
        foreach (SettlementObject arch in arches)
        {
            SolidBox box = SolidObstacles.Of(arch);
            output.WriteLine($"{arch} {box}");
            // Both feet stand on the deck, and the middle on the joint of two sections.
            foreach (float share in (ReadOnlySpan<float>)[-.99f, 0, .99f])
            {
                Vector2 point = box.Middle + box.Across * (box.Half.X * share);
                Assert.InRange(box.Bottom - place.Ground.Height(point.X, point.Y), -.6f, .6f);
            }
            Assert.Equal(2, place.Crossings.Count(crossing => Vector2.Distance(new(crossing.Position.X, crossing.Position.Z), box.Middle) < box.Half.X));
        }
    }

    [Fact]
    public void TheSameSourceGivesTheSameInfrastructureOnEverySystem()
    {
        PlaceInfrastructure first = Cologne.Value, second = PlaceInfrastructure.Create(PlaceSource.Load(Path.Combine(Root(), "assets/source/maps/cologne")));
        Assert.Equal("105c3fdfb7d54e3f6bc3b69bd234dc806b70cb0ca15ee195d5888b9fabc1b04d", first.Ground.Diagnostics.TerrainSha256);
        Assert.Equal(first.Ground.Diagnostics.TerrainSha256, second.Ground.Diagnostics.TerrainSha256);
        Assert.Equal(first.RoadEdges, second.RoadEdges);
        Assert.Equal(first.Streets, second.Streets);
        Assert.Equal(first.Tracks, second.Tracks);
    }

    internal static NavigationGrid Grid(PlaceInfrastructure place, AxisAlignedBounds[] more, int cell = 16) =>
        NavigationWorld.Build(place.Ground.Terrain, [.. place.WaterBlockers, .. more], new NavigationGridSettings { CellSizeMeters = cell, StaticObstacleClearanceMeters = .5f }).Grid;

    /// <summary>All cells that a vehicle reaches from the longest road, moving along the axes and across open corners.</summary>
    internal static HashSet<NavigationCellCoordinate> Reach(PlaceInfrastructure place, NavigationGrid grid, NavigationMovementClass movement)
    {
        NavigationCapabilities capabilities = NavigationCapabilities.For(movement);
        Assert.True(grid.TryWorldToCell(place.RoadNodes[0].Position, out NavigationCellCoordinate start));
        var reached = new HashSet<NavigationCellCoordinate> { start };
        var next = new Queue<NavigationCellCoordinate>([start]);
        while (next.TryDequeue(out NavigationCellCoordinate cell))
            foreach ((int x, int z) in (ReadOnlySpan<(int, int)>)[(1, 0), (-1, 0), (0, 1), (0, -1)])
                if (new NavigationCellCoordinate(cell.X + x, cell.Z + z) is var other && grid.IsTraversable(other, capabilities) && grid.CanCross(cell, other, capabilities) && reached.Add(other)) next.Enqueue(other);
        return reached;
    }

    internal static bool Near(NavigationGrid grid, HashSet<NavigationCellCoordinate> reached, Vector2 point) =>
        grid.TryWorldToCell(new(point.X, 0, point.Y), out NavigationCellCoordinate cell) &&
        (reached.Contains(cell) || reached.Contains(new(cell.X + 1, cell.Z)) || reached.Contains(new(cell.X - 1, cell.Z)) || reached.Contains(new(cell.X, cell.Z + 1)) || reached.Contains(new(cell.X, cell.Z - 1)));

    private static bool Inside(AxisAlignedBounds box, Vector2 point, float margin) =>
        point.X >= box.Minimum.X - margin && point.X <= box.Maximum.X + margin && point.Y >= box.Minimum.Z - margin && point.Y <= box.Maximum.Z + margin;

    /// <summary>A point every 16 m on all roads and streets.</summary>
    internal static IEnumerable<Vector2> Roads(PlaceInfrastructure place)
    {
        var nodes = place.RoadNodes.ToDictionary(static node => node.Key, static node => new Vector2(node.Position.X, node.Position.Z));
        foreach ((Vector2 a, Vector2 b) in place.RoadEdges.Select(edge => (nodes[edge.SourceNodeKey], nodes[edge.DestinationNodeKey])).Concat(place.Streets.Select(static street => (street.Start, street.End))))
        {
            int steps = Math.Max(1, (int)(Vector2.Distance(a, b) / 16));
            for (int step = 0; step <= steps; step++) yield return Vector2.Lerp(a, b, step / (float)steps);
        }
    }

    private static HashSet<string> Linked(PlaceInfrastructure place, string? without)
    {
        var links = place.RoadEdges.Where(edge => edge.Key != without).SelectMany(static edge => new[] { (edge.SourceNodeKey, edge.DestinationNodeKey), (edge.DestinationNodeKey, edge.SourceNodeKey) }).ToLookup(static link => link.Item1, static link => link.Item2);
        var seen = new HashSet<string> { place.RoadNodes[0].Key };
        var next = new Queue<string>(seen);
        while (next.TryDequeue(out string? node)) foreach (string other in links[node]) if (seen.Add(other)) next.Enqueue(other);
        return seen;
    }

    internal static string Root()
    {
        string folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "assets/source/maps"))) folder = Path.GetDirectoryName(folder)!;
        return folder;
    }
}
