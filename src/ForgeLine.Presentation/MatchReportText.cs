using System.Globalization;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>All words and numbers of an after-action report. They are written once, because a report never changes.</summary>
internal sealed class MatchReportText
{
    internal readonly record struct Pair(string Name, string Own, string Enemy, float OwnShare, float EnemyShare);
    internal readonly record struct GroupRow(string Name, string OwnLosses, string EnemyLosses, string OwnDamage, string EnemyDamage);
    internal readonly record struct Battle(string Number, string Time, string Place, string Losses, bool Won);

    internal MatchDebriefSummary Report { get; }
    internal CultureInfo Culture { get; } = CultureInfo.CurrentUICulture;
    internal string Result { get; }
    internal string Duration { get; }
    /// <summary>Empty without a named commander.</summary>
    internal string Commander { get; }
    internal string[] Reasons { get; }
    internal Pair[] Losses { get; }
    /// <summary>One row for every unit group that lost or hit something. Empty for an older report.</summary>
    internal GroupRow[] Groups { get; }
    internal Pair[] Economy { get; }
    internal Battle[] Battles { get; }
    internal string[] Times { get; }
    internal double Strongest { get; }

    internal MatchReportText(MatchDebriefSummary report)
    {
        Report = report;
        MatchHistory history = report.History!;
        ulong end = report.ResultAtTick ?? report.ObservedThroughTick;
        var world = new AxisAlignedBounds(System.Numerics.Vector3.Zero, new(history.WidthMeters, 1, history.DepthMeters));
        Result = HudText.Get("Debrief." + report.Outcome);
        Duration = Say("Duration", Time(end));
        Commander = report.EnemyCommander == OpponentCommanderId.None ? string.Empty : RankText.EnemyCommander(report.EnemyCommander);
        MatchDebriefFront front = report.Front is { Count: > 0 } moments ? moments[^1] : default;
        Times = [Time(report.StartedAtTick), Time(report.StartedAtTick + (end - report.StartedAtTick) / 2), Time(end)];
        Strongest = Math.Max(1, history.Samples.Select(static sample => Math.Max(sample.Own, sample.Enemy)).DefaultIfEmpty(1).Max());
        int most = Math.Max(1, history.Losses.Select(static item => Math.Max(item.Own, item.Enemy)).DefaultIfEmpty(1).Max());
        Losses = [.. history.Losses.Select(item => new Pair(HudText.Get("Debrief." + item.Kind), Number(item.Own), Number(item.Enemy), item.Own / (float)most, item.Enemy / (float)most))];
        Groups = [.. (history.Groups ?? []).Where(static item => item.OwnLosses + item.EnemyLosses > 0 || item.OwnDamage + item.EnemyDamage > 0)
            .Select(item => new GroupRow(item.Group is { } group ? UnitMenuText.GroupLabel(group) : HudText.Get("Debrief.Buildings"), Number(item.OwnLosses), Number(item.EnemyLosses), Number(item.OwnDamage), Number(item.EnemyDamage)))];
        MatchHistorySide own = history.Own, enemy = history.Enemy;
        Economy =
        [
            Amount("UnitsBuilt", own.UnitsBuilt, enemy.UnitsBuilt), Amount("BuildingsBuilt", own.BuildingsBuilt, enemy.BuildingsBuilt), Amount("Extracted", own.Extracted, enemy.Extracted),
            Share("ShortSupply", own.ShortSupply, enemy.ShortSupply), Share("IdleFactories", own.IdleFactories, enemy.IdleFactories), Share("ShortPower", own.ShortPower, enemy.ShortPower)
        ];
        Battles = [.. history.Battles.Select((battle, i) => new Battle(Number(i + 1), Time(battle.FirstTick), Square(battle), Say("BattleLosses", Number(battle.OwnLosses), Number(battle.EnemyLosses)),
            battle.EnemyStrength >= battle.OwnStrength))];
        Reasons = [.. MatchResultReasons.Explain(report).Select(Sentence)];

        Pair Amount(string name, double a, double b) => new(HudText.Get("Debrief." + name), Number(a), Number(b), (float)(a / Math.Max(1, Math.Max(a, b))), (float)(b / Math.Max(1, Math.Max(a, b))));
        Pair Share(string name, double a, double b) => new(HudText.Get("Debrief." + name), Percent(a) + " %", Percent(b) + " %", (float)a, (float)b);
        string Square(MatchHistoryBattle battle) => MapGrid.Name(world, new(battle.X, 0, battle.Z));
        string Time(ulong tick)
        {
            var time = TimeSpan.FromSeconds((tick - Math.Min(tick, report.StartedAtTick)) / (double)report.TickRate);
            return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
        }
        string Sentence(MatchResultReason reason) => reason.Kind switch
        {
            MatchResultReasonKind.Ending => Say(report.Reason switch
            {
                MatchDebriefReason.CommandCoreDestroyed => report.Outcome == MatchDebriefOutcome.Defeat ? "Why.OwnCore" : "Why.EnemyCore",
                MatchDebriefReason.Surrender => report.Outcome == MatchDebriefOutcome.Defeat ? "Why.OwnSurrender" : "Why.EnemySurrender",
                MatchDebriefReason.MutualCommandCoreDestruction => "Why.BothCores",
                MatchDebriefReason.AllParticipantsEliminated => "Why.AllGone",
                MatchDebriefReason.PointGoalReached => report.Outcome == MatchDebriefOutcome.Defeat ? "Why.EnemyPoints" : "Why.OwnPoints",
                MatchDebriefReason.TownHeld => "Why.TownHeld",
                MatchDebriefReason.TownLost => "Why.TownLost",
                _ => "Why.Ended"
            }, Time(reason.Tick), report.Reason == MatchDebriefReason.TownHeld ? report.TownRating : Number(front.OwnPoints), Number(front.EnemyPoints)),
            MatchResultReasonKind.Battle => Say("Why.Battle", Number(reason.Battle + 1), Square(history.Battles[reason.Battle]), Number(reason.Own), Number(reason.Enemy)),
            MatchResultReasonKind.Lead => Say(report.Outcome == MatchDebriefOutcome.Defeat ? "Why.EnemyLead" : "Why.OwnLead", Time(reason.Tick)),
            MatchResultReasonKind.ShortSupply or MatchResultReasonKind.ShortPower or MatchResultReasonKind.IdleFactories => Say("Why." + reason.Kind, Percent(reason.Own), Percent(reason.Enemy)),
            _ => Say("Why." + reason.Kind, Number(reason.Own), Number(reason.Enemy))
        };
    }

    private static string Number(double value) => value.ToString("#,0", HudText.Numbers);
    private static string Percent(double share) => (share * 100).ToString("0", HudText.Numbers);
    private static string Say(string key, params object[] values) => string.Format(HudText.Numbers, HudText.Get("Debrief." + key), values);
}
