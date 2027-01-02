using System.Globalization;
using ForgeLine.Combat;
using ForgeLine.Core;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

/// <summary>Reads the latest table of the unit duels: nobody is good at everything, and everybody is good enough at the own task. The tasks stand in docs/UnitDuels.md.</summary>
public sealed class UnitTaskTests
{
    private const double HighestMeanShare = .7, LowestTaskShare = .3;

    /// <summary>Everything that fights on the ground, whom it is made for, and from where it does that.</summary>
    private static readonly (UnitId Unit, Foe Foe, int Distance)[] Tasks =
    [
        (UnitIds.RifleSquad, Foe.Infantry, 0), (UnitIds.MachineGunTeam, Foe.Infantry, 0), (UnitIds.AssaultSquad, Foe.Infantry, 80), (UnitIds.MarksmanTeam, Foe.Infantry, 250),
        (UnitIds.MortarTeam, Foe.Infantry, 250), (UnitIds.MobileArtillery, Foe.Infantry, 250), (UnitIds.InfantryFightingVehicle, Foe.Infantry, 0), (UnitIds.ArmouredCarrier, Foe.Infantry, 0),
        (UnitIds.ScoutVehicle, Foe.Light, 0), (UnitIds.PatrolVehicle, Foe.Light, 0), (UnitIds.LightTank, Foe.Light, 0),
        (UnitIds.AntiTankTeam, Foe.Armor, 0), (UnitIds.MissileCarrier, Foe.Armor, 250), (UnitIds.DroneTeam, Foe.Armor, 250), (UnitIds.MainBattleTank, Foe.Armor, 0), (UnitIds.AssaultTank, Foe.Armor, 0)
    ];

    /// <summary>Their task is not to win a battle against one kind of ground unit. Other tests cover it.</summary>
    private static readonly UnitId[] OtherTasks =
    [
        UnitIds.CombatEngineer, UnitIds.ReconTeam, UnitIds.FieldMedic, UnitIds.CargoTruck, UnitIds.SupplyTruck, UnitIds.TroopTruck, UnitIds.JammingVehicle,
        UnitIds.FlakTank, UnitIds.AirDefenceTeam, UnitIds.AirDefenceLauncher, UnitIds.ReconDrone, UnitIds.AttackDrone,
        UnitIds.TransportHelicopter, UnitIds.Gunship, UnitIds.GroundAttackAircraft, UnitIds.Fighter
    ];

    private static readonly UnitDefinition[] Units = [.. CreateUnitCatalog().Definitions];
    private static readonly List<(UnitId First, UnitId Second, int Distance, int Battles, int FirstWins, int SecondWins)> Duels = Read();

    private enum Foe { Infantry, Light, Armor }

    [Fact]
    public void EveryUnitHasATaskOfItsOwn() =>
        Assert.Equal(Units.Select(static unit => unit.Id.Value).Order(), Tasks.Select(static task => task.Unit).Concat(OtherTasks).Select(static unit => unit.Value).Order());

    [Fact]
    public void NoUnitFailsAtItsOwnTask() => Assert.All(Tasks, static task =>
    {
        double share = Share(task.Unit, task.Foe, task.Distance);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{task.Unit.Value} {task.Foe} {task.Distance}: {share:P0}"));
        Assert.True(share >= LowestTaskShare, $"{task.Unit.Value} against {task.Foe}: {share}");
    });

    [Fact]
    public void NoUnitWinsAgainstEverything()
    {
        UnitId[] armed = [.. Units.Select(static unit => unit.Id).Where(static unit => Duels.Any(duel => duel.First == unit && duel.FirstWins > 0 || duel.Second == unit && duel.SecondWins > 0))];
        Assert.All(armed, unit =>
        {
            double[] shares = [.. armed.Where(enemy => enemy != unit).Select(enemy => UnitMatchups.Share(unit, enemy)).OfType<double>()];
            Assert.InRange(shares.Average(), 0, HighestMeanShare);
            Assert.Contains(armed, enemy => enemy != unit && UnitMatchups.Share(enemy, unit) >= UnitMatchups.Advantage);
        });
    }

    private static double Share(UnitId unit, Foe foe, int distance)
    {
        int wins = 0, battles = 0;
        foreach (var duel in Duels)
        {
            if (duel.First != unit && duel.Second != unit || distance > 0 && duel.Distance != distance || !Is(duel.First == unit ? duel.Second : duel.First, foe)) continue;
            wins += duel.First == unit ? duel.FirstWins : duel.SecondWins;
            battles += duel.Battles;
        }
        return (double)wins / battles;
    }

    private static bool Is(UnitId id, Foe foe)
    {
        UnitDefinition unit = Units.Single(unit => unit.Id == id);
        return foe switch { Foe.Infantry => unit.TargetClass == TargetClass.Infantry, Foe.Light => unit.TargetClass == TargetClass.LightVehicle, _ => unit.TargetClass == TargetClass.ArmoredVehicle };
    }

    private static List<(UnitId, UnitId, int, int, int, int)> Read()
    {
        using Stream stream = typeof(UnitMatchups).Assembly.GetManifestResourceStream("ForgeLine.UnitDuels.csv")!;
        using var reader = new StreamReader(stream);
        string[] header = reader.ReadLine()!.Split(',');
        var ids = Units.ToDictionary(static unit => unit.Key, static unit => unit.Id);
        var duels = new List<(UnitId, UnitId, int, int, int, int)>();
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            string[] cells = line.Split(',');
            duels.Add((ids[Cell("first")], ids[Cell("second")], Number("distance_m"), Number("battles"), Number("first_wins"), Number("second_wins")));
            string Cell(string column) => cells[Array.IndexOf(header, column)];
            int Number(string column) => int.Parse(Cell(column), CultureInfo.InvariantCulture);
        }
        return duels;
    }
}
