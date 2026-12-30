using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>30 infantry fighting vehicles and 60 rifle squads: the squads stand next to the vehicles, ride in them, or get in.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class TroopTransportBenchmarks
{
    public enum Squads { Outside, Inside, GettingIn }

    private const int Vehicles = 30, Ticks = 100;
    private MatchRuntime? _match;
    private Vector3 _middle;

    [ParamsAllValues]
    public Squads Place { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        _middle = GuidedMissileBenchmarks.FindOpenGround(_match);
        EntityRegistry entities = _match.Simulation.Entities;
        var units = new List<EntityId>();
        for (int i = 0; i < Vehicles; i++)
        {
            float x = (i % 6 - 2.5f) * 24, z = (i / 6 - 2) * 34;
            units.Add(Unit(UnitIds.InfantryFightingVehicle, x, z));
            units.Add(Unit(UnitIds.RifleSquad, x - 5, z - 14));
            units.Add(Unit(UnitIds.RifleSquad, x + 5, z - 14));
        }
        _match.Simulation.RunTicks(10);
        if (Place == Squads.Outside) return;
        _match.Simulation.SubmitCommand(new MoveEntitiesCommand(new(1), [.. units], _middle, _match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Board }), _match.Simulation.CurrentTick.Next());
        _match.Simulation.RunTicks(Place == Squads.Inside ? 300UL : 2UL);
        int inside = units.Count(entities.HasComponent<Passenger>), coming = units.Count(entities.HasComponent<BoardOrder>);
        if (Place == Squads.Inside ? inside != Vehicles * 2 : coming != Vehicles * 2) throw new InvalidOperationException($"{inside} squads are inside, {coming} on their way.");
    }

    [Benchmark(OperationsPerInvoke = Ticks)]
    public ulong Tick()
    {
        _match!.Simulation.RunTicks(Ticks);
        return _match.Simulation.CurrentTick.Value;
    }

    [IterationCleanup]
    public void Cleanup() { _match?.Dispose(); _match = null; }

    private EntityId Unit(UnitId kind, float x, float z)
    {
        Vector3 place = _middle + new Vector3(x, 0, z);
        _match!.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
        return _match.UnitFactory.Create(_match.Services.UnitDefinitions[kind], place, new PlayerId(1));
    }
}
