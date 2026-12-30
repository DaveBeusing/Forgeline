using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>One tick of only the setup system. All crews stand ready, or all have to turn their weapon at once.</summary>
[MemoryDiagnoser]
public class WeaponSetupBenchmarks
{
    private SimulationCoordinator _simulation = null!;

    [Params(20, 200)]
    public int CrewCount { get; set; }

    [Params(false, true)]
    public bool Turn { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _simulation = new SimulationCoordinator(ticksPerSecond: 20, seed: 1, initialEntityCapacity: CrewCount);
        _simulation.RegisterSystem(new WeaponSetupSystem());
        for (int crew = 0; crew < CrewCount; crew++)
        {
            EntityId entity = _simulation.Entities.CreateEntity();
            _simulation.Entities.AddComponent(entity, new WorldTransform(new Vector3(crew * 4, 0, 0), Quaternion.Identity, Vector3.One));
            _simulation.Entities.AddComponent(entity, GroundMovement.CreateDefault(.5f));
            _simulation.Entities.AddComponent(entity, default(GroundMovementState));
            _simulation.Entities.AddComponent(entity, new WeaponSetupState(new(60, 90), WeaponSetupStatus.Ready, Vector3.UnitZ, new(0), new(0)));
            _simulation.Entities.AddComponent(entity, Turn
                ? new SuppressionState(.1, SuppressionLevel.Normal, new(1), new(1)) { FireDirection = Vector3.UnitZ }
                : SuppressionState.Clear);
        }
    }

    [Benchmark]
    public ulong OneTick()
    {
        _simulation.AdvanceOneTick();
        return _simulation.CurrentTick.Value;
    }
}
