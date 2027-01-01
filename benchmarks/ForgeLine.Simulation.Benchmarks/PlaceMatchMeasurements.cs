using System.Diagnostics;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>
/// Computer opponents play a place against each other, to show whether one side of the map has it easier. The 40 games are
/// all pairs of commanders at two difficulties; a commander who meets itself plays once with each player on each side.
/// Equal opponents often need more than an hour. A game that is still open counts for the side whose units and buildings cost more.
/// </summary>
internal static class PlaceMatchMeasurements
{
    private static readonly UnitDefinitionCatalog s_units = CentralDivideScenario.CreateContent().Units;
    private const ulong Sample = 200;
    /// <summary>A smaller lead says nothing about the side.</summary>
    private const double Lead = 1.1;

    private readonly record struct Game(OpponentCommanderId First, OpponentCommanderId Second, OpponentDifficultyId Difficulty, bool Swapped);

    public static void Run(string source, int first, int step, int count, int ticks)
    {
        PlaceSource outlines = PlaceSource.Load(source);
        PlaceQualification fair = PlaceLayoutFinder.Create(outlines);
        PlaceScenery scenery = PlaceScenery.Create(outlines, fair.Place, fair.Houses, fair.Layout.Open);
        Game[] games = [.. Games()];
        for (int index = first, played = 0; index < games.Length && played < count; index += step, played++)
        {
            Game game = games[index];
            var clock = Stopwatch.StartNew();
            using MatchRuntime match = Create(fair, scenery, game, seed: (ulong)(100 + index));
            ulong west = game.Swapped ? 2UL : 1UL;
            var units = new Dictionary<EntityId, (ulong Owner, double Cost)>();
            double[] lost = new double[3];
            while (!match.GetMatchState().IsTerminal && match.Simulation.CurrentTick.Value < (ulong)ticks)
            {
                match.RunUntil(static current => current.GetMatchState().IsTerminal, Sample);
                Dictionary<EntityId, (ulong Owner, double Cost)> alive = Units(match);
                foreach ((EntityId unit, (ulong owner, double cost)) in units)
                    if (!alive.ContainsKey(unit)) lost[owner] += cost;
                units = alive;
            }
            var state = match.GetMatchState();
            double[] owned = new double[3];
            foreach ((ulong owner, double cost) in units.Values) owned[owner] += cost;
            foreach (EntityId entity in match.Simulation.Entities.Query<CompletedBuilding>())
            {
                CompletedBuilding building = match.Simulation.Entities.GetComponent<CompletedBuilding>(entity);
                if (building.Owner.Value is 1 or 2) owned[building.Owner.Value] += match.Services.BuildingDefinitions[building.BuildingId].Costs.Sum(static cost => cost.Quantity);
            }
            double western = owned[west], eastern = owned[3 - west];
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                game = index,
                difficulty = game.Difficulty.ToString(),
                first = game.First.ToString(),
                second = game.Second.ToString(),
                swapped = game.Swapped,
                winner = !state.IsTerminal ? "open" : state.Winner.Value == west ? "first" : state.Winner.Value == 3 - west ? "second" : "draw",
                ahead = state.IsTerminal ? "" : western > eastern * Lead ? "first" : eastern > western * Lead ? "second" : "even",
                tick = match.Simulation.CurrentTick.Value,
                owned = new[] { western, eastern },
                lost = new[] { lost[west], lost[3 - west] },
                seconds = (int)clock.Elapsed.TotalSeconds
            }));
        }
    }

    private static Dictionary<EntityId, (ulong Owner, double Cost)> Units(MatchRuntime match)
    {
        var entities = match.Simulation.Entities;
        var units = new Dictionary<EntityId, (ulong, double)>();
        foreach (EntityId entity in entities.Query<UnitIdentity>())
            if (entities.TryGetComponent(entity, out ControllableEntity owned) && owned.Owner.Value is 1 or 2)
                units.Add(entity, (owned.Owner.Value, UnitDuels.Cost(s_units[entities.GetComponent<UnitIdentity>(entity).UnitId])));
        return units;
    }

    private static IEnumerable<Game> Games()
    {
        OpponentCommanderId[] commanders = [OpponentCommanderId.Hammer, OpponentCommanderId.Fox, OpponentCommanderId.Wall, OpponentCommanderId.Foreman];
        foreach (OpponentDifficultyId difficulty in new[] { OpponentDifficultyId.Hard, OpponentDifficultyId.Standard })
            foreach (OpponentCommanderId one in commanders)
                foreach (OpponentCommanderId other in commanders)
                {
                    yield return new(one, other, difficulty, false);
                    if (one == other) yield return new(one, other, difficulty, true);
                }
    }

    private static MatchRuntime Create(PlaceQualification fair, PlaceScenery scenery, Game game, ulong seed)
    {
        BattlefieldStartPosition[] starts = [.. fair.Layout.Starts
            .Select(start => game.Swapped ? start with { Player = new(3 - start.Player.Value) } : start)
            .OrderBy(static start => start.Player.Value)];
        BattlefieldDefinition map = fair.Place.CreateMap(new("measurement.place", "Place", 4096, 4096, 2), starts,
            fair.Layout.Deposits, fair.Layout.Sites, fair.Houses, scenery);
        var composition = new MatchComposition("measurement.place.v1", map, CentralDivideScenario.CreateContent(), _ => fair.Place.Ground.Terrain,
            static (entities, inventories, factory, world, start, catalogs, stock) =>
                CentralDivideStartingBaseFactory.Create(entities, inventories, factory, world, start, stock, catalogs.Units, catalogs.Buildings),
            static systems => systems);
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed, composition: composition);
        SkirmishOpponentConfiguration strength = OpponentDifficultyProfiles.Get(game.Difficulty).Configuration;
        ulong west = game.Swapped ? 2UL : 1UL;
        return MatchRuntime.Create(settings with
        {
            Scenario = settings.Scenario with
            {
                NavigationCellSizeMeters = PlaceBuildings.NavigationCellMeters,
                OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>
                {
                    [west] = OpponentCommanders.Lead(strength, game.First),
                    [3 - west] = OpponentCommanders.Lead(strength, game.Second)
                }
            }
        });
    }
}
