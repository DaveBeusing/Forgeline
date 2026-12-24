using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

public enum InfantryCoverLoad { Quiet, FirstSearch, NoFreeCover }

/// <summary>One tick of only the cover system with every squad in the same situation.</summary>
[MemoryDiagnoser]
public class InfantryCoverBenchmarks
{
    private SimulationCoordinator _simulation = null!;

    [Params(100, 1000)]
    public int UnitCount { get; set; }

    [ParamsAllValues]
    public InfantryCoverLoad Load { get; set; }

    [IterationSetup]
    public void Setup()
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 64, RegionSizeInChunks = 4, HeightSamplesPerSide = 3 };
        var terrain = new TerrainWorld(settings, [.. Enumerable.Range(0, 64).Select(index =>
            new TerrainChunk(new ChunkCoordinate(index % 8, index / 8), new TerrainHeightfield(3, 64, new float[9])))]);
        // Cover in front of every squad, or a strip that lies only toward the fire.
        bool blocked = Load == InfantryCoverLoad.NoFreeCover;
        TacticalAreaDefinition[] areas = [.. Enumerable.Range(0, 8).Select(index => new TacticalAreaDefinition(
            $"cover.{index}", $"Cover {index}", new AxisAlignedBounds(new(4, -10, index * 60 + 30), new(508, 10, index * 60 + 50)), .75, false))];
        var index = new SpatialGridIndex();
        _simulation = new SimulationCoordinator(ticksPerSecond: 20, seed: 1, initialEntityCapacity: UnitCount + 32);
        _simulation.RegisterSystem(new InfantryCoverSystem(terrain, new CoverMap(new TacticalAreaSet(areas)),
            new HierarchicalNavigationSystem(new HierarchicalPathfinder(NavigationWorld.Build(terrain))), index));
        for (int unit = 0; unit < UnitCount; unit++)
        {
            EntityId entity = _simulation.Entities.CreateEntity();
            _simulation.Entities.AddComponent(entity, new WorldTransform(
                new Vector3(8 + unit % 125 * 4, 0, unit / 125 * 60 + 18), Quaternion.Identity, Vector3.One));
            _simulation.Entities.AddComponent(entity, new ControllableEntity(new PlayerId(1), ControllableEntityCategory.Unit));
            _simulation.Entities.AddComponent(entity, GroundMovement.CreateDefault(.5f));
            _simulation.Entities.AddComponent(entity, new NavigationAgent(NavigationMovementClass.Infantry));
            _simulation.Entities.AddComponent(entity, SuppressionProfile.InfantryDefault);
            _simulation.Entities.AddComponent(entity, Load == InfantryCoverLoad.Quiet ? SuppressionState.Clear
                : new SuppressionState(.1, SuppressionLevel.Normal, new(1), new(1)) { FireDirection = blocked ? -Vector3.UnitZ : Vector3.UnitZ });
        }
        _simulation.AdvanceOneTick();
    }

    [Benchmark]
    public ulong OneTick()
    {
        _simulation.AdvanceOneTick();
        return _simulation.CurrentTick.Value;
    }
}
