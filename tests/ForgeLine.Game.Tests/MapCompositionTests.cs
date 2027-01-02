using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class MapCompositionTests
{
    private static readonly string Assets = new('a', 64);
    private static readonly GeneratedMapRecipe Plain = new() { SettlementProfileId = SettlementGenerator.CountrysideProfile };
    private static readonly GeneratedMapRecipe Composed = Plain with { CompositionProfileId = MapCompositionProfiles.Strongholds };
    private static readonly Lazy<(GeneratedMapPackage Before, GeneratedMapPackage After)> Maps = new(() =>
        (GeneratedMapCompiler.Compile(Plain, Assets), GeneratedMapCompiler.Compile(Composed, Assets)));

    [Fact]
    public void EverySideOfAStrongholdGetsACoveredWayAndTheGroundOpensBetweenThem()
    {
        var before = Measure(Maps.Value.Before);
        var after = Measure(Maps.Value.After);
        Assert.Equal(1, after.CoveredApproachShare);
        Assert.True(before.CoveredApproachShare < .5);
        Assert.True(after.CoverSpots > before.CoverSpots);
        Assert.All(after.Sides, side => Assert.InRange(side.OpenShare, .4, .85));
        Assert.True(after.Landmarks > before.Landmarks);
        Assert.True(after.LandmarkDistanceMeters < before.LandmarkDistanceMeters);
    }

    [Fact]
    public void BothSidesOfferTheSameCover()
    {
        var sides = Measure(Maps.Value.After).Sides;
        Assert.Equal(2, sides.Count);
        Assert.InRange(sides[0].CoverDistanceMeters / sides[1].CoverDistanceMeters, .9, 1.1);
        Assert.InRange(sides[0].OpenShare / sides[1].OpenShare, .9, 1.1);
    }

    [Theory]
    [InlineData(SettledBattlefields.CentralDivideKey, SettledBattlefields.ComposedCentralDivideKey)]
    [InlineData(SettledBattlefields.SplitBasinKey, SettledBattlefields.ComposedSplitBasinKey)]
    [InlineData(SettledBattlefields.CentralDivideKey, SettledBattlefields.FieldsCentralDivideKey)]
    [InlineData(SettledBattlefields.SplitBasinKey, SettledBattlefields.FieldsSplitBasinKey)]
    public void TheFixedMapsFollowTheSameRules(string replaced, string key)
    {
        var before = Measure(replaced);
        var after = Measure(key);
        TestContext.Current.TestOutputHelper?.WriteLine($"{before} {string.Join(' ', before.Sides)} {before.CoveredApproachShare:F2}\n{after} {string.Join(' ', after.Sides)} {after.CoveredApproachShare:F2}\n{string.Join('\n', after.Approaches.Where(a => !a.IsReserved && !(a.LargestGapMeters <= MapComposition.LargestGapMeters)))}");
        Assert.Equal(1, after.CoveredApproachShare);
        Assert.True(after.Landmarks > before.Landmarks);
        Assert.InRange(after.Sides[0].CoverDistanceMeters / after.Sides[1].CoverDistanceMeters, .9, 1.1);
        Assert.InRange(after.Sides[0].OpenShare / after.Sides[1].OpenShare, .9, 1.1);
        Assert.True(SettledBattlefields.IsReplaced(replaced) && SettledBattlefields.IsReplaced(key) == key is SettledBattlefields.ComposedCentralDivideKey or SettledBattlefields.ComposedSplitBasinKey);

        static MapCompositionReport Measure(string scenario)
        {
            var composition = ScenarioRegistry.Default.Resolve(scenario);
            return MapComposition.Measure(composition.Battlefield, composition.CreateTerrain(composition.Battlefield), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void TheSameRecipeGivesTheSameMapAndPassesTheAudit()
    {
        var first = Maps.Value.After;
        var second = GeneratedMapCompiler.Compile(Composed, Assets, TestContext.Current.CancellationToken);
        Assert.Equal(first.GetManifestBytes(), second.GetManifestBytes());
        Assert.Equal(0, first.Audit.ErrorCount);
        Assert.Equal(0, first.Audit.WarningCount);
    }

    [Fact]
    public void OldPositionsProtectToAllSidesAndStopNoVehicle()
    {
        var map = Maps.Value.After.Definition;
        ushort trench = SettlementCatalog.IndexOf("old_trench"), crater = SettlementCatalog.IndexOf("old_crater");
        Assert.True(map.Settlement.Objects.Count(o => o.Model == trench) >= map.Sites.Count);
        Assert.True(map.Settlement.Objects.Count(o => o.Model == crater) >= map.Sites.Count);
        var terrain = Maps.Value.After.CreateTerrain();
        int index = map.Settlement.Objects.ToList().FindIndex(o => o.Model == trench);
        var spots = DerivedCover.Of(map.Settlement.Objects, index, CoverKind.Trench, terrain, null, null);
        Assert.Equal(2, spots.Length);
        Assert.All(spots, spot => Assert.True(spot.ProtectsAllAround && !spot.IsHeavy));
        var place = SolidObstacles.Of(map.Settlement.Objects[index]).Middle;
        Assert.DoesNotContain(map.StaticNavigationObstacles, box =>
            place.X > box.Minimum.X && place.X < box.Maximum.X && place.Y > box.Minimum.Z && place.Y < box.Maximum.Z);
    }

    [Fact]
    public void MapsWithoutACompositionKeepTheirIdentity()
    {
        Assert.DoesNotContain("CompositionProfileId", System.Text.Encoding.UTF8.GetString(Maps.Value.Before.GetManifestBytes()), StringComparison.Ordinal);
        Assert.NotEqual(Maps.Value.Before.CompositionKey, Maps.Value.After.CompositionKey);
        Assert.Throws<InvalidDataException>(() => (Plain with { CompositionProfileId = "composition.other.v1" }).Validate());
        // Without places there is nothing to arrange.
        Assert.Throws<InvalidDataException>(() => (Composed with { SettlementProfileId = null }).Validate());
    }

    private static MapCompositionReport Measure(GeneratedMapPackage map) =>
        MapComposition.Measure(map.Definition, map.CreateTerrain(), TestContext.Current.CancellationToken);
}
