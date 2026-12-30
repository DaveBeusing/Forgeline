using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class OpponentToolTests
{
    private static readonly PlayerId Computer = new(1), Enemy = new(2);

    [Fact]
    public void SquadsFightFromAHouseAndComeOutAfterwards()
    {
        using var town = Town(OpponentTools.HoldHouses);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Computer, new(0, 0, 30));
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Enemy, new(10, 0, 130));
        // The enemy must not win before the squad is inside.
        Assert.True(Until(town, 600, () =>
        {
            town.Entities.SetComponent(squad, new HealthState(town.FullHealth(squad), town.FullHealth(squad)));
            return town.Entities.HasComponent<Garrison>(squad);
        }));
        Assert.Equal(OpponentToolReason.EnemyNearby, Assert.Single(Uses(town, OpponentTools.HoldHouses)).Reason);
        town.Entities.DestroyEntity(enemy);
        Assert.True(Until(town, 2000, () => !town.Entities.HasComponent<Garrison>(squad)));
    }

    [Fact]
    public void ThreeSquadsStormAHouseOnceTheEnemyInsideIsIdentified()
    {
        using var town = Town(OpponentTools.AssaultHouses);
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Enemy, new(0, 0, 32));
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Enemy, [enemy], town.Ground(default), town.Match.Simulation.CurrentTick,
            shape: new() { Enter = GarrisonPlace.OfHouse(0) }), town.Match.Simulation.CurrentTick.Next());
        town.Run(500);
        Assert.True(town.Entities.HasComponent<Garrison>(enemy));
        EntityId[] squads = [.. Enumerable.Range(0, 4).Select(i => town.Unit(UnitIds.RifleSquad, Computer, new(-24 + i * 12, 0, 75)))];
        var storming = new HashSet<EntityId>();
        Assert.True(Until(town, 400, () =>
        {
            storming.UnionWith(squads.Where(squad => town.Entities.TryGetComponent(squad, out GarrisonOrder order) && order.Assault));
            return storming.Count > 0;
        }));
        Assert.Equal(3, storming.Count);
        Assert.Contains(town.Match.Intelligence.Capture(FactionOf(town, squads[0])).Contacts, static contact => contact.IsIdentified);
    }

    [Fact]
    public void ASingleSquadLeavesAnOccupiedHouseAlone()
    {
        using var town = Town(OpponentTools.AssaultHouses);
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Enemy, new(0, 0, 32));
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Enemy, [enemy], town.Ground(default), town.Match.Simulation.CurrentTick,
            shape: new() { Enter = GarrisonPlace.OfHouse(0) }), town.Match.Simulation.CurrentTick.Next());
        town.Run(500);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Computer, new(0, 0, 75));
        for (int step = 0; step < 40; step++) { town.Run(5); Assert.False(town.Entities.HasComponent<GarrisonOrder>(squad)); }
        Assert.Empty(Uses(town, OpponentTools.AssaultHouses));
    }

    [Theory]
    [InlineData(OpponentTools.None)]
    [InlineData(OpponentTools.All & ~OpponentTools.HoldHouses & ~OpponentTools.AssaultHouses)]
    public void ASwitchedOffToolIsNeverUsed(OpponentTools tools)
    {
        using var town = Town(tools);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Computer, new(0, 0, 30));
        town.Unit(UnitIds.RifleSquad, Enemy, new(10, 0, 130));
        for (int step = 0; step < 60; step++) { town.Run(5); Assert.False(town.Entities.HasComponent<GarrisonOrder>(squad)); }
        Assert.All(town.Match.Opponents.CaptureToolUses(), use => Assert.True(tools.HasFlag(use.Tool)));
    }

    [Fact]
    public void AMachineGunKeepsThePlaceUnderFireWhereAnEnemyWentOutOfSight()
    {
        using var town = Town(OpponentTools.SupportTeams | OpponentTools.SuppressiveFire);
        EntityId team = town.Unit(UnitIds.MachineGunTeam, Computer, new(0, 0, 60));
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Enemy, new(90, 0, -70));
        Assert.True(Until(town, 200, () => town.Match.Intelligence.Capture(FactionOf(town, team)).Contacts.Any(static contact => contact.IsIdentified)));
        Vector3 seen = town.Position(enemy);
        town.Entities.DestroyEntity(enemy);
        CombatOrderState order = default;
        Assert.True(Until(town, 100, () => town.Entities.TryGetComponent(team, out order) && order.Kind == CombatOrderKind.SuppressArea));
        Assert.InRange(Vector3.Distance(order.Destination, seen), 0, 25);
        // After a while nobody fires at an empty place any more.
        Assert.True(Until(town, 400, () => !town.Entities.TryGetComponent(team, out order) || order.Kind != CombatOrderKind.SuppressArea));
        Assert.Equal(OpponentToolReason.OutOfSight, Assert.Single(Uses(town, OpponentTools.SuppressiveFire)).Reason);
    }

    [Fact]
    public void AMortarFiresOverTheLineButNotNextToItsOwnTroops()
    {
        using var town = Town(OpponentTools.Mortars);
        EntityId mortar = town.Unit(UnitIds.MortarTeam, Computer, new(0, 0, 110));
        EntityId scout = town.Unit(UnitIds.ScoutVehicle, Computer, new(40, 0, 60));
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Enemy, new(60, 0, -40));
        Assert.True(Until(town, 300, () => town.Entities.TryGetComponent(mortar, out FireMissionState mission) && !mission.Smoke));
        FireMissionState fired = town.Entities.GetComponent<FireMissionState>(mortar);
        Assert.InRange(Vector3.Distance(fired.TargetPosition, town.Position(enemy)), 0, 40);
        Assert.True(town.Entities.IsAlive(scout));
        Assert.Equal(OpponentToolReason.IdentifiedEnemy, Assert.Single(Uses(town, OpponentTools.Mortars)).Reason);
    }

    [Fact]
    public void SmokeCoversSquadsThatArePinnedDownInTheOpen()
    {
        using var town = Town(OpponentTools.Mortars | OpponentTools.Smoke);
        EntityId mortar = town.Unit(UnitIds.MortarTeam, Computer, new(0, 0, 150));
        EntityId squad = town.Unit(UnitIds.RifleSquad, Computer, new(60, 0, 60));
        town.Unit(UnitIds.MachineGunTeam, Enemy, new(60, 0, -80));
        town.Match.Simulation.SubmitCommand(new AttackMoveCommand(Computer, [squad], town.Ground(new(60, 0, -80)), town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());
        Assert.True(Until(town, 400, () =>
        {
            if (town.Entities.IsAlive(squad)) town.Entities.SetComponent(squad, new SuppressionState(.6, SuppressionLevel.Suppressed, town.Match.Simulation.CurrentTick, town.Match.Simulation.CurrentTick));
            return town.Entities.TryGetComponent(mortar, out FireMissionState mission) && mission.Smoke;
        }));
        Assert.Equal(OpponentToolReason.PinnedInTheOpen, Assert.Single(Uses(town, OpponentTools.Smoke)).Reason);
    }

    [Fact]
    public void ATankGoesForAnIdentifiedGunBehindTheEnemyLine()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with { Participants = CentralDivideScenario.CreateDefaultParticipants(true, false) };
        // Without raids, which choose their units themselves.
        settings = settings with { Scenario = settings.Scenario with { OpponentConfigurations = settings.Scenario.OpponentConfigurations
            .ToDictionary(static pair => pair.Key, static pair => pair.Value with { Raids = pair.Value.Raids with { Enabled = false } }) } };
        using MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Computer).CommandCore).Position;
        EntityId tank = Create(match, UnitIds.MainBattleTank, home + new Vector3(160, 0, 160));
        EntityId squad = Create(match, UnitIds.RifleSquad, home + new Vector3(220, 0, 220), Enemy);
        EntityId gun = Create(match, UnitIds.MobileArtillery, home + new Vector3(270, 0, 270), Enemy);
        bool Hunting() => match.Opponents.CaptureToolUses().Any(use => use.Player == Computer.Value && use.Tool == OpponentTools.HuntGuns && use.Reason == OpponentToolReason.IdentifiedEnemy);
        for (int step = 0; step < 80 && !Hunting(); step++)
        {
            match.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
            // Everybody stays, whoever shoots.
            foreach (EntityId unit in new[] { tank, squad, gun })
                entities.SetComponent(unit, new HealthState(entities.GetComponent<HealthState>(unit).Maximum, entities.GetComponent<HealthState>(unit).Maximum));
        }
        Assert.True(Hunting());
        // It attacks the gun, or the place where the gun was seen, and not the squad in front of it.
        CombatOrderState order = entities.GetComponent<CombatOrderState>(tank);
        Assert.True(order.ExplicitTarget == gun || Vector3.Distance(order.Destination, entities.GetComponent<WorldTransform>(gun).Position) < 5, order.ToString());
    }

    [Fact]
    public void AnEstablishedForceDigsInOnTheSideOfTheEnemy()
    {
        using MatchRuntime match = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation), seed: 2026);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Computer).CommandCore).Position, enemy = entities.GetComponent<WorldTransform>(match.GetBase(Enemy).CommandCore).Position;
        (UnitId Kind, int Count)[] force = [(UnitIds.ScoutVehicle, 2), (UnitIds.MainBattleTank, 6), (UnitIds.MobileArtillery, 2), (UnitIds.RifleSquad, 12), (UnitIds.CombatEngineer, 1), (UnitIds.SupplyTruck, 4), (UnitIds.CargoTruck, 6)];
        int index = 0;
        foreach (var (kind, count) in force)
            for (int i = 0; i < count; i++, index++) Create(match, kind, home + new Vector3(200 + index % 6 * 16, 0, 200 + index / 6 * 16));
        List<EntityId> trenches = [];
        for (int step = 0; step < 300 && trenches.Count < 2; step++)
        {
            match.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
            trenches.Clear();
            foreach (EntityId piece in entities.Query<Fortification, CompletedBuilding>())
                if (entities.GetComponent<CompletedBuilding>(piece).Owner == Computer && Fortification.IsTrench(entities, piece)) trenches.Add(piece);
        }
        Assert.True(trenches.Count >= 2, $"{trenches.Count} trenches");
        Vector3 way = Vector3.Normalize((enemy - home) with { Y = 0 });
        foreach (EntityId trench in trenches)
        {
            Vector3 place = entities.GetComponent<WorldTransform>(trench).Position - home;
            Assert.InRange(Vector3.Dot(place with { Y = 0 }, way), 60, 230);
        }
        Assert.Contains(match.Opponents.CaptureToolUses(), use => use.Player == Computer.Value && use.Tool == OpponentTools.FieldDefences && use.Reason == OpponentToolReason.ThreatenedSide);
    }

    [Fact]
    public void EasyUsesAVisibleShareOfTheToolsAndTheOthersAllOfThem()
    {
        OpponentTools easy = OpponentDifficultyProfiles.Get(OpponentDifficultyId.Easy).Configuration.Tools;
        Assert.False(easy.HasFlag(OpponentTools.Smoke) || easy.HasFlag(OpponentTools.Mortars) || easy.HasFlag(OpponentTools.AssaultHouses) || easy.HasFlag(OpponentTools.FieldDefences));
        Assert.True(easy.HasFlag(OpponentTools.HoldHouses));
        Assert.Equal(OpponentTools.All, OpponentDifficultyProfiles.Get(OpponentDifficultyId.Standard).Configuration.Tools);
        Assert.Equal(OpponentTools.All, OpponentDifficultyProfiles.Get(OpponentDifficultyId.Hard).Configuration.Tools);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SkirmishOpponentConfiguration { Tools = (OpponentTools)(1 << 20) }.Validate());
    }

    private static SolidObstacleTests.Town Town(OpponentTools tools) => new("house_row", 0, reach: 10,
        // Fresh units have half a tank. They should fight here and not look for fuel.
        new SkirmishOpponentConfiguration { Tools = tools, ResupplyThreshold = .1, OffensiveFuelThreshold = .2 });
    private static OpponentToolUse[] Uses(SolidObstacleTests.Town town, OpponentTools tool) => [.. town.Match.Opponents.CaptureToolUses().Where(use => use.Player == Computer.Value && use.Tool == tool)];
    private static FactionId FactionOf(SolidObstacleTests.Town town, EntityId unit) => town.Entities.GetComponent<Combatant>(unit).Faction;

    private static bool Until(SolidObstacleTests.Town town, int ticks, Func<bool> condition)
    {
        for (int tick = 0; tick < ticks; tick++)
        {
            if (condition()) return true;
            town.Run(1);
        }
        return condition();
    }

    private static EntityId Create(MatchRuntime match, UnitId kind, Vector3 place, PlayerId? owner = null)
    {
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        return match.UnitFactory.Create(match.Services.UnitDefinitions[kind] with { InitialFuelFraction = 1, InitialAmmunitionFraction = 1 }, place, owner ?? Computer);
    }
}
