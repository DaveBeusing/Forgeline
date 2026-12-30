using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class OpponentCommanderTests
{
    private static MatchRuntimeSettings Settings(OpponentCommanderId commander, MatchScenarioProfile profile = MatchScenarioProfile.Gameplay)
    {
        var settings = CentralDivideScenario.CreateHeadless(profile, 2026, enableDebugCapture: true);
        return settings with { Scenario = OpponentCommanders.Apply(settings.Scenario, new Dictionary<ulong, OpponentCommanderId> { [1] = commander, [2] = commander }) };
    }

    [Fact]
    public void EveryCommanderIsAValidProfileOnTopOfEveryDifficulty()
    {
        Assert.Equal(4, OpponentCommanders.All.Count);
        Assert.Equal(4, OpponentCommanders.All.Select(c => c.Key).Distinct().Count());
        var seen = new HashSet<string>();
        foreach (var difficulty in OpponentDifficultyProfiles.All)
        {
            Assert.Equal(difficulty.Configuration, OpponentCommanders.Lead(difficulty.Configuration, OpponentCommanderId.None));
            foreach (var commander in OpponentCommanders.All)
            {
                var configuration = OpponentCommanders.Lead(difficulty.Configuration, commander.Id);
                configuration.Validate();
                Assert.True(seen.Add(OpponentDifficultyProfiles.Identify(configuration)));
                // A commander is a style. What makes a level hard stays the same.
                Assert.Equal(difficulty.Configuration.ReactionCadenceTicks, configuration.ReactionCadenceTicks);
                Assert.Equal(difficulty.Configuration.MaximumQueuedUnitsPerFacility, configuration.MaximumQueuedUnitsPerFacility);
                Assert.Equal(difficulty.Configuration.Tools, configuration.Tools);
            }
        }

        Assert.DoesNotContain("custom", seen);
        Assert.Throws<ArgumentOutOfRangeException>(() => OpponentCommanders.Get((OpponentCommanderId)9));
        Assert.Throws<ArgumentOutOfRangeException>(() => (new SkirmishCommanderPolicy { ExtraTanks = 9 }).Validate());
        Assert.Throws<ArgumentException>(() => OpponentCommanders.Apply(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Gameplay),
            new Dictionary<ulong, OpponentCommanderId> { [7] = OpponentCommanderId.Fox }));
    }

    [Fact]
    public void ASeedAlwaysDrawsTheSameCommanderAndAllOfThemAppearEquallyOften()
    {
        var counts = new Dictionary<OpponentCommanderId, int>();
        for (ulong seed = 0; seed < 4000; seed++)
        {
            var drawn = OpponentCommanders.Draw(seed);
            Assert.Equal(drawn, OpponentCommanders.Draw(seed));
            counts[drawn] = counts.GetValueOrDefault(drawn) + 1;
        }

        Assert.Equal(4, counts.Count);
        Assert.All(counts.Values, count => Assert.InRange(count, 850, 1150));
    }

    [Fact]
    public void TheCommanderStaysInSavesAndReplays()
    {
        using var match = CentralDivideScenario.Create(Settings(OpponentCommanderId.Wall), TestContext.Current.CancellationToken);
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(match)));
        using var restored = MatchPersistenceService.Restore(save);
        Assert.Equal(OpponentCommanderId.Wall, restored.RuntimeSettings.Scenario.OpponentConfigurations[2].Commander.Id);
        Assert.Equal(match.RuntimeSettings.Scenario.OpponentConfigurations[2], restored.RuntimeSettings.Scenario.OpponentConfigurations[2]);
        var replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match)));
        Assert.Equal(OpponentCommanderId.Wall, replay.Configuration.Scenario.OpponentConfigurations[2].Commander.Id);
    }

    [Fact]
    public void TheReportNamesTheEnemyCommanderOnlyAfterTheMatch()
    {
        using var match = CentralDivideScenario.Create(Settings(OpponentCommanderId.Fox), TestContext.Current.CancellationToken);
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.Equal(OpponentCommanderId.None, MatchDebriefCapture.Capture(match, new(1)).EnemyCommander);
        Assert.True(match.Simulation.Entities.DestroyEntity(match.GetBase(new(2)).CommandCore));
        match.RunUntil(m => m.GetMatchState().IsTerminal, 200, TestContext.Current.CancellationToken);
        var report = MatchDebriefCapture.Capture(match, new(1));
        Assert.Equal(OpponentCommanderId.Fox, report.EnemyCommander);
        Assert.Equal(OpponentCommanderId.Fox, MatchDebriefSerializer.Deserialize(MatchDebriefSerializer.Serialize(report), 1).EnemyCommander);
    }
}
