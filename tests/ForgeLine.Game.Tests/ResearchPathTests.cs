using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ResearchPathTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void ThreePathsStartAtTheBasicsAndEndWithAProjectThatCostsRareElements()
    {
        TechnologyDefinitionCatalog catalog = DirectorateTechnologyDefinitions.CreateCatalog();
        foreach (TechnologyDefinition definition in catalog.Definitions)
        {
            TechnologyPath path = TechnologyIds.PathOf(definition.Id);
            Assert.Equal(path == TechnologyPath.Basics, definition.Prerequisites.Count == 0);
            // A project only needs projects of its own path, so a path never hides behind another one.
            Assert.All(definition.Prerequisites, needed => Assert.Contains(TechnologyIds.PathOf(needed), (TechnologyPath[])[TechnologyPath.Basics, path]));
            Assert.Equal(definition.Phase == TechnologyPhase.IntegratedWarfare, definition.Costs.Any(cost => cost.ResourceId == ResourceIds.RareElements));
        }

        foreach (TechnologyPath path in (TechnologyPath[])[TechnologyPath.Industry, TechnologyPath.Army])
            Assert.Single(catalog.Definitions, definition => TechnologyIds.PathOf(definition.Id) == path && definition.Phase == TechnologyPhase.IntegratedWarfare);
    }

    [Theory]
    [InlineData(new int[0], 1.0)]
    [InlineData(new[] { 10 }, 1.25)]
    [InlineData(new[] { 10, 13 }, 1.5)]
    public void ExtractorsOfTheSideWorkFaster(int[] finished, double factor)
    {
        var simulation = new SimulationCoordinator();
        simulation.RegisterSystem(new ResourceExtractionSystem { RateFactor = ResearchEffects.ExtractionFactor });
        Finish(simulation.Entities, Blue, finished);
        EntityId own = Deposit(Blue), foreign = Deposit(Red);
        simulation.RunTicks(200, TestContext.Current.CancellationToken);
        Assert.Equal(40 * factor, Extracted(own), 3);
        Assert.Equal(40, Extracted(foreign), 3);

        double Extracted(EntityId deposit) => 1000 - simulation.Entities.GetComponent<ResourceDeposit>(deposit).RemainingQuantity;
        EntityId Deposit(PlayerId owner)
        {
            EntityId deposit = simulation.Entities.CreateEntity(), extractor = simulation.Entities.CreateEntity();
            simulation.Entities.AddComponent(deposit, new ResourceDeposit(ResourceIds.FerrousOre, new(Vector3.Zero, Vector3.One), 1000, 4));
            simulation.Entities.AddComponent(extractor, new ResourceExtractor(deposit, ResourceIds.FerrousOre, 4, new FactionId((uint)owner.Value)));
            return deposit;
        }
    }

    [Theory]
    [InlineData(new int[0], 100)]
    [InlineData(new[] { 12 }, 125)]
    [InlineData(new[] { 12, 13 }, 150)]
    public void ProcessingOfTheSideRunsFaster(int[] finished, int percent)
    {
        var simulation = new SimulationCoordinator();
        var inventories = new InventoryStore();
        ProductionRecipeCatalog recipes = CentralDivideScenario.CreateContent().Recipes;
        ProductionRecipeDefinition steel = recipes.Definitions.First(recipe => recipe.Outputs.Any(output => output.ResourceId == ResourceIds.Steel));
        simulation.RegisterSystem(new ProductionSystem(recipes, inventories, automaticProcessing: true) { SpeedPercent = ResearchEffects.ProcessingPercent });
        Finish(simulation.Entities, Blue, finished);
        InventoryId own = Smelter(Blue), foreign = Smelter(Red);
        simulation.RunTicks(steel.DurationTicks * 20 + 10, TestContext.Current.CancellationToken);
        double output = steel.Outputs.Single(item => item.ResourceId == ResourceIds.Steel).Quantity;
        Assert.InRange(inventories.GetQuantity(own, ResourceIds.Steel) / output, percent / 5 - 2, percent / 5 + 1);
        Assert.InRange(inventories.GetQuantity(foreign, ResourceIds.Steel) / output, 18, 21);

        InventoryId Smelter(PlayerId owner)
        {
            InventoryId input = inventories.CreateInventory(new InventorySpecification(100_000)), result = inventories.CreateInventory(new InventorySpecification(100_000));
            foreach (ProductionIngredient item in steel.Inputs) inventories.Add(input, item.ResourceId, item.Quantity * 100);
            EntityId facility = simulation.Entities.CreateEntity();
            simulation.Entities.AddComponent(facility, new ControllableEntity(owner, ControllableEntityCategory.Building));
            simulation.Entities.AddComponent(facility, new PowerConsumer(10, allocatedPower: 10, state: PowerOperationalState.Powered));
            simulation.Entities.AddComponent(facility, new ProductionFacility(input, result, steel.RequiredCapability, SimulationTick.Zero));
            return result;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewTrucksCarryMoreAndNewUnitsStartAsVeterans(bool researched)
    {
        var simulation = new SimulationCoordinator();
        var inventories = new InventoryStore();
        UnitDefinitionCatalog units = DirectorateContent.CreateUnitCatalog();
        InventoryId stock = inventories.CreateInventory(new InventorySpecification(100_000));
        foreach (UnitId unit in (UnitId[])[UnitIds.CargoTruck, UnitIds.ScoutVehicle])
            foreach (UnitResourceCost cost in units[unit].Costs) inventories.Add(stock, cost.ResourceId, cost.Quantity);
        simulation.RegisterSystem(new UnitProductionSystem(units, inventories, new UnitFactory(simulation.Entities, inventories, new CargoTransportSystem(new LogisticsNetwork(), inventories))));
        EntityId factory = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(factory, new WorldTransform(new(50, 0, 50), Quaternion.Identity, new(20, 10, 20)));
        simulation.Entities.AddComponent(factory, new UnitProductionFacility(stock, UnitProductionCapability.All, Blue, new(0, 0, 18), SimulationTick.Zero));
        simulation.Entities.AddComponent(factory, new PowerConsumer(40, allocatedPower: 40, state: PowerOperationalState.Powered));
        if (researched) Finish(simulation.Entities, Blue, 11, 14);
        foreach (UnitId unit in (UnitId[])[UnitIds.CargoTruck, UnitIds.ScoutVehicle])
            simulation.SubmitCommand(PlayerUnitProductionActionCommand.Queue(Blue, factory, unit, default), simulation.CurrentTick.Next());
        simulation.RunTicks(units[UnitIds.CargoTruck].ProductionTicks + units[UnitIds.ScoutVehicle].ProductionTicks + 10, TestContext.Current.CancellationToken);

        CargoTransport truck = simulation.Entities.GetComponent<CargoTransport>(Unit(UnitIds.CargoTruck));
        double load = units[UnitIds.CargoTruck].CargoCapacity * (researched ? 1.5 : 1);
        Assert.Equal(load, truck.Capacity);
        Assert.True(inventories.Add(truck.CargoInventory, ResourceIds.Steel, load).Succeeded);
        Assert.False(inventories.Add(truck.CargoInventory, ResourceIds.Steel, 1).Succeeded);
                Assert.Equal(researched ? UnitRank.Veteran : UnitRank.None, UnitExperienceRules.RankOf(simulation.Entities, Unit(UnitIds.ScoutVehicle)));

        EntityId Unit(UnitId id)
        {
            foreach (EntityId entity in simulation.Entities.Query<UnitIdentity>())
                if (simulation.Entities.GetComponent<UnitIdentity>(entity).UnitId == id) return entity;
            throw new InvalidOperationException(id.ToString());
        }
    }

    [Fact]
    public void TrucksOnTheRoadGetTheLargerBedAndSaveAndReplayKeepIt()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 888);
        MatchComposition basis = settings.Composition;
        UnitDefinitionCatalog units = DirectorateContent.CreateUnitCatalog();
        EntityId core = default, truck = default;
        double before = 0;
        MatchComposition composition = basis with { Key = "research-path", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            SkirmishStartingBase result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            core = result.CommandCore;
            InventoryId store = entities.GetComponent<InventoryStorage>(core).InventoryId;
            inventories.Add(store, ResourceIds.Electronics, 100);
            inventories.Add(store, ResourceIds.Steel, 200);
            Finish(entities, Blue, 1, 2);
            if (entities.HasComponent<PowerGenerator>(core)) entities.SetComponent(core, new PowerGenerator(10_000));
            else entities.AddComponent(core, new PowerGenerator(10_000));
            truck = factory.Create(units[UnitIds.CargoTruck], entities.GetComponent<WorldTransform>(core).Position + new Vector3(60, 0, 60), Blue);
            before = entities.GetComponent<CargoTransport>(truck).Capacity;
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        PlayerTechnologyActionCommand command = PlayerTechnologyActionCommand.Start(Blue, TechnologyIds.BulkHaulage, core, core, original.Simulation.CurrentTick, original.Services.TechnologyDefinitions);
        original.Simulation.SubmitCommand(command, original.Simulation.CurrentTick.Next(), new SimulationCommandSource(Blue.Value));
        original.Simulation.RunTicks(210, TestContext.Current.CancellationToken);
        Assert.True(TechnologyStateQueries.IsCompleted(original.Simulation.Entities, Blue, TechnologyIds.BulkHaulage), command.Accepted.ToString());

        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        MatchReplayData replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(original)));
        using MatchRuntime restored = MatchPersistenceService.Restore(save, Resolve), replayed = MatchPersistenceService.PlayReplay(replay, Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(before * 1.5, runtime.Simulation.Entities.GetComponent<CargoTransport>(truck).Capacity);
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }
    }

    [Fact]
    public void OpponentsOnDifferentPathsReachTheThirdPhaseAtAboutTheSameTime()
    {
        ulong industry = Opponent(TechnologyPath.Industry, TechnologyIds.AutomatedIndustry), army = Opponent(TechnologyPath.Army, TechnologyIds.VeteranCadre);
        Assert.InRange((double)industry / army, 0.85, 1.15);
    }

    [Fact]
    public void WithoutAChosenPathTheOpponentResearchesAsBefore()
    {
        EntityRegistry entities = Run(TechnologyPath.Basics, 3000);
        foreach (TechnologyDefinition definition in DirectorateTechnologyDefinitions.CreateCatalog().Definitions)
            Assert.Equal(definition.Id == TechnologyIds.IndustrialStandardization || definition.Id == TechnologyIds.MechanizedSystems || definition.Id == TechnologyIds.SensorFusion,
                TechnologyStateQueries.IsCompleted(entities, Blue, definition.Id));
    }

    private static ulong Opponent(TechnologyPath path, TechnologyId last)
    {
        EntityRegistry entities = Run(path, 4000);
        foreach (EntityId entity in entities.Query<CompletedTechnology>())
            if (entities.GetComponent<CompletedTechnology>(entity) is var done && done.TechnologyId == last) return done.CompletedAtTick.Value;
        throw new InvalidOperationException($"{path} did not reach the third phase.");
    }

    /// <summary>An opponent with the same income for every path, so the time depends on what the path costs.</summary>
    private static EntityRegistry Run(TechnologyPath path, ulong ticks)
    {
        var simulation = new SimulationCoordinator();
        var stock = new InventoryStore();
        InventoryId inventory = stock.CreateInventory(new InventorySpecification(100_000));
        stock.Add(inventory, ResourceIds.Steel, 400);
        stock.Add(inventory, ResourceIds.Electronics, 100);
        var buildings = new List<EntityId>();
        foreach (BuildingId id in (BuildingId[])[BuildingIds.CommandCore, BuildingIds.VehicleFactory, BuildingIds.Radar])
        {
            EntityId building = simulation.Entities.CreateEntity();
            buildings.Add(building);
            simulation.Entities.AddComponent(building, new CompletedBuilding(id, Blue, SimulationTick.Zero));
            simulation.Entities.AddComponent(building, new PowerConsumer(10, allocatedPower: 10, state: PowerOperationalState.Powered));
            simulation.Entities.AddComponent(building, new InventoryStorage(inventory));
        }

        EntityId controller = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(controller, new SkirmishOpponentController(Blue, new FactionId(1), buildings[0], Vector3.Zero));
        TechnologyDefinitionCatalog definitions = DirectorateTechnologyDefinitions.CreateCatalog();
        var planner = new SkirmishResearchPlanner(definitions, DirectorateContent.CreateUnitCatalog(), stock);
        simulation.RegisterSystem(new TechnologyResearchSystem(definitions, stock));
        simulation.RegisterSystem(new Decision(context => planner.Evaluate(context, controller, context.Entities.GetComponent<SkirmishOpponentController>(controller), buildings, false, true, path: path)));
        for (ulong tick = 0; tick < ticks; tick++)
        {
            stock.Add(inventory, ResourceIds.Steel, 0.5);
            stock.Add(inventory, ResourceIds.Electronics, 0.25);
            stock.Add(inventory, ResourceIds.RareElements, 0.4);
            simulation.AdvanceOneTick();
        }
        return simulation.Entities;
    }

    private static void Finish(EntityRegistry entities, PlayerId player, params int[] technologies)
    {
        foreach (int technology in technologies)
            entities.AddComponent(entities.CreateEntity(), new CompletedTechnology(player, new TechnologyId((ushort)technology), SimulationTick.Zero));
    }

    private sealed class Decision(Action<SimulationContext> evaluate) : ISimulationSystem
    {
        public SimulationPhase Phase => SimulationPhase.AiDecisions;
        public void Execute(SimulationContext context) => evaluate(context);
    }
}
