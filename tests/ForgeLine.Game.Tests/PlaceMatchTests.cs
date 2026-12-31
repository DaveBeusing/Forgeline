using System.Diagnostics;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>A match on the ground of Cologne with one base on each bank of the Rhine.</summary>
public sealed class PlaceMatchTests(ITestOutputHelper output)
{
    private static readonly Lazy<MatchComposition> s_match = new(static () => Compose(false));
    private const int Guns = 8;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ADestroyedBridgeSendsConvoysAndTanksOverAnotherOne()
    {
        BattlefieldDefinition map = s_match.Value.Battlefield;
        using MatchRuntime runtime = Start(2026);
        BattlefieldRuntime battlefield = runtime.BattlefieldRuntime;
        LogisticsRouteSearchResult before = Route();
        Assert.True(before.Succeeded);
        string used = Bridge(map.Crossings.First(crossing => Uses(before, crossing)).Key);
        float shortest = Way();

        BattlefieldCrossingDefinition fallen = map.Crossings.Where(crossing => Bridge(crossing.Key) == used).ElementAt(2);
        var disable = new DisableStrategicInfrastructureCommand(battlefield.CrossingEntities[fallen.Key], runtime.Simulation.CurrentTick);
        runtime.Simulation.SubmitCommand(disable, runtime.Simulation.CurrentTick.Next());
        runtime.Simulation.AdvanceOneTick();
        Assert.True(disable.Accepted);

        LogisticsRouteSearchResult after = Route();
        Assert.True(after.Succeeded);
        Assert.DoesNotContain(map.Crossings, crossing => Uses(after, crossing) && crossing.Key == fallen.Key);
        Assert.Contains(map.Crossings, crossing => Uses(after, crossing) && Bridge(crossing.Key) != used);
        float detour = Way();
        output.WriteLine($"{fallen.DisplayName} falls: tanks go {detour:0} m instead of {shortest:0} m");
        Assert.True(detour > shortest);

        LogisticsRouteSearchResult Route() => runtime.Logistics.FindRoute(battlefield.RoadNodes[Nearest(0)], battlefield.RoadNodes[Nearest(1)]);
        string Nearest(int side) => map.RoadNodes.MinBy(node => Vector3.Distance(node.Position, map.Starts[side].Position)).Key;
        bool Uses(LogisticsRouteSearchResult route, BattlefieldCrossingDefinition crossing) => route.Route!.Segments.Any(segment => segment.EdgeId == battlefield.RoadEdges[crossing.LogisticsEdgeKey]);
        float Way()
        {
            var pathfinder = new HierarchicalPathfinder(runtime.Services.Navigation.World, maximumFallbackExpandedNodes: runtime.Services.Navigation.World.Grid.CellCount);
            NavigationSearchResult path = pathfinder.FindPath(map.Starts[0].Position, map.Starts[1].Position, NavigationCapabilities.For(NavigationMovementClass.Tracked));
            Assert.True(path.Succeeded);
            return path.Path!.Diagnostics.RouteLengthMeters;
        }
    }

    [Fact]
    public void ASavedMatchWithAFallenBridgeGoesOnTheSame()
    {
        using MatchRuntime runtime = Start(7);
        EntityRegistry entities = runtime.Simulation.Entities;
        runtime.Simulation.RunTicks(3, Token);
        EntityId section = runtime.BattlefieldRuntime.CrossingEntities[Target(s_match.Value.Battlefield).Key];
        LogisticsEdgeId edge = entities.GetComponent<StrategicInfrastructure>(section).LogisticsEdge;
        var guns = new List<EntityId>();
        foreach (EntityId entity in entities.Query<UnitIdentity>())
            if (entities.GetComponent<UnitIdentity>(entity).UnitId == UnitIds.MobileArtillery) guns.Add(entity);
        Assert.Equal(Guns, guns.Count);
        PlayerTacticalActionCommand fire = PlayerTacticalActionCommand.FireMissionCoordinate(new(1), [.. guns], entities.GetComponent<WorldTransform>(section).Position, 12, runtime.Simulation.CurrentTick,
            runtime.Intelligence, runtime.Services.Weapons, runtime.Services.ArtilleryWeapons);
        runtime.Simulation.SubmitCommand(fire, runtime.Simulation.CurrentTick.Next());
        LogisticsEdge closed;
        do runtime.Simulation.RunTicks(20, Token);
        while (runtime.Logistics.TryGetEdge(edge, out closed) && closed.Enabled && runtime.Simulation.CurrentTick.Value < 2000);
        Assert.Equal(PlayerTacticalActionFailureReason.None, fire.FailureReason);
        output.WriteLine($"the section fell before tick {runtime.Simulation.CurrentTick.Value}");
        Assert.False(closed.Enabled);

        using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceService.CaptureSave(runtime), static _ => s_match.Value);
        Assert.True(restored.Logistics.TryGetEdge(edge, out LogisticsEdge kept));
        Assert.False(kept.Enabled);
        runtime.Simulation.RunTicks(60, Token);
        restored.Simulation.RunTicks(60, Token);

