using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Roads, bridges and waters of Cologne look the way the simulation uses them.</summary>
public sealed class PlacePictureTests(ITestOutputHelper output)
{
    private static readonly Lazy<(BattlefieldDefinition Map, PlaceTerrainOutput Ground)> s_cologne = new(Create);

    [Fact]
    public void WaterFillsTheRealShapesAndRunsBelowTheDecks()
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = s_cologne.Value;
        MapWater water = MapWater.Create(map, ground.Terrain)!;
        water.Validate();
        int wet = 0, dry = 0, flooded = 0;
        for (float z = 4; z < 4096; z += 16)
            for (float x = 4; x < 4096; x += 16)
            {
                if (ground.WaterDepth(x, z) > 1) { if (water.Depth(x, z) > .5f) wet++; else dry++; }
                else if (ground.WaterDepth(x, z) == 0 && !NearWater(ground, x, z) && water.Depth(x, z) > 0 && !NearDeck(map, x, z)) flooded++;
            }
        output.WriteLine($"{wet} wet, {dry} dry, {flooded} flooded");
        Assert.InRange(dry, 0, wet / 200);
        Assert.Equal(0, flooded);
        // The simulation has the height of the deck there, so the water beside it tells where a section stands in the river.
        BattlefieldCrossingDefinition[] sections = [.. map.Crossings.Where(crossing => ground.WaterDepth(crossing.Position.X, crossing.Position.Z - 48) > 1 && ground.WaterDepth(crossing.Position.X, crossing.Position.Z + 48) > 1)];
        Assert.InRange(sections.Length, 15, map.Crossings.Count);
        foreach (BattlefieldCrossingDefinition section in sections)
        {
            Assert.True(water.Depth(section.Position.X, section.Position.Z) > .5f, $"{section.Key}: {water.Depth(section.Position.X, section.Position.Z):0.00}");
            Assert.True(water.SurfaceHeight(section.Position.X, section.Position.Z) < section.Position.Y - 5);
        }
    }

    [Fact]
    public void WatersThatTouchShowOneSurface()
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = s_cologne.Value;
        PlaceWaterSheet sheet = MapWater.Create(map, ground.Terrain)!.Sheet!;
        int touching = 0;
        for (int z = 0; z < 4096; z += 4)
            for (int x = 0; x < 4088; x += 4)
            {
                if (sheet.Level(x, z) is not { } here || sheet.Level(x + 4, z) is not { } beside) continue;
                touching++;
                Assert.False(MathF.Abs(here - beside) is > 0 and < 1, $"crack of {here - beside:0.00} m at {x}, {z}");
            }
        Assert.True(touching > 10_000);
    }

    [Fact]
    public void DecksMeetEndToEndOnPiersThatReachTheBed()
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = s_cologne.Value;
        CrossingVisualLayout layout = CrossingVisualLayout.Create(map, ground.Terrain);
        MapWater water = MapWater.Create(map, ground.Terrain)!;
        Assert.Equal(map.Crossings.Count, layout.Crossings.Count);
        foreach (var bridge in map.Crossings.GroupBy(static crossing => crossing.Key[..crossing.Key.LastIndexOf('.')]))
        {
            RenderTransform[] decks = [.. bridge.Select(section => layout.Crossings[section.Key])];
            for (int i = 1; i < decks.Length; i++) Assert.InRange(Vector3.Distance(End(decks[i - 1], .5f), End(decks[i], -.5f)), 0, .1f);
        }
        Assert.NotEmpty(layout.Approaches);
        foreach (RenderInstance pier in layout.Approaches)
        {
            Assert.True(water.Ground.TrySampleHeight(pier.Transform.Position.X, pier.Transform.Position.Z, out float bed));
            Assert.True(bed < water.SurfaceHeight(pier.Transform.Position.X, pier.Transform.Position.Z), $"pier on {bed}");
            // The visible slab of the model is 0.08 high.
            Assert.True(pier.Transform.Scale.Y * .08f > 5);
        }

        static Vector3 End(RenderTransform deck, float share) => deck.Position + Vector3.Transform(Vector3.UnitZ, deck.Rotation) * (deck.Scale.Z * share);
    }

    [Fact]
    public void RoadsFollowTheirRealLinesWithRoundCorners()
    {
        (BattlefieldDefinition map, _) = s_cologne.Value;
        RoadVisualNetwork network = RoadVisualNetwork.Create(map)!;
        var links = map.RoadEdges.Select(edge => (A: Node(edge.SourceNodeKey), B: Node(edge.DestinationNodeKey))).ToArray();
        float farthest = 0;
        foreach (Vector2[] road in network.Roads)
        {
            for (int i = 2; i < road.Length; i++)
                foreach (Vector2 point in (ReadOnlySpan<Vector2>)[road[i - 1], (road[i - 1] + road[i]) / 2])
                    farthest = MathF.Max(farthest, links.Min(link => RoadVisualNetwork.DistanceToSegment(point, link.A, link.B)));
        }
        output.WriteLine($"{network.Roads.Count} roads, at most {farthest:0.0} m from their links");
        Assert.InRange(farthest, 0, RoadVisualNetwork.LargestShiftMeters);

        Vector2 Node(string key) => map.RoadNodes.First(node => node.Key == key).Position is var place ? new(place.X, place.Z) : default;
    }

    [Fact]
    public void TheMapShowsTheRhineAndItsHarboursButNotTheLand()
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = s_cologne.Value;
        MapWater water = MapWater.Create(map, ground.Terrain)!;
        MapChartSheet sheet = MapChart.Create(map, water.Ground, water.Reaches, null).Detail;
        int river = 0, blue = 0, wrong = 0;
        for (int row = 2; row < sheet.Height - 2; row += 8)
            for (int column = 2; column < sheet.Width - 2; column += 8)
            {
                float x = (column + .5f) * 4096 / sheet.Width, z = (row + .5f) * 4096 / sheet.Height;
                int pixel = (row * sheet.Width + column) * 4;
                bool isBlue = sheet.Pixels[pixel + 2] > sheet.Pixels[pixel] + 50;
                if (ground.WaterDepth(x, z) > 2 && !NearDeck(map, x, z)) { river++; if (isBlue) blue++; }
                else if (isBlue && ground.WaterDepth(x, z) == 0 && !NearWater(ground, x, z) && !NearDeck(map, x, z)) wrong++;
            }
        output.WriteLine($"{blue} of {river} pixels in the water are blue, {wrong} on land");
        Assert.InRange(blue, river * 97 / 100, river);
        Assert.Equal(0, wrong);
        // Every deck crosses the water as a road.
        Assert.All(map.Crossings, crossing =>
        {
            int pixel = ((int)(crossing.Position.Z * sheet.Height / 4096) * sheet.Width + (int)(crossing.Position.X * sheet.Width / 4096)) * 4;
            Assert.True(sheet.Pixels[pixel] > 150, $"{crossing.Key} is missing on the map");
        });
    }

    [Fact]
    public void TheMeshOfTheWaterCoversAllWatersAndGoesOnBeyondTheBorder()
    {
        (BattlefieldDefinition map, PlaceTerrainOutput ground) = s_cologne.Value;
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(map, ground.Terrain, place: ground).WithSurroundings(ground.Terrain);
        var mesh = new WaterSurfaceMesh(profile.Water!, Vector3.Normalize(new(.4f, .8f, .3f)), profile.Surroundings);
        output.WriteLine($"{mesh.Vertices.Length} vertices, {mesh.Indices.Length / 3} triangles, {mesh.Parts.Length} parts");
        Assert.Contains(mesh.Vertices, vertex => vertex.Place.Z < -500);
        Assert.Contains(mesh.Vertices, vertex => vertex.Place.Z > 4096 + 500);
        Assert.All(map.Waters, area => Assert.Contains(mesh.Vertices, vertex => MathF.Abs(vertex.Place.X - area.Outline[0] / 10f) < 24 && MathF.Abs(vertex.Place.Z - area.Outline[1] / 10f) < 24 || area.Outline[0] < 0 || area.Outline[1] < 0 || area.Outline[0] > 40960 || area.Outline[1] > 40960));
    }

    private static bool NearDeck(BattlefieldDefinition map, float x, float z) => map.Crossings.Any(crossing => Vector2.Distance(new(crossing.Position.X, crossing.Position.Z), new(x, z)) < 60);

    private static bool NearWater(PlaceTerrainOutput ground, float x, float z)
    {
        for (int row = -16; row <= 16; row += 4)
            for (int column = -16; column <= 16; column += 4) if (ground.WaterDepth(Math.Clamp(x + column, 0, 4096), Math.Clamp(z + row, 0, 4096)) > 0) return true;
        return false;
    }

    private static (BattlefieldDefinition, PlaceTerrainOutput) Create()
    {
        string folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "assets/source/maps"))) folder = Path.GetDirectoryName(folder)!;
        PlaceInfrastructure place = PlaceInfrastructure.Create(PlaceSource.Load(Path.Combine(folder, "assets/source/maps/cologne")));
        return (place.CreateMap(new("test.cologne", "Cologne", 4096, 4096, 2), [], [], []), place.Ground);
    }
}
