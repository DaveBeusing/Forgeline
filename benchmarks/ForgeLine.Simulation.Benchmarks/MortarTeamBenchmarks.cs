using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>40 mortar teams and 40 rifle squads that hold their fire, with all mortars firing and with none.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class MortarTeamBenchmarks
{
    private const int Pairs = 40, Ticks = 100;
    private MatchRuntime? _match;
    private Vector3 _middle;

    [Params(false, true)]
    public bool Fires { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        _middle = GuidedMissileBenchmarks.FindOpenGround(_match);
        EntityRegistry entities = _match.Simulation.Entities;
        var teams = new List<EntityId>();
        for (int pair = 0; pair < Pairs; pair++)
        {
            float z = (pair - Pairs / 2) * 5;
            EntityId team = Unit(UnitIds.MortarTeam, -90, z, 1);
            teams.Add(team);
            entities.SetComponent(team, entities.GetComponent<GroundMovementState>(team) with { HeadingRadians = MathF.PI / 2 });
            entities.SetComponent(Unit(UnitIds.RifleSquad, 90, z, 2), new FirePolicyState(FirePolicy.HoldFire));
            if (pair % 5 == 0) entities.SetComponent(Unit(UnitIds.ScoutVehicle, 0, z, 1), new FirePolicyState(FirePolicy.HoldFire));
        }
        _match.Simulation.RunTicks(70);
        if (!Fires) return;
        for (int pair = 0; pair < Pairs; pair++)
            _match.Simulation.SubmitCommand(new FireMissionCommand(new(1), [teams[pair]], Ground(90, (pair - Pairs / 2) * 5), 24, _match.Simulation.CurrentTick), _match.Simulation.CurrentTick.Next());
        _match.Simulation.RunTicks(110);
        if (teams.Count(team => entities.TryGetComponent(team, out FireMissionState mission) && mission.RoundsFired > 0) < Pairs / 2) throw new InvalidOperationException("The mortars do not fire.");
    }

    [Benchmark(OperationsPerInvoke = Ticks)]
    public ulong Tick()
    {
        _match!.Simulation.RunTicks(Ticks);
        return _match.Simulation.CurrentTick.Value;
    }

    [IterationCleanup]
    public void Cleanup() { _match?.Dispose(); _match = null; }

    private EntityId Unit(UnitId kind, float x, float z, ulong side) => _match!.UnitFactory.Create(_match.Services.UnitDefinitions[kind], Ground(x, z), new PlayerId(side));

    private Vector3 Ground(float x, float z)
    {
        Vector3 place = _middle + new Vector3(x, 0, z);
        _match!.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
        return place;
    }
}
