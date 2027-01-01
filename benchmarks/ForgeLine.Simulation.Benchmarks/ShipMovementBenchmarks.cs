using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>100 ships of two sizes that cross a bay of 4 km with three islands. One operation is one second, which is 20 ticks.</summary>
[MemoryDiagnoser]
public class ShipMovementBenchmarks
{
    private const int ShipCount = 100;
    private const int SizeMeters = 4_096;

    private SimulationCoordinator _simulation = null!;
    private EntityId[] _ships = null!;

    [GlobalSetup]
    public void Setup()
    {
        BattlefieldDefinition land = SplitBasinBattlefield.Create();
        var bay = new BattlefieldDefinition(new("benchmark.bay", "Bay", SizeMeters, SizeMeters, 2), [], [], [], [], [], [], [], [], [], land.TerrainVisual)
        {
            Waters = [new("bay", 100, false, Square(0, 0, SizeMeters), [Square(700, 900, 500), Square(1900, 1800, 600), Square(2900, 700, 400)])]
        };
        _simulation = new SimulationCoordinator(ticksPerSecond: 20);
        _simulation.RegisterSystem(new ShipMovementSystem(WaterMap.Create(bay, new SeaBed())));
        var small = new ShipMovement(16, 2, .5f, 18, 5, 1, 6);
        var large = new ShipMovement(10, 1, .3f, 42, 10, 1.5f, 8);
        _ships = new EntityId[ShipCount];
        for (int index = 0; index < ShipCount; index++)
        {
            EntityId ship = _simulation.Entities.CreateEntity();
            _simulation.Entities.AddComponent(ship, new WorldTransform(new(200 + index % 10 * 60, 100, 200 + index / 10 * 60), Quaternion.Identity, Vector3.One));
            _simulation.Entities.AddComponent(ship, index % 4 == 0 ? large : small);
            _simulation.Entities.AddComponent(ship, ShipMovementState.At());
            _ships[index] = ship;
        }

        // The ships leave their first place and spread over the bay.
        for (int second = 0; second < 120; second++) OneSecond();
    }

    [Benchmark]
    public void OneSecond()
    {
        for (int index = 0; index < ShipCount; index++)
        {
            if (_simulation.Entities.HasComponent<MovementOrder>(_ships[index])) continue;
            int draw = (int)(_simulation.CurrentTick.Value % 1_000) + index * 7;
            Vector3 target = new(200 + (SizeMeters - 400) * (draw * .754877f % 1), 0, 200 + (SizeMeters - 400) * (draw * .569840f % 1));
            _simulation.Entities.AddComponent(_ships[index], new MovementOrder(new PlayerId(1), target, _simulation.CurrentTick, _simulation.CurrentTick));
        }

        for (int tick = 0; tick < 20; tick++) _simulation.AdvanceOneTick();
    }

    private static int[] Square(int left, int top, int side) =>
        [left * 10, top * 10, (left + side) * 10, top * 10, (left + side) * 10, (top + side) * 10, left * 10, (top + side) * 10];

    private sealed class SeaBed : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new Vector3(SizeMeters, 200, SizeMeters));

        public bool TrySampleHeight(float worldX, float worldZ, out float height)
        {
            height = 90;
            return true;
        }

        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal)
        {
            normal = Vector3.UnitY;
            return true;
        }
    }
}
