using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Game.Tests.OpponentForceMixTests;

namespace ForgeLine.Game.Tests;

public sealed class OpponentAirAttackTests
{
    private const OpponentTools Air = OpponentTools.Drones | OpponentTools.AirLift | OpponentTools.AirAttacks;
    private static readonly PlayerId Computer = new(1), Enemy = new(2);

    [Fact]
    public void EveryKindOfAirUnitIsOrderedOnceItsBuildingStands()
    {
        using MatchRuntime match = Prepared(new());
        match.Simulation.RunTicks(2_400, TestContext.Current.CancellationToken);
        string[] ordered = [.. Choices(match).Where(static choice => choice.Reason == OpponentUnitReason.AttackFromTheAir).Select(static choice => choice.Unit)];
        Assert.Contains("directorate.unit.drone_team", ordered);
        Assert.Contains("directorate.unit.transport_helicopter", ordered);
        Assert.Contains("directorate.unit.gunship", ordered);
        Assert.Contains("directorate.unit.ground_attack_aircraft", ordered);
        Assert.Contains("directorate.unit.fighter", ordered);
    }

    [Fact]
    public void AnEasyOpponentHasDronesAndTransportFlightsOnly()
    {
        using MatchRuntime match = Prepared(new() { Tools = OpponentDifficultyProfiles.Get(OpponentDifficultyId.Easy).Configuration.Tools });
        match.Simulation.RunTicks(2_400, TestContext.Current.CancellationToken);
        string[] ordered = [.. Choices(match).Where(static choice => choice.Reason == OpponentUnitReason.AttackFromTheAir).Select(static choice => choice.Unit)];
        Assert.Equal(["directorate.unit.drone_team", "directorate.unit.transport_helicopter"], ordered.Order());
    }

