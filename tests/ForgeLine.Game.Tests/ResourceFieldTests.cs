using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Resource fields: how much lies on a map of a size, where it lies, and that both sides have the same chance.</summary>
public sealed class ResourceFieldTests(ITestOutputHelper output)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(2048, 30, 12, 5500, 2, 1)]
    [InlineData(3072, 45, 18, 8100, 3, 2)]
    [InlineData(4096, 60, 24, 10800, 4, 2)]
    [InlineData(5120, 67.5, 27, 12200, 4, 2)]
    [InlineData(6144, 75, 30, 13500, 5, 3)]
    [InlineData(8192, 90, 36, 16200, 6, 4)]
    public void AmountsGrowWithTheMap(float width, double target, double start, double ore, int contested, int rare)
    {
        DepositPlan plan = DepositPlan.For(width);
        Assert.Equal((target, start, contested, rare), (plan.TargetMinutes, plan.StartMinutes, plan.ContestedFields, plan.RareFields));
        Assert.Equal(ore, plan.Quantity(0), 100.0);
        // At the full rate of an extractor the deposits of a base last as long as the opening should.
        for (int type = 0; type < 3; type++) Assert.InRange(plan.Quantity(type) / DepositPlan.Rate(type, false) / 60 / start, .8, 1.2);
        foreach (bool middle in new[] { true, false })
        {
            var slots = plan.Slots(middle);
            // Nothing is lost where two fields share the amount of the middle one.
            Assert.Equal(contested, slots.Where(slot => !slot.Rare).Sum(slot => slot.Share), 1e-9);
            Assert.Equal(rare, slots.Where(slot => slot.Rare).Sum(slot => slot.Share), 1e-9);
            Assert.Equal(slots.Length, slots.Select(slot => Math.Round(slot.Along, 6)).Distinct().Count());
            if (!middle) Assert.DoesNotContain(slots, slot => slot.Along == 0);
        }
    }

    public static TheoryData<int, int, bool, ulong> GeneratedMaps => new()
    {
        { 8, 0, false, 3 }, { 12, 0, false, 17 }, { 16, 0, false, 4 }, { 24, 0, false, 5 }, { 12, 1, false, 6 }, { 16, 2, false, 7 }, { 12, 0, true, 8 }, { 24, 1, true, 9 }
    };

    [Theory]
    [MemberData(nameof(GeneratedMaps))]
    public void GeneratedMapsHaveFairFieldsWithRoomToBuild(int side, int rivers, bool corners, ulong seed)
    {
        GeneratedMapRecipe recipe = new GeneratedMapRecipe().WithSize(side, side).WithRivers(rivers).WithCornerStarts(corners).WithFields();
        WorldGenerationRecipe grid = recipe.Terrain.Generation with { Seed = seed };
        (recipe with { Terrain = recipe.Terrain with { Generation = grid } }).Validate();
        ProceduralStrategicLayoutResult result = ProceduralStrategicLayoutGenerator.Generate(ProceduralTerrainFactory.Create(recipe.Terrain with { Generation = grid }).Terrain, grid, cancellationToken: Token);
        Assert.True(result.Succeeded, string.Join("; ", result.Attempts.Select(attempt => attempt.Message)));
        BattlefieldDefinition map = result.Layout!.Definition;
        DepositPlan plan = DepositPlan.For(map.Metadata.WidthMeters);
        Assert.Equal(DepositPlan.ContestedAmount * plan.ContestedFields * plan.Quantity(0), map.Resources.Where(r => r.Contested && r.ResourceId == ResourceIds.FerrousOre).Sum(r => r.TotalQuantity), 400.0);
        Assert.Equal(DepositPlan.RareAmount * plan.RareFields, map.Resources.Where(r => r.ResourceId == ResourceIds.RareElements).Sum(r => r.TotalQuantity), 400.0);
        foreach (BattlefieldStartPosition start in map.Starts)
        {
            // Reserves behind the base count as a part of its amount.
            double own = map.Resources.Where(r => !r.Contested && r.ResourceId == ResourceIds.FerrousOre && (r.Center.X < map.Metadata.WidthMeters / 2) == (start.Position.X < map.Metadata.WidthMeters / 2)).Sum(r => r.TotalQuantity);
            Assert.Equal(plan.Quantity(0), own, 200.0);
        }
        AssertFields(map, result.Layout.Terrain);
        Assert.Null(ProceduralStrategicLayoutGenerator.FindFieldFault(map, result.Layout.Audit));
        // Every field has a road.
        Assert.All(map.Sites.Where(static site => ProceduralStrategicLayoutGenerator.IsField(site)), site => Assert.Contains(map.RoadNodes, node => Vector3.Distance(node.Position with { Y = 0 }, site.Position with { Y = 0 }) < 17));
    }

    [Theory]
    [InlineData(SettledBattlefields.FieldsCentralDivideKey, 4, 2)]
    [InlineData(SettledBattlefields.FieldsSplitBasinKey, 2, 2)]
    public void TheDrawnMapsHaveFairFields(string key, int contested, int rare)
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(key);
        BattlefieldDefinition map = composition.Battlefield;
        TerrainWorld terrain = composition.CreateTerrain(map);
        AssertFields(map, terrain);
        Assert.Equal(contested * 3, map.Resources.Count(r => r.Contested && r.ResourceId != ResourceIds.RareElements));
        Assert.Equal(rare, map.Resources.Count(r => r.ResourceId == ResourceIds.RareElements));
        StrategicMapAuditReport audit = StrategicMapAudit.Analyze(map, terrain, cancellationToken: Token);
        Assert.Equal(0, audit.ErrorCount);
        Assert.Null(ProceduralStrategicLayoutGenerator.FindFieldFault(map, audit));
        // Without a crossing the ridge divides the map. Nothing else is worth a warning.
        Assert.All(audit.Diagnostics, found => Assert.Equal("AllCrossingsClosed", found.State));
        Assert.Equal(SettledBattlefields.Create(key).Resources, map.Resources);
        Assert.Equal(SettledBattlefields.Create(key).Sites, map.Sites);
    }

    [Theory]
    [InlineData(SettledBattlefields.FieldsSplitBasinKey)]
    [InlineData(SettledBattlefields.FieldsCentralDivideKey)]
    [InlineData("place.cologne.v2")]
    [InlineData("place.ruhrort.v2")]
    [InlineData("place.rur-reservoir.v2")]
    public void AFieldHasRoomForADepotExtractorsAndTwoDefences(string key)
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 7, composition: ScenarioRegistry.Default.Resolve(key)), Token);
        BattlefieldDefinition map = match.Battlefield;
        foreach (BattlefieldSiteDefinition yard in map.Sites.Where(static site => ProceduralStrategicLayoutGenerator.IsField(site)))
        {
            BattlefieldStartPosition start = map.Starts.MinBy(start => Vector3.Distance(start.Position, yard.Position));
            Assert.True(Fits(BuildingIds.SupplyDepot, yard.Position));
            Assert.True(Fits(BuildingIds.WeaponPosition, yard.Position + new Vector3(-32, 0, 0)) && Fits(BuildingIds.WeaponPosition, yard.Position + new Vector3(32, 0, 0)));
            foreach (BattlefieldResourceDepositDefinition deposit in Deposits(map, yard)) Assert.True(Fits(BuildingIds.Extractor, deposit.Center), deposit.Key);

            bool Fits(BuildingId id, Vector3 middle)
            {
                string reason = "";
                for (int x = -16; x <= 16; x += 2)
                    for (int z = -16; z <= 16; z += 2)
                    {
                        BuildingPlacementResult placed = match.Services.BuildingPlacement.Evaluate(match.Simulation.Entities, start.Player, id, middle + new Vector3(x, 0, z), BuildingOrientation.North, playerGrid: true);
                        if (placed.IsValid) return true;
                        reason = placed.ToString();
                    }
                output.WriteLine($"{yard.Key} {id}: {reason}");
                return false;
            }
        }
    }

    private static IEnumerable<BattlefieldResourceDepositDefinition> Deposits(BattlefieldDefinition map, BattlefieldSiteDefinition yard) =>
        map.Resources.Where(deposit => deposit.Key.StartsWith(yard.Key[ProceduralStrategicLayoutGenerator.FieldPrefix.Length..] + ".", StringComparison.Ordinal));

    /// <summary>Each field is complete, lies on level ground, overlaps nothing and belongs to one sector.</summary>
    internal static void AssertFields(BattlefieldDefinition map, TerrainWorld terrain, bool level = true)
    {
        BattlefieldSiteDefinition[] yards = [.. map.Sites.Where(static site => ProceduralStrategicLayoutGenerator.IsField(site))];
        Assert.Contains(yards, yard => Deposits(map, yard).Count() == 3);
        Assert.Contains(yards, yard => Deposits(map, yard).Any(deposit => deposit.ResourceId == ResourceIds.RareElements));
        Assert.Equal(map.Resources.Count(deposit => deposit.Contested), yards.Sum(yard => Deposits(map, yard).Count()));
        BattlefieldSectors sectors = BattlefieldSectors.Create(map, terrain.WorldBounds);
        var taken = new HashSet<int>();
        foreach (BattlefieldSiteDefinition yard in yards)
        {
            BattlefieldResourceDepositDefinition[] deposits = [.. Deposits(map, yard)];
            Vector3[] lots = [yard.Position, .. deposits.Select(deposit => deposit.Center)];
            if (deposits.Length > 1) Assert.Equal(DepositPlan.Vital, deposits.Select(deposit => deposit.ResourceId).Order());
            // On a real place the ground is as it is. There the placement of the buildings decides.
            if (level) Assert.All(lots, lot => Assert.True(ProceduralStrategicLayoutGenerator.IsSuitableConstructionFootprint(terrain, new(new(lot.X - 48, -64, lot.Z - 48), new(lot.X + 48, 128, lot.Z + 48))), $"{yard.Key} at {lot}"));
            for (int a = 0; a < lots.Length; a++)
                for (int b = 0; b < a; b++) Assert.True(Math.Max(Math.Abs(lots[a].X - lots[b].X), Math.Abs(lots[a].Z - lots[b].Z)) >= 96, yard.Key);
            int sector = Assert.Single(lots.Select(lot => sectors.Find(lot.X, lot.Z)).Distinct());
            Assert.True(taken.Add(sector), yard.Key);
            Assert.EndsWith("Field", sectors.Sectors[sector].Name.TrimEnd(' ', '2', '3', '4', '5'), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OlderRecipesKeepTheirDeposits()
    {
        var old = new GeneratedMapRecipe();
        Assert.Equal(ProceduralStrategicLayoutGenerator.RulesProfile, old.Terrain.Generation.RulesProfileId);
        BattlefieldDefinition before = GeneratedMapCompiler.Compile(old, new string('a', 64), Token).Definition, after = GeneratedMapCompiler.Compile(old.WithFields(), new string('a', 64), Token).Definition;
        Assert.DoesNotContain(before.Sites, static site => ProceduralStrategicLayoutGenerator.IsField(site));
        Assert.Equal(5500, before.Resources.First(r => r.ResourceId == ResourceIds.FerrousOre).TotalQuantity);
        Assert.Contains(after.Sites, static site => ProceduralStrategicLayoutGenerator.IsField(site));
    }
}