        Assert.Equal(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    [Fact]
    public void AMatchBetweenTheHousesLetsTanksAndSquadsThrough()
    {
        MatchComposition city = Compose(true);
        var clock = Stopwatch.StartNew();
        using MatchRuntime runtime = Start(11, city, PlaceBuildings.NavigationCellMeters);
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s to create the match with {city.Battlefield.Settlement.Obstacles.Count} boxes");
        clock.Restart();
        var pathfinder = new HierarchicalPathfinder(runtime.Services.Navigation.World, maximumFallbackExpandedNodes: runtime.Services.Navigation.World.Grid.CellCount);
        NavigationSearchResult path = pathfinder.FindPath(city.Battlefield.Starts[0].Position, city.Battlefield.Starts[1].Position, NavigationCapabilities.For(NavigationMovementClass.Heavy));
        Assert.True(path.Succeeded);
        output.WriteLine($"{path.Path!.Diagnostics.RouteLengthMeters:0} m for a heavy vehicle from base to base, found in {clock.Elapsed.TotalMilliseconds:0} ms");

        // A squad walks into the next house of its street and leaves the ruin when it falls.
        SettlementBuildingState houses = runtime.Services.SettlementBuildings;
        EntityId squad = runtime.GetBase(new(1)).StartingUnits.First(unit => GarrisonRules.CanEnter(runtime.Simulation.Entities, unit));
        Vector3 from = runtime.Simulation.Entities.GetComponent<WorldTransform>(squad).Position;
        var house = houses.Buildings.Where(building => GarrisonRules.CapacityOf(SettlementCatalog.Models[city.Battlefield.Settlement.Objects[building.ObjectIndex].Model], 1000, out _) > 0)
            .MinBy(building => Vector3.Distance(building.Bounds.Center, from))!;
        runtime.Simulation.SubmitCommand(new MoveEntitiesCommand(new(1), [squad], house.Bounds.Center, runtime.Simulation.CurrentTick,
            shape: new MoveShape { Enter = GarrisonPlace.OfHouse(house.ObjectIndex) }), runtime.Simulation.CurrentTick.Next());
        clock.Restart();
        int ticks = 0;
        for (; ticks < 1500 && !runtime.Simulation.Entities.HasComponent<Garrison>(squad); ticks += 20) runtime.Simulation.RunTicks(20, Token);
        output.WriteLine($"inside after {ticks} ticks, {clock.Elapsed.TotalMilliseconds / ticks:0.00} ms per tick");
        Assert.True(runtime.Simulation.Entities.HasComponent<Garrison>(squad));
        houses.ApplyDamage(house.ObjectIndex, int.MaxValue);
        clock.Restart();
        runtime.Simulation.RunTicks(3, Token);
        output.WriteLine($"{clock.Elapsed.TotalMilliseconds:0} ms for the collapse");
        Assert.False(runtime.Simulation.Entities.HasComponent<Garrison>(squad));
        Assert.Equal(SettlementBuildingStage.Rubble, houses.GetCondition(house.ObjectIndex).Stage);
    }

    [Fact]
    public void ATruckDrivesThroughTheStreets()
    {
        MatchComposition city = Compose(true);
        using MatchRuntime runtime = Start(11, city, PlaceBuildings.NavigationCellMeters);
        EntityRegistry entities = runtime.Simulation.Entities;
        BattlefieldDefinition map = city.Battlefield;
        Vector3 from = map.RoadNodes.MinBy(node => Vector3.Distance(node.Position, map.Starts[0].Position + new Vector3(0, 0, 160))).Position;
        Vector3 to = map.RoadNodes.MinBy(node => Vector3.Distance(node.Position, from + new Vector3(0, 0, 500))).Position;
        EntityId truck = runtime.UnitFactory.Create(DirectorateContent.CreateUnitCatalog()[UnitIds.CargoTruck], from, new(1));
        runtime.Simulation.SubmitCommand(new MoveEntitiesCommand(new(1), [truck], to, runtime.Simulation.CurrentTick), runtime.Simulation.CurrentTick.Next());
        int ticks = 0;
        for (; ticks < 60 && Distance(from) < 2; ticks++) runtime.Simulation.AdvanceOneTick();
        output.WriteLine($"starts after {ticks} ticks");
        Assert.True(ticks < 60);
        for (; ticks < 400; ticks++) runtime.Simulation.AdvanceOneTick();
        output.WriteLine($"{Distance(from):0} m in {ticks} ticks");
        Assert.True(Distance(from) > 60);

        float Distance(Vector3 place) => Vector3.Distance(entities.GetComponent<WorldTransform>(truck).Position with { Y = 0 }, place with { Y = 0 });
    }

    /// <summary>The west end of the bridge at Deutz.</summary>
    private static BattlefieldCrossingDefinition Target(BattlefieldDefinition map) => map.Crossings.First(static crossing => crossing.Key.StartsWith("crossing.bridge4.", StringComparison.Ordinal));

    private static string Bridge(string crossing) => crossing[..crossing.LastIndexOf('.')];

    private static MatchRuntime Start(ulong seed, MatchComposition? composition = null, float cell = 16)
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed, composition: composition ?? s_match.Value);
        return MatchRuntime.Create(settings with { Scenario = settings.Scenario with { NavigationCellSizeMeters = cell } }, Token);
    }

    private static MatchComposition Compose(bool houses)
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        BattlefieldStartPosition[] starts = [Base(1, new(900, 0, 2700)), Base(2, new(3300, 0, 2600))];
        BattlefieldDefinition map = place.CreateMap(new("test.cologne", "Cologne", 4096, 4096, 2), starts, [], [],
            houses ? PlaceBuildings.Create(PlaceSource.Load(Path.Combine(PlaceInfrastructureTests.Root(), "assets/source/maps/cologne")), place, [.. starts.Select(static start => start.BuildArea)]) : null);
        return new("test.cologne.v1", map, CentralDivideScenario.CreateContent(), _ => place.Ground.Terrain,
            (entities, inventories, factory, world, start, catalogs, stock) =>
            {
                SkirmishStartingBase result = CentralDivideStartingBaseFactory.Create(entities, inventories, factory, world, start, stock, catalogs.Units, catalogs.Buildings);
                if (start.Player.Value != 1) return result;
                Vector3 target = Target(map).Position;
                // The guns need somebody who sees the bridge.
                return result with
                {
                    StartingUnits = [.. result.StartingUnits, Unit(UnitIds.ScoutVehicle, new(-60, 0, 0)),
                        .. Enumerable.Range(0, Guns).Select(gun => Unit(UnitIds.MobileArtillery, new(-500, 0, (gun - 4) * 16)))]
                };

                EntityId Unit(UnitId unit, Vector3 offset)
                {
                    Vector3 spot = target + offset;
                    Assert.True(world.TrySampleHeight(spot.X, spot.Z, out spot.Y));
                    return factory.Create(catalogs.Units[unit], spot, start.Player);
                }
            },
            static systems => systems)
        { Identity = new("test.cologne", 1, place.Ground.Diagnostics.TerrainSha256, 1, ScenarioContentIdentity.DirectorateKey, place.Ground.Diagnostics.TerrainSha256, ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule) };

        BattlefieldStartPosition Base(uint player, Vector3 wish)
        {
            Vector3 centre = place.RoadNodes.MinBy(node => Vector3.Distance(node.Position with { Y = 0 }, wish)).Position;
            return new(new(player), centre + new Vector3(player == 1 ? 40 : -40, 0, 0), centre, new(centre - new Vector3(120, 60, 120), centre + new Vector3(120, 60, 120)));
        }
    }
}
