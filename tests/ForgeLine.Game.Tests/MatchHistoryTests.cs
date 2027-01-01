using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class MatchHistoryTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void AFinishedMatchTellsItsLossesBattlesAndProductionAndKeepsTheEnemySecretBefore()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId[] red = [.. Enumerable.Range(0, 3).Select(i => town.Unit(UnitIds.RifleSquad, Red, new(-60 + i * 6, 0, 900)))];
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-60, 0, 700));
        town.Run(1);
        double before = town.Match.History.Capture(Blue, 4000, 4000, 1)!.Samples[^1].Own;
        foreach (EntityId squad in red) town.Entities.SetComponent(squad, new HealthState(0, town.FullHealth(squad)));
        foreach (EntityId squad in red) town.Match.History.RecordLoss(town.Match.Simulation.CurrentTick, squad);
        foreach (EntityId squad in red) town.Entities.DestroyEntity(squad);
        town.Run(1);
        Assert.Null(MatchDebriefCapture.Capture(town.Match, Blue).History);

        town.Entities.DestroyEntity(town.Match.GetBase(Red).CommandCore);
        town.Run(1);
        MatchDebriefSummary report = MatchDebriefCapture.Capture(town.Match, Blue);
        MatchHistory history = Assert.IsType<MatchHistory>(report.History);
        Assert.Equal(3, history.Losses.Single(static item => item.Kind == MatchForceKind.Infantry).Enemy);
        Assert.Equal(0, history.Losses.Sum(static item => item.Own));
        Assert.Equal(UnitGroups.Count + 1, history.Groups!.Count);
        Assert.Equal(3, history.Groups.Single(static item => item.Group == UnitGroup.Infantry).EnemyLosses);
        MatchHistoryBattle battle = Assert.Single(history.Battles);
        Assert.Equal((0, 3), (battle.OwnLosses, battle.EnemyLosses));
        Assert.InRange(battle.Z, 0, history.DepthMeters);
        Assert.Equal(before, history.Samples[^1].Own, 1);
        Assert.True(town.Entities.IsAlive(tank));

        MatchDebriefSummary read = MatchDebriefSerializer.Deserialize(MatchDebriefSerializer.Serialize(report), Blue.Value);
        Assert.Equal(history.Samples, read.History!.Samples);
        Assert.Equal(history.Battles, read.History.Battles);
        Assert.Equal(history.Groups, read.History.Groups);
        Assert.Equal(history.Own, read.History.Own);
        Assert.InRange(MatchResultReasons.Explain(report).Count, MatchResultReasons.Minimum, MatchResultReasons.Maximum);
        // The other side sees the same course from its own point of view.
        MatchHistory theirs = MatchDebriefCapture.Capture(town.Match, Red).History!;
        Assert.Equal(3, theirs.Losses.Sum(static item => item.Own));
        Assert.Equal(history.Samples[^1].Own, theirs.Samples[^1].Enemy);
    }

    [Fact]
    public void DamageCountsForTheGroupThatFiredAlsoAfterItWasLostButNeverOnItsOwnSide()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-60, 0, 700)), ship = town.Unit(UnitIds.Gunship, Blue, new(-60, 0, 660)), drone = town.Unit(UnitIds.AttackDrone, Red, new(-60, 0, 900));
        EntityId squad = town.Unit(UnitIds.RifleSquad, Red, new(-60, 0, 880)), mate = town.Unit(UnitIds.RifleSquad, Blue, new(-80, 0, 700));
        town.Run(1);
        MatchHistoryRecorder record = town.Match.History;
        double tanks = Group(UnitGroup.Tank).OwnDamage;
        record.RecordDamage(tank, squad, 40);
        record.RecordDamage(tank, mate, 500);
        record.RecordLoss(town.Match.Simulation.CurrentTick, ship);
        town.Entities.DestroyEntity(ship);
        record.RecordDamage(ship, squad, 25);
        record.RecordLoss(town.Match.Simulation.CurrentTick, drone);
        record.RecordDamage(drone, tank, 90);
        record.RecordDamage(town.Match.GetBase(Red).CommandCore, tank, 7);
        Assert.Equal(tanks + 40, Group(UnitGroup.Tank).OwnDamage, 1);
        Assert.Equal((1, 25.0), (Group(UnitGroup.Helicopter).OwnLosses, Group(UnitGroup.Helicopter).OwnDamage));
        Assert.Equal((1, 90.0), (Group(UnitGroup.Drone).EnemyLosses, Group(UnitGroup.Drone).EnemyDamage));
        Assert.Equal(7, Group(null).EnemyDamage, 1);

        MatchHistoryGroup Group(UnitGroup? group) => record.Capture(Blue, 4000, 4000, town.Match.Simulation.CurrentTick.Value)!.Groups!.Single(item => item.Group == group);
    }

    [Fact]
    public void ALongMatchKeepsABoundedCourseFromItsStartToItsEnd()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        var recorder = new MatchHistoryRecorder(town.Entities, [Blue, Red]);
        for (ulong tick = 100; tick <= 400_000; tick += 100) recorder.OnTickCompleted(SimulationContext.ForObservation(town.Entities, new(tick), TimeSpan.FromMilliseconds(50)));
        MatchHistory history = recorder.Capture(Blue, 1000, 1000, 400_000)!;
        Assert.InRange(history.Samples.Count, MatchHistory.MaximumSamples / 2, MatchHistory.MaximumSamples);
        Assert.Equal((100UL, 400_000UL), (history.Samples[0].Tick, history.Samples[^1].Tick));
        Assert.Equal(history.Samples.OrderBy(static sample => sample.Tick), history.Samples);
    }

    [Theory]
    [InlineData(MatchDebriefOutcome.Victory)]
    [InlineData(MatchDebriefOutcome.Defeat)]
    [InlineData(MatchDebriefOutcome.Draw)]
    public void EveryResultHasAtLeastThreeReasonsAndTheyFavourTheWinner(MatchDebriefOutcome outcome)
    {
        var quiet = new MatchHistorySide(0, 0, 0, 0, 0, 0);
        Assert.Equal([MatchResultReasonKind.Ending, MatchResultReasonKind.Losses, MatchResultReasonKind.Production],
            MatchResultReasons.Explain(Report(outcome, new(1000, 1000, [], [], [], quiet, quiet))).Select(static reason => reason.Kind));

        var strong = new MatchHistorySide(40, 9, 9000, .02, .1, 0);
        var weak = new MatchHistorySide(12, 4, 3000, .4, .6, .3);
        bool won = outcome != MatchDebriefOutcome.Defeat;
        MatchHistorySample Sample(ulong tick, double winner, double loser) => won ? new(tick, winner, loser) : new(tick, loser, winner);
        var history = new MatchHistory(1000, 1000, [Sample(0, 100, 100), Sample(400, 90, 120), Sample(600, 150, 110), Sample(1000, 200, 5)],
            [won ? new(MatchForceKind.Tanks, 3, 20) : new(MatchForceKind.Tanks, 20, 3)],
            [new(300, 350, 10, 10, 2, 2, 50, 50), won ? new(500, 560, 600, 400, 1, 9, 20, 400) : new(500, 560, 600, 400, 9, 1, 400, 20)], won ? strong : weak, won ? weak : strong);
        var reasons = MatchResultReasons.Explain(Report(outcome, history));
        Assert.Equal(MatchResultReasons.Maximum, reasons.Count);
        Assert.Equal(MatchResultReasonKind.Ending, reasons[0].Kind);
        Assert.Equal(1, Assert.Single(reasons, static reason => reason.Kind == MatchResultReasonKind.Battle).Battle);
        Assert.Contains(reasons, static reason => reason.Kind == MatchResultReasonKind.Losses);
        Assert.Equal(reasons.Count, reasons.Distinct().Count());
    }

    [Fact]
    public void AReportRejectsACourseThatDoesNotFitToTheMatch()
    {
        var side = new MatchHistorySide(0, 0, 0, 0, 0, 0);
        var good = new MatchHistory(1000, 1000, [new(5, 1, 1)], [], [], side, side);
        Assert.NotNull(Report(MatchDebriefOutcome.Victory, good).History);
        foreach (MatchHistory bad in new[]
        {
            good with { Samples = [new(2000, 1, 1)] }, good with { Samples = [new(9, 1, 1), new(5, 1, 1)] }, good with { Samples = [new(5, double.NaN, 1)] },
            good with { Battles = [new(5, 6, 5000, 1, 1, 1, 1, 1)] }, good with { Losses = [new(MatchForceKind.Tanks, -1, 0)] }, good with { Own = side with { ShortSupply = 2 } },
            good with { WidthMeters = 0 }, good with { Samples = [.. Enumerable.Range(0, MatchHistory.MaximumSamples + 1).Select(static i => new MatchHistorySample((ulong)i, 1, 1))] }
        }) Assert.Throws<ArgumentException>(() => Report(MatchDebriefOutcome.Victory, bad));
    }

    private static MatchDebriefSummary Report(MatchDebriefOutcome outcome, MatchHistory history) => new(MatchDebriefSummary.CurrentSchemaVersion, 1, 1, "fixture", 20, 0, 1000, 1000,
        outcome, MatchDebriefReason.CommandCoreDestroyed, false, [new(1000, MatchDebriefEventKind.MatchEnded, 0, "RESULT", null, MatchDebriefEvidence.PublicResult)], history: history);
}
