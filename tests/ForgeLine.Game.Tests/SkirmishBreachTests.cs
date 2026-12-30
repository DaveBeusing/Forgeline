using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SkirmishBreachTests
{
    private const int RingCells = 12;

    /// <summary>The whole western base stands behind a closed wall. The eastern opponent has to shoot its way in.</summary>
    [Fact]
    public void TheOpponentBreaksThroughAClosedWall()
    {
        // This opponent drives straight at the enemy base.
        var opponent = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation).OpponentConfigurations[2] with { Aggression = 0.9 };
        SkirmishScenarioHarness scenario = SkirmishScenarioHarness.Create(seed: 2026, eastConfiguration: opponent);
        EntityRegistry entities = scenario.Simulation.Entities;
        entities.RemoveComponent<SkirmishOpponentController>(scenario.West.Controller);
        Vector3 core = entities.GetComponent<WorldTransform>(scenario.West.CommandCore).Position;
        EntityId[] walls = BuildRing(scenario, core);
        CreateAttackForce(scenario, core + new Vector3(400, 0, 0));

        EntityId controller = scenario.East.Controller;
        bool planned = scenario.RunUntil(_ => entities.HasComponent<SkirmishBreachState>(controller), 3_000, TestContext.Current.CancellationToken);
        Assert.True(planned, Describe(scenario));
        EntityId obstacle = entities.GetComponent<SkirmishBreachState>(controller).Obstacle;
        Assert.Contains(obstacle, walls);

        Assert.True(scenario.RunUntil(_ => !entities.IsAlive(obstacle), 3_000, TestContext.Current.CancellationToken), Describe(scenario));
        Assert.True(scenario.RunUntil(_ => !entities.HasComponent<SkirmishBreachState>(controller) &&
            All<UnitIdentity, WorldTransform>(entities).Any(unit =>
                entities.GetComponent<ControllableEntity>(unit).Owner == scenario.East.Player &&
                Inside(entities.GetComponent<WorldTransform>(unit).Position - core)), 3_000, TestContext.Current.CancellationToken), Describe(scenario));
        // One gap is enough. The force does not tear down the whole ring.
        Assert.True(walls.Count(entities.IsAlive) > walls.Length - 8, $"{walls.Count(entities.IsAlive)} of {walls.Length} left.");
    }

    private static List<EntityId> All<TFirst, TSecond>(EntityRegistry entities)
        where TFirst : struct where TSecond : struct
    {
        var found = new List<EntityId>();
        foreach (EntityId entity in entities.Query<TFirst, TSecond>()) found.Add(entity);
        return found;
    }

    private static bool Inside(Vector3 offset) => MathF.Max(MathF.Abs(offset.X), MathF.Abs(offset.Z)) < (RingCells - 1) * 16;

    private static string Describe(SkirmishScenarioHarness scenario) => string.Join(" / ", scenario.Opponents.DebugSnapshot) + " / " +
        string.Join(" / ", All<UnitIdentity, CombatOrderState>(scenario.Simulation.Entities).Select(unit =>
            $"{scenario.Simulation.Entities.GetComponent<UnitIdentity>(unit).UnitId.Value} {scenario.Simulation.Entities.GetComponent<WorldTransform>(unit).Position:F0} {scenario.Simulation.Entities.GetComponent<CombatOrderState>(unit).Kind} {(scenario.Simulation.Entities.TryGetComponent(unit, out NavigationFailureState failure) ? failure.FailureReason.ToString() : "")}"));

    private static EntityId[] BuildRing(SkirmishScenarioHarness scenario, Vector3 core)
    {
        EntityRegistry entities = scenario.Simulation.Entities;
        BuildingDefinition wall = scenario.Services.BuildingDefinitions[BuildingIds.BarrierWall];
        InventoryId stock = entities.GetComponent<InventoryStorage>(scenario.West.CommandCore).InventoryId;
        float x = MathF.Floor(core.X / 16) * 16, z = MathF.Floor(core.Z / 16) * 16, reach = RingCells * 16;
        for (float offset = -reach + 8; offset < reach; offset += 16)
            foreach ((Vector3 position, BuildingOrientation orientation) in new[]
            {
                (new Vector3(x + offset, 0, z - reach), BuildingOrientation.North), (new Vector3(x + offset, 0, z + reach), BuildingOrientation.North),
                (new Vector3(x - reach, 0, z + offset), BuildingOrientation.East), (new Vector3(x + reach, 0, z + offset), BuildingOrientation.East)
            })
            {
                if (scenario.Inventories.GetQuantity(stock, ResourceIds.Steel) < 100)
                    Assert.True(scenario.Inventories.Add(stock, ResourceIds.Steel, 200).Succeeded);
                var build = new BuildCommand(scenario.West.Player, wall.Id, position, orientation, scenario.West.CommandCore, scenario.Simulation.CurrentTick, playerGrid: true);
                scenario.Simulation.SubmitCommand(build, scenario.Simulation.CurrentTick.Next());
                scenario.Simulation.AdvanceOneTick();
                Assert.True(scenario.Services.BuildingCommands.TryGetLastResult(scenario.West.Player, out BuildCommandResult result));
                Assert.True(result.Accepted, $"{position} {orientation} {result.RejectionReason} {result.PlacementFailure}");
            }
        // Engineers would need many minutes for the whole ring, so it is finished here.
        foreach (EntityId site in All<ConstructionSite, Fortification>(entities))
            entities.SetComponent(site, entities.GetComponent<ConstructionSite>(site).Advance(finish: true));
        scenario.Simulation.RunTicks(wall.ConstructionTicks + 3, TestContext.Current.CancellationToken);
        EntityId[] walls = [.. All<Fortification, CompletedBuilding>(entities)];
        Assert.Equal(RingCells * 8, walls.Length);
        return walls;
    }

    private static void CreateAttackForce(SkirmishScenarioHarness scenario, Vector3 staging)
    {
        var units = DirectorateContent.CreateUnitCatalog();
        EntityRegistry entities = scenario.Simulation.Entities;
        var force = new List<EntityId>();
        for (int index = 0; index < 4; index++) Add(UnitIds.MainBattleTank, new(0, 0, index * 14 - 21));
        for (int index = 0; index < 6; index++) Add(UnitIds.RifleSquad, new(24, 0, index * 8 - 20));
        Add(UnitIds.ScoutVehicle, new(48, 0, 0));
        for (int index = 0; index < 2; index++)
        {
            SupplyTruck supply = entities.GetComponent<SupplyTruck>(Add(UnitIds.SupplyTruck, new(72, 0, index * 12)));
            Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Fuel, supply.FuelTarget).Succeeded);
            Assert.True(scenario.Inventories.Add(supply.InventoryId, ResourceIds.Ammunition, supply.AmmunitionTarget).Succeeded);
        }
        foreach (EntityId unit in force)
        {
            if (entities.TryGetComponent(unit, out UnitFuelState fuel)) Fill(fuel.InventoryId, ResourceIds.Fuel, fuel.Capacity);
            if (entities.TryGetComponent(unit, out AmmunitionState ammunition)) Fill(ammunition.InventoryId, ResourceIds.Ammunition, ammunition.Capacity);
        }

        EntityId Add(UnitId type, Vector3 offset)
        {
            EntityId unit = scenario.UnitFactory.Create(units[type], staging + offset, scenario.East.Player);
            force.Add(unit);
            return unit;
        }
        void Fill(InventoryId inventory, ResourceId resource, double capacity) =>
            Assert.True(scenario.Inventories.Add(inventory, resource, capacity - scenario.Inventories.GetQuantity(inventory, resource)).Succeeded);
    }
}
