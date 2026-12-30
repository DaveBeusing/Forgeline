using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class DerivedCoverTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly CoverSpot Wall = new(new(20, 0, 20), Vector2.UnitX, CoverKind.Wall, 2);

    [Fact]
    public void AWallOnlyProtectsAgainstFireFromItsOwnSide()
    {
        var cover = new CoverMap(TacticalAreaSet.Empty);
        cover.SetSpots((1, 0), [Wall]);
        Assert.Equal(.55, cover.ProtectionAt(Wall.Position, -Vector3.UnitX).DamageMultiplier);
        Assert.Equal(1, cover.ProtectionAt(Wall.Position, Vector3.UnitX).DamageMultiplier);
        Assert.Equal(1, cover.ProtectionAt(Wall.Position, Vector3.UnitZ).DamageMultiplier);
        // 60 degrees to each side, whatever the height and the speed of the shot.
        Assert.Equal(.55, cover.ProtectionAt(Wall.Position, 300 * new Vector3(-MathF.Cos(1.03f), .1f, MathF.Sin(1.03f))).DamageMultiplier);
        Assert.Equal(1, cover.ProtectionAt(Wall.Position, 300 * new Vector3(-MathF.Cos(1.07f), .1f, MathF.Sin(1.07f))).DamageMultiplier);
        Assert.Equal(1, cover.ProtectionAt(Wall.Position + new Vector3(0, 0, 3.3f), -Vector3.UnitX).DamageMultiplier);
        Assert.Equal("WALL", cover.NameOf(cover.ProtectionAt(Wall.Position).AreaKey));
        // A wall is no roof.
        Assert.Equal(1, cover.FragmentMultiplierAt(Wall.Position));
    }

    [Fact]
    public void TheStrongestCoverCountsAndNothingAddsUp()
    {
        var cover = new CoverMap(TacticalAreaSet.Empty);
        CoverSpot hedge = Wall with { Kind = CoverKind.Hedge }, crater = new(Wall.Position, Vector2.Zero, CoverKind.Crater, 1);
        cover.SetSpots((1, 0), [Wall]);
        cover.SetSpots((1, 1), [hedge]);
        cover.SetSpots((5, 0), [crater]);
        cover.SetBuilt([new(new(new(18, -1, 18), new(22, 1, 22)), .6)]);
        Assert.Equal(.55, cover.ProtectionAt(Wall.Position, -Vector3.UnitX).DamageMultiplier);
        Assert.Equal(.6, cover.ProtectionAt(Wall.Position, Vector3.UnitX).DamageMultiplier);
        Assert.Equal(.6, cover.FragmentMultiplierAt(Wall.Position));
        cover.SetBuilt([]);
        Assert.Equal(.75, cover.ProtectionAt(Wall.Position, Vector3.UnitX).DamageMultiplier);
        Assert.Equal(.75, cover.FragmentMultiplierAt(Wall.Position));

        CoverMap before = cover.Freeze();
        cover.SetSpots((1, 0), []);
        Assert.Equal(.75, cover.ProtectionAt(Wall.Position, -Vector3.UnitX).DamageMultiplier);
        Assert.Equal(.55, before.ProtectionAt(Wall.Position, -Vector3.UnitX).DamageMultiplier);
        Assert.Equal((2, 3), (cover.SpotCount, before.SpotCount));
        Assert.False((Wall with { HeightMeters = 1 }).IsHeavy);
    }

    [Theory]
    [InlineData(SettledBattlefields.CentralDivideKey)]
    [InlineData(SettledBattlefields.SplitBasinKey)]
    public void EveryVillageOffersFortyPlacesThatASquadCanReach(string key)
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026,
            composition: ScenarioRegistry.Default.Resolve(key)), TestContext.Current.CancellationToken);
        var finder = new HierarchicalPathfinder(match.Services.Navigation.World);
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        NavigationCapabilities foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
        var spots = new List<CoverSpot>();
        int villages = 0;
        foreach (SettlementPlace place in match.Battlefield.Settlement.Places)
        {
            Vector3 start = match.GetBase(Blue).StartingUnits.Select(unit => match.Simulation.Entities.GetComponent<WorldTransform>(unit).Position).First();
            match.Services.Cover.FindSpots(place.Bounds.Center, Vector3.Distance(place.Bounds.Minimum, place.Bounds.Maximum) / 2, spots);
            CoverSpot[] free = [.. spots.Where(spot => TacticalAreaSet.Contains(place.Bounds, spot.Position) && grid.IsOpenGround(spot.Position, foot))];
            if (place.Kind is not (SettlementKind.Village or SettlementKind.Town)) continue;
            villages++;
            Assert.True(free.Length >= 40, $"{place.Kind} at {place.Bounds.Center} has {free.Length} places.");
            // A route really ends at the place itself and not in the middle of the next free cell.
            int reached = 0, asked = 0;
            foreach (CoverSpot spot in free.Where((_, index) => index % Math.Max(1, free.Length / 12) == 0))
            {
                NavigationSearchResult route = finder.FindPath(start, spot.Position, foot, projectBlockedEndpoints: true);
                if (route.Path is { } path && Vector2.Distance(Flat(path.Waypoints[^1]), Flat(spot.Position)) < .1f) reached++;
                asked++;
            }
            Assert.True(free.Length * reached / asked >= 40, $"{reached} of {asked} places in the {place.Kind} at {place.Bounds.Center} have a route.");
        }
        Assert.True(villages >= 2);
        Assert.InRange(match.Services.Cover.SpotCount, 1000, 10_000);
    }

    [Fact]
    public void ASquadUnderFireRunsBehindTheHouseAndFindsAnotherSideWhenItIsFlanked()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 8);
        CoverSpot[] behind = town.Around(static spot => spot.Kind == CoverKind.House);
        Assert.True(behind.Length >= 4);
        // The enemy is far to the west and the squad stands in the open, east of the house.
        CoverSpot east = behind.First(spot => spot.Facing.X < -.9f);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, east.Position - town.Ground(default) + new Vector3(1, 0, 14));
        town.Run(1);
        town.UnderFire(squad, Vector3.UnitX, 240);
        Assert.Equal(CoverReactionStatus.InCover, town.Entities.GetComponent<CoverReaction>(squad).Status);
        Assert.Equal(.55, town.Match.Services.Cover.ProtectionAt(town.Position(squad), Vector3.UnitX).DamageMultiplier);

        // Now the fire comes from the east. The wall does not help any more, but a low wall nearby does.
        Vector3 place = town.Position(squad) + new Vector3(2, 0, 18);
        town.Match.Services.Cover.SetSpots((9, 0), [new(place, Vector2.UnitX, CoverKind.Fence, 1)]);
        town.UnderFire(squad, -Vector3.UnitX, 400);
        Assert.Equal(CoverReactionStatus.InCover, town.Entities.GetComponent<CoverReaction>(squad).Status);
        Assert.Equal(.75, town.Match.Services.Cover.ProtectionAt(town.Position(squad), -Vector3.UnitX).DamageMultiplier);
    }

    [Theory]
    [InlineData(1, .55)]
    [InlineData(-1, 1)]
    public void ShotsFromTheWallSideDoLessDamage(int side, double expected)
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 8);
        CoverSpot east = town.Around(static spot => spot.Kind == CoverKind.House && spot.Facing.X < -.9f)[0];
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, east.Position - town.Ground(default));
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Red, new(-100, 0, 60));
        town.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(1);
        double before = town.Health(squad);
        town.Match.Services.CombatRuntime.QueueDamage(enemy, squad, default, WeaponIds.Rifle, town.Position(squad), Vector3.UnitX * side, new DamagePayload(4));
        town.Run(1);
        double open = Damage(town, enemy, 4);
        Assert.Equal(open * expected, before - town.Health(squad), 3);
    }

    [Fact]
    public void ABarrageLeavesCratersThatAreSavedAndTheOldestIsForgotten()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0, reach: 8);
        town.Run(1);
        int before = town.Match.Services.Cover.SpotCount;
        string quiet = MatchAuthoritativeSnapshot.Capture(town.Match).ComputeSha256();
        Assert.DoesNotContain(MatchAuthoritativeSnapshot.Capture(town.Match).Domains, domain => domain.Name == "world.craters.v1");
        void Impact(Vector3 place) => town.Match.Services.CombatRuntime.RecordImpact(default, default, default, WeaponIds.MobileArtillery, place);
        for (int i = 0; i < 12; i++) Impact(town.Ground(new(40 + i % 4 * 9, 0, i / 4 * 9)));
        Impact(town.Ground(new(41, 0, 1))); // Falls into the first one.
        Impact(town.Ground(new(60, 0, 40)) + Vector3.UnitY * 20); // Bursts in the air.
        town.Run(1);
        CoverSpot[] craters = town.Around(static spot => spot.Kind == CoverKind.Crater);
        Assert.Equal(12, craters.Length);
        Assert.Equal(before + 12, town.Match.Services.Cover.SpotCount);
        Assert.All(craters, crater => Assert.Equal(.75, town.Match.Services.Cover.FragmentMultiplierAt(crater.Position)));
        Assert.Contains(MatchAuthoritativeSnapshot.Capture(town.Match).Domains, domain => domain.Name == "world.craters.v1");
        Assert.NotEqual(quiet, MatchAuthoritativeSnapshot.Capture(town.Match).ComputeSha256());

        for (int i = 0; i < DerivedCoverSystem.MaximumCraters; i++) Impact(town.Ground(new(-60 + i % 16 * 4.5f, 0, 20 + i / 16 * 4.5f)));
        town.Run(1);
        Assert.Equal(DerivedCoverSystem.MaximumCraters, town.Match.Services.DerivedCover.CaptureCraters().Length);
        Assert.Equal(before + DerivedCoverSystem.MaximumCraters, town.Match.Services.Cover.SpotCount);
    }

    [Fact]
    public void ACollapsedHouseAndAWreckGiveOtherCover()
    {
        using var town = new SolidObstacleTests.Town("house_cottage", 0, reach: 8);
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Red, new(50, 0, 0));
        town.Run(1);
        Assert.NotEmpty(town.Around(static spot => spot.Kind == CoverKind.House));
        Assert.Empty(town.Around(static spot => spot.Kind is CoverKind.Rubble or CoverKind.Wreck));

        town.Match.Services.SettlementBuildings.ApplyDamage(0, int.MaxValue);
        town.Match.Services.SettlementBuildings.FlushGeometry();
        town.Match.Services.CombatRuntime.QueueDamage(default, tank, default, WeaponIds.MainBattleCannon, town.Position(tank), Vector3.UnitX, new DamagePayload(1_000_000));
        town.Run(4);
        Assert.NotEmpty(town.Around(static spot => spot.Kind == CoverKind.Rubble && !spot.IsHeavy));
        CoverSpot[] wreck = town.Around(static spot => spot.Kind == CoverKind.Wreck);
        Assert.InRange(wreck.Length, 4, 12);
        Assert.All(wreck, spot => Assert.True(spot.IsHeavy));
    }

    private static double Damage(SolidObstacleTests.Town town, EntityId from, double amount)
    {
        EntityId other = town.Unit(UnitIds.RifleSquad, Blue, new(80, 0, -60));
        town.Entities.SetComponent(other, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(1);
        double before = town.Health(other);
        town.Match.Services.CombatRuntime.QueueDamage(from, other, default, WeaponIds.Rifle, town.Position(other), Vector3.UnitX, new DamagePayload(amount));
        town.Run(1);
        return before - town.Health(other);
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
