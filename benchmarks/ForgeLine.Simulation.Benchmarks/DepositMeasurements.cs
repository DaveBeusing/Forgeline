using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>Two equal opponents on Hard play a map, to show how long its deposits last. Writes one line of JSON per match.</summary>
internal static class DepositMeasurements
{
    /// <param name="map">A registered map such as <c>central-divide.composed.v1</c> or <c>place.cologne.v1</c>, or <c>generated:</c> with the width in kilometers.</param>
    public static void Run(string map, int firstSeed, int matches, int ticks)
    {
        for (int seed = firstSeed; seed < firstSeed + matches; seed++)
        {
            MatchComposition composition = Compose(map, (ulong)seed);
            MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, (ulong)seed, composition: composition);
            // The seed alone hardly changes a match. Both sides have the same commander, and every seed has another one.
            SkirmishOpponentConfiguration opponent = OpponentCommanders.Lead(OpponentDifficultyProfiles.Get(OpponentDifficultyId.Hard).Configuration, (OpponentCommanderId)(1 + (seed - 1) % 4));
            settings = settings with
            {
                Scenario = settings.Scenario with
                {
                    NavigationCellSizeMeters = composition.NavigationCellMeters,
                    OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration> { [1] = opponent, [2] = opponent }
                }
            };
            var clock = Stopwatch.StartNew();
            using MatchRuntime match = MatchRuntime.Create(settings);
            var history = new DepositHistoryObserver(match);
            while (!match.GetMatchState().IsTerminal && match.Simulation.CurrentTick.Value < (ulong)ticks)
            {
                match.Simulation.AdvanceOneTick();
                history.Observe();
            }
            MatchState state = match.GetMatchState();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                map,
                seed,
                winner = state.IsTerminal ? state.Winner.Value : 0,
                ended = state.IsTerminal,
                tick = match.Simulation.CurrentTick.Value,
                seconds = (int)clock.Elapsed.TotalSeconds,
                history = history.Capture()
            }));
        }
    }

    private static MatchComposition Compose(string map, ulong seed)
    {
        const string generated = "generated:";
        if (!map.StartsWith(generated, StringComparison.Ordinal)) return ScenarioRegistry.Default.Resolve(map);
        int chunks = int.Parse(map[generated.Length..], CultureInfo.InvariantCulture) * 4;
        var defaults = new GeneratedMapRecipe
        {
            ScatterProfileId = EnvironmentScatterProfile.TemperateWoodsId,
            SettlementProfileId = SettlementGenerator.CountrysideProfile,
            CompositionProfileId = MapCompositionProfiles.Strongholds
        };
        // Some seeds give no valid map. The next one of the same hundred stands in.
        for (ulong number = seed * 100; ; number++)
            try
            {
                GeneratedMapRecipe recipe = (defaults with { Terrain = defaults.Terrain with { Generation = defaults.Terrain.Generation with { Seed = number } } }).WithSize(chunks, chunks).WithFields();
                return GeneratedMapCompiler.Compile(recipe, new string('0', 64)).CreateComposition();
            }
            catch (InvalidOperationException) when (number % 100 < 99) { }
    }
}
