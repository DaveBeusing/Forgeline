using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Game.Tests.OpponentForceMixTests;

namespace ForgeLine.Game.Tests;

public sealed class OpponentAirDefenceTests
{
    private static readonly PlayerId Computer = new(1), Enemy = new(2);

    [Fact]
    public void KnownHelicoptersAreAnsweredWithUnitsAndPositionsAtTheBase()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityId[] aircraft = [Fly(match, UnitIds.Gunship, new(260, 0, 150)), Fly(match, UnitIds.Gunship, new(300, 0, 150))];
        match.Simulation.RunTicks(1_500, TestContext.Current.CancellationToken);
        EntityRegistry entities = match.Simulation.Entities;
        OpponentUnitChoice[] choices = Choices(match);
        Assert.Contains(choices, static choice => choice.Reason == OpponentUnitReason.KnownAircraft && choice.Unit == "directorate.unit.air_defence_team");
        Assert.Contains(choices, static choice => choice.Reason == OpponentUnitReason.KnownAircraft && choice.Unit == "directorate.unit.flak_tank");
        // Tanks and guns do not run after something that they cannot hit.
        foreach (EntityId unit in Own(entities).Where(unit => !Reaches(match.Services.UnitDefinitions[entities.GetComponent<UnitIdentity>(unit).UnitId])))
            if (entities.TryGetComponent(unit, out CombatOrderState order)) Assert.True(!aircraft.Contains(order.ExplicitTarget), $"{match.Services.UnitDefinitions[entities.GetComponent<UnitIdentity>(unit).UnitId].Key} attacks an aircraft");
        EntityId[] teams = [.. Own(entities).Where(unit => entities.GetComponent<UnitIdentity>(unit).UnitId == UnitIds.AirDefenceTeam)];
        Assert.NotEmpty(teams);
        Assert.All(teams, team => Assert.InRange(Vector3.Distance(entities.GetComponent<WorldTransform>(team).Position, Home(match, Computer)), 0, 450));
        bool Reaches(UnitDefinition unit) => unit.WeaponId.IsSpecified && match.Services.Weapons.GetRequired(unit.WeaponId).Effectiveness.CanEngage(TargetClass.Helicopter);
        // The army still consists of other units.
        Assert.InRange(Share(match), .01, SkirmishOpponentSystem.AirborneEnemyShare);
    }

    [Fact]
    public void AircraftThatNobodyHasNoticedChangeNoDecision()
    {
        Assert.Equal(Decisions(aircraft: false), Decisions(aircraft: true));

        static string Decisions(bool aircraft)
        {
            using MatchRuntime match = Battle(new(), knownEnemies: false);
            // The same units on the ground in both cases, so that nothing but the aircraft differs.
            for (int i = 0; i < 3 && aircraft; i++) Fly(match, UnitIds.Gunship, Home(match, Enemy) - Home(match, Computer) + new Vector3(i * 40, 0, 60));
            match.Simulation.RunTicks(1_200, TestContext.Current.CancellationToken);
            return string.Join('\n', match.Opponents.CaptureUnitChoices().Where(static choice => choice.Player == Computer.Value).Select(static choice => choice.ToString())
                .Concat(match.Opponents.CaptureToolUses().Where(static use => use.Player == Computer.Value).Select(static use => use.ToString())));
        }
    }

    [Fact]
    public void WithTheToolSwitchedOffNobodyLooksUp()
    {
        using MatchRuntime match = Battle(new() { Tools = OpponentTools.All & ~OpponentTools.AirDefence & ~OpponentTools.EarlyAirDefence }, knownEnemies: false);
        Fly(match, UnitIds.Gunship, new(260, 0, 150));
        match.Simulation.RunTicks(800, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(Choices(match), static choice => choice.Reason is OpponentUnitReason.KnownAircraft or OpponentUnitReason.AircraftPossible);
    }

    [Fact]
    public void DronesAreAnsweredWithAJammerThatIsSwitchedOn()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        for (int i = 0; i < 3; i++) Fly(match, UnitIds.ReconDrone, new(230 + i * 20, 0, 160));
        EntityId jammer = Create(match, UnitIds.JammingVehicle, Home(match, Computer) + new Vector3(150, 0, 150));
        match.Simulation.Entities.SetComponent(jammer, match.Simulation.Entities.GetComponent<Jammer>(jammer) with { Wanted = false });
        match.Simulation.RunTicks(200, TestContext.Current.CancellationToken);
        Assert.True(match.Simulation.Entities.GetComponent<Jammer>(jammer).Wanted);
    }

    [Theory]
    [InlineData(420, true)]
    [InlineData(1_100, false)]
    public void ATeamMeetsAnAircraftNearTheBaseButDoesNotFollowItAway(float fromHome, bool meets)
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match, Computer), way = Vector3.Normalize(new(1, 0, .6f));
        EntityId team = Create(match, UnitIds.AirDefenceTeam, home + way * 80);
        EntityId aircraft = Fly(match, UnitIds.Gunship, way * fromHome);
        // Somebody has to see it.
        Create(match, UnitIds.ScoutVehicle, home + way * (fromHome - 60));
        float nearest = float.PositiveInfinity, farthest = 0;
        for (int i = 0; i < 60; i++)
        {
            match.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
            Vector3 position = entities.GetComponent<WorldTransform>(team).Position;
            nearest = MathF.Min(nearest, Flat(position - entities.GetComponent<WorldTransform>(aircraft).Position));
            farthest = MathF.Max(farthest, Flat(position - home));
        }
        if (meets) Assert.InRange(nearest, 0, 280);
        Assert.InRange(farthest, 0, 520);

        static float Flat(Vector3 value) => (value with { Y = 0 }).Length();
    }

    [Fact]
    public void ALauncherThatHasBeenLocatedLeavesItsPlace()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        EntityId launcher = Create(match, UnitIds.AirDefenceLauncher, Home(match, Computer) + new Vector3(60, 0, 190));
        entities.SetComponent(launcher, new FirePolicyState(FirePolicy.HoldFire));
        match.Simulation.RunTicks(600, TestContext.Current.CancellationToken);
        Vector3 before = entities.GetComponent<WorldTransform>(launcher).Position;
        match.Simulation.RunTicks(700, TestContext.Current.CancellationToken);
        Assert.InRange(Vector3.Distance(before, entities.GetComponent<WorldTransform>(launcher).Position), 0, 5);
        Fly(match, UnitIds.Gunship, new(260, 0, 150));
        match.Simulation.RunTicks(500, TestContext.Current.CancellationToken);
        Assert.True(Vector3.Distance(before, entities.GetComponent<WorldTransform>(launcher).Position) > 50);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAnEngineerASiteDoesNotKeepBackSteelForever(bool engineer)
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        foreach (EntityId unit in Own(entities).Where(unit => ObstacleClearing.IsEngineer(entities, unit))) entities.DestroyEntity(unit);
        Vector3 place = Home(match, Computer) + new Vector3(0, 0, 120);
        if (engineer) Create(match, UnitIds.CombatEngineer, place + new Vector3(400, 0, 0));
        EntityId core = match.GetBase(Computer).CommandCore;
        BuildingDefinition position = match.Services.BuildingDefinitions[BuildingIds.AirDefencePosition];
        foreach (BuildingResourceCost cost in position.Costs) match.Inventories.Add(match.GetBase(Computer).StartingInventory, cost.ResourceId, cost.Quantity);
        for (int step = 0; step < 12 && Sites() == 0; step++)
            match.Simulation.SubmitCommand(new BuildCommand(Computer, position.Id, place + new Vector3(step * 24 - 120, 0, step % 3 * 24), BuildingOrientation.North, core, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        bool began = Sites() > 0;
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.True(began || !engineer, "No site began, so the test shows nothing.");
        Assert.Equal(engineer, Sites() > 0);

        int Sites()
        {
            int count = 0;
            foreach (EntityId site in entities.Query<ConstructionSite>(QueryIterationOrder.StableByEntityIndex))
                if (entities.GetComponent<ConstructionSite>(site) is { } state && state.Owner == Computer && state.BuildingId == position.Id) count++;
            return count;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AgainstAircraftAloneItDoesNotWaitForATankAtTheWaypoint(bool aircraft)
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        if (aircraft) for (int i = 0; i < 2; i++) Fly(match, UnitIds.Gunship, new(260 + i * 40, 0, 150));
        match.Simulation.RunTicks(400, TestContext.Current.CancellationToken);
        bool committed = false;
        foreach (EntityId controller in match.Simulation.Entities.Query<SkirmishOpponentController, SkirmishOpponentState>(QueryIterationOrder.StableByEntityIndex))
            if (match.Simulation.Entities.GetComponent<SkirmishOpponentController>(controller).Player == Computer)
                committed = match.Simulation.Entities.GetComponent<SkirmishOpponentState>(controller).DeepOffensiveCommitted;
        Assert.Equal(aircraft, committed);
    }

    // Aircraft that only fly there. They have so much health that nothing changes while the opponent decides.
    private static EntityId Fly(MatchRuntime match, UnitId kind, Vector3 fromHome)
    {
        EntityRegistry entities = match.Simulation.Entities;
        EntityId unit = Create(match, kind, Home(match, Computer) + fromHome, Enemy);
        Vector3 place = entities.GetComponent<WorldTransform>(unit).Position + new Vector3(0, 60, 0);
        entities.SetComponent(unit, new WorldTransform(place, Quaternion.Identity, Vector3.One));
        entities.SetComponent(unit, AirMovementState.At(place));
        entities.SetComponent(unit, new HealthState(1_000_000, 1_000_000));
        if (entities.HasComponent<FirePolicyState>(unit)) entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        return unit;
    }

    private static OpponentUnitChoice[] Choices(MatchRuntime match) => [.. match.Opponents.CaptureUnitChoices().Where(static choice => choice.Player == Computer.Value)];

    private static EntityId[] Own(EntityRegistry entities) => OwnUnits(entities).ToArray();

    private static List<EntityId> OwnUnits(EntityRegistry entities)
    {
        var units = new List<EntityId>();
        foreach (EntityId unit in entities.Query<UnitIdentity, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
            if (entities.GetComponent<ControllableEntity>(unit).Owner == Computer) units.Add(unit);
        return units;
    }

    private static double Share(MatchRuntime match)
    {
        double army = 0, defence = 0;
        foreach (EntityId unit in Own(match.Simulation.Entities))
        {
            UnitDefinition definition = match.Services.UnitDefinitions[match.Simulation.Entities.GetComponent<UnitIdentity>(unit).UnitId];
            if (definition.Roles.Has(UnitRole.Truck)) continue;
            double price = definition.Costs.Sum(static cost => cost.Quantity);
            army += price;
            if (definition.Roles.Has(UnitRole.AirDefence)) defence += price;
        }
        return defence / army;
    }
}
