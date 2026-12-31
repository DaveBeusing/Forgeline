using System.Diagnostics;
using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>What the houses and trees of a real city cost: creating the match, a way across the city, a save, falling houses and a battle in the streets.</summary>
internal static class DenseCityMeasurements
{
    private const int Repeats = 9;

    public static void Run(string source, string output, int buildings, int unitsPerSide, int ticks, int workers)
    {
        PlaceSource outlines = PlaceSource.Load(source);
        PlaceInfrastructure place = PlaceInfrastructure.Create(outlines);
        BattlefieldStartPosition[] starts = [Base(place, 1, new(900, 0, 2700)), Base(place, 2, new(3300, 0, 2600))];
        AxisAlignedBounds[] open = [.. starts.Select(static start => start.BuildArea)];
        var clock = Stopwatch.StartNew();
        PlaceBuildings houses = PlaceBuildings.Create(outlines, place, open);
        double planning = clock.Elapsed.TotalMilliseconds;
        BattlefieldDefinition map = place.CreateMap(new("measurement.city", "City", 4096, 4096, 2), starts, [], [], houses, PlaceScenery.Create(outlines, place, houses, open));
        if (buildings < houses.Objects.Length) map = Thin(map, buildings);
        string terrain = place.Ground.Diagnostics.TerrainSha256;
        var composition = new MatchComposition("measurement.city.v1", map, CentralDivideScenario.CreateContent(), _ => place.Ground.Terrain,
            static (entities, inventories, factory, world, start, catalogs, stock) =>
                CentralDivideStartingBaseFactory.Create(entities, inventories, factory, world, start, stock, catalogs.Units, catalogs.Buildings),
            static systems => systems)
        { Identity = new("measurement.city", 1, terrain, 1, ScenarioContentIdentity.DirectorateKey, terrain, ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule) };

        object about = Describe(composition, planning);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(about));
        if (ticks > 0)
            LargeBattleMeasurements.Run(composition, output, unitsPerSide, ticks, workers, front: .33f, PlaceBuildings.NavigationCellMeters, about);
    }

    private static object Describe(MatchComposition composition, double planning)
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026, composition: composition);
        settings = settings with { Scenario = settings.Scenario with { NavigationCellSizeMeters = PlaceBuildings.NavigationCellMeters } };
        MatchRuntime.Create(settings).Dispose();
        var systems = new Dictionary<string, double>(StringComparer.Ordinal);
        settings = settings with { SystemObserver = (system, elapsed, _) => systems[system.GetType().Name] = systems.GetValueOrDefault(system.GetType().Name) + elapsed.TotalMilliseconds };
        long before = GC.GetTotalMemory(true);
        var clock = Stopwatch.StartNew();
        using MatchRuntime match = MatchRuntime.Create(settings);
        double creation = clock.Elapsed.TotalMilliseconds;
        long memory = GC.GetTotalMemory(true) - before;
        BattlefieldDefinition map = composition.Battlefield;
        SettlementBuildingState state = match.Services.SettlementBuildings;

        NavigationWorld world = match.Services.Navigation.World;
        var pathfinder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: world.Grid.CellCount);
        float length = 0;
        double way = Best(() => length = pathfinder.FindPath(map.Starts[0].Position, map.Starts[1].Position,
            NavigationCapabilities.For(NavigationMovementClass.Heavy)).Path?.Diagnostics.RouteLengthMeters ?? 0);
        int save = 0;
        double saving = Best(() => save = System.Text.Encoding.UTF8.GetByteCount(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(match))));
        match.Simulation.RunTicks(200);
        double quiet = Best(match.Simulation.AdvanceOneTick);
        systems.Clear();
        double[] falls = [.. state.Buildings.Where((_, index) => index % Math.Max(1, state.Buildings.Count / Repeats) == 0).Take(Repeats).Select(house =>
        {
            state.ApplyDamage(house.ObjectIndex, int.MaxValue);
            clock.Restart();
            match.Simulation.AdvanceOneTick();
            return clock.Elapsed.TotalMilliseconds;
        })];
        Array.Sort(falls);
        return new
        {
            Buildings = state.Buildings.Count,
            Obstacles = map.Settlement.Obstacles.Count,
            PlanningMilliseconds = planning,
            MatchCreationMilliseconds = creation,
            ManagedBytesOfTheMatch = memory,
            PathAcrossTheCityMilliseconds = way,
            PathMeters = length,
            SaveBytes = save,
            SaveMilliseconds = saving,
            QuietTickMilliseconds = quiet,
            TickWithACollapseMilliseconds = falls.Length == 0 ? 0 : falls[falls.Length / 2],
            SystemsOfACollapse = systems.OrderByDescending(static system => system.Value).Take(4).ToDictionary(static system => system.Key, system => system.Value / Math.Max(1, falls.Length))
        };
    }

    /// <summary>The same map with fewer houses, spread over the whole city.</summary>
    private static BattlefieldDefinition Thin(BattlefieldDefinition map, int count)
    {
        IReadOnlyList<SettlementBuildingDefinition> all = new SettlementBuildingState(map).Buildings;
        double share = (double)count / all.Count;
        SettlementBuildingDefinition[] kept = [.. all.Where((_, index) => (int)((index + 1) * share) > (int)(index * share))];
        SettlementPlan city = map.Settlement;
        var gone = all.Select(static house => house.ObjectIndex).Except(kept.Select(static house => house.ObjectIndex)).ToHashSet();
        AxisAlignedBounds[] walls = [.. kept.SelectMany(static house => house.OriginalObstacles)];
        return new(map.Metadata, [.. map.Starts], [.. map.Resources], [.. map.WorldObjects], [.. map.Sites], [.. map.RoadNodes], [.. map.RoadEdges], [.. map.Crossings], [.. map.Objectives],
            [.. map.StaticNavigationObstacles.Take(map.StaticNavigationObstacles.Count - city.Obstacles.Count), .. walls], map.TerrainVisual)
        {
            Rivers = map.Rivers, Waters = map.Waters, TacticalAreas = map.TacticalAreas,
            Settlement = new([.. city.Objects.Where((_, index) => !gone.Contains(index))], [.. city.Streets], [], [], walls, null) { ExactObstacles = true }
        };
    }

    private static double Best(Action action)
    {
        double best = double.MaxValue;
        for (int run = 0; run < Repeats; run++)
        {
            long started = Stopwatch.GetTimestamp();
            action();
            best = Math.Min(best, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        return best;
    }

    private static BattlefieldStartPosition Base(PlaceInfrastructure place, uint player, Vector3 wish)
    {
        Vector3 centre = place.RoadNodes.MinBy(node => Vector3.Distance(node.Position with { Y = 0 }, wish))!.Position;
        // West of the second one lies an embankment that is too steep for vehicles.
        return new(new(player), centre + new Vector3(40, 0, 0), centre, new(centre - new Vector3(120, 60, 120), centre + new Vector3(120, 60, 120)));
    }
}
