using System.Numerics;
using ForgeLine.Core;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Which waters of the real and the generated maps ships can use. docs/ShipMovement.md lists the same numbers.</summary>
public sealed class WaterMapTests(ITestOutputHelper output)
{
    private static readonly ShipMovement Boat = ShipMovementTests.Boat;
    // A large ship that fits below the bridges, and a deep and tall one.
    private static readonly ShipMovement Landing = new(maximumSpeed: 10, acceleration: 1, turnRateRadiansPerSecond: .3f, lengthMeters: 42, beamMeters: 10, draftMeters: 1.5f, heightMeters: 8);
    private static readonly ShipMovement Frigate = new(maximumSpeed: 14, acceleration: .8f, turnRateRadiansPerSecond: .15f, lengthMeters: 95, beamMeters: 13, draftMeters: 4, heightMeters: 24);

    [Theory]
    [InlineData("cologne", 151, 145, 43, 360)]
    [InlineData("ruhrort", 146, 130, 39, 350)]
    [InlineData("rur-reservoir", 227, 219, 195, 750)]
    public void LargestWatersOfRealPlacesCarryShipsOfEverySize(string id, int boat, int landing, int frigate, int width)
    {
        RealPlace place = RealPlaces.All.Single(place => place.Id == id);
        PlacePackage package = PlacePackage.FromFile(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "maps", id + PlacePackage.Extension)), place.Sha256);
        WaterMap water = WaterMap.Create(package.Map, package.Ground.Terrain)!;
        WaterLayer[] layers = [.. new[] { Boat, Landing, Frigate }.Select(ship => new WaterLayer(water, ship))];
        // Small ships pass below the bridges, so one water reaches over the whole map. The bridges divide it for tall ones.
        int[] largest = [.. layers.Select(layer => layer.AreaSizes[0] * WaterMap.CellMeters * WaterMap.CellMeters / 10000)];
        output.WriteLine($"{id}: {string.Join(", ", largest)} ha, {layers[0].WidestClearance * 2:F0} m wide, {water.Bridges.Count} parts of bridges");
        Assert.InRange(largest[0], boat - 3, boat + 3);
        Assert.InRange(largest[1], landing - 3, landing + 3);
        Assert.InRange(largest[2], frigate - 3, frigate + 3);
        Assert.InRange(layers[0].WidestClearance * 2, width, width + 50);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GeneratedRiversCarrySmallShipsBelowTheirBridgesUpToTheFord(int rivers)
    {
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(new GeneratedMapRecipe().WithRivers(rivers), new('a', 64), TestContext.Current.CancellationToken);
        BattlefieldDefinition map = package.Definition;
        WaterMap water = WaterMap.Create(map, package.CreateTerrain())!;
        foreach (ShipMovement ship in (ShipMovement[])[Boat, Landing])
        {
            var layer = new WaterLayer(water, ship);
            Assert.Equal(2 * rivers, layer.AreaSizes.Count);
            foreach (BattlefieldCrossingDefinition crossing in map.Crossings)
            {
                Vector3 middle = (crossing.PassageBounds.Minimum + crossing.PassageBounds.Maximum) / 2;
                MapRiver river = map.Rivers.MinBy(river => MathF.Abs(river.At(middle.Z).X - middle.X))!;
                Vector3 before = On(river, middle.Z - 150), behind = On(river, middle.Z + 150);
                bool passes = layer.FindWay(before, behind) is not null;
                Assert.Equal(water.Bridges.ContainsKey(crossing.Key), passes);
                if (!passes) continue;
                layer.Close([crossing.Key]);
                Assert.Null(layer.FindWay(before, behind));
                layer.Close([]);
            }
        }
        Assert.Equal(2 * rivers, water.Bridges.Count);
        Assert.Equal(0, new WaterLayer(water, Frigate).SailableCells);

        static Vector3 On(MapRiver river, float z) => new(river.At(z).X, 0, z);
    }

    [Fact]
    public void MapsWithoutWaterHaveNoWaterMap()
    {
        GeneratedMapPackage dry = GeneratedMapCompiler.Compile(new(), new('a', 64), TestContext.Current.CancellationToken);
        Assert.Null(WaterMap.Create(dry.Definition, dry.CreateTerrain()));
    }
}
