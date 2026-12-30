using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class UnitExperienceTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    /// <summary>
    /// Without chance the better of two equal units always wins, because the simulation is deterministic. In a real fight it matters most
    /// who opens fire first, so both sides notice the other one after a random time of up to six seconds.
    /// </summary>
    [Fact]
    public void AnEliteTankWinsSixOfTenDuelsAgainstAnEqualNewOne()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        int elite = 0, plain = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            float distance = 40 + 60 * random.NextSingle(), side = -60 + 40 * random.NextSingle();
            EntityId blue = town.Unit(UnitIds.MainBattleTank, Blue, new(side, 0, 0)), red = town.Unit(UnitIds.MainBattleTank, Red, new(side, 0, distance));
            foreach (EntityId tank in new[] { blue, red })
                town.Entities.SetComponent(tank, town.Entities.GetComponent<WeaponState>(tank) with { NextFireTick = new(town.Match.Simulation.CurrentTick.Value + 10 + (ulong)random.Next(120)) });
            bool blueIsElite = random.Next(2) == 0;
            Rank(town.Entities, blueIsElite ? blue : red, UnitRank.Elite);
            int ticks = 0;
            for (; ticks < 1000 && town.Health(blue) > 0 && town.Health(red) > 0; ticks++) town.Run(1);
            Assert.True(ticks < 1000);
            if (town.Health(blue) > 0 != town.Health(red) > 0) { if (town.Health(blue) > 0 == blueIsElite) elite++; else plain++; }
            foreach (EntityId tank in new[] { blue, red }) if (town.Entities.IsAlive(tank)) town.Entities.DestroyEntity(tank);
            town.Run(1);
        }
        Assert.True(elite is >= 112 and <= 136 && elite + plain >= 190, $"{elite} won and {plain} lost");
    }

    [Fact]
    public void DamageDealtAndSurvivedTeachesButNotFromTheOwnSideOrABridge()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId blue = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 0)), red = town.Unit(UnitIds.RifleSquad, Red, new(-60, 0, 60)), friend = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 900));
        Assert.Equal(0, Experience(town.Entities, blue).Points);
        // Equal squads would destroy each other in the same moment.
        town.Entities.SetComponent(red, new HealthState(town.FullHealth(red) * .6, town.FullHealth(red)));
        while (town.Health(blue) > 0 && town.Health(red) > 0) town.Run(1);
        EntityId winner = blue;
        UnitExperience experience = Experience(town.Entities, winner);
        double lost = town.FullHealth(winner) - town.Health(winner);
        Assert.Equal(1, experience.Destroyed);
        Assert.Equal(town.FullHealth(winner) * .6, experience.DamageDealt, 6);
        Assert.Equal(lost, experience.DamageSurvived, 6);
        Assert.Equal(100 * (experience.DamageDealt + lost * UnitExperienceRules.SurvivedShare) / town.FullHealth(winner), experience.Points, 6);
        UnitServiceRecord fallen = Assert.Single(town.Match.Services.CombatRuntime.LostUnits);
        Assert.True(fallen.Lost && fallen.Unit == UnitIds.RifleSquad && fallen.Points > 0);

        UnitExperience before = Experience(town.Entities, friend);
        UnitExperienceRules.RecordDamage(town.Entities, friend, blue, 30, false, town.Match.Simulation.CurrentTick);
        Assert.Equal(before, Experience(town.Entities, friend));
        EntityId bridge = town.Entities.CreateEntity();
        town.Entities.AddComponent(bridge, new Combatant(new FactionId(2)));
        town.Entities.AddComponent(bridge, new BridgeCombat(new FactionId(2)));
        UnitExperienceRules.RecordDamage(town.Entities, friend, bridge, 30, false, town.Match.Simulation.CurrentTick);
        Assert.Equal(before, Experience(town.Entities, friend));

    }

    [Fact]
    public void EveryRankAddsItsBonusFromTheDefinitionInOnePlace()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 0));
        foreach ((UnitRank rank, double reload, double recovery, double sight) in new[] { (UnitRank.None, 1, 1, 1), (UnitRank.Seasoned, .95, 1.1, 1.05), (UnitRank.Veteran, .9, 1.2, 1.1), (UnitRank.Elite, .85, 1.3, 1.15) })
        {
            Rank(town.Entities, squad, rank);
            Assert.Equal(rank, UnitExperienceRules.RankOf(town.Entities, squad));
            (double ReloadTime, double Recovery, double Sight) factors = UnitExperienceRules.FactorsOf(town.Entities, squad);
            Assert.Equal((reload, recovery, sight), (Math.Round(factors.ReloadTime, 9), Math.Round(factors.Recovery, 9), Math.Round(factors.Sight, 9)));
            var sensor = town.Entities.GetComponent<Intelligence.VisualSensorState>(squad);
            Assert.Equal(sensor.RangeMeters * sight, UnitExperienceRules.SensorOf(town.Entities, squad, sensor).RangeMeters, 3);
            SimulationTick now = town.Match.Simulation.CurrentTick;
            town.Entities.SetComponent(squad, new SuppressionState(.5, SuppressionLevel.Suppressed, now, now));
            town.Run(5);
            double faded = .5 - town.Entities.GetComponent<SuppressionState>(squad).Value;
            Assert.Equal(town.Entities.GetComponent<SuppressionProfile>(squad).DecayPerSecond * .25 * recovery, faded, 6);
        }
        Assert.Equal(17, UnitExperienceRules.ReloadTicks(18, .95));
        Assert.Throws<InvalidOperationException>(() => (town.Match.Services.UnitDefinitions[UnitIds.RifleSquad] with { RankBonus = new(2, 0, 0) }).Validate());
    }

    [Fact]
    public void NewSoldiersAndHelpUnderFireChangeTheExperience()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 0)), carrier = town.Unit(UnitIds.InfantryFightingVehicle, Blue, new(-60, 0, 8));
        Rank(town.Entities, squad, UnitRank.Elite);
        town.Entities.SetComponent(squad, new HealthState(town.FullHealth(squad) / 2, town.FullHealth(squad)));
        Reinforce(town, squad);
        for (int tick = 0; tick < 2000 && town.Health(squad) < town.FullHealth(squad); tick++) town.Run(1);
        Assert.Equal(town.FullHealth(squad), town.Health(squad), 6);
        // Half of the soldiers are new, so half of the experience is left.
        Assert.Equal(UnitExperienceRules.ElitePoints / 2, Experience(town.Entities, squad).Points, 3);
        Assert.Equal(UnitRank.Seasoned, Experience(town.Entities, squad).Rank);

        EntityId truck = town.Unit(UnitIds.SupplyTruck, Blue, new(-60, 0, 40)), tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-60, 0, 50));
        InventoryId load = town.Entities.GetComponent<SupplyProvider>(truck).InventoryId, own = town.Entities.GetComponent<AmmunitionState>(tank).InventoryId;
        Assert.True(town.Match.Inventories.Add(load, ResourceIds.Ammunition, 50).Succeeded);
        Use(5);
        Assert.Equal(0, Experience(town.Entities, truck).Points);
        UnitExperienceRules.RecordDamage(town.Entities, town.Unit(UnitIds.RifleSquad, Red, new(-60, 0, 900)), tank, 1, false, town.Match.Simulation.CurrentTick);
        Use(5);
        Assert.Equal(UnitExperienceRules.SupplyPoints * 5 / town.Entities.GetComponent<AmmunitionState>(tank).Capacity, Experience(town.Entities, truck).SupportTasks, 3);
        Assert.Equal(Experience(town.Entities, truck).SupportTasks, Experience(town.Entities, truck).Points);

        void Use(double rounds)
        {
            Assert.True(town.Match.Inventories.Remove(own, ResourceIds.Ammunition, rounds).Succeeded);
            town.Run(100);
            Assert.Equal(town.Entities.GetComponent<AmmunitionState>(tank).Capacity, town.Match.Inventories.GetQuantity(own, ResourceIds.Ammunition), 6);
        }
    }

    [Fact]
    public void TheReportNamesThreeUnitsOfEachSideAndKeepsTheSecretsOfARunningMatch()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        SimulationTick now = town.Match.Simulation.CurrentTick;
        for (int i = 0; i < 5; i++)
        {
            EntityId blue = town.Unit(UnitIds.RifleSquad, Blue, new(-60 + i * 6, 0, 0)), red = town.Unit(UnitIds.MachineGunTeam, Red, new(-60 + i * 6, 0, 1200));
            UnitExperienceRules.RecordDamage(town.Entities, blue, red, 10 + i, destroyed: i == 4, now);
            UnitExperienceRules.RecordDamage(town.Entities, red, blue, 20 + i, destroyed: false, now);
        }
        MatchDebriefSummary running = MatchDebriefCapture.Capture(town.Match, Blue);
        Assert.Equal(3, running.BestUnits.Count);
        Assert.All(running.BestUnits, static unit => Assert.True(unit.Own));
        Assert.Equal(town.Match.Services.UnitDefinitions[UnitIds.RifleSquad].DisplayName, running.BestUnits[0].Name);
        Assert.Equal((14d, 24d, 1), (running.BestUnits[0].DamageDealt, running.BestUnits[0].DamageSurvived, running.BestUnits[0].Destroyed));

        town.Entities.DestroyEntity(town.Match.GetBase(Red).CommandCore);
        town.Run(1);
        MatchDebriefSummary over = MatchDebriefCapture.Capture(town.Match, Blue);
        Assert.Equal(3, over.BestUnits.Count(static unit => unit.Own));
        Assert.Equal(3, over.BestUnits.Count(static unit => !unit.Own));
        Assert.Equal(town.Match.Services.UnitDefinitions[UnitIds.MachineGunTeam].DisplayName, over.BestUnits[^1].Name);
        MatchDebriefSummary read = MatchDebriefSerializer.Deserialize(MatchDebriefSerializer.Serialize(over), Blue.Value);
        Assert.Equal(over.BestUnits, read.BestUnits);
    }

    [Fact]
    public void AFightLeavesTheSameExperienceInAReplayAndAfterLoading()
    {
        using var runtime = EngagementPolicyTests.Create();
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity, 8, intelligence: runtime.Intelligence,
            weapons: runtime.Services.Weapons, artilleryWeapons: runtime.Services.ArtilleryWeapons);
        runtime.Simulation.RegisterTickObserver(gateway);
        EntityRegistry entities = runtime.Simulation.Entities;
        foreach ((PlayerId side, PlayerId enemy) in new[] { (Blue, Red), (Red, Blue) })
            Assert.True(gateway.SubmitAttackMove(side, [.. runtime.GetBase(side).StartingUnits.Where(entities.HasComponent<WeaponState>)],
                entities.GetComponent<WorldTransform>(runtime.GetBase(enemy).CommandCore).Position, runtime.Simulation.CurrentTick, FormationTemplate.Compact).Accepted);
        int fought = 0;
        for (int step = 0; step < 400 && fought < 3; step++)
        {
            runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
            if (Results(runtime).Length > 0) fought++;
        }
        UnitExperience[] results = Results(runtime);
        Assert.NotEmpty(results);

        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        using var restored = MatchPersistenceService.Restore(save);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(runtime));
        foreach (MatchRuntime other in new[] { restored, replayed })
        {
            Assert.Equal(results, Results(other));
            Assert.Equal(MatchDebriefCapture.Capture(runtime, Blue).BestUnits, MatchDebriefCapture.Capture(other, Blue).BestUnits);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(other).ComputeSha256());
        }

        static UnitExperience[] Results(MatchRuntime match)
        {
            var found = new List<UnitExperience>();
            foreach (EntityId unit in match.Simulation.Entities.Query<UnitExperience>(QueryIterationOrder.StableByEntityIndex))
                if (Experience(match.Simulation.Entities, unit) is { Points: > 0 } experience) found.Add(experience);
            return [.. found];
        }
    }

    private static UnitExperience Experience(EntityRegistry entities, EntityId unit) => entities.GetComponent<UnitExperience>(unit);

    private static void Reinforce(SolidObstacleTests.Town town, EntityId squad) =>
        town.Entities.AddComponent(squad, new ReinforceOrder(EntityId.Invalid, Blue, town.Match.Simulation.CurrentTick, default, default));

    private static void Rank(EntityRegistry entities, EntityId unit, UnitRank rank) =>
        entities.SetComponent(unit, entities.GetComponent<UnitExperience>(unit) with { Points = UnitExperienceRules.PointsFor(rank) });
}
