using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Jobs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class HierarchicalNavigationSystemTests
{
    private static readonly PlayerId LocalPlayer = new(1);

    [Fact]
    public void StuckWaypointReplansFromCurrentPositionWithoutChangingDestination()
    {
        var simulation = new SimulationCoordinator(ticksPerSecond: 20);
        var navigation = new HierarchicalNavigationSystem(
            new HierarchicalPathfinder(CreateNavigationWorld(CreateFlatWorld())));
        EntityId unit = AddUnit(simulation, new Vector3(4.0f, 0.5f, 4.0f));
        Vector3 destination = new(60.0f, 0.0f, 28.0f);
        simulation.Entities.AddComponent(unit,
            new MovementOrder(LocalPlayer, destination, SimulationTick.Zero, new SimulationTick(1)));
        simulation.RegisterSystem(navigation);
        simulation.RunTicks(2, TestContext.Current.CancellationToken);
        MovementOrder waypoint = simulation.Entities.GetComponent<MovementOrder>(unit);
        Vector3 current = new(10.0f, 0.5f, 20.0f);
        WorldTransform transform = simulation.Entities.GetComponent<WorldTransform>(unit);
        simulation.Entities.SetComponent(unit, transform with { Position = current });
        GroundMovementState state = simulation.Entities.GetComponent<GroundMovementState>(unit);
        simulation.Entities.SetComponent(unit, state with
        {
            Status = GroundMovementStatus.Stuck,
            ObservedOrderTick = waypoint.AcceptedAtTick,
            StalledTicks = GroundMovementSystemOptions.DefaultStuckTickThreshold
        });

        simulation.AdvanceOneTick();

        NavigationPendingPath pending = simulation.Entities.GetComponent<NavigationPendingPath>(unit);
        Assert.Equal(current, pending.Request.Start);
        Assert.Equal(destination, pending.Request.Destination);
        Assert.Equal(SimulationTick.Zero, pending.OriginalOrder.SubmittedAtTick);
        Assert.Equal(simulation.CurrentTick, pending.OriginalOrder.AcceptedAtTick);
        simulation.AdvanceOneTick();
        Assert.False(simulation.Entities.HasComponent<NavigationPendingPath>(unit));
        Assert.Equal(destination,
            simulation.Entities.GetComponent<NavigationRouteState>(unit).OriginalOrder.WorldTarget);
    }

    [Fact]
    public void ScheduledHierarchicalRouteFeedsGroundMovementWaypoints()
    {
        TerrainWorld terrain = CreateFlatWorld();
        NavigationWorld navigationWorld =
            CreateNavigationWorld(terrain);
        var pathfinder =
            new HierarchicalPathfinder(navigationWorld);

        using var scheduler = new JobScheduler(
            new JobSchedulerOptions
            {
                WorkerCount = 1
            });

        var simulation = new SimulationCoordinator(
            ticksPerSecond: 20,
            jobScheduler: scheduler);
        var navigationSystem =
            new HierarchicalNavigationSystem(pathfinder);
        var movementSystem =
            new GroundMovementSystem(terrain);

        EntityId entity = AddUnit(
            simulation,
            new Vector3(4.0f, 0.5f, 4.0f));

        Vector3 destination =
            new(60.0f, 0.0f, 28.0f);

        simulation.Entities.AddComponent(
            entity,
            new MovementOrder(
                LocalPlayer,
                destination,
                SimulationTick.Zero,
                new SimulationTick(1)));

        simulation.RegisterSystem(navigationSystem);
        simulation.RegisterSystem(movementSystem);

        simulation.AdvanceOneTick();

        Assert.True(
            simulation.Entities.HasComponent<
                NavigationPendingPath>(entity));
        Assert.False(
            simulation.Entities.HasComponent<
                MovementOrder>(entity));

        simulation.AdvanceOneTick();

        Assert.True(
            navigationSystem.LastDiagnostics.CompletedPathCount > 0);
        Assert.True(
            scheduler.GetMetrics().SubmittedJobs > 0);

        int safety = 0;
        while ((simulation.Entities.HasComponent<
                    NavigationRouteState>(entity) ||
                simulation.Entities.HasComponent<
                    MovementOrder>(entity)) &&
               safety < 400)
        {
            simulation.AdvanceOneTick();
            safety++;
        }

        Assert.True(safety < 400);

        WorldTransform transform =
            simulation.Entities.GetComponent<WorldTransform>(entity);

        Assert.InRange(
            Vector2.Distance(
                new Vector2(transform.Position.X, transform.Position.Z),
                new Vector2(destination.X, destination.Z)),
            0.0f,
            1.0f);
        Assert.False(
            simulation.Entities.HasComponent<
                NavigationFailureState>(entity));
    }

    [Fact]
    public void NewOrderRejectsCompletedResultFromSupersededRequest()
    {
        TerrainWorld terrain = CreateFlatWorld();
        NavigationWorld navigationWorld =
            CreateNavigationWorld(terrain);

        using var scheduler = new JobScheduler(
            new JobSchedulerOptions
            {
                WorkerCount = 1
            });

        var simulation = new SimulationCoordinator(
            ticksPerSecond: 20,
            jobScheduler: scheduler);
        var navigationSystem =
            new HierarchicalNavigationSystem(
                new HierarchicalPathfinder(navigationWorld));

        EntityId entity = AddUnit(
            simulation,
            new Vector3(4.0f, 0.5f, 4.0f));

        simulation.Entities.AddComponent(
            entity,
            new MovementOrder(
                LocalPlayer,
                new Vector3(60.0f, 0.0f, 4.0f),
                SimulationTick.Zero,
                new SimulationTick(1)));

        simulation.RegisterSystem(navigationSystem);
        simulation.AdvanceOneTick();

        var newer = new MovementOrder(
            LocalPlayer,
            new Vector3(4.0f, 0.0f, 28.0f),
            new SimulationTick(1),
            new SimulationTick(2));
        simulation.Entities.AddComponent(entity, newer);

        simulation.AdvanceOneTick();

        Assert.True(
            navigationSystem.LastDiagnostics.StaleResultCount > 0);
        Assert.True(
            simulation.Entities.HasComponent<
                NavigationPendingPath>(entity));

        simulation.AdvanceOneTick();

        Assert.True(
            simulation.Entities.TryGetComponent(
                entity,
                out NavigationRouteState route));
        Assert.Equal(
            newer.WorldTarget,
            route.OriginalOrder.WorldTarget);
    }

    [Fact]
    public void NewStaticObstacleReplansActiveRouteAndRemovalReopensCells()
    {
        TerrainWorld terrain = CreateFlatWorld();
        var simulation = new SimulationCoordinator();
        var pathfinder = new HierarchicalPathfinder(CreateNavigationWorld(terrain));
        var navigation = new HierarchicalNavigationSystem(pathfinder);
        var infrastructure = new StrategicInfrastructureSystem(
            new LogisticsNetwork(),
            terrain,
            navigation,
            [],
            new NavigationGridSettings { CellSizeMeters = 4.0f },
            new NavigationSectorSettings { SectorSizeCells = 4 });
        simulation.RegisterSystem(infrastructure);
        simulation.RegisterSystem(navigation);
        EntityId unit = AddUnit(simulation, new Vector3(4.0f, 0.5f, 4.0f));
        simulation.Entities.AddComponent(
            unit,
            new MovementOrder(
                LocalPlayer,
                new Vector3(60.0f, 0.0f, 4.0f),
                SimulationTick.Zero,
                SimulationTick.Zero.Next()));
        simulation.RunTicks(2, TestContext.Current.CancellationToken);
        NavigationRouteState original =
            simulation.Entities.GetComponent<NavigationRouteState>(unit);

        EntityId building = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(
            building,
            new WorldTransform(
                new Vector3(28.0f, 0.0f, 4.0f),
                Quaternion.Identity,
                Vector3.One));
        simulation.Entities.AddComponent(
            building,
            new SpatialPresence(
                new Vector3(4.0f, 4.0f, 4.0f),
                new SpatialEntryMetadata(1, 0, SpatialMobility.Static)));
        simulation.RunTicks(2, TestContext.Current.CancellationToken);

        NavigationRouteState detour =
            simulation.Entities.GetComponent<NavigationRouteState>(unit);
        Assert.NotEqual(original.Path.Version, detour.Path.Version);
        Assert.Equal(navigation.World.Version, detour.Path.Version);
        Assert.True(detour.Path.Diagnostics.RouteLengthMeters > original.Path.Diagnostics.RouteLengthMeters);
        var blockedCell = new NavigationCellCoordinate(7, 1);
        NavigationCapabilities capabilities = NavigationCapabilities.For(NavigationMovementClass.Tracked);
        Assert.False(navigation.World.Grid.IsTraversable(blockedCell, capabilities));

        simulation.AdvanceOneTick();
        Assert.Equal(detour.Path.Version, navigation.World.Version);
        Assert.True(simulation.Entities.DestroyEntity(building));
        simulation.AdvanceOneTick();
        Assert.NotEqual(detour.Path.Version, navigation.World.Version);
        Assert.True(navigation.World.Grid.IsTraversable(blockedCell, capabilities));
    }

    [Fact]
    public void ProjectedDestinationFinishesWithLocalApproachToRequestedPoint()
    {
        TerrainWorld terrain = CreateFlatWorld();
        NavigationWorld world = NavigationWorld.Build(
            terrain,
            [new AxisAlignedBounds(new Vector3(28.0f, -1.0f, 12.0f), new Vector3(29.0f, 2.0f, 13.0f))],
            new NavigationGridSettings { CellSizeMeters = 4.0f },
            new NavigationSectorSettings { SectorSizeCells = 4 });
        var simulation = new SimulationCoordinator();
        simulation.RegisterSystem(new HierarchicalNavigationSystem(new HierarchicalPathfinder(world)));
        simulation.RegisterSystem(new GroundMovementSystem(terrain));
        EntityId unit = AddUnit(simulation, new Vector3(4.0f, 0.5f, 14.0f));
        Vector3 destination = new(30.0f, 0.5f, 14.0f);
        simulation.Entities.AddComponent(unit,
            new MovementOrder(LocalPlayer, destination, SimulationTick.Zero, SimulationTick.Zero.Next()));

        simulation.RunTicks(400, TestContext.Current.CancellationToken);

        Assert.False(simulation.Entities.HasComponent<MovementOrder>(unit));
        Assert.False(simulation.Entities.HasComponent<NavigationRouteState>(unit));
        Assert.InRange(Vector3.Distance(destination,
            simulation.Entities.GetComponent<WorldTransform>(unit).Position), 0.0f, 1.0f);
    }

    [Fact]
    public void ABuildingThatGoesUpWhileManyTrucksWaitForTheirRouteStopsNone()
    {
        using MatchRuntime match = MatchRuntime.Create(
            CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 610), TestContext.Current.CancellationToken);
        var entities = match.Simulation.Entities;
        UnitDefinition truck = DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck];
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        float width = match.Battlefield.Metadata.WidthMeters, height = match.Battlefield.Metadata.HeightMeters;
        var trucks = new List<EntityId>();
        for (int slot = 0; trucks.Count < 40; slot++)
        {
            var place = new Vector3(width * .25f + slot % 10 * 12, 0, height * .5f + slot / 10 * 12);
            if (grid.TryWorldToCell(place, out NavigationCellCoordinate cell) &&
                grid.IsTraversable(cell, NavigationCapabilities.For(NavigationMovementClass.Wheeled)))
                trucks.Add(match.UnitFactory.Create(truck, place, LocalPlayer));
        }

        foreach (EntityId unit in trucks)
            entities.AddComponent(unit, new MovementOrder(LocalPlayer, entities.GetComponent<WorldTransform>(unit).Position + new Vector3(120, 0, 0),
                SimulationTick.Zero, SimulationTick.Zero.Next()));
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.Contains(trucks, unit => entities.TryGetComponent(unit, out NavigationPendingPath pending) && pending.BoundSearch is null);

        NavigationVersion before = match.Services.Navigation.World.Version;
        EntityId building = entities.CreateEntity();
        entities.AddComponent(building, new WorldTransform(new Vector3(width * .3f, 0, height * .4f), Quaternion.Identity, Vector3.One));
        entities.AddComponent(building, new SpatialPresence(new Vector3(8), new SpatialEntryMetadata(1, 0, SpatialMobility.Static)));
        match.Simulation.RunTicks(60, TestContext.Current.CancellationToken);

        Assert.NotEqual(before, match.Services.Navigation.World.Version);
        Assert.DoesNotContain(trucks, unit => entities.HasComponent<NavigationPendingPath>(unit));
    }

    private static EntityId AddUnit(
        SimulationCoordinator simulation,
        Vector3 position)
    {
        EntityId entity = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(
            entity,
            new WorldTransform(
                position,
                Quaternion.Identity,
                Vector3.One));
        simulation.Entities.AddComponent(
            entity,
            GroundMovement.CreateDefault(heightOffset: 0.5f));
        simulation.Entities.AddComponent(
            entity,
            GroundMovementState.Stationary());
        simulation.Entities.AddComponent(
            entity,
            new NavigationAgent(
                NavigationMovementClass.Tracked));
        return entity;
    }

    private static NavigationWorld CreateNavigationWorld(
        TerrainWorld terrain)
    {
        return NavigationWorld.Build(
            terrain,
            gridSettings: new NavigationGridSettings
            {
                CellSizeMeters = 4.0f
            },
            sectorSettings: new NavigationSectorSettings
            {
                SectorSizeCells = 4
            });
    }

    private static TerrainWorld CreateFlatWorld()
    {
        var settings = new WorldGridSettings
        {
            ChunkSizeMeters = 32.0f,
            HeightSamplesPerSide = 9
        };

        var chunks = new List<TerrainChunk>();
        for (int x = 0; x < 2; x++)
        {
            int count =
                settings.HeightSamplesPerSide *
                settings.HeightSamplesPerSide;

            chunks.Add(
                new TerrainChunk(
                    new ChunkCoordinate(x, 0),
                    new TerrainHeightfield(
                        settings.HeightSamplesPerSide,
                        settings.ChunkSizeMeters,
                        new float[count])));
        }

        return new TerrainWorld(settings, chunks);
    }
}
