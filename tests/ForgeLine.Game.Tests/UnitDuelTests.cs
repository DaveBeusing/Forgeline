using ForgeLine.Core;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class UnitDuelTests
{
    private static readonly MatchComposition Map = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey);

    [Fact]
    public void TwoRunsGiveTheSameTableWithAnyNumberOfWorkers()
    {
        var options = new UnitDuelOptions
        {
            Units = [UnitIds.RifleSquad, UnitIds.MortarTeam, UnitIds.ScoutVehicle], Places = [DuelPlace.Wood, DuelPlace.Village], Seeds = 1, Workers = 1
        };
        DuelTable first = UnitDuels.Run(Map, options, TestContext.Current.CancellationToken);
        DuelTable second = UnitDuels.Run(Map, options with { Workers = 3 }, TestContext.Current.CancellationToken);
        Assert.Equal(first.ToCsv(), second.ToCsv());
        Assert.Equal(first.ToMarkdown(), second.ToMarkdown());
        Assert.Equal(3 * 2 * 2, first.Rows.Count);
        // Mortars shoot only on orders. The comparison has to give them.
        Assert.Contains(first.Rows, static row => row.First == UnitIds.MortarTeam && row.FirstAmmunition > 0 || row.Second == UnitIds.MortarTeam && row.SecondAmmunition > 0);
    }

    [Fact]
    public void EachUnitAttacksInHalfOfTheBattlesAndTheTableNamesTheWinner()
    {
        DuelTable table = UnitDuels.Run(Map, new() { Units = [UnitIds.InfantryFightingVehicle, UnitIds.RifleSquad], Places = [DuelPlace.Open], Distances = [UnitDuels.ShortMeters], Seeds = 2 },
            TestContext.Current.CancellationToken);
        DuelRow row = Assert.Single(table.Rows);
        Assert.Equal((UnitIds.RifleSquad, UnitIds.InfantryFightingVehicle, 4), (row.First, row.Second, row.Battles));
        Assert.Equal((0, 4), (row.FirstWins, row.SecondWins));
        Assert.Equal(1, table.WinShare(UnitIds.InfantryFightingVehicle, UnitIds.RifleSquad));
        Assert.Equal(0, table.WinShare(UnitIds.RifleSquad, UnitIds.InfantryFightingVehicle));
        Assert.Equal(UnitIds.InfantryFightingVehicle, Assert.Single(table.WithoutCounter).Id);
        Assert.Equal(UnitIds.RifleSquad, Assert.Single(table.WithoutVictory).Id);
        Assert.Contains("beat no other armed unit: Rifle Squad.", table.ToMarkdown(), StringComparison.Ordinal);
        Assert.Equal((1.0, 0.0), (table.MeanShare(UnitIds.InfantryFightingVehicle), table.MeanShare(UnitIds.RifleSquad)));
        Assert.Equal(UnitIds.InfantryFightingVehicle, Assert.Single(table.Counters(UnitIds.RifleSquad)).Id);
        Assert.Contains("| Rifle Squad | 0 % | Infantry Fighting Vehicle |  |", table.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public void SomeoneWhoOnlyShootsAtAircraftDoesNotCountAsAnOpponent()
    {
        DuelTable table = UnitDuels.Run(Map, new() { Units = [UnitIds.AirDefenceTeam, UnitIds.ScoutVehicle], Places = [DuelPlace.Open], Distances = [UnitDuels.ShortMeters], Seeds = 1 },
            TestContext.Current.CancellationToken);
        Assert.Equal(1, table.WinShare(UnitIds.ScoutVehicle, UnitIds.AirDefenceTeam));
        Assert.Null(table.MeanShare(UnitIds.ScoutVehicle));
    }

    [Fact]
    public void GroupsCostNearlyTheSame()
    {
        // Drones belong to a team, and helicopters do not fight for ground.
        UnitDefinition[] units = [.. Map.Content.Units.Definitions.Where(static unit => unit.Flight is null)];
        foreach (UnitDefinition first in units)
            foreach (UnitDefinition second in units)
            {
                if (!UnitDuels.CanAttack(Map.Content, first, second) && !UnitDuels.CanAttack(Map.Content, second, first)) continue;
                (int a, int b) = UnitDuels.Groups(UnitDuels.Cost(first), UnitDuels.Cost(second));
                double cost = a * UnitDuels.Cost(first), other = b * UnitDuels.Cost(second);
                Assert.InRange(cost / other, .85, 1 / .85);
                Assert.Equal((b, a), UnitDuels.Groups(UnitDuels.Cost(second), UnitDuels.Cost(first)));
            }
    }

    [Fact]
    public void UnitsThatCannotAttackEachOtherAreLeftOut()
    {
        Assert.False(UnitDuels.CanAttack(Map.Content, Map.Content.Units[UnitIds.MainBattleTank], Map.Content.Units[UnitIds.RifleSquad]));
        Assert.Empty(UnitDuels.Run(Map, new() { Units = [UnitIds.CargoTruck, UnitIds.SupplyTruck], Seeds = 1 }, TestContext.Current.CancellationToken).Rows);
    }
}
