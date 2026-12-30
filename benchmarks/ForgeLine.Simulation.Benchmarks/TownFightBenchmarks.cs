using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>400 units that fight in a town, with houses that stop sight and shots and without.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class TownFightBenchmarks
{
    private const int UnitsPerSide = 200, Ticks = 100;
    private static readonly UnitId[] Kinds = [UnitIds.RifleSquad, UnitIds.MainBattleTank, UnitIds.ScoutVehicle, UnitIds.RifleSquad];
    private MatchRuntime? _match;

    [Params(false, true)]
    public bool Houses { get; set; }

    [IterationSetup]
    public void Setup()
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
        if (!Houses)
            map = map with { Key = "benchmark.town.v1", Identity = null, ConfigureSystems = static systems => [.. systems.Where(static system => system is not SolidObstacleSystem)] };
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026, composition: map) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        if (!Houses) _match.Services.Obstacles.SetFixed([]);
        SettlementPlace town = _match.Battlefield.Settlement.Places.First(static place => place.Kind == SettlementKind.Town);
        Vector3 middle = new(town.X * .001f, 0, town.Z * .001f);
        for (int side = 0; side < 2; side++)
        {
            var units = new List<EntityId>();
            // Outside of the houses, from the edge of the town inwards.
            for (int row = 0; units.Count < UnitsPerSide && row < 60; row++)
                for (int column = -20; column <= 20 && units.Count < UnitsPerSide; column++)
                {
                    Vector3 place = middle + new Vector3((side == 0 ? -1 : 1) * (190 - row * 9), 0, column * 9);
                    if (_match.Services.SettlementBuildings.SceneryObstacles.Any(house => place.X > house.Minimum.X - 4 && place.X < house.Maximum.X + 4 &&
                        place.Z > house.Minimum.Z - 4 && place.Z < house.Maximum.Z + 4) || !_match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y)) continue;
                    units.Add(_match.UnitFactory.Create(_match.Services.UnitDefinitions[Kinds[units.Count % Kinds.Length]], place, new PlayerId((ulong)side + 1)));
                }
            _match.Simulation.SubmitCommand(PlayerTacticalActionCommand.AttackMove(new PlayerId((ulong)side + 1), units.ToArray(), middle,
                _match.Simulation.CurrentTick, FormationTemplate.Line, _match.Intelligence, _match.Services.Weapons, _match.Services.ArtilleryWeapons), _match.Simulation.CurrentTick.Next());
        }
        _match.Simulation.RunTicks(20);
    }

    [Benchmark(OperationsPerInvoke = Ticks)]
    public ulong Tick()
    {
        _match!.Simulation.RunTicks(Ticks);
        return _match.Simulation.CurrentTick.Value;
    }

    [IterationCleanup]
    public void Cleanup() { _match?.Dispose(); _match = null; }
}
