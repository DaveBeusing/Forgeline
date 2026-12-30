using System.Diagnostics;
using System.Globalization;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Headless;

/// <summary>Compares all units at equal cost and writes the result as unit-duels.csv and unit-duels.md.</summary>
internal static class UnitDuelCommand
{
    public const string Option = "--unit-duels";

    public static int Run(string[] args, CancellationToken cancellationToken)
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey);
        var options = new UnitDuelOptions();
        if (args.Length % 2 != 0) throw new ArgumentException($"{Option} needs a folder, and every option after it needs a value.");
        for (int i = 2; i < args.Length; i += 2)
            options = args[i] switch
            {
                "--duel-seeds" => options with { Seeds = Number(args[i], args[i + 1]) },
                "--duel-workers" => options with { Workers = Number(args[i], args[i + 1]) },
                "--duel-units" => options with { Units = [.. args[i + 1].Split(',').Select(name => Unit(composition, name))] },
                _ => throw new ArgumentException($"Unknown option '{args[i]}' after {Option}.")
            };

        long started = Stopwatch.GetTimestamp();
        DuelTable table = UnitDuels.Run(composition, options, cancellationToken);
        string folder = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "unit-duels.csv"), table.ToCsv());
        File.WriteAllText(Path.Combine(folder, "unit-duels.md"), table.ToMarkdown());
        Console.WriteLine($"{table.Rows.Sum(static row => row.Battles)} battles in {Stopwatch.GetElapsedTime(started).TotalSeconds:0} s, written to {folder}.");
        return 0;
    }

    private static int Number(string option, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
            ? number : throw new ArgumentException($"Option '{option}' requires a number above zero.");

    private static UnitId Unit(MatchComposition composition, string name) =>
        composition.Content.Units.Definitions.FirstOrDefault(unit => unit.Key == name || unit.Key.EndsWith("." + name, StringComparison.Ordinal))?.Id
            ?? throw new ArgumentException($"There is no unit '{name}'.");
}
