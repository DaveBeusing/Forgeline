namespace ForgeLine.Game;

public enum MatchResultReasonKind : byte { Ending, Battle, Losses, Production, Lead, ShortSupply, ShortPower, IdleFactories, Extraction }

/// <summary>One recorded fact that helps to understand a result. The numbers are those of the player and of the enemy.</summary>
/// <param name="Tick">When it happened or began. Zero if it covers the whole match.</param>
/// <param name="Battle">The place in the list of battles, or -1.</param>
public readonly record struct MatchResultReason(MatchResultReasonKind Kind, double Own = 0, double Enemy = 0, ulong Tick = 0, int Battle = -1);

/// <summary>Chooses what explains a result best. It only compares what was recorded and never claims more than the numbers say.</summary>
public static class MatchResultReasons
{
    public const int Minimum = 3, Maximum = 4;

    /// <summary>Empty if the report has no course of the match. Otherwise the ending comes first, then what favoured the winner, strongest first.</summary>
    public static IReadOnlyList<MatchResultReason> Explain(MatchDebriefSummary report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.History is not { } history || report.ResultAtTick is not { } end) return [];
        // 1 if the player won, -1 if the enemy won. A draw takes the clearest differences in either direction.
        int winner = report.Outcome switch { MatchDebriefOutcome.Victory => 1, MatchDebriefOutcome.Defeat => -1, _ => 0 };
        var found = new List<(MatchResultReason Reason, double Weight)>();

        int battle = -1;
        double gain = 0;
        for (int i = 0; i < history.Battles.Count; i++)
        {
            double difference = history.Battles[i].EnemyStrength - history.Battles[i].OwnStrength;
            if ((winner == 0 ? Math.Abs(difference) : difference * winner) is var size && size > gain) (battle, gain) = (i, size);
        }
        if (battle >= 0) found.Add((new(MatchResultReasonKind.Battle, history.Battles[battle].OwnLosses, history.Battles[battle].EnemyLosses, history.Battles[battle].FirstTick, battle), 2));

        int ownLosses = history.Losses.Sum(static item => item.Own), enemyLosses = history.Losses.Sum(static item => item.Enemy);
        var losses = new MatchResultReason(MatchResultReasonKind.Losses, ownLosses, enemyLosses);
        var production = new MatchResultReason(MatchResultReasonKind.Production, history.Own.UnitsBuilt, history.Enemy.UnitsBuilt);
        // More losses of the enemy are good for the player, more units of the enemy are not.
        Compare(losses, Ratio(enemyLosses, ownLosses), 1.2);
        Compare(production, Ratio(history.Own.UnitsBuilt, history.Enemy.UnitsBuilt), 1.2);
        Compare(new(MatchResultReasonKind.Extraction, history.Own.Extracted, history.Enemy.Extracted), .8 * Ratio(history.Own.Extracted, history.Enemy.Extracted), 1.2);
        Compare(new(MatchResultReasonKind.ShortSupply, history.Own.ShortSupply, history.Enemy.ShortSupply), 5 * (history.Enemy.ShortSupply - history.Own.ShortSupply), 1.4);
        Compare(new(MatchResultReasonKind.ShortPower, history.Own.ShortPower, history.Enemy.ShortPower), 3 * (history.Enemy.ShortPower - history.Own.ShortPower), 1.4);
        Compare(new(MatchResultReasonKind.IdleFactories, history.Own.IdleFactories, history.Enemy.IdleFactories), 2 * (history.Enemy.IdleFactories - history.Own.IdleFactories), 1.4);
        if (winner != 0 && LeadSince(history.Samples, winner) is { } since && since < end)
            found.Add((new(MatchResultReasonKind.Lead, Tick: since), 1.5 * (end - since) / Math.Max(1, end - report.StartedAtTick)));

        var reasons = new List<MatchResultReason> { new(MatchResultReasonKind.Ending, Tick: end) };
        reasons.AddRange(found.OrderByDescending(static item => item.Weight).ThenBy(static item => item.Reason.Kind).Take(Maximum - 1).Select(static item => item.Reason));
        // A result against the numbers is worth knowing too, so the comparison is given even if it favours the loser.
        foreach (MatchResultReason reason in (MatchResultReason[])[losses, production])
            if (reasons.Count < Minimum && !reasons.Contains(reason)) reasons.Add(reason);
        return reasons;

        void Compare(MatchResultReason reason, double advantage, double least)
        {
            double weight = winner == 0 ? Math.Abs(advantage) : advantage * winner;
            if (weight >= Math.Log(least)) found.Add((reason, Math.Min(weight, 1.9)));
        }
    }

    private static double Ratio(double a, double b) => Math.Log((a + 1) / (b + 1));

    /// <summary>From when on the winner was stronger until the end.</summary>
    private static ulong? LeadSince(IReadOnlyList<MatchHistorySample> samples, int winner)
    {
        ulong? since = null;
        foreach (MatchHistorySample sample in samples)
            if ((sample.Own - sample.Enemy) * winner <= 0) since = null;
            else since ??= sample.Tick;
        return since;
    }
}
