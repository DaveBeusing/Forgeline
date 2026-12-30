using System.Numerics;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class HoldTheLineTests
{
    private static readonly PlayerId Defender = new(1), Attacker = new(2);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TheAttacksGrowAndTheDifficultyChangesOnlySizeAndTime()
    {
        var plans = HoldTheLineRules.Difficulties.Select(HoldTheLineRules.Plan).ToArray();
        for (int attack = 0; attack < HoldTheLineRules.Attacks; attack++)
        {
            Assert.True(plans[0][attack].Size <= plans[1][attack].Size && plans[1][attack].Size <= plans[2][attack].Size);
            Assert.Equal(plans[1][attack].Rank, plans[0][attack].Rank);
            Assert.Equal(plans[1][attack].Rank, plans[2][attack].Rank);
            Assert.All(plans[0][attack].Units, group => Assert.True(group.Count > 0));
            if (attack > 0) Assert.All(plans, plan => Assert.True(plan[attack].Size >= plan[attack - 1].Size && plan[attack].Rank >= plan[attack - 1].Rank));
        }

        Assert.All(plans, plan => Assert.Equal(HoldTheLineRules.Attacks, plan.Count));
        Assert.True(plans[0][^1].Size < plans[2][^1].Size);
        Assert.Equal([120, 90, 60], HoldTheLineRules.Difficulties.Select(id => HoldTheLineRules.Get(id).PauseSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(() => HoldTheLineRules.Get((OpponentDifficultyId)99));
    }

    [Theory]
    [InlineData(false, 10, 0, 0)]
    [InlineData(true, 0, 0, 5)]
    [InlineData(true, 10, 1, 5)]
    [InlineData(true, 10, 5, 3)]
    [InlineData(true, 10, 10, 1)]
    public void TheRatingFollowsTheLosses(bool held, int fielded, int lost, int rating) => Assert.Equal(rating, HoldTheLineRules.Rate(held, fielded, lost));

    [Fact]
    public void TheAttackersHaveNoBaseAndTheTownHasItsGarrison()
    {
        using var match = Create();
        EntityRegistry entities = match.Simulation.Entities;
        HoldTheLineSystem system = match.HoldTheLine!;
        Assert.DoesNotContain(Collect(entities.Query<ControllableEntity, WorldTransform>()), entity => entities.GetComponent<ControllableEntity>(entity).Owner == Attacker);
        int garrison = Collect(entities.Query<ControllableEntity, GroundMovement>()).Count(entity => entities.GetComponent<ControllableEntity>(entity).Owner == Defender &&
            Vector3.Distance(entities.GetComponent<WorldTransform>(entity).Position, system.Town) < 160);
        Assert.Equal(HoldTheLineRules.Garrison.Sum(group => group.Count), garrison);
        Assert.Equal(new HoldTheLineReadModel(HoldTheLinePhase.Preparation, 0, HoldTheLineRules.Attacks, HoldTheLineRules.PreparationSeconds, "", default, system.Town, 0, false, 0), system.Capture());

        match.Simulation.RunTicks(40, Token);
        HoldTheLineReadModel next = system.Capture();
        Assert.False(next.Direction.Length == 0);
        Assert.InRange(next.SecondsLeft, HoldTheLineRules.PreparationSeconds - 3, HoldTheLineRules.PreparationSeconds);
        Assert.True(Vector2.Distance(new(next.Arrival.X, next.Arrival.Z), new(system.Town.X, system.Town.Z)) >= HoldTheLineRules.MinimumArrivalMeters);
        Assert.False(match.GetMatchState().HasResult);
    }

    [Fact]
    public void TheMatchIsLostWithoutAnyDefence()
    {
        using var match = Create();
        EntityRegistry entities = match.Simulation.Entities;
        match.Simulation.RunTicks(20, Token);
        RemoveUnits(match, Defender);
        match.HoldTheLine!.Hurry();
        match.Simulation.RunTicks(40, Token);
        EntityId[] attackers = UnitsOf(match, Attacker);
        Assert.Equal(HoldTheLineRules.Waves[0].Size, attackers.Length);
        Assert.Equal((HoldTheLinePhase.Attack, 1), (match.HoldTheLine.Capture().Phase, match.HoldTheLine.Capture().Attack));
        Assert.All(attackers, unit => Assert.InRange(Vector2.Distance(Flat(entities, unit), new(match.HoldTheLine.Arrival.X, match.HoldTheLine.Arrival.Z)), 0, 120));

        // The way itself takes minutes, so the test puts the squads into the town.
        for (int i = 0; i < attackers.Length; i++)
        {
            WorldTransform place = entities.GetComponent<WorldTransform>(attackers[i]);
            entities.SetComponent(attackers[i], place with { Position = new(match.HoldTheLine.Town.X + i * 3, place.Position.Y, match.HoldTheLine.Town.Z) });
        }

        match.Simulation.RunTicks((ulong)(HoldTheLineRules.CaptureSeconds - 2) * FixedTickClock.DefaultTicksPerSecond, Token);
        Assert.False(match.GetMatchState().HasResult);
        Assert.True(match.HoldTheLine.Capture().CaptureSeconds > 0);
        match.Simulation.RunTicks(4 * FixedTickClock.DefaultTicksPerSecond, Token);
        MatchState state = match.GetMatchState();
        Assert.Equal((MatchOutcome.Victory, MatchTerminationReason.TownLost, Attacker), (state.Outcome, state.TerminationReason, state.Winner));
        Assert.Equal((MatchDebriefReason.TownLost, 0), (MatchDebriefCapture.Capture(match, Defender).Reason, MatchDebriefCapture.Capture(match, Defender).TownRating));
    }

    [Fact]
    public void TenBeatenAttacksWinTheMatch()
    {
        using var match = Create();
        match.Simulation.RunTicks(20, Token);
        var directions = new List<string>();
        for (int attack = 1; attack <= HoldTheLineRules.Attacks; attack++)
        {
            directions.Add(match.HoldTheLine!.Capture().Direction);
            match.HoldTheLine.Hurry();
            match.Simulation.RunTicks(40, Token);
            Assert.Equal((HoldTheLinePhase.Attack, attack), (match.HoldTheLine.Capture().Phase, match.HoldTheLine.Capture().Attack));
            Assert.Equal(HoldTheLineRules.Waves[attack - 1].Size, UnitsOf(match, Attacker).Length);
            Assert.False(match.GetMatchState().HasResult);
            RemoveUnits(match, Attacker);
            match.Simulation.RunTicks(20, Token);
        }

        MatchState state = match.GetMatchState();
        Assert.Equal((MatchOutcome.Victory, MatchTerminationReason.TownHeld, Defender), (state.Outcome, state.TerminationReason, state.Winner));
        MatchDebriefSummary report = MatchDebriefCapture.Capture(match, Defender);
        Assert.Equal((MatchDebriefReason.TownHeld, 5), (report.Reason, report.TownRating));
        for (int i = 1; i < directions.Count; i++) Assert.NotEqual(directions[i - 1], directions[i]);
    }

    [Fact]
    public void TheMatchIsLostWithTheCommandCore()
    {
        using var match = Create();
        match.Simulation.RunTicks(20, Token);
        EntityRegistry entities = match.Simulation.Entities;
        foreach (EntityId core in Collect(entities.Query<CommandFacility, ControllableEntity>())) entities.DestroyEntity(core);
        match.Simulation.RunTicks(40, Token);
        MatchState state = match.GetMatchState();
        Assert.Equal((MatchTerminationReason.CommandCoreDestroyed, Attacker), (state.TerminationReason, state.Winner));
    }

    [Fact]
    public void ASaveDuringAnAttackGoesOnTheSameWay()
    {
        using var original = Create();
        original.Simulation.RunTicks((HoldTheLineRules.PreparationSeconds + 20) * FixedTickClock.DefaultTicksPerSecond, Token);
        Assert.Equal(HoldTheLinePhase.Attack, original.HoldTheLine!.Capture().Phase);
        using var restored = MatchPersistenceService.RestoreCancellable(MatchPersistenceService.CaptureSave(original), Token);
        Assert.Equal(original.HoldTheLine.Capture(), restored.HoldTheLine!.Capture());
        original.Simulation.RunTicks(200, Token);
        restored.Simulation.RunTicks(200, Token);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    [Fact]
    public void OtherMatchesKnowNothingOfTheTown()
    {
        MatchRuntimeSettings usual = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, seed: 831);
        Assert.DoesNotContain(nameof(MatchScenarioSettings.HoldTheLineDifficulty), JsonSerializer.Serialize(usual.Scenario), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => (usual.Scenario with { HoldTheLineDifficulty = OpponentDifficultyId.Hard }).Validate());
        Assert.Throws<InvalidOperationException>(() => (usual.Scenario with { MatchType = SkirmishMatchType.HoldTheLine, HoldTheLineDifficulty = (OpponentDifficultyId)9 }).Validate());
    }

    private static MatchRuntime Create()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, seed: 831);
        return MatchRuntime.Create(settings with
        {
            Scenario = settings.Scenario with { MatchType = SkirmishMatchType.HoldTheLine, HoldTheLineDifficulty = OpponentDifficultyId.Standard }
        }, Token);
    }

    private static List<EntityId> Collect<TFirst, TSecond>(EntityQuery<TFirst, TSecond> query) where TFirst : struct where TSecond : struct
    {
        var found = new List<EntityId>();
        foreach (EntityId entity in query) found.Add(entity);
        return found;
    }

    private static Vector2 Flat(EntityRegistry entities, EntityId unit)
    {
        Vector3 position = entities.GetComponent<WorldTransform>(unit).Position;
        return new(position.X, position.Z);
    }

    private static EntityId[] UnitsOf(MatchRuntime match, PlayerId owner) => [.. Collect(match.Simulation.Entities.Query<ControllableEntity, GroundMovement>())
        .Where(unit => match.Simulation.Entities.GetComponent<ControllableEntity>(unit).Owner == owner)];

    private static void RemoveUnits(MatchRuntime match, PlayerId owner)
    {
        foreach (EntityId unit in UnitsOf(match, owner)) match.Simulation.Entities.DestroyEntity(unit);
    }
}
