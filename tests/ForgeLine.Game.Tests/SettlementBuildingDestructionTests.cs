using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SettlementBuildingDestructionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly PlayerId Player = new(1);

    [Theory]
    [InlineData(SettledBattlefields.CentralDivideKey)]
    [InlineData(SettledBattlefields.SplitBasinKey)]
    public void StablePlanIndicesAndOriginalGeometryNeedNoPerBuildingEntities(string key)
    {
        var map = ScenarioRegistry.Default.Resolve(key).Battlefield;
        var state = new SettlementBuildingState(map);
        Assert.Equal(map.Settlement.Objects.Select((item, index) => (item, index))
            .Where(pair => SettlementCatalog.Models[pair.item.Model].Role == SettlementRole.Building)
            .Select(pair => pair.index), state.Buildings.Select(building => building.ObjectIndex));
        Assert.Equal(map.StaticNavigationObstacles, state.StaticNavigationObstacles);
        Assert.Empty(state.CaptureChanges());
        Assert.All(state.Buildings, building => Assert.Equal(SettlementBuildingStage.Intact, state.GetCondition(building.ObjectIndex).Stage));
    }

    [Fact]
    public void ChangedHealthIsSparseAndTraversesAllFourStages()
    {
        var state = new SettlementBuildingState(FixtureMap());
        var building = Assert.Single(state.Buildings);
        int health = building.MaximumHealth;
        Assert.True(state.ApplyDamage(building.ObjectIndex, 1));
        Assert.Equal(SettlementBuildingStage.Damaged, state.GetCondition(building.ObjectIndex).Stage);
        Assert.True(state.ApplyDamage(building.ObjectIndex, health - 2));
        Assert.Equal(SettlementBuildingStage.Ruined, state.GetCondition(building.ObjectIndex).Stage);
        Assert.True(state.ApplyDamage(building.ObjectIndex, 1));
        state.FlushGeometry();
        Assert.Equal(SettlementBuildingStage.Rubble, state.GetCondition(building.ObjectIndex).Stage);
        Assert.Empty(state.SceneryObstacles);
        Assert.Equal(new SettlementBuildingChange(building.ObjectIndex, 0), Assert.Single(state.CaptureChanges()));
        Assert.False(state.ApplyDamage(building.ObjectIndex, int.MaxValue));
        Assert.Equal(1UL, state.GeometryVersion);
    }

    [Fact]
    public void TallRubbleRetainsOnlyItsCoreAndBothVehicleClassesSlow()
    {
        var state = new SettlementBuildingState(FixtureMap("apartment_tower"));
        var building = Assert.Single(state.Buildings);
        state.ApplyDamage(building.ObjectIndex, int.MaxValue); state.FlushGeometry();
        var core = Assert.Single(state.SceneryObstacles);
        Assert.True(core.Extents.X < building.Bounds.Extents.X);
        Assert.True(core.Extents.Z < building.Bounds.Extents.Z);
        Assert.Equal(building.Bounds.Minimum.Y, core.Minimum.Y);
        Assert.True(core.Maximum.Y < building.Bounds.Maximum.Y);
        Assert.Equal(1, state.MaximumSpeedScale(building.Bounds.Center, NavigationMovementClass.Infantry));
        Assert.Equal(.55f, state.MaximumSpeedScale(building.Bounds.Center, NavigationMovementClass.Wheeled));
        Assert.Equal(.7f, state.MaximumSpeedScale(building.Bounds.Center, NavigationMovementClass.Tracked));
        Assert.Equal(1, state.MaximumSpeedScale(building.Bounds.Maximum + new Vector3(10), NavigationMovementClass.Wheeled));
    }

    [Theory]
    [InlineData(MatchScenarioProfile.Gameplay, NavigationMovementClass.Infantry)]
    [InlineData(MatchScenarioProfile.Gameplay, NavigationMovementClass.Wheeled)]
    [InlineData(MatchScenarioProfile.Gameplay, NavigationMovementClass.Tracked)]
    [InlineData(MatchScenarioProfile.Validation, NavigationMovementClass.Infantry)]
    [InlineData(MatchScenarioProfile.Validation, NavigationMovementClass.Wheeled)]
    [InlineData(MatchScenarioProfile.Validation, NavigationMovementClass.Tracked)]
    public void TallRubbleKeepsItsRasterCoreBlockedAndOpensItsOuterFootprint(MatchScenarioProfile profile,
        NavigationMovementClass movementClass)
    {
        using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(profile, 2026,
            composition: FixtureComposition(model: "apartment_tower", wideFootprint: true)) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, Token);
        runtime.Simulation.AdvanceOneTick();
        var state = runtime.Services.SettlementBuildings;
        var building = Assert.Single(state.Buildings);
        var capabilities = NavigationCapabilities.For(movementClass);
        var before = runtime.Services.Navigation.World.Grid;
        Assert.True(before.TryWorldToCell(building.Bounds.Center, out var centre));
        Vector3 outsideCore = building.Bounds.Center with { X = building.Bounds.Maximum.X - 1 };
        Assert.True(before.TryWorldToCell(outsideCore, out var outer));
        Assert.NotEqual(centre, outer);
        Assert.False(before.IsTraversable(centre, capabilities));
        Assert.False(before.IsTraversable(outer, capabilities));

        state.ApplyDamage(building.ObjectIndex, int.MaxValue);
        runtime.Simulation.AdvanceOneTick();

        var after = runtime.Services.Navigation.World.Grid;
        Assert.NotSame(before, after);
        Assert.True(after.GetCell(centre).StaticBlocked);
        Assert.False(after.IsTraversable(centre, capabilities));
        Assert.False(after.GetCell(outer).StaticBlocked);
        Assert.True(after.IsTraversable(outer, capabilities));
        Vector3 opened = after.GetCellCenter(outer);
        Assert.InRange(opened.X, building.Bounds.Minimum.X, building.Bounds.Maximum.X);
        Assert.InRange(opened.Z, building.Bounds.Minimum.Z, building.Bounds.Maximum.Z);
    }

    [Fact]
    public void SmallArmsCannotDamageBuildingsButHeavyImpactsCan()
    {
        var state = new SettlementBuildingState(FixtureMap());
        var combat = new CombatRuntime();
        var simulation = new SimulationCoordinator();
        var weapon = DirectorateContent.WeaponIds.Rifle;
        simulation.RegisterSystem(new ImpactEmitter(combat, () => weapon, state.Buildings[0].Bounds.Center));
        simulation.RegisterSystem(new SettlementBuildingDamageSystem(state, combat,
            DirectorateContent.CreateWeaponCatalog(), DirectorateContent.CreateArtilleryWeaponCatalog()));
        simulation.AdvanceOneTick();
        Assert.Empty(state.CaptureChanges());
        weapon = DirectorateContent.WeaponIds.MainBattleCannon;
        simulation.AdvanceOneTick();
        Assert.Equal(SettlementBuildingStage.Damaged, state.GetCondition(0).Stage);
        weapon = DirectorateContent.WeaponIds.MobileArtillery;
        simulation.AdvanceOneTick();
        Assert.Equal(SettlementBuildingStage.Ruined, state.GetCondition(0).Stage);
        simulation.AdvanceOneTick();
        Assert.Equal(SettlementBuildingStage.Rubble, state.GetCondition(0).Stage);
    }

    [Fact]
    public void CollapseOpensInfantryNavigationPlacementAndProductionSpawn()
    {
        using var runtime = Create(FixtureComposition());
        runtime.Simulation.AdvanceOneTick();
        var state = runtime.Services.SettlementBuildings;
        var building = Assert.Single(state.Buildings);
        var grid = runtime.Services.Navigation.World.Grid;
        Assert.True(grid.TryWorldToCell(building.Bounds.Center, out var cell));
        Assert.False(grid.IsTraversable(cell, NavigationCapabilities.For(NavigationMovementClass.Infantry)));
        var unit = runtime.Services.UnitDefinitions[UnitIds.RifleSquad];
        Assert.False(runtime.UnitFactory.TryGroundProductionPosition(unit, building.Bounds.Center, out _));
        state.ApplyDamage(building.ObjectIndex, int.MaxValue);
        runtime.Simulation.AdvanceOneTick();
        grid = runtime.Services.Navigation.World.Grid;
        Assert.True(grid.IsTraversable(cell, NavigationCapabilities.For(NavigationMovementClass.Infantry)));
        Assert.Empty(runtime.Services.BuildingPlacement.Scenery);
        Assert.True(runtime.UnitFactory.TryGroundProductionPosition(unit, building.Bounds.Center, out _));
        Assert.Equal(1UL, runtime.Services.StrategicInfrastructure.SettlementNavigationPublications);
    }

    [Fact]
    public void TwoHundredCollapsesPublishOneNavigationChangeAndNoMoreOnIdleTicks()
    {
        using var runtime = Create(ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey));
        runtime.Simulation.AdvanceOneTick();
        var state = runtime.Services.SettlementBuildings;
        var buildings = state.Buildings.Take(200).ToArray();
        Assert.Equal(200, buildings.Length);
        foreach (var building in buildings) state.ApplyDamage(building.ObjectIndex, int.MaxValue);
        runtime.Simulation.AdvanceOneTick();
        Assert.Equal(200, state.ChangedCount);
        Assert.Equal(1UL, runtime.Services.StrategicInfrastructure.SettlementNavigationPublications);
        runtime.Simulation.RunTicks(3, Token);
        Assert.Equal(1UL, runtime.Services.StrategicInfrastructure.SettlementNavigationPublications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoHundredHeavyImpactCollapsesShareTheTickEndPublicationWithPlayerDestruction(bool destroyCore)
    {
        MatchRuntime? runtime = null;
        var composition = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
        var definitions = new SettlementBuildingState(composition.Battlefield).Buildings.Take(200).ToArray();
        Assert.Equal(200, definitions.Length);
        composition = composition with
        {
            Key = "test.settlement.batch.v1", Identity = null,
            ConfigureSystems = systems => [.. systems, new BatchImpacts(() => runtime!, definitions, destroyCore)]
        };
        using var match = Create(composition);
        runtime = match;
        match.Simulation.AdvanceOneTick();
        var originalWorld = match.Services.Navigation.World;
        match.Simulation.AdvanceOneTick();
        Assert.All(definitions, building => Assert.Equal(SettlementBuildingStage.Rubble,
            match.Services.SettlementBuildings.GetCondition(building.ObjectIndex).Stage));
        Assert.Equal(1UL, match.Services.StrategicInfrastructure.SettlementNavigationPublications);
        Assert.NotSame(originalWorld, match.Services.Navigation.World);
        var publishedWorld = match.Services.Navigation.World;
        if (destroyCore) Assert.False(match.Simulation.Entities.IsAlive(match.GetBase(Player).CommandCore));
        match.Simulation.RunTicks(3, Token);
        Assert.Same(publishedWorld, match.Services.Navigation.World);
        Assert.Equal(1UL, match.Services.StrategicInfrastructure.SettlementNavigationPublications);
    }

    [Theory]
    [InlineData("cargo")]
    [InlineData("tank")]
    public void VehiclesUseTheOpenedFootprintWithoutTheOldAuthoredCollision(string kind)
    {
        using var runtime = Create(FixtureComposition());
        runtime.Simulation.AdvanceOneTick();
        var state = runtime.Services.SettlementBuildings;
        var building = Assert.Single(state.Buildings);
        state.ApplyDamage(building.ObjectIndex, int.MaxValue);
        runtime.Simulation.AdvanceOneTick();
        UnitId id = kind == "cargo" ? UnitIds.CargoTruck : UnitIds.MainBattleTank;
        Vector3 start = building.Bounds.Center with { X = 1080 };
        Vector3 target = building.Bounds.Center with { X = 1170 };
        EntityId vehicle = runtime.UnitFactory.Create(runtime.Services.UnitDefinitions[id], start, Player);
        runtime.Simulation.Entities.AddComponent(vehicle, new MovementOrder(Player, target,
            runtime.Simulation.CurrentTick, runtime.Simulation.CurrentTick));
        bool crossed = false;
        Vector3 nearest = start;
        float nearestDistance = float.MaxValue;
        for (int tick = 0; tick < 800; tick++)
        {
            runtime.Simulation.AdvanceOneTick();
            Vector3 position = runtime.Simulation.Entities.GetComponent<WorldTransform>(vehicle).Position;
            float distance = Vector2.Distance(new(position.X, position.Z), new(building.Bounds.Center.X, building.Bounds.Center.Z));
            if (distance < nearestDistance) { nearestDistance = distance; nearest = position; }
            if (position.X > building.Bounds.Minimum.X + 5 && position.X < building.Bounds.Maximum.X - 5 &&
                position.Z > building.Bounds.Minimum.Z + 5 && position.Z < building.Bounds.Maximum.Z - 5)
                crossed = true;
            if (Vector2.Distance(new(position.X, position.Z), new(target.X, target.Z)) < 5) break;
        }
        Vector3 end = runtime.Simulation.Entities.GetComponent<WorldTransform>(vehicle).Position;
        Assert.True(crossed, $"Vehicle must use the opened footprint, not retain its old collision detour. End={end}, nearest={nearest}, distance={nearestDistance}, route={string.Join(';', runtime.Services.Navigation.LastCompletedPath?.Waypoints ?? [])}");
        Assert.InRange(Vector2.Distance(new(end.X, end.Z), new(target.X, target.Z)), 0, 5);
    }

    [Fact]
    public void RealArtilleryCommandsReconstructDestroyedBuildingsInSaveAndReplay()
    {
        var composition = FixtureComposition(artillery: true);
        using var runtime = Create(composition);
        runtime.Simulation.RunTicks(3, Token);
        var guns = new List<EntityId>();
        foreach (var entity in runtime.Simulation.Entities.Query<ArtilleryCapability>()) guns.Add(entity);
        EntityId gun = Assert.Single(guns);
        var position = runtime.Services.SettlementBuildings.Buildings[0].Bounds.Center;
        Assert.True(runtime.Terrain.TrySampleHeight(position.X, position.Z, out float height));
        position.Y = height;
        var command = PlayerTacticalActionCommand.FireMissionCoordinate(Player, [gun], position, 4,
            runtime.Simulation.CurrentTick, runtime.Intelligence, runtime.Services.Weapons, runtime.Services.ArtilleryWeapons);
        runtime.Simulation.SubmitCommand(command, runtime.Simulation.CurrentTick.Next());
        runtime.Simulation.RunTicks(240, Token);
        Assert.Equal(1, command.AcceptedTargetCount);
        Assert.Equal(SettlementBuildingStage.Rubble, runtime.Services.SettlementBuildings.GetCondition(0).Stage);
        var known = runtime.Services.SettlementKnowledge.Capture(new(1)).Get(0);
        Assert.Equal(SettlementBuildingStage.Rubble, known.Stage);
        Assert.NotNull(known.WitnessedAtTick);
        Assert.Equal(SceneryBreak.Blasted, runtime.Services.Scenery.At(new(position.X, position.Z)).Breaks);
        Assert.NotEmpty(runtime.Services.SceneryKnowledge.Capture(new(1)).Chunks);
        var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        var replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(runtime)));
        using var restored = MatchPersistenceService.Restore(save, _ => composition);
        using var playback = MatchPersistenceService.PlayReplay(replay, _ => composition);
        Assert.Equal(runtime.Services.SettlementBuildings.CaptureChanges(), restored.Services.SettlementBuildings.CaptureChanges());
        Assert.Equal(runtime.Services.SettlementBuildings.CaptureChanges(), playback.Services.SettlementBuildings.CaptureChanges());
        Assert.Equal(known, restored.Services.SettlementKnowledge.Capture(new(1)).Get(0));
        Assert.Equal(known, playback.Services.SettlementKnowledge.Capture(new(1)).Get(0));
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(playback).ComputeSha256());
        foreach (int schema in new[] { 23, 24 })
        {
            var old = save with { State = save.State with { SchemaVersion = schema } };
            Assert.Equal(MatchPersistenceFailureReason.IncompatibleVersion,
                Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(old, _ => composition)).Reason);
        }
    }

    private static MatchRuntime Create(MatchComposition composition) => MatchRuntime.Create(
        CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026, composition: composition) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, Token);

    private static MatchComposition FixtureComposition(bool artillery = false, string model = "house_cottage",
        bool wideFootprint = false)
    {
        var original = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey);
        var map = FixtureMap(model, wideFootprint);
        return original with { Key = "test.settlement.destruction.v1", Battlefield = map, Identity = null,
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                var result = original.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                if (!artillery || start.Player != Player) return result;
                Vector3 target = map.Settlement.Obstacles[0].Center;
                EntityId gun = factory.Create(content.Units[UnitIds.MobileArtillery], target + new Vector3(140, 0, 0), start.Player);
                EntityId scout = factory.Create(content.Units[UnitIds.ScoutVehicle], target + new Vector3(25, 0, 0), start.Player);
                return result with { StartingUnits = [.. result.StartingUnits, gun, scout] };
            } };
    }

    private static BattlefieldDefinition FixtureMap(string model = "house_cottage", bool wideFootprint = false)
    {
        var map = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey).Battlefield;
        // The wider footprint leaves a distinct outer cell at both Gameplay (16 m) and Validation (32 m) raster sizes.
        var obstacle = wideFootprint ? new AxisAlignedBounds(new(1104, -100, 1104), new(1168, 100, 1168)) :
            new AxisAlignedBounds(new(1100, -100, 1100), new(1148, 100, 1148));
        int centre = wideFootprint ? 1136000 : 1124000;
        var plan = new SettlementPlan([new(SettlementCatalog.IndexOf(model), centre, 0, centre, 0, 1000, 255)],
            [], [], [], [obstacle], null);
        return new(map.Metadata, map.Starts.ToArray(), map.Resources.ToArray(), map.WorldObjects.ToArray(), map.Sites.ToArray(),
            map.RoadNodes.ToArray(), map.RoadEdges.ToArray(), map.Crossings.ToArray(), map.Objectives.ToArray(),
            [.. map.StaticNavigationObstacles, obstacle], map.TerrainVisual) { Settlement = plan };
    }

    private sealed class ImpactEmitter(CombatRuntime combat, Func<WeaponId> weapon, Vector3 position) : ISimulationSystem
    {
        public SimulationPhase Phase => SimulationPhase.Combat;
        public void Execute(SimulationContext context)
        {
            combat.BeginTick(context.Tick);
            combat.RecordImpact(default, default, default, weapon(), position);
        }
    }

    private sealed class BatchImpacts(Func<MatchRuntime> getRuntime, SettlementBuildingDefinition[] buildings,
        bool destroyCore) : ISimulationSystem
    {
        public SimulationPhase Phase => SimulationPhase.Combat;
        public void Execute(SimulationContext context)
        {
            if (context.Tick.Value != 2) return;
            var runtime = getRuntime();
            var combat = runtime.Services.CombatRuntime;
            combat.BeginTick(context.Tick);
            var weapon = runtime.Services.Weapons.GetRequired(DirectorateContent.WeaponIds.MainBattleCannon);
            foreach (var building in buildings)
                for (int hit = 0; hit < Math.Ceiling(building.MaximumHealth / weapon.Damage.Amount); hit++)
                    combat.RecordImpact(default, default, default, weapon.Id, building.Bounds.Center);
            if (!destroyCore) return;
            EntityId core = runtime.GetBase(Player).CommandCore;
            Vector3 position = context.Entities.GetComponent<WorldTransform>(core).Position;
            combat.QueueDamage(default, core, default, weapon.Id, position, Vector3.UnitZ, new DamagePayload(1_000_000));
        }
    }
}
