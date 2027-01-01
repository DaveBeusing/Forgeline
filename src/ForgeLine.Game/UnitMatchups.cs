using System.Globalization;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;

namespace ForgeLine.Game;

/// <summary>
/// Who beats whom at equal cost, read from the latest table of the unit duels. A new unit is known here as soon as that table is written again.
/// </summary>
public static class UnitMatchups
{
    /// <summary>The share of battles that counts as a clear advantage, as in the table.</summary>
    public const double Advantage = .55;

    private static readonly Lazy<Dictionary<(uint, uint), double>> Shares = new(Read);

    /// <summary>The share of battles that the first unit wins, or nothing if they never fought or cannot attack each other.</summary>
    public static double? Share(UnitId unit, UnitId enemy) => Shares.Value.TryGetValue((unit.Value, enemy.Value), out double share) ? share : null;

    /// <summary>The mean share against several enemies. Pairs without a result do not count, and without any the answer is even.</summary>
    public static double Against(UnitId unit, IEnumerable<KeyValuePair<UnitId, int>> enemies)
    {
        double sum = 0;
        int count = 0;
        foreach ((UnitId enemy, int number) in enemies)
        {
            if (Share(unit, enemy) is not { } share) continue;
            sum += share * number;
            count += number;
        }
        return count == 0 ? .5 : sum / count;
    }

    /// <summary>The cheapest unit with a clear advantage. If none has one, the unit that does best.</summary>
    public static UnitDefinition? Choose(IEnumerable<UnitDefinition> units, IReadOnlyCollection<KeyValuePair<UnitId, int>> enemies)
    {
        UnitDefinition? best = null;
        (bool Clear, double Value) bestRank = default;
        foreach (UnitDefinition unit in units.OrderBy(static unit => unit.Id.Value))
        {
            double share = Against(unit.Id, enemies);
            bool clear = share >= Advantage;
            (bool, double) rank = (clear, clear ? -Price(unit) : share);
            if (best is not null && rank.CompareTo(bestRank) <= 0) continue;
            (best, bestRank) = (unit, rank);
        }
        return best;
    }

    private static double Price(UnitDefinition unit) => unit.Costs.Sum(static cost => cost.Quantity);

    private static Dictionary<(uint, uint), double> Read()
    {
        var ids = DirectorateContent.CreateUnitCatalog().Definitions.ToDictionary(static unit => unit.Key, static unit => unit.Id.Value);
        var sums = new Dictionary<(uint, uint), (int Wins, int Battles, bool Hurt)>();
        using Stream stream = typeof(UnitMatchups).Assembly.GetManifestResourceStream("ForgeLine.UnitDuels.csv") ??
            throw new InvalidOperationException("The table of the unit duels is missing.");
        using var reader = new StreamReader(stream);
        string[] header = (reader.ReadLine() ?? "").Split(',');
        int first = At("first"), second = At("second"), battles = At("battles"), firstWins = At("first_wins"), secondWins = At("second_wins");
        int firstLeft = At("first_left"), secondLeft = At("second_left");
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            string[] cells = line.Split(',');
            // A unit that has left the game may still stand in the table.
            if (!ids.TryGetValue(cells[first], out uint a) || !ids.TryGetValue(cells[second], out uint b)) continue;
            bool hurt = Fraction(cells[firstLeft]) < 1 || Fraction(cells[secondLeft]) < 1;
            Add((a, b), Number(cells[firstWins]), Number(cells[battles]), hurt);
            Add((b, a), Number(cells[secondWins]), Number(cells[battles]), hurt);
        }
        // Nobody was hurt in any battle, so neither of them has a weapon for the other.
        return sums.Where(static pair => pair.Value.Hurt).ToDictionary(static pair => pair.Key, static pair => (double)pair.Value.Wins / pair.Value.Battles);

        int At(string column) => Array.IndexOf(header, column) is >= 0 and var index ? index : throw new InvalidOperationException($"The table of the unit duels has no column {column}.");
        static int Number(string cell) => int.Parse(cell, NumberStyles.Integer, CultureInfo.InvariantCulture);
        static double Fraction(string cell) => double.Parse(cell, NumberStyles.Float, CultureInfo.InvariantCulture);
        void Add((uint, uint) pair, int wins, int count, bool hurt)
        {
            (int Wins, int Battles, bool Hurt) old = sums.GetValueOrDefault(pair);
            sums[pair] = (old.Wins + wins, old.Battles + count, old.Hurt | hurt);
        }
    }
}
