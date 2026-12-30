using System.Collections.Frozen;
using System.Globalization;

namespace ForgeLine.Presentation;

/// <summary>Who beats whom, from the measured battles at equal cost in docs/evidence/unit-duels.</summary>
internal static class UnitMatchups
{
    private static readonly Lazy<FrozenDictionary<string, KeyValuePair<string, double>[]>> Table = new(Load);

    /// <summary>The other units with the share of won battles minus the share of lost ones, best first.</summary>
    internal static IReadOnlyList<KeyValuePair<string, double>> Of(string unit) => Table.Value.TryGetValue(unit, out var list) ? list : [];

    private static FrozenDictionary<string, KeyValuePair<string, double>[]> Load()
    {
        using Stream data = typeof(UnitMatchups).Assembly.GetManifestResourceStream("ForgeLine.UnitDuels") ?? throw new InvalidDataException("The table of the unit duels is missing.");
        using var reader = new StreamReader(data);
        string[] head = (reader.ReadLine() ?? "").Split(',');
        int first = Array.IndexOf(head, "first"), second = Array.IndexOf(head, "second"), battles = Array.IndexOf(head, "battles"),
            won = Array.IndexOf(head, "first_wins"), lost = Array.IndexOf(head, "second_wins");
        var sums = new Dictionary<(string Unit, string Other), (double Score, double Battles)>();
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            string[] cells = line.Split(',');
            double count = Number(cells[battles]), score = Number(cells[won]) - Number(cells[lost]);
            Add(cells[first], cells[second], score, count);
            Add(cells[second], cells[first], -score, count);
        }

        return sums.GroupBy(static entry => entry.Key.Unit, StringComparer.Ordinal).ToFrozenDictionary(static group => group.Key,
            static group => group.Select(static entry => KeyValuePair.Create(entry.Key.Other, entry.Value.Score / Math.Max(1, entry.Value.Battles)))
                .OrderByDescending(static entry => entry.Value).ThenBy(static entry => entry.Key, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        void Add(string unit, string other, double score, double count)
        {
            (double Score, double Battles) sum = sums.GetValueOrDefault((unit, other));
            sums[(unit, other)] = (sum.Score + score, sum.Battles + count);
        }

        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
    }
}
