using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>200 squads on an attack move through a village that 200 others hold, from cover to cover and straight on.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class CoverAdvanceBenchmarks
{
    private const int Squads = 200, Ticks = 100;
    private MatchRuntime? _match;

    [Params(AdvanceBehaviour.Fast, AdvanceBehaviour.Balanced, AdvanceBehaviour.Careful)]
    public AdvanceBehaviour Behaviour { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026,
            composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        SettlementPlan plan = _match.Battlefield.Settlement;
        SettlementPlace town = plan.Places.Where(static place => place.Kind == SettlementKind.Village)
            .MaxBy(place => plan.Objects.Count(item => Math.Abs(item.X - place.X) < 90_000 && Math.Abs(item.Z - place.Z) < 90_000));
        Vector3 middle = new(town.X * .001f, 0, town.Z * .001f);
        EntityId[] attackers = [];
        for (int side = 0; side < 2; side++)
        {
            var units = new List<EntityId>();
            for (int row = 0; units.Count < Squads && row < 60; row++)
                for (int column = -20; column <= 20 && units.Count < Squads; column++)
                {
                    Vector3 place = middle + new Vector3((side == 0 ? -1 : 1) * (55 + row * 9), 0, column * 9);
                    if (_match.Services.SettlementBuildings.SceneryObstacles.Any(house => place.X > house.Minimum.X - 4 && place.X < house.Maximum.X + 4 &&
                        place.Z > house.Minimum.Z - 4 && place.Z < house.Maximum.Z + 4) || !_match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y)) continue;
                    EntityId squad = _match.UnitFactory.Create(_match.Services.UnitDefinitions[UnitIds.RifleSquad], place, new PlayerId((ulong)side + 1));
                    _match.Simulation.Entities.AddComponent(squad, new AdvanceStyle(Behaviour));
                    units.Add(squad);
                }
            if (side == 0) attackers = [.. units];
            else
                foreach (EntityId[] group in attackers.Chunk(20))
                    _match.Simulation.SubmitCommand(new AttackMoveCommand(new PlayerId(1), group,
                        _match.Simulation.Entities.GetComponent<WorldTransform>(units[Array.IndexOf(attackers, group[0])]).Position, _match.Simulation.CurrentTick), _match.Simulation.CurrentTick.Next());
        }
        _match.Simulation.RunTicks(40);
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
