using System.Numerics;
using Xunit;

namespace ForgeLine.World.Tests;

public sealed class PlaceLandUseTests(ITestOutputHelper output)
{
    private static readonly Lazy<PlaceSource> s_source = new(static () => PlaceSource.Load(Path.Combine(PlaceTerrainTests.Root(), "assets/source/maps/cologne")));
    private static readonly Lazy<PlaceLandUse> s_cologne = new(static () => PlaceLandUse.Create(s_source.Value));

    [Theory]
    [InlineData("park", PlaceGround.Park)]
    [InlineData("cemetery", PlaceGround.Park)]
    [InlineData("grass", PlaceGround.Lawn)]
    [InlineData("residential", PlaceGround.Lawn)]
    [InlineData("meadow", PlaceGround.Meadow)]
    [InlineData("farmland", PlaceGround.Field)]
    [InlineData("allotments", PlaceGround.Garden)]
    [InlineData("scrub", PlaceGround.Scrub)]
    [InlineData("forest", PlaceGround.Wood)]
    [InlineData("wood", PlaceGround.Wood)]
    [InlineData("retail", PlaceGround.Paved)]
    [InlineData("plaza", PlaceGround.Paved)]
    [InlineData("parking", PlaceGround.Paved)]
    [InlineData("railway", PlaceGround.Gravel)]
    [InlineData("industrial", PlaceGround.Industrial)]
    [InlineData("sand", PlaceGround.Sand)]
    [InlineData("construction", PlaceGround.Soil)]
    [InlineData("bridge", null)]
    public void EveryLandUseHasItsGround(string name, PlaceGround? ground) => Assert.Equal(ground, PlaceLandUse.GroundOf(name));

    [Fact]
    public void EveryLandUseOfCologneIsKnown() =>
        Assert.DoesNotContain(s_source.Value.LandUse, static area => PlaceLandUse.GroundOf(area.Class) is null);

    [Fact]
    public void AlmostTheWholeMapHasALandUseFromTheDataOrARule()
    {
        var grounds = new Dictionary<PlaceGround, int>();
        var origins = new int[3];
        int all = 0;
        for (int z = 2; z < s_source.Value.EdgeMeters; z += 4)
            for (int x = 2; x < s_source.Value.EdgeMeters; x += 4, all++)
            {
                PlaceGround ground = s_cologne.Value.At(x, z);
                PlaceGroundOrigin origin = s_cologne.Value.OriginAt(x, z);
                grounds[ground] = grounds.GetValueOrDefault(ground) + 1;
                origins[(int)origin]++;
                // A gap is no hole: it keeps the ground of the climate.
                Assert.Equal(origin == PlaceGroundOrigin.Gap, ground == PlaceGround.Open);
            }
        output.WriteLine($"data {origins[0] * 100.0 / all:0.0} %, rules {origins[1] * 100.0 / all:0.0} %, gaps {origins[2] * 100.0 / all:0.0} %");
        foreach ((PlaceGround ground, int count) in grounds.OrderByDescending(static item => item.Value)) output.WriteLine($"{ground} {count * 100.0 / all:0.0} %");
        output.WriteLine($"woods {s_cologne.Value.Woods.CellCount * 64 / 10_000.0:0.0} ha");
        Assert.True(origins[2] <= all * .05);
    }

    [Fact]
    public void TheSameSourceGivesTheSameLandUse()
    {
        PlaceLandUse second = PlaceLandUse.Create(s_source.Value);
        Assert.Equal(s_cologne.Value.Woods.Sha256, second.Woods.Sha256);
        for (int z = -500; z < 4600; z += 12)
            for (int x = -500; x < 4600; x += 12) Assert.Equal(s_cologne.Value.At(x, z), second.At(x, z));
    }

    [Fact]
    public void WoodsHideWhatIsBehindThemAndProtectInfantry()
    {
        var cells = new bool[100];
        for (int row = 3; row < 6; row++) for (int column = 4; column < 7; column++) cells[row * 10 + column] = true;
        var woods = new WoodMap(10, cells);
        var areas = new TacticalAreaSet([], woods);
        Assert.True(areas.BlocksVisual(new(10, 0, 36), new(70, 0, 36)));
        Assert.True(areas.BlocksVisual(new(70, 0, 36), new(10, 0, 36)));
        Assert.True(areas.BlocksVisual(new(5, 0, 5), new(70, 0, 70)));
        Assert.False(areas.BlocksVisual(new(10, 0, 20), new(70, 0, 20)));
        Assert.False(areas.BlocksVisual(new(5, 0, 60), new(30, 0, 5)));
        // Units close to each other see each other among the trees.
        Assert.False(areas.BlocksVisual(new(34, 0, 36), new(50, 0, 36)));
        Assert.Equal(WoodMap.Key, areas.VisualScreenAt(new(33, 0, 25)));
        Assert.Equal(string.Empty, areas.VisualScreenAt(new(31, 0, 25)));
        Assert.Equal(.75, areas.ProtectionAt(new(33, 0, 25)).DamageMultiplier);
        Assert.Equal(1, areas.ProtectionAt(new(31, 0, 25)).DamageMultiplier);
        Assert.Equal("WOOD", new CoverMap(areas).NameOf(WoodMap.Key));
        Assert.True(woods.IsNear(25, 30, 8));
        Assert.False(woods.IsNear(20, 30, 8));
    }

    [Fact]
    public void ALineThatStepsFromCellToCellAgreesWithManyPoints()
    {
        WoodMap woods = s_cologne.Value.Woods;
        var random = new Random(5);
        int crossed = 0;
        for (int line = 0; line < 20_000; line++)
        {
            Vector3 start = new(random.NextSingle() * 4096, 0, random.NextSingle() * 4096), end = start + new Vector3(random.NextSingle() * 600 - 300, 0, random.NextSingle() * 600 - 300);
            bool touches = false;
            for (int point = 0; point <= 600 && !touches; point++) { Vector3 at = Vector3.Lerp(start, end, point / 600f); touches = woods.Contains(at.X, at.Z); }
            bool found = woods.Crosses(start, end);
            // Points every meter can miss a corner, but the steps miss nothing.
            if (touches) { Assert.True(found); crossed++; }
            else if (found) Assert.Contains(Enumerable.Range(0, 60_001), point => { Vector3 at = Vector3.Lerp(start, end, point / 60_000f); return woods.IsNear(at.X, at.Z, .01f); });
        }
        Assert.InRange(crossed, 100, 19_000);
    }
}