    [Fact]
    public void GunshipsMeetABreakthroughAndNameTheReason()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: true);
        EntityRegistry entities = match.Simulation.Entities;
        EntityId gunship = Lift(match, UnitIds.Gunship, new(60, 0, 60));
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.Equal(OpponentAirTaskKind.Gunships, TaskOf(entities, gunship)?.Kind);
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirAttacks, Reason: OpponentToolReason.Breakthrough });
        double before = Health(entities, Enemy);
        match.Simulation.RunTicks(600, TestContext.Current.CancellationToken);
        Assert.True(Health(entities, Enemy) < before);
    }

    [Fact]
    public void EnemiesThatNobodyHasSeenAreNoTarget()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityId gunship = Lift(match, UnitIds.Gunship, new(60, 0, 60));
        match.Simulation.RunTicks(400, TestContext.Current.CancellationToken);
        Assert.Null(TaskOf(match.Simulation.Entities, gunship));
        Assert.DoesNotContain(Uses(match), static use => (use.Tool & Air) != 0);
    }

    [Fact]
    public void KnownAirDefenceNextToTheTargetKeepsGunshipsAway()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: true);
        for (int i = 0; i < 4; i++) Create(match, UnitIds.FlakTank, Home(match, Computer) + new Vector3(340 + i * 14, 0, 350), Enemy);
        match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        EntityId gunship = Lift(match, UnitIds.Gunship, new(-60, 0, -60));
        match.Simulation.RunTicks(100, TestContext.Current.CancellationToken);
        Assert.Null(TaskOf(match.Simulation.Entities, gunship));
    }

    [Fact]
    public void LossesAboveTheValueEndATaskAndLeaveAWarning()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: true);
        EntityRegistry entities = match.Simulation.Entities;
        EntityId gunship = Lift(match, UnitIds.Gunship, new(60, 0, 60));
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        EntityId task = ((EntityId[])[.. entities.Query<OpponentAirTask>(QueryIterationOrder.StableByEntityIndex)])[0];
        entities.SetComponent(task, entities.GetComponent<OpponentAirTask>(task) with { Value = 10 });
        HealthState health = entities.GetComponent<HealthState>(gunship);
        entities.SetComponent(gunship, new HealthState(health.Maximum * .4, health.Maximum));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        Assert.False(entities.IsAlive(task));
        Assert.Equal(1, entities.GetComponentCount<OpponentAirWarning>());
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirAttacks, Reason: OpponentToolReason.TooManyLosses });
    }

    [Fact]
    public void ADroneTeamAttacksAVehicleAndNoTwoTeamsTheSame()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: true);
        EntityRegistry entities = match.Simulation.Entities;
        EntityId[] teams = [Create(match, UnitIds.DroneTeam, Home(match, Computer) + new Vector3(60, 0, 80)), Create(match, UnitIds.DroneTeam, Home(match, Computer) + new Vector3(80, 0, 80))];
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        EntityId[] targets = [.. teams.Select(team => entities.GetComponent<CombatOrderState>(team)).Where(static order => order.Kind == CombatOrderKind.Attack).Select(static order => order.ExplicitTarget)];
        Assert.Equal(2, targets.Length);
        Assert.NotEqual(targets[0], targets[1]);
    }

    [Fact]
    public void AnIdleGunshipFliesAPatrol()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityId gunship = Lift(match, UnitIds.Gunship, new(60, 0, 60));
        bool flew = false;
        for (int i = 0; i < 40 && !flew; i++)
        {
            match.Simulation.RunTicks(100, TestContext.Current.CancellationToken);
            flew = TaskOf(match.Simulation.Entities, gunship)?.Kind == OpponentAirTaskKind.Patrol;
        }
        Assert.True(flew);
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirAttacks, Reason: OpponentToolReason.WatchTheFront });
    }

    [Fact]
    public void ALocatedLauncherIsAttackedByAircraft()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 place = Home(match, Computer) + new Vector3(560, 0, 560);
        Create(match, UnitIds.ReconTeam, place - new Vector3(200, 0, 0));
        EntityId launcher = Create(match, UnitIds.AirDefenceLauncher, place, Enemy);
        entities.SetComponent(launcher, new FirePolicyState(FirePolicy.HoldFire));
        entities.SetComponent(launcher, new HealthState(100_000, 100_000));
        match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        EntityId aircraft = Lift(match, UnitIds.GroundAttackAircraft, new(-100, 60, -100));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        Assert.True(TaskOf(entities, aircraft)?.Kind == OpponentAirTaskKind.Strike, Describe(match));
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirAttacks, Reason: OpponentToolReason.LocatedLauncher });
    }

    [Fact]
    public void FightersMeetKnownAircraft()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        EntityId fighter = Lift(match, UnitIds.Fighter, new(-100, 60, -100));
        EntityId enemy = Lift(match, UnitIds.Gunship, new(250, 0, 200), Enemy);
        entities.SetComponent(enemy, new HealthState(100_000, 100_000));
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.Equal(OpponentAirTaskKind.Patrol, TaskOf(entities, fighter)?.Kind);
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirAttacks, Reason: OpponentToolReason.KnownAircraft });
    }

    [Fact]
    public void SquadsLandAtAKnownGunBehindTheFrontAndAttackIt()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 place = new(560, 0, 560);
        Create(match, UnitIds.ReconTeam, Home(match, Computer) + place - new Vector3(200, 0, 0));
        EntityId gun = Create(match, UnitIds.MobileArtillery, Home(match, Computer) + place, Enemy);
        entities.SetComponent(gun, new HealthState(100_000, 100_000));
        EntityId helicopter = Lift(match, UnitIds.TransportHelicopter, new(200, 0, 200));
        OpponentAirTask? landing = null;
        for (int i = 0; i < 60 && landing is not { Landed: true }; i++)
        {
            match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
            landing = TaskOf(entities, helicopter) is { Kind: OpponentAirTaskKind.Landing } task ? task : null;
        }
        Assert.True(landing is { Landed: true }, Describe(match));
        Assert.InRange(Vector3.Distance(entities.GetComponent<WorldTransform>(landing!.Value.Second).Position, Home(match, Computer) + place), 0, 260);
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirLift, Reason: OpponentToolReason.BehindTheFront });
    }

    [Fact]
    public void TroopsFarFromEveryDepotGetALoad()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        InventoryId store = entities.GetComponent<InventoryStorage>(match.GetBase(Computer).CommandCore).InventoryId;
        match.Inventories.Add(store, ResourceIds.Ammunition, 900);
        EntityId tank = Create(match, UnitIds.MainBattleTank, Home(match, Computer) + new Vector3(500, 0, 300));
        InventoryId rounds = entities.GetComponent<AmmunitionState>(tank).InventoryId;
        match.Inventories.Remove(rounds, ResourceIds.Ammunition, match.Inventories.GetAvailableQuantity(rounds, ResourceIds.Ammunition) * .9);
        EntityId helicopter = Lift(match, UnitIds.TransportHelicopter, new(60, 0, 60));
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.Equal(OpponentAirTaskKind.Supply, TaskOf(entities, helicopter)?.Kind);
        Assert.Contains(Uses(match), static use => use is { Tool: OpponentTools.AirLift, Reason: OpponentToolReason.CutOff });
    }

    [Fact]
    public void GunshipsFlyAroundAirDefenceThatIsKnown()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match, Computer), target = home + new Vector3(900, 0, 900), flak = home + new Vector3(450, 0, 450);
        foreach (Vector3 place in new[] { target, flak }) Create(match, UnitIds.ReconTeam, place + new Vector3(-150, 0, 60));
        foreach ((UnitId kind, Vector3 place) in new[] { (UnitIds.FlakTank, flak), (UnitIds.MobileArtillery, target) })
        {
            EntityId enemy = Create(match, kind, place, Enemy);
            entities.SetComponent(enemy, new HealthState(100_000, 100_000));
            if (entities.HasComponent<FirePolicyState>(enemy)) entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        }

        match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        EntityId gunship = Lift(match, UnitIds.Gunship, new(-60, 0, -60));
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
        OpponentAirTask? task = TaskOf(entities, gunship);
        Assert.True(task is { Kind: OpponentAirTaskKind.Gunships, Way: not null }, Describe(match));
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < 60 && TaskOf(entities, gunship) is { Way: not null }; i++)
        {
            match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
            Vector3 way = entities.GetComponent<WorldTransform>(gunship).Position - flak;
            nearest = MathF.Min(nearest, new Vector2(way.X, way.Z).Length());
        }
        Assert.InRange(nearest, 350, 5_000);
    }

    [Fact]
    public void AnAttackFromTheAirSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026);
        MatchComposition basis = settings.Composition;
        Vector3 west = default;
        MatchComposition composition = basis with
        {
            Key = "opponent-air-attack",
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                SkirmishStartingBase result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                if (start.Player == Computer)
                {
                    west = entities.GetComponent<WorldTransform>(result.CommandCore).Position;
                    foreach ((UnitId kind, Vector3 place) in new[] { (UnitIds.Gunship, new Vector3(80, 0, 60)), (UnitIds.ReconTeam, new Vector3(300, 0, 0)) })
                        factory.Create(content.Units[kind] with { InitialFuelFraction = 1, InitialAmmunitionFraction = 1 }, west + place, Computer);
                }
                else
                {
                    int parked = 0;
                    foreach (EntityId unit in result.StartingUnits)
                        if (entities.GetComponent<UnitIdentity>(unit).UnitId == UnitIds.CargoTruck) entities.SetComponent(unit, new WorldTransform(west + new Vector3(420, 0, parked++ * 12), Quaternion.Identity, Vector3.One));
                }

                return result;
            }
        };
        settings = settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(true, false) };
        using MatchRuntime original = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        Assert.True(original.RunUntil(static match => match.Simulation.Entities.GetComponentCount<OpponentAirTask>() > 0, 1_000, TestContext.Current.CancellationToken), Describe(original));
        using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original))), Resolve);
        using MatchRuntime playback = MatchPersistenceService.PlayReplay(MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(original))), Resolve);
        foreach (ulong ticks in new ulong[] { 0, 1, 60, 300 })
        {
            foreach (MatchRuntime match in new[] { original, restored, playback }) match.Simulation.RunTicks(ticks, TestContext.Current.CancellationToken);
            string expected = MatchAuthoritativeSnapshot.Capture(original).ComputeSha256();
            Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
            Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(playback).ComputeSha256());
        }

        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
    }

    // A battle with all research done and with a helipad and an airfield whose stores are full.
    private static MatchRuntime Prepared(SkirmishOpponentConfiguration configuration)
    {
        MatchRuntime match = Battle(configuration, knownEnemies: false);
        // Aircraft wait for a full fleet of trucks.
        for (int i = 0; i < 6; i++) Create(match, UnitIds.CargoTruck, Home(match, Computer) + new Vector3(-150 + i * 14, 0, 150), Computer);
        EntityRegistry entities = match.Simulation.Entities;
        foreach ((TechnologyId technology, TechnologyCapabilityId capability) in new[] { (TechnologyIds.UnmannedSystems, TechnologyCapabilityIds.UnmannedSystems), (TechnologyIds.RotorFlight, TechnologyCapabilityIds.RotorFlight),
            (TechnologyIds.AirAssault, TechnologyCapabilityIds.AirAssault), (TechnologyIds.JetPower, TechnologyCapabilityIds.JetPower) })
        {
            entities.AddComponent(entities.CreateEntity(), new CompletedTechnology(Computer, technology, SimulationTick.Zero));
            entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(Computer, capability, technology, SimulationTick.Zero));
        }

        AddBase(BuildingIds.Helipad, UnitProductionCapability.Air, new(-200, 0, 0));
        AddBase(BuildingIds.Airfield, UnitProductionCapability.Runway, new(-300, 0, 100));
        return match;

        void AddBase(BuildingId building, UnitProductionCapability capability, Vector3 place)
        {
            InventoryId input = match.Inventories.CreateInventory(new InventorySpecification(60_000));
            foreach (ResourceId resource in new[] { ResourceIds.Steel, ResourceIds.Electronics, ResourceIds.Fuel, ResourceIds.Ammunition }) match.Inventories.Add(input, resource, 8_000);
            EntityId entity = entities.CreateEntity();
            entities.AddComponent(entity, new WorldTransform(Home(match, Computer) + place, Quaternion.Identity, new Vector3(10)));
            entities.AddComponent(entity, new CompletedBuilding(building, Computer, SimulationTick.Zero));
            entities.AddComponent(entity, new InventoryStorage(input));
            entities.AddComponent(entity, new PowerNetworkMembership(new(9_500 + (uint)building.Value)));
            entities.AddComponent(entity, new PowerGenerator(200));
            entities.AddComponent(entity, new PowerConsumer(demand: 10));
            entities.AddComponent(entity, new UnitProductionFacility(input, capability, Computer, new Vector3(0, 0, 14), SimulationTick.Zero));
        }
    }

    private static EntityId Lift(MatchRuntime match, UnitId kind, Vector3 fromHome, PlayerId? owner = null)
    {
        EntityRegistry entities = match.Simulation.Entities;
        EntityId unit = Create(match, kind, Home(match, Computer) + fromHome with { Y = 0 }, owner);
        Vector3 place = entities.GetComponent<WorldTransform>(unit).Position + new Vector3(0, 60 + fromHome.Y, 0);
        entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Position = place });
        entities.SetComponent(unit, AirMovementState.At(place));
        return unit;
    }

    private static string Describe(MatchRuntime match) => string.Join('\n', match.Intelligence.CaptureContacts(UnitFactory.ToFactionId(Computer)).Select(static contact => contact.ToString())
        .Concat(Uses(match).Select(static use => use.ToString())));

    private static OpponentAirTask? TaskOf(EntityRegistry entities, EntityId unit)
    {
        foreach (EntityId task in entities.Query<OpponentAirTask>()) if (entities.GetComponent<OpponentAirTask>(task).Contains(unit)) return entities.GetComponent<OpponentAirTask>(task);
        return null;
    }

    private static double Health(EntityRegistry entities, PlayerId owner)
    {
        double health = 0;
        foreach (EntityId unit in entities.Query<UnitIdentity, ControllableEntity>()) if (entities.GetComponent<ControllableEntity>(unit).Owner == owner) health += entities.GetComponent<HealthState>(unit).Current;
        return health;
    }

    private static OpponentUnitChoice[] Choices(MatchRuntime match) => [.. match.Opponents.CaptureUnitChoices().Where(static choice => choice.Player == Computer.Value)];

    private static OpponentToolUse[] Uses(MatchRuntime match) => [.. match.Opponents.CaptureToolUses().Where(static use => use.Player == Computer.Value)];
}
