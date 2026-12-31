using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class DirectorateVerticalSliceSmokeTests
{
    private static readonly PlayerId Player = new(1);

    [Fact]
    public void HeadlessVerticalSliceLoadsConstructsAndComposesCompleteRoster()
    {
        FactionContentDefinition faction =
            DirectorateContent.CreateFactionDefinition();
        BuildingDefinitionCatalog buildings =
            DirectorateContent.CreateBuildingCatalog();
        UnitDefinitionCatalog units =
            DirectorateContent.CreateUnitCatalog();
        ResourceCatalog resources =
            InitialResourceDefinitions.CreateCatalog();
        ProductionRecipeCatalog recipes =
            InitialProductionRecipes.CreateCatalog();
        WeaponCatalog weapons =
            DirectorateContent.CreateWeaponCatalog();
        ArmorCatalog armor =
            DirectorateContent.CreateArmorCatalog();
        ArtilleryWeaponCatalog artillery =
            DirectorateContent.CreateArtilleryWeaponCatalog();

        GameContentValidator.ValidateDirectorate(
            faction,
            resources,
            buildings,
            units,
            recipes,
            weapons,
            armor,
            artillery);

        var terrain = new FlatTerrainQuery();
        var spatialIndex =
            new SpatialGridIndex(
                new SpatialGridSettings
                {
                    World = new WorldGridSettings(),
                    CellSizeMeters = 16.0f
                });
        var inventories = new InventoryStore();
        var placement =
            new BuildingPlacementService(
                buildings,
                terrain,
                spatialIndex);
        var buildingCommands =
            new BuildingCommandProcessingSystem(
                buildings,
                placement,
                inventories,
                spatialIndex);
        var construction =
            new BuildingConstructionSystem(
                buildings,
                inventories,
                spatialIndex);
        var simulation = new SimulationCoordinator();
        var logisticsNetwork = new LogisticsNetwork();
        var cargo =
            new CargoTransportSystem(
                logisticsNetwork,
                inventories);
        var unitFactory =
            new UnitFactory(
                simulation.Entities,
                inventories,
                cargo);
        var unitProduction =
            new UnitProductionSystem(
                units,
                inventories,
                unitFactory);
        var battlefieldSupply =
            new BattlefieldSupplySystem(inventories);

        simulation.RegisterSystem(buildingCommands);
        simulation.RegisterSystem(construction);
        simulation.RegisterSystem(unitProduction);
        var technologies = DirectorateTechnologyDefinitions.CreateCatalog();
        simulation.RegisterSystem(new TechnologyResearchSystem(technologies, inventories));
        simulation.RegisterSystem(battlefieldSupply);
        simulation.RegisterSystem(new GroundMovementSystem(terrain, spatialIndex));

        EntityId source =
            CreateFundedConstructionInventory(
                simulation,
                inventories);

        BuildingId[] requiredBuildings =
        [
            BuildingIds.CommandCore,
            BuildingIds.PowerPlant,
            BuildingIds.Extractor,
            BuildingIds.StorageDepot,
            BuildingIds.Smelter,
            BuildingIds.Refinery,
            BuildingIds.ElectronicsPlant,
            BuildingIds.LogisticsHub,
            BuildingIds.Barracks,
            BuildingIds.VehicleFactory,
            BuildingIds.AmmunitionPlant,
            BuildingIds.SupplyDepot,
            BuildingIds.Radar
        ];

        var completedBuildings =
            new Dictionary<BuildingId, EntityId>();

        for (int index = 0; index < requiredBuildings.Length; index++)
        {
            BuildingId buildingId = requiredBuildings[index];
            Vector3 position =
                new(
                    55.0f + (index % 4) * 65.0f,
                    0.0f,
                    35.0f + (index / 4) * 60.0f);

            if (buildingId == BuildingIds.Extractor)
            {
                _ = ResourceDepositSpawner.Place(
                    simulation.Entities,
                    new ResourceDepositPlacement(
                        ResourceIds.FerrousOre,
                        new AxisAlignedBounds(
                            position - new Vector3(12.0f, 1.0f, 12.0f),
                            position + new Vector3(12.0f, 1.0f, 12.0f)),
                        totalQuantity: 10_000.0,
                        baseExtractionRatePerSecond: 10.0));
            }

            var command =
                new BuildCommand(
                    Player,
                    buildingId,
                    position,
                    BuildingOrientation.North,
                    source,
                    simulation.CurrentTick);

            simulation.SubmitCommand(
                command,
                simulation.CurrentTick.Next(),
                new SimulationCommandSource(Player.Value));
            simulation.AdvanceOneTick();

            Assert.True(buildingCommands.Metrics.LastRejection == BuildCommandRejectionReason.None,
                $"{buildingId}: {buildingCommands.Metrics.LastRejection}");

            EntityId site =
                buildingCommands.Metrics.LastCreatedSite;
            Assert.True(site.IsValid);

            BuildingDefinition definition =
                buildings[buildingId];

            if (definition.ConstructionTicks > 1)
            {
                simulation.RunTicks(
                    definition.ConstructionTicks - 1,
                    TestContext.Current.CancellationToken);
            }

            Assert.True(
                simulation.Entities.HasComponent<CompletedBuilding>(site));

            AssertPrimaryBuildingCapability(
                simulation,
                site,
                definition);

            completedBuildings.Add(
                buildingId,
                site);
        }

        Assert.Equal(
            requiredBuildings.Length,
            completedBuildings.Count);

        EntityId barracks =
            completedBuildings[BuildingIds.Barracks];
        EntityId commandCore = completedBuildings[BuildingIds.CommandCore];
        FullyPowerFacility(simulation, commandCore);
        var research = PlayerTechnologyActionCommand.Start(Player,
            TechnologyIds.IndustrialStandardization, commandCore, source,
            simulation.CurrentTick, technologies);
        simulation.SubmitCommand(research, simulation.CurrentTick.Next(),
            new SimulationCommandSource(Player.Value));
        simulation.RunTicks(technologies[TechnologyIds.IndustrialStandardization].ResearchTicks,
            TestContext.Current.CancellationToken);
        Assert.True(research.Accepted);
        Assert.True(TechnologyStateQueries.IsCapabilityUnlocked(simulation.Entities,
            Player, TechnologyCapabilityIds.FieldEngineering));
        EntityId vehicleFactory =
            completedBuildings[BuildingIds.VehicleFactory];

        FullyPowerFacility(
            simulation,
            barracks);
        FullyPowerFacility(
            simulation,
            vehicleFactory);

        EntityId radar = completedBuildings[BuildingIds.Radar];
        FullyPowerFacility(simulation, radar);

        foreach ((TechnologyId technology, TechnologyCapabilityId capability, EntityId place) in new[]
                 {
                     (TechnologyIds.MechanizedSystems, TechnologyCapabilityIds.MechanizedSystems, vehicleFactory),
                     (TechnologyIds.HeavyArmour, TechnologyCapabilityIds.HeavyArmour, vehicleFactory),
                     (TechnologyIds.SensorFusion, TechnologyCapabilityIds.SensorFusion, radar)
                 })
        {
            var start = PlayerTechnologyActionCommand.Start(Player,
                technology, place, source,
                simulation.CurrentTick, technologies);
            simulation.SubmitCommand(start, simulation.CurrentTick.Next(),
                new SimulationCommandSource(Player.Value));
            simulation.RunTicks(technologies[technology].ResearchTicks,
                TestContext.Current.CancellationToken);
            Assert.True(start.Accepted);
            Assert.True(TechnologyStateQueries.IsCapabilityUnlocked(simulation.Entities,
                Player, capability));
        }

        // A field unit comes from another unit and from no building. Helicopters and aircraft have tests of their own with a pad or an airfield.
        UnitDefinition[] built = units.Definitions.Where(static definition =>
            definition.RequiredProductionCapability is not (UnitProductionCapability.Field or UnitProductionCapability.Air or UnitProductionCapability.Runway)).ToArray();
        Assert.Equal(26, built.Length);
        // The stock of a facility does not hold the price of every unit at once.
        foreach (UnitDefinition[] batch in built.Chunk(8))
        {
            uint productionTicks = 0;
            foreach (UnitDefinition definition in batch)
            {
                EntityId facility =
                    definition.RequiredProductionCapability ==
                    UnitProductionCapability.Infantry
                        ? barracks
                        : vehicleFactory;

                FundUnitProductionFacility(
                    simulation,
                    inventories,
                    facility,
                    definition);
                simulation.SubmitCommand(
                    new QueueUnitProductionCommand(
                        Player,
                        facility,
                        definition.Id,
                        simulation.CurrentTick),
                    simulation.CurrentTick.Next(),
                    new SimulationCommandSource(Player.Value));

                productionTicks =
                    checked(productionTicks + definition.ProductionTicks);
            }

            simulation.RunTicks(
                checked((ulong)productionTicks + 2UL),
                TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            24L,
            unitProduction.Metrics.CompletedUnits);

        var createdUnits =
            new Dictionary<UnitId, EntityId>();

        foreach (EntityId entity in
                 simulation.Entities.Query<UnitIdentity>())
        {
            UnitIdentity identity =
                simulation.Entities.GetComponent<UnitIdentity>(entity);

            createdUnits.Add(
                identity.UnitId,
                entity);

            Assert.True(
                simulation.Entities.HasComponent<GroundMovement>(entity));
            Assert.True(
                simulation.Entities.HasComponent<UnitFuelState>(entity));
            Assert.True(
                simulation.Entities.HasComponent<AmmunitionState>(entity));
            Assert.True(
                simulation.Entities.HasComponent<Combatant>(entity));
            Assert.True(
                simulation.Entities.HasComponent<IntelligenceSignature>(entity));
        }

        Assert.Equal(24, createdUnits.Count);
        Assert.True(
            simulation.Entities.HasComponent<WeaponState>(
                createdUnits[UnitIds.RifleSquad]));
        Assert.True(
            simulation.Entities.HasComponent<WeaponState>(
                createdUnits[UnitIds.CombatEngineer]));
        Assert.True(
            simulation.Entities.HasComponent<RadarSensorState>(
                createdUnits[UnitIds.ScoutVehicle]));
        Assert.True(
            simulation.Entities.HasComponent<ArmorState>(
                createdUnits[UnitIds.MainBattleTank]));
        Assert.True(
            simulation.Entities.HasComponent<ArtilleryCapability>(
                createdUnits[UnitIds.MobileArtillery]));
        Assert.True(
            simulation.Entities.HasComponent<CargoTransport>(
                createdUnits[UnitIds.CargoTruck]));
        Assert.True(
            simulation.Entities.HasComponent<SupplyTruck>(
                createdUnits[UnitIds.SupplyTruck]));

        VerifyBattlefieldResupply(
            simulation,
            inventories,
            completedBuildings[BuildingIds.SupplyDepot],
            createdUnits[UnitIds.SupplyTruck],
            createdUnits[UnitIds.MainBattleTank]);
    }

    private static void FullyPowerFacility(
        SimulationCoordinator simulation,
        EntityId facility)
    {
        PowerConsumer consumer =
            simulation.Entities.GetComponent<PowerConsumer>(facility);

        simulation.Entities.SetComponent(
            facility,
            new PowerConsumer(
                consumer.Demand,
                consumer.Priority,
                enabled: true,
                allocatedPower: consumer.Demand,
                state: PowerOperationalState.Powered));
    }

    private static void FundUnitProductionFacility(
        SimulationCoordinator simulation,
        InventoryStore inventories,
        EntityId facility,
        UnitDefinition definition)
    {
        UnitProductionFacility production =
            simulation.Entities.GetComponent<UnitProductionFacility>(
                facility);

        foreach (UnitResourceCost cost in definition.Costs)
        {
            Assert.True(
                inventories.Add(
                    production.InputInventory,
                    cost.ResourceId,
                    cost.Quantity).Succeeded);
        }
    }

    private static void VerifyBattlefieldResupply(
        SimulationCoordinator simulation,
        InventoryStore inventories,
        EntityId supplyDepotEntity,
        EntityId supplyTruckEntity,
        EntityId tankEntity)
    {
        SupplyDepot depot =
            simulation.Entities.GetComponent<SupplyDepot>(
                supplyDepotEntity);
        WorldTransform depotTransform =
            simulation.Entities.GetComponent<WorldTransform>(
                supplyDepotEntity);

        Assert.True(
            inventories.Add(
                depot.InventoryId,
                ResourceIds.Fuel,
                300.0).Succeeded);
        Assert.True(
            inventories.Add(
                depot.InventoryId,
                ResourceIds.Ammunition,
                300.0).Succeeded);

        var authoredDock = simulation.Entities.GetComponent<BuildingLoadingDock>(supplyDepotEntity);
        var dockForward = Vector3.Transform(authoredDock.Forward, depotTransform.Rotation);
        float dockHeading = MathF.Atan2(dockForward.X, dockForward.Z);
        simulation.Entities.SetComponent(
            supplyTruckEntity,
            simulation.Entities.GetComponent<WorldTransform>(
                supplyTruckEntity) with
            {
                Position = depotTransform.Position + Vector3.Transform(authoredDock.ServicePosition, depotTransform.Rotation) + new Vector3(0, simulation.Entities.GetComponent<GroundMovement>(supplyTruckEntity).HeightOffset, 0),
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, dockHeading)
            });

        var forward = Vector3.Transform(Vector3.UnitX, depotTransform.Rotation);
        simulation.Entities.SetComponent(supplyTruckEntity, GroundMovementState.Stationary(MathF.Atan2(forward.X, forward.Z)));
        simulation.SubmitCommand(new ResupplyCommand(new PlayerId(1), [supplyTruckEntity], simulation.CurrentTick), simulation.CurrentTick.Next());
        simulation.AdvanceOneTick();
        for (int tick = 0; tick < 1000 && simulation.Entities.HasComponent<SupplyLoadingOrder>(supplyTruckEntity); tick++)
            simulation.AdvanceOneTick();
        Assert.False(simulation.Entities.HasComponent<SupplyLoadingOrder>(supplyTruckEntity));

        SupplyTruck supplyTruck =
            simulation.Entities.GetComponent<SupplyTruck>(
                supplyTruckEntity);

        Assert.True(
            inventories.GetQuantity(
                supplyTruck.InventoryId,
                ResourceIds.Fuel) > 0.0);
        Assert.True(
            inventories.GetQuantity(
                supplyTruck.InventoryId,
                ResourceIds.Ammunition) > 0.0);

        UnitFuelState tankFuel =
            simulation.Entities.GetComponent<UnitFuelState>(
                tankEntity);
        AmmunitionState tankAmmunition =
            simulation.Entities.GetComponent<AmmunitionState>(
                tankEntity);

        double fuelBefore =
            inventories.GetQuantity(
                tankFuel.InventoryId,
                ResourceIds.Fuel);
        double ammunitionBefore =
            inventories.GetQuantity(
                tankAmmunition.InventoryId,
                ResourceIds.Ammunition);

        Vector3 resupplyPosition =
            depotTransform.Position +
            new Vector3(30.0f, 0.0f, 0.0f);

        simulation.Entities.SetComponent(
            supplyTruckEntity,
            simulation.Entities.GetComponent<WorldTransform>(
                supplyTruckEntity) with
            {
                Position = resupplyPosition
            });
        simulation.Entities.SetComponent(
            tankEntity,
            simulation.Entities.GetComponent<WorldTransform>(
                tankEntity) with
            {
                Position = resupplyPosition
            });

        simulation.AdvanceOneTick();

        Assert.True(
            inventories.GetQuantity(
                tankFuel.InventoryId,
                ResourceIds.Fuel) >
            fuelBefore);
        Assert.True(
            inventories.GetQuantity(
                tankAmmunition.InventoryId,
                ResourceIds.Ammunition) >
            ammunitionBefore);
    }

    private static EntityId CreateFundedConstructionInventory(
        SimulationCoordinator simulation,
        InventoryStore inventories)
    {
        InventoryId inventory =
            inventories.CreateInventory(
                new InventorySpecification(100_000.0));

        ResourceId[] resources =
        [
            ResourceIds.FerrousOre,
            ResourceIds.Silicates,
            ResourceIds.Volatiles,
            ResourceIds.Steel,
            ResourceIds.Fuel,
            ResourceIds.Electronics,
            ResourceIds.Ammunition
        ];

        foreach (ResourceId resource in resources)
        {
            Assert.True(
                inventories.Add(
                    inventory,
                    resource,
                    10_000.0).Succeeded);
        }

        EntityId source =
            simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(
            source,
            new InventoryStorage(inventory));
        simulation.Entities.AddComponent(source,
            new ControllableEntity(Player, ControllableEntityCategory.Building));
        simulation.Entities.AddComponent(
            source,
            new StorageDepot(
                inventory,
                DirectorateContent.FactionId));

        return source;
    }

    private static void AssertPrimaryBuildingCapability(
        SimulationCoordinator simulation,
        EntityId entity,
        BuildingDefinition definition)
    {
        if (definition.Capabilities.HasFlag(BuildingCapability.Command))
        {
            Assert.True(
                simulation.Entities.HasComponent<CommandFacility>(entity));
        }

        if (definition.Capabilities.HasFlag(
                BuildingCapability.PowerGeneration))
        {
            Assert.True(
                simulation.Entities.HasComponent<PowerGenerator>(entity));
        }

        if (definition.Capabilities.HasFlag(
                BuildingCapability.PowerConsumption))
        {
            Assert.True(
                simulation.Entities.HasComponent<PowerConsumer>(entity));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Extraction))
        {
            Assert.True(
                simulation.Entities.HasComponent<ResourceExtractor>(entity));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Storage))
        {
            Assert.True(
                simulation.Entities.HasComponent<InventoryStorage>(entity));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Processing))
        {
            Assert.True(
                simulation.Entities.HasComponent<ProductionFacility>(entity));
        }

        if (definition.Capabilities.HasFlag(
                BuildingCapability.UnitProduction))
        {
            Assert.True(
                simulation.Entities.HasComponent<UnitProductionFacility>(
                    entity));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Radar))
        {
            Assert.True(
                simulation.Entities.HasComponent<RadarSensorState>(entity));
        }

        if (definition.Capabilities.HasFlag(BuildingCapability.Supply))
        {
            Assert.True(
                simulation.Entities.HasComponent<SupplyProvider>(entity));
        }

        Assert.True(
            simulation.Entities.HasComponent<IntelligenceSignature>(entity));
    }

    private sealed class FlatTerrainQuery : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds { get; } =
            new(
                Vector3.Zero,
                new Vector3(320.0f, 20.0f, 320.0f));

        public bool TrySampleHeight(
            float worldX,
            float worldZ,
            out float height)
        {
            bool contained =
                worldX >= WorldBounds.Minimum.X &&
                worldX <= WorldBounds.Maximum.X &&
                worldZ >= WorldBounds.Minimum.Z &&
                worldZ <= WorldBounds.Maximum.Z;

            height = 0.0f;
            return contained;
        }

        public bool TrySampleNormal(
            float worldX,
            float worldZ,
            out Vector3 normal)
        {
            bool contained =
                worldX >= WorldBounds.Minimum.X &&
                worldX <= WorldBounds.Maximum.X &&
                worldZ >= WorldBounds.Minimum.Z &&
                worldZ <= WorldBounds.Maximum.Z;

            normal = Vector3.UnitY;
            return contained;
        }
    }
}
