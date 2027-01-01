using ForgeLine.Core;
using ForgeLine.Economy;

namespace ForgeLine.Game;

/// <summary>
/// How much lies on a map and in how many fields. All maps with resource fields read this one table. The deposits of a base
/// last as long as the opening should at the full rate of their extractors, and the contested fields feed the rest of the match.
/// </summary>
/// <param name="TargetMinutes">How long a match on a map of this size should take.</param>
/// <param name="StartMinutes">How long the deposits of a base last.</param>
/// <param name="Amount">The amounts compared with the smallest map.</param>
/// <param name="ContestedFields">Fields with one deposit of each vital resource.</param>
/// <param name="RareFields">Fields with one deposit of Rare Elements.</param>
public sealed record DepositPlan(double TargetMinutes, double StartMinutes, double Amount, int ContestedFields, int RareFields)
{
    /// <summary>A contested deposit holds this many times the amount of one beside a base, and gives it this much faster.</summary>
    public const double ContestedAmount = 2, ContestedRate = 1.3;
    /// <summary>Where a base has two reserves behind it, it starts with half of its amount, and each reserve holds a quarter.</summary>
    public const double BaseShareWithReserves = .5, ReserveShare = .25;
    public const double RareAmount = 4500, RareRate = 3.5;
    private const double SmallestOre = 5500;

    private static readonly (double Width, double Target, double Start, double Ore, int Contested, int Rare)[] s_table =
    [
        (2048, 30, 12, 5500, 2, 1),
        (3072, 45, 18, 8100, 3, 2),
        (4096, 60, 24, 10800, 4, 2),
        (6144, 75, 30, 13500, 5, 3),
        (8192, 90, 36, 16200, 6, 4)
    ];

    public static IReadOnlyList<ResourceId> Vital { get; } = [ResourceIds.FerrousOre, ResourceIds.Volatiles, ResourceIds.Silicates];
    private static readonly double[] s_quantities = [5500, 3500, 4000], s_rates = [7.5, 5, 5.5];

    /// <summary>The plan for a map, by its width. Between two sizes of the table everything grows evenly.</summary>
    public static DepositPlan For(double widthMeters)
    {
        if (!double.IsFinite(widthMeters) || widthMeters <= 0) throw new ArgumentOutOfRangeException(nameof(widthMeters));
        widthMeters = Math.Clamp(widthMeters, s_table[0].Width, s_table[^1].Width);
        int index = Math.Max(1, Array.FindIndex(s_table, row => widthMeters <= row.Width));
        var (from, to) = (s_table[index - 1], s_table[index]);
        double share = (widthMeters - from.Width) / (to.Width - from.Width);
        double Between(double a, double b) => a + (b - a) * share;
        return new(Between(from.Target, to.Target), Between(from.Start, to.Start), Between(from.Ore, to.Ore) / SmallestOre,
            (int)Math.Round(Between(from.Contested, to.Contested)), (int)Math.Round(Between(from.Rare, to.Rare)));
    }

    /// <summary>The amount of a deposit beside a base, or a part or a multiple of it. Amounts are whole hundreds.</summary>
    public double Quantity(int vital, double share = 1) => Math.Round(s_quantities[vital] * Amount * share / 100) * 100;

    /// <summary>Units per second of a deposit.</summary>
    public static double Rate(int vital, bool contested) => s_rates[vital] * (contested ? ContestedRate : 1);

    /// <summary>
    /// Where the fields lie along the line that both sides reach equally fast, from -1 to 1. Each pair has the middle of the map
    /// between it. The outermost fields are contested ones, and Rare Elements lie between them.
    /// </summary>
    /// <param name="middle">Whether a field may lie in the middle. Otherwise two fields share the amount of the one in the middle.</param>
    internal (double Along, bool Rare, double Share)[] Slots(bool middle)
    {
        int contested = middle ? ContestedFields : ContestedFields + ContestedFields % 2, rare = middle ? RareFields : RareFields + RareFields % 2;
        var pairs = new List<bool>();
        for (int c = contested / 2, r = rare / 2; c + r > 0;)
        {
            if (c > 0) { pairs.Add(false); c--; }
            if (r > 0) { pairs.Add(true); r--; }
        }
        int count = contested + rare;
        double Along(int slot) => count == 1 ? 0 : 1 - 2.0 * slot / (count - 1);
        double Share(bool isRare) => isRare ? (double)RareFields / rare : (double)ContestedFields / contested;
        var slots = new List<(double, bool, double)>();
        for (int i = 0; i < pairs.Count; i++)
            slots.AddRange([(-Along(i), pairs[i], Share(pairs[i])), (Along(i), pairs[i], Share(pairs[i]))]);
        // An odd number of both kinds puts one of each beside the middle.
        if (contested % 2 == 1) slots.Add((rare % 2 == 1 ? Along(pairs.Count) : 0, false, 1));
        if (rare % 2 == 1) slots.Add((contested % 2 == 1 ? -Along(pairs.Count) : 0, true, 1));
        return [.. slots];
    }
}
