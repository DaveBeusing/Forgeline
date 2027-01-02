using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Game.Tests.OpponentForceMixTests;

namespace ForgeLine.Game.Tests;

public sealed class OpponentAlarmTests
{
    private static readonly PlayerId Computer = new(1), Enemy = new(2);

    [Fact]
    public void AShotAtABuildingCallsTheDefendersEvenWhenNobodySeesWhoFired()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false, mainForce: false);
        Vector3 home = Home(match, Computer);
        EntityId tank = Create(match, UnitIds.MainBattleTank, Home(match, Enemy), Enemy), building = BuildingAt(match, home, 60, 300);
        BuildingAlarm.Record(match.Simulation.Entities, tank, building, match.Simulation.CurrentTick);

        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Vector3 place = match.Simulation.Entities.GetComponent<WorldTransform>(building).Position;
        Assert.NotEmpty(Defenders(match, place));
        Assert.Empty(match.Intelligence.CaptureContacts(new(1)));
    }

    [Fact]
    public void AircraftGunsAndOwnUnitsRaiseNoAlarm()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false, mainForce: false);
        EntityRegistry entities = match.Simulation.Entities;
        EntityId building = BuildingAt(match, Home(match, Computer), 60, 300);
        foreach ((UnitId kind, PlayerId owner) in new[] { (UnitIds.MobileArtillery, Enemy), (UnitIds.Gunship, Enemy), (UnitIds.MainBattleTank, Computer) })
            BuildingAlarm.Record(entities, Create(match, kind, Home(match, Enemy) + new Vector3(60, 0, 60), owner), building, match.Simulation.CurrentTick);
        Assert.Equal(0, entities.GetComponentCount<BuildingAlarm>());
    }

    [Fact]
    public void KnownTanksAreAnsweredBeforeTheMainForceStands()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: true, mainForce: false);
        match.Simulation.RunTicks(400, TestContext.Current.CancellationToken);
        Assert.True(AntiTankTeams(match) > 0);

        using MatchRuntime unseen = Battle(new(), knownEnemies: false, mainForce: false);
        unseen.Simulation.RunTicks(400, TestContext.Current.CancellationToken);
        Assert.Equal(0, AntiTankTeams(unseen));
    }

    /// <summary>Teams and orders for them.</summary>
    private static int AntiTankTeams(MatchRuntime match)
    {
        EntityRegistry entities = match.Simulation.Entities;
        int count = match.CountUnits(Computer, UnitIds.AntiTankTeam);
        foreach (EntityId request in entities.Query<UnitProductionRequest>(QueryIterationOrder.StableByEntityIndex)) if (entities.GetComponent<UnitProductionRequest>(request).UnitId == UnitIds.AntiTankTeam) count++;
        return count;
    }

    private static EntityId BuildingAt(MatchRuntime match, Vector3 home, float from, float to)
    {
        EntityRegistry entities = match.Simulation.Entities;
        foreach (EntityId entity in entities.Query<CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<CompletedBuilding>(entity).Owner == Computer && Vector3.Distance(entities.GetComponent<WorldTransform>(entity).Position, home) is var distance && distance >= from && distance <= to) return entity;
        throw new InvalidOperationException("No building in this distance.");
    }

    private static EntityId[] Defenders(MatchRuntime match, Vector3 place)
    {
        EntityRegistry entities = match.Simulation.Entities;
        var found = new List<EntityId>();
        foreach (EntityId unit in entities.Query<CombatOrderState>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<CombatOrderState>(unit) is { Kind: CombatOrderKind.AttackMove, HasDestination: true } order && Vector3.Distance(order.Destination, place) < 90) found.Add(unit);
        return [.. found];
    }
}
