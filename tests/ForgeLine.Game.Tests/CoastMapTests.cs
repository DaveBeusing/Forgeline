using System.Numerics;
using System.Text;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>A sea along one border of a generated map, with beaches, steep banks and places for harbours that are fair to both sides.</summary>
public sealed class CoastMapTests
{
    private static readonly string Assets = new('a', 64);
    private static readonly Dictionary<int, Lazy<GeneratedMapPackage>> Maps = new[] { 8, 16 }
        .ToDictionary(side => side, side => new Lazy<GeneratedMapPackage>(() => GeneratedMapCompiler.Compile(Recipe(side, 1), Assets)));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TheSameRecipeLaysTheSameCoastAndAPackageKeepsIt()
    {
        GeneratedMapPackage first = Maps[8].Value, second = GeneratedMapCompiler.Compile(Recipe(8, 1), Assets, Token);
        Assert.Equal(first.GetManifestBytes(), second.GetManifestBytes());
        Assert.Equal(0, first.Audit.ErrorCount);
        string directory = Path.Combine(Path.GetTempPath(), "forgeline-coast-" + Guid.NewGuid().ToString("N"));
        try
        {
            first.Write(directory);
            GeneratedMapPackage loaded = GeneratedMapPackage.Load(directory, Assets, first.ManifestSha256, Token);
            Assert.Equal(first.Definition.Coast!.ReachMeters, loaded.Definition.Coast!.ReachMeters);
            Assert.Equal(first.CreateComposition().Identity, loaded.CreateComposition().Identity);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void OtherMapsKnowNothingOfACoast(int rivers)
    {
        GeneratedMapPackage inland = GeneratedMapCompiler.Compile(new GeneratedMapRecipe().WithRivers(rivers), Assets, Token);
        Assert.Null(inland.Definition.Coast);
        Assert.Empty(inland.Definition.Waters);
        Assert.DoesNotContain("coast", Encoding.UTF8.GetString(inland.GetManifestBytes()), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void BothSidesHaveTheSameShoreAndEnoughPlacesForHarbours(int side)
    {
        GeneratedMapPackage package = Maps[side].Value;
        MapCoast coast = package.Definition.Coast!;
        TerrainWorld terrain = package.CreateTerrain();
        foreach (int half in (int[])[0, 1])
        {
            Assert.Equal(2, coast.Places.Count(place => place.Shore == CoastShore.Harbour && place.Side == half));
            Assert.Contains(coast.Places, place => place.Shore == CoastShore.Beach && place.Side == half);
        }
        foreach (CoastPlace place in coast.Places.Where(static place => place.Side == 0))
            Assert.Contains(coast.Places, other => other.Side == 1 && other.Shore == place.Shore && other.Position.Z == place.Position.Z && MathF.Abs(other.Position.X + place.Position.X - coast.WidthMeters) < .01f);
        Assert.Contains(Enumerable.Range(0, (int)coast.WidthMeters / 16), step => coast.BankShare(step * 16, coast.ToZ(coast.ReachAt(step * 16))) > .9f);
        Assert.Equal(side * 256 >= 4096, coast.Island is not null);
        // A harbour needs level ground at the shore and deep water before it.
        float seaward = coast.South ? 1 : -1;
        foreach (CoastPlace place in coast.Places.Where(static place => place.Shore == CoastShore.Harbour))
        {
            for (int inland = 16; inland <= 96; inland += 16)
                Assert.InRange(Height(place.Position.X, place.Position.Z - seaward * inland) - coast.LevelMeters, 1.8f, 2.2f);
            Assert.True(Height(place.Position.X, place.Position.Z + seaward * 24) < coast.LevelMeters - 4.5f);
        }

        float Height(float x, float z) => terrain.TrySampleHeight(x, z, out float height) ? height : float.NaN;
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void ArmiesLeaveTheSeaOnlyOverBeaches(int side)
    {
        GeneratedMapPackage package = Maps[side].Value;
        MapCoast coast = package.Definition.Coast!;
        NavigationWorld world = NavigationWorld.Build(package.CreateTerrain(), package.Definition.StandingObstacles, new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f });
        NavigationCapabilities[] all = [NavigationCapabilities.For(NavigationMovementClass.Infantry), NavigationCapabilities.For(NavigationMovementClass.Tracked), NavigationCapabilities.For(NavigationMovementClass.Wheeled)];
        for (float z = 8; z < coast.HeightMeters; z += 16)
            for (float x = 8; x < coast.WidthMeters; x += 16)
                if (coast.Inland(x, z) < -28) Assert.All(all, unit => Assert.False(Open(x, z, unit), $"sea at {x}, {z}"));
        float landward = coast.South ? -1 : 1;
        foreach (CoastPlace beach in coast.Places.Where(static place => place.Shore == CoastShore.Beach))
            for (float inland = 8; inland < 80; inland += 16)
                Assert.All(all, unit => Assert.True(Open(beach.Position.X, beach.Position.Z + landward * inland, unit), $"beach {inland} m inland"));
        for (float x = 8; x < coast.WidthMeters; x += 16)
            if (coast.BankShare(x, coast.ToZ(coast.ReachAt(x))) > .95f)
                Assert.Contains(Enumerable.Range(-2, 5), step => !Open(x, coast.ToZ(coast.ReachAt(x)) + step * 16, all[1]));

        bool Open(float x, float z, NavigationCapabilities unit) => world.Grid.TryWorldToCell(new(x, 0, z), out NavigationCellCoordinate cell) && world.Grid.IsTraversable(cell, unit);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void LargeShipsReachEveryHarbourAndGoAroundTheIsland(int side)
    {
        GeneratedMapPackage package = Maps[side].Value;
        MapCoast coast = package.Definition.Coast!;
        WaterMap water = WaterMap.Create(package.Definition, package.CreateTerrain())!;
        var frigate = new WaterLayer(water, new(maximumSpeed: 14, acceleration: .8f, turnRateRadiansPerSecond: .15f, lengthMeters: 95, beamMeters: 13, draftMeters: 4, heightMeters: 24));
        float seaward = coast.South ? 1 : -1;
        Vector3[] quays = [.. coast.Places.Where(static place => place.Shore == CoastShore.Harbour).Select(place => place.Position + new Vector3(0, 0, seaward * 48))];
        Assert.All(quays, quay => Assert.NotNull(frigate.FindWay(quays[0], quay)));
        // No ship reaches the border without passing open water.
        Assert.NotNull(frigate.FindWay(quays[0], new(coast.WidthMeters / 2, 0, coast.ToZ(40))));
        if (coast.Island is not { } island) return;
        Assert.False(frigate.IsOpen(coast.WidthMeters / 2, coast.ToZ(island.ReachMeters)));
        Assert.True(coast.IsIsland(coast.WidthMeters / 2, coast.ToZ(island.ReachMeters)));
        foreach (float along in (float[])[40, island.ReachMeters + island.EdgeMeters[^1] + 60])
            Assert.NotNull(frigate.FindWay(new(coast.WidthMeters / 2 - 600, 0, coast.ToZ(along)), new(coast.WidthMeters / 2 + 600, 0, coast.ToZ(along))));
    }

    [Theory]
    [InlineData(8, 2UL)]
    [InlineData(12, 3UL)]
    public void BothBasesHaveTheSameWayToTheSea(int side, ulong seed)
    {
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(Recipe(side, seed), Assets, Token);
        MapCoast coast = package.Definition.Coast!;
        NavigationWorld world = NavigationWorld.Build(package.CreateTerrain(), package.Definition.StandingObstacles, new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f });
        var finder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: world.Grid.CellCount);
        float landward = coast.South ? -1 : 1;
        foreach (CoastShore shore in (CoastShore[])[CoastShore.Beach, CoastShore.Harbour])
        {
            float[] ways = [.. package.Definition.Starts.Select(start => coast.Places.Where(place => place.Shore == shore).Min(place =>
                finder.FindPath(start.Position, place.Position + new Vector3(0, 0, landward * 40), NavigationCapabilities.For(NavigationMovementClass.Tracked)).Path?.Diagnostics.RouteLengthMeters ?? float.PositiveInfinity))];
            Assert.InRange(ways.Max() / ways.Min(), 1, 1.15f);
        }
    }

    [Fact]
    public void ACoastNeedsTheResourceFieldsAndHasNoRivers()
    {
        GeneratedMapRecipe coast = new GeneratedMapRecipe().WithRivers(2).WithCoast();
        Assert.True(coast.Coast);
        Assert.Equal(0, coast.Rivers);
        Assert.False(coast.WithRivers(1).Coast);
        Assert.Null(Record.Exception(coast.Validate));
    }

    private static GeneratedMapRecipe Recipe(int side, ulong seed)
    {
        GeneratedMapRecipe recipe = new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.CountrysideProfile }.WithSize(side, side).WithCoast();
        return recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } };
    }
}
