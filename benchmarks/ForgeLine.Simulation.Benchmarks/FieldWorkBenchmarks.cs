using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>48 sites of trenches: nobody is there, or 48 engineers and 48 rifle squads come and build them.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class FieldWorkBenchmarks
{
    public enum Work { None, Waiting, Building }

    private const int Rows = 6, Columns = 8, Ticks = 100;
    private MatchRuntime? _match;

    [ParamsAllValues]
    public Work State { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        Vector3 middle = GuidedMissileBenchmarks.FindOpenGround(_match);
        EntityRegistry entities = _match.Simulation.Entities;
        PlayerId player = new(1);
        for (int i = 0; i < Rows * Columns; i++)
        {
            Vector3 place = Ground(middle + new Vector3((i % Columns - 3.5f) * 8, 0, (i / Columns - 2.5f) * 28));
            if (State != Work.None)
                _match.Simulation.SubmitCommand(new BuildCommand(player, BuildingIds.Trench, ConstructionGrid.Snap(place, _match.Services.BuildingDefinitions[BuildingIds.Trench], BuildingOrientation.North),
                    BuildingOrientation.North, _match.GetBase(player).CommandCore, _match.Simulation.CurrentTick, playerGrid: true), _match.Simulation.CurrentTick.Next());
            // Machine gun teams keep the ground, but they do not build.
            if (State == Work.Waiting) { Unit(UnitIds.MachineGunTeam, new(-2, 0, 8)); Unit(UnitIds.MachineGunTeam, new(2, 0, 8)); }
            else { Unit(UnitIds.CombatEngineer, new(-2, 0, 8)); Unit(UnitIds.RifleSquad, new(2, 0, 8)); }

            void Unit(UnitId kind, Vector3 offset) => _match!.UnitFactory.Create(_match.Services.UnitDefinitions[kind], Ground(place + offset), player);
        }
        _match.Simulation.RunTicks(12);
        if (State == Work.Building && entities.GetComponentCount<FieldWorkOrder>() < 40) throw new InvalidOperationException($"Only {entities.GetComponentCount<FieldWorkOrder>()} units build.");
        if (State != Work.None && entities.GetComponentCount<SiteCrew>() < 40) throw new InvalidOperationException($"Only {entities.GetComponentCount<SiteCrew>()} sites.");
    }

    [Benchmark(OperationsPerInvoke = Ticks)]
    public ulong Tick()
    {
        _match!.Simulation.RunTicks(Ticks);
        return _match.Simulation.CurrentTick.Value;
    }

    [IterationCleanup]
    public void Cleanup() { _match?.Dispose(); _match = null; }

    private Vector3 Ground(Vector3 place)
    {
        _match!.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
        return place;
    }
}
