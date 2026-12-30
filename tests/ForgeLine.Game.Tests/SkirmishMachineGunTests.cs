using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SkirmishMachineGunTests
{
    private static readonly PlayerId Owner = new(1);

    [Fact]
    public void AnEstablishedForceGetsTwoTeamsFromItsBarracks()
    {
        using MatchRuntime scenario = Create();
        EntityRegistry entities = scenario.Simulation.Entities;
        WorldTransform home = Home(scenario);
        Force(scenario, home.Position + new Vector3(200, 0, 200));
        EntityId barracks = entities.CreateEntity();
        InventoryId input = scenario.Inventories.CreateInventory(new InventorySpecification(4000));
        entities.AddComponent(barracks, home with { Position = home.Position + new Vector3(300, 0, 300) });
        entities.AddComponent(barracks, new CompletedBuilding(BuildingIds.Barracks, Owner, SimulationTick.Zero));
        entities.AddComponent(barracks, new ControllableEntity(Owner, ControllableEntityCategory.Building));
        entities.AddComponent(barracks, new UnitProductionFacility(input, UnitProductionCapability.Infantry, Owner, new Vector3(0, 0, 18), SimulationTick.Zero));
        entities.AddComponent(barracks, new PowerNetworkMembership(new PowerNetworkId(10999)));
        entities.AddComponent(barracks, new PowerGenerator(10));
        entities.AddComponent(barracks, new PowerConsumer(1, PowerPriority.Industrial, enabled: true));
        foreach (UnitResourceCost cost in scenario.Services.UnitDefinitions[UnitIds.MachineGunTeam].Costs)
            Assert.True(scenario.Inventories.Add(input, cost.ResourceId, cost.Quantity * 4).Succeeded);
        int teams = 0;
        for (int step = 0; step < 60 && teams < 2; step++)
        {
            scenario.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
            teams = scenario.CountUnits(Owner, UnitIds.MachineGunTeam);
        }
        Assert.Equal(2, teams);
        scenario.Simulation.RunTicks(200, TestContext.Current.CancellationToken);
        Assert.Equal(2, scenario.CountUnits(Owner, UnitIds.MachineGunTeam));
    }

    [Fact]
    public void TeamsSetUpInFrontOfTheBaseAndFollowTheAdvancingSquadsAtADistance()
    {
        using MatchRuntime scenario = Create();
        EntityRegistry entities = scenario.Simulation.Entities;
        Vector3 home = Home(scenario).Position;
        EntityId[] teams = [.. Enumerable.Range(0, 2).Select(i => Unit(scenario, UnitIds.MachineGunTeam, home + new Vector3(-60, 0, 40 + i * 14)))];
        scenario.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Vector3[] posts = [.. teams.Select(team => Post(entities, team))];
        Assert.All(posts, post => Assert.InRange(Distance(post, home), 60, 120));
        Assert.True(Distance(posts[0], posts[1]) > 15);

        // Two squads are on their way to the enemy. The teams go after them, but stop behind.
        EntityId opponent = default;
        foreach (EntityId entity in entities.Query<SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(entity).Player == Owner) opponent = entity;
        entities.SetComponent(opponent, entities.GetComponent<SkirmishOpponentState>(opponent) with { DeepOffensiveCommitted = true });
        EntityId[] squads = [.. Enumerable.Range(0, 2).Select(i => Unit(scenario, UnitIds.RifleSquad, home + new Vector3(500, 0, 60 + i * 14)))];
        scenario.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Vector3 line = squads.Aggregate(Vector3.Zero, (sum, squad) => sum + entities.GetComponent<WorldTransform>(squad).Position) / squads.Length;
        foreach (EntityId team in teams)
        {
            Vector3 post = Post(entities, team);
            Assert.InRange(Distance(home, line) - Distance(home, post), 20, 70);
            Assert.InRange(Distance(line, post), 25, 80);
        }
    }

    private static MatchRuntime Create() => CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation), seed: 2026);
    private static WorldTransform Home(MatchRuntime scenario) => scenario.Simulation.Entities.GetComponent<WorldTransform>(scenario.GetBase(Owner).CommandCore);
    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    private static Vector3 Post(EntityRegistry entities, EntityId team)
    {
        CombatOrderState order = entities.GetComponent<CombatOrderState>(team);
        Assert.Equal((CombatOrderKind.AttackMove, true), (order.Kind, order.HasDestination));
        return order.Destination;
    }

    private static EntityId Unit(MatchRuntime scenario, UnitId kind, Vector3 place)
    {
        Assert.True(scenario.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        return scenario.UnitFactory.Create(scenario.Services.UnitDefinitions[kind], place, Owner);
    }

    private static void Force(MatchRuntime scenario, Vector3 place)
    {
        (UnitId Kind, int Count)[] units = [(UnitIds.ScoutVehicle, 2), (UnitIds.MainBattleTank, 6), (UnitIds.MobileArtillery, 2), (UnitIds.RifleSquad, 12),
            (UnitIds.CombatEngineer, 1), (UnitIds.SupplyTruck, 4), (UnitIds.CargoTruck, 6)];
        int index = 0;
        foreach (var (kind, count) in units)
            for (int i = 0; i < count; i++, index++) Unit(scenario, kind, place + new Vector3(index % 6 * 16, 0, index / 6 * 16));
    }
}
