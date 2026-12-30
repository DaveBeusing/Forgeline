using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>60 hurt rifle squads: nobody looks after them, 30 medics do, or 30 fighting vehicles send new soldiers.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class FieldMedicineBenchmarks
{
    public enum Care { None, Medics, NewSoldiers }

    private const int Groups = 30, Ticks = 100;
    private MatchRuntime? _match;
    private Vector3 _middle;

    [ParamsAllValues]
    public Care By { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        _middle = GuidedMissileBenchmarks.FindOpenGround(_match);
        EntityRegistry entities = _match.Simulation.Entities;
        var units = new List<EntityId>();
        for (int i = 0; i < Groups; i++)
        {
            float x = (i % 6 - 2.5f) * 24, z = (i / 6 - 2) * 34;
            if (By != Care.None) Unit(By == Care.Medics ? UnitIds.FieldMedic : UnitIds.InfantryFightingVehicle, x, z);
            units.Add(Unit(UnitIds.RifleSquad, x - 5, z - 14));
            units.Add(Unit(UnitIds.RifleSquad, x + 5, z - 14));
        }
        foreach (EntityId squad in units)
        {
            double full = entities.GetComponent<HealthState>(squad).Maximum;
            entities.SetComponent(squad, new HealthState(full * .55, full));
        }
        _match.Simulation.RunTicks(10);
        if (By != Care.NewSoldiers) return;
        _match.Simulation.SubmitCommand(new MoveEntitiesCommand(new(1), [.. units], _middle, _match.Simulation.CurrentTick, shape: new() { Reinforce = true }), _match.Simulation.CurrentTick.Next());
        _match.Simulation.RunTicks(2);
        if (units.Count(entities.HasComponent<ReinforceOrder>) != units.Count) throw new InvalidOperationException("Not every squad has the order.");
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
