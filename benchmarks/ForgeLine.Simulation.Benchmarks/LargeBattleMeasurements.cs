using System.Numerics;
using ForgeLine.Benchmarks;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Jobs;
using ForgeLine.Navigation;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>
/// Two armies fight on three fronts of a generated map while the opponents run their economies. Each minute every
/// group gets a new order and lost units are replaced, so the load stays the same over the whole time.
/// </summary>
internal static class LargeBattleMeasurements
{
    private const int GroupSize = 25;
    private const int OrderInterval = 1_200;
    private const int LongestReaction = 100;

    private static readonly (UnitId Id, int Count)[] s_group =
    [
        (UnitIds.RifleSquad, 13), (UnitIds.MainBattleTank, 6), (UnitIds.ScoutVehicle, 3),
        (UnitIds.MobileArtillery, 2), (UnitIds.SupplyTruck, 1)
    ];

    public static void Run(string map, string output, int unitsPerSide, int ticks, int workers) =>
        Run(GeneratedMapPackage.Load(map, new string('a', 64)).CreateComposition(), output, unitsPerSide, ticks, workers);

    /// <summary>The armies meet on the line <paramref name="front"/>, given as a share of the map's width.</summary>
    public static void Run(MatchComposition composition, string output, int unitsPerSide, int ticks, int workers, float front = .5f, float? cell = null, object? about = null)
    {
        var systems = new Dictionary<string, SystemCost>(StringComparer.Ordinal);
        using JobScheduler? scheduler = workers == 0 ? null : new JobScheduler(new JobSchedulerOptions { WorkerCount = workers });
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026, composition: composition) with
        {
            Scheduler = scheduler,
            SchedulerOwnership = scheduler is null ? MatchSchedulerOwnership.None : MatchSchedulerOwnership.Host,
            SystemObserver = (system, elapsed, bytes) =>
            {
                string name = system.GetType().Name;
                if (!systems.TryGetValue(name, out SystemCost? cost)) systems.Add(name, cost = new SystemCost());
                cost.Current += elapsed.TotalMilliseconds;
                cost.Bytes += bytes;
            }
        };
        if (cell is { } meters) settings = settings with { Scenario = settings.Scenario with { NavigationCellSizeMeters = meters } };
        using MatchRuntime match = MatchRuntime.Create(settings);
        UnitDefinitionCatalog catalog = DirectorateContent.CreateUnitCatalog();
        List<Group> groups = CreateGroups(match, unitsPerSide, front);
        var reactions = new List<int>();
        var waiting = new Dictionary<EntityId, ulong>();
        int created = 0;
        TimeSpan pause = TimeSpan.Zero;

        object result = ScalabilityMeasurement.Measure(
            $"large-battle-{unitsPerSide}-per-side", "One 20-Hz tick of a whole match without graphics", () =>
            {
                match.Simulation.AdvanceOneTick();
                return match.Simulation.CurrentTick.Value;
            },
            ticks, budgetMilliseconds: 25, observe: index =>
            {
                foreach (SystemCost cost in systems.Values) cost.EndTick();
                if (index == 0)
                {
                    foreach (SystemCost cost in systems.Values) cost.Reset();
                    pause = GC.GetTotalPauseDuration();
                }

                FollowOrders(match, waiting, reactions);
                if (index % OrderInterval == 0) created += Order(match, catalog, groups, index / OrderInterval, waiting);
            },
            counters: () => new
            {
                Units = groups.Sum(group => group.Units.Count(match.Simulation.Entities.IsAlive)),
                CreatedUnits = created,
                Workers = workers,
                GarbageCollectionPauseMilliseconds = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds,
                TicksUntilAnOrderedUnitMoves = reactions.Count == 0 ? null : ScalabilityMeasurement.Summarize([.. reactions.Select(static ticks => (double)ticks)]),
                OrderedUnitsWithoutMovement = waiting.Count,
                StateSha256 = MatchAuthoritativeSnapshot.Capture(match).ComputeSha256()
            },
            windowCounters: () => new { Tick = match.Simulation.CurrentTick.Value, match.Simulation.Entities.EntityCount });

