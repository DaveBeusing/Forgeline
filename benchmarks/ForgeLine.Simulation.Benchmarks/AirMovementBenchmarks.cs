using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>200 flying units of both kinds that cross an 8,192 m map. One operation is one second, which is 20 ticks.</summary>
[MemoryDiagnoser]
public class AirMovementBenchmarks
{
    private const int UnitCount = 200;
    private const float SizeMeters = 8_192.0f;

    private SimulationCoordinator _simulation = null!;
    private EntityId[] _units = null!;

    [GlobalSetup]
    public void Setup()
    {
        _simulation = new SimulationCoordinator(ticksPerSecond: 20);
        _simulation.RegisterSystem(new AirMovementSystem(new RollingGround()));
        var hovering = new AirMovement(35, 0, 8, 1.6f, 9, 4, 14, 45, 120, 0);
        var forward = new AirMovement(100, 55, 15, 0.6f, 25, 6, 24, 60, 200, 0);
        _units = new EntityId[UnitCount];
        for (int index = 0; index < UnitCount; index++)
        {
            AirMovement movement = index % 2 == 0 ? hovering : forward;
            Vector3 position = Place(index);
            position.Y = RollingGround.Height(position.X, position.Z) + movement.LowHeightMeters;
            EntityId unit = _simulation.Entities.CreateEntity();
            _simulation.Entities.AddComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            _simulation.Entities.AddComponent(unit, movement);
            _simulation.Entities.AddComponent(unit, AirMovementState.At(position));
            _units[index] = unit;
        }

        _simulation.AdvanceOneTick();
    }

    [Benchmark(OperationsPerInvoke = 1)]
    public void OneSecond()
    {
        // Units that arrive leave again for the place of another one, so that all of them stay in motion.
        for (int index = 0; index < UnitCount; index++)
        {
            if (_simulation.Entities.HasComponent<MovementOrder>(_units[index])) continue;
            Vector3 target = Place((int)(_simulation.CurrentTick.Value % 1_000) + index * 7);
            _simulation.Entities.AddComponent(_units[index],
                new MovementOrder(new PlayerId(1), target, _simulation.CurrentTick, _simulation.CurrentTick));
        }

        for (int tick = 0; tick < 20; tick++) _simulation.AdvanceOneTick();
    }

    // Spreads the places evenly without a regular grid.
    private static Vector3 Place(int index) => new(
        700.0f + (SizeMeters - 1_400.0f) * (index * 0.754877f % 1.0f), 0.0f,
        700.0f + (SizeMeters - 1_400.0f) * (index * 0.569840f % 1.0f));

    private sealed class RollingGround : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new Vector3(SizeMeters, 400.0f, SizeMeters));

        public static float Height(float x, float z) =>
            70.0f + 45.0f * MathF.Sin(x / 260.0f) * MathF.Cos(z / 310.0f) + 25.0f * MathF.Sin((x + z) / 140.0f);

        public bool TrySampleHeight(float worldX, float worldZ, out float height)
        {
            height = Height(worldX, worldZ);
            return true;
        }

        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal)
        {
            normal = Vector3.UnitY;
            return true;
        }
    }
}