        ScalabilityMeasurement.Write(output, "Headless CPU; whole match with two computer opponents.", new object[]
        {
            new
            {
                About = about,
                Measurement = result,
                Systems = systems.OrderByDescending(static pair => pair.Value.Milliseconds.Sum()).Select(pair => new
                {
                    Name = pair.Key,
                    MeanMilliseconds = pair.Value.Milliseconds.Average(),
                    Timing = ScalabilityMeasurement.Summarize([.. pair.Value.Milliseconds]),
                    BytesPerTick = pair.Value.Bytes / ticks
                }),
                SlowestTicks = Enumerable.Range(0, ticks).Select(tick => (Tick: tick, Sum: systems.Values.Sum(cost => cost.Before(ticks - tick))))
                    .OrderByDescending(static entry => entry.Sum).Take(20).Select(entry => new
                    {
                        entry.Tick,
                        Milliseconds = entry.Sum,
                        Systems = systems.OrderByDescending(pair => pair.Value.Before(ticks - entry.Tick)).Take(4)
                            .ToDictionary(static pair => pair.Key, pair => pair.Value.Before(ticks - entry.Tick))
                    })
            }
        }, [typeof(SimulationCoordinator).Assembly.Location, typeof(MatchRuntime).Assembly.Location]);
    }

    private static List<Group> CreateGroups(MatchRuntime match, int unitsPerSide, float middle)
    {
        float width = match.Battlefield.Metadata.WidthMeters, height = match.Battlefield.Metadata.HeightMeters;
        var groups = new List<Group>();
        for (int side = 0; side < 2; side++)
        for (int index = 0; index < unitsPerSide / GroupSize; index++)
        {
            float front = height * (.2f + .3f * (index % 3)), line = width * middle;
            float row = (index / 3 - unitsPerSide / GroupSize / 6f) * 70;
            groups.Add(new Group(new PlayerId((ulong)side + 1), new Vector3(line + (side == 0 ? -170 : 170), 0, front + row),
                new Vector3(line, 0, front + row)));
        }

        return groups;
    }

    private static int Order(
        MatchRuntime match, UnitDefinitionCatalog catalog, List<Group> groups, int round, Dictionary<EntityId, ulong> waiting)
    {
        int created = 0;
        waiting.Clear();
        var executing = new SimulationTick(match.Simulation.CurrentTick.Value + 1);
        foreach (Group group in groups)
        {
            group.Units.RemoveAll(unit => !match.Simulation.Entities.IsAlive(unit));
            created += Fill(match, catalog, group);
            if (group.Units.Count == 0) continue;
            match.Simulation.SubmitCommand(
                new AttackMoveCommand(group.Owner, [.. group.Units], round % 2 == 0 ? group.Front : group.Home, match.Simulation.CurrentTick),
                executing);
            foreach (EntityId unit in group.Units) waiting.Add(unit, executing.Value);
        }

        return created;
    }

    private static int Fill(MatchRuntime match, UnitDefinitionCatalog catalog, Group group)
    {
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        NavigationCapabilities wheels = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        int created = 0;
        float back = group.Home.X < group.Front.X ? -1 : 1;
        for (int slot = 0; group.Units.Count < GroupSize && slot < GroupSize * 8; slot++)
        {
            Vector3 place = group.Home + new Vector3(back * (slot / 8) * 9, 0, (slot % 8 - 4) * 8);
            if (!grid.TryWorldToCell(place, out NavigationCellCoordinate cell) || !grid.IsTraversable(cell, wheels)) continue;
            int kind = 0;
            for (int rest = group.Units.Count; rest >= s_group[kind].Count; kind++) rest -= s_group[kind].Count;
            group.Units.Add(match.UnitFactory.Create(catalog[s_group[kind].Id], place, group.Owner));
            created++;
        }

        return created;
    }

    // A unit reacts when it has its own way to follow. One that fights or refuels where it stands has no reason to move.
    private static void FollowOrders(MatchRuntime match, Dictionary<EntityId, ulong> waiting, List<int> reactions)
    {
        ulong tick = match.Simulation.CurrentTick.Value;
        foreach ((EntityId unit, ulong ordered) in waiting)
        {
            var entities = match.Simulation.Entities;
            bool moves = entities.IsAlive(unit) && entities.HasComponent<MovementOrder>(unit);
            if (!moves && entities.IsAlive(unit) && tick < ordered + LongestReaction) continue;
            waiting.Remove(unit);
            if (moves) reactions.Add((int)(tick - ordered));
        }
    }

    private sealed record Group(PlayerId Owner, Vector3 Home, Vector3 Front)
    {
        public List<EntityId> Units { get; } = [];
    }

    private sealed class SystemCost
    {
        public List<double> Milliseconds { get; } = [];

        public double Current { get; set; }

        public long Bytes { get; set; }

        /// <summary>A system that runs for the first time later than others has nothing for the ticks before.</summary>
        public double Before(int ticksBeforeTheEnd) => Milliseconds.Count >= ticksBeforeTheEnd ? Milliseconds[^ticksBeforeTheEnd] : 0;

        public void EndTick()
        {
            Milliseconds.Add(Current);
            Current = 0;
        }

        // The first measured tick still holds the runs of the warm-up.
        public void Reset()
        {
            Milliseconds.Clear();
            Bytes = 0;
        }
    }
}
