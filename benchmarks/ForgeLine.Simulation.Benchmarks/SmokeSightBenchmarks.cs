using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>The most sight checks that one tick admits, with and without the most smoke that can exist.</summary>
[MemoryDiagnoser]
public class SmokeSightBenchmarks
{
    private const int ChecksPerTick = 2048;
    private readonly (Vector3 Source, Vector3 Target)[] _rays = new (Vector3, Vector3)[ChecksPerTick];
    private VisualOcclusionPolicy _policy = null!;

    [Params(0, SmokeScreenSet.MaximumClouds)]
    public int Clouds { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 64, RegionSizeInChunks = 4, HeightSamplesPerSide = 3 };
        var terrain = new TerrainWorld(settings, [.. Enumerable.Range(0, 64).Select(index =>
            new TerrainChunk(new ChunkCoordinate(index % 8, index / 8), new TerrainHeightfield(3, 64, new float[9])))]);
        var smoke = new SmokeScreenSet();
        // No ray touches the clouds, so every check has to test all of them and then the terrain.
        for (int cloud = 0; cloud < Clouds; cloud++) smoke.TryAdd(new(8 * cloud, 0, 500), 10);
        _policy = new VisualOcclusionPolicy(terrain, TacticalAreaSet.Empty, smoke);
        for (int ray = 0; ray < ChecksPerTick; ray++)
            _rays[ray] = (new(10 + ray % 64 * 4, 0, 10 + ray / 64 * 4), new(190 + ray % 64 * 4, 0, 200 + ray / 64 * 4));
    }

    [Benchmark]
    public int OneTick()
    {
        int clear = 0;
        foreach ((Vector3 source, Vector3 target) in _rays)
            if (_policy.Evaluate(source, target) == VisualTraceResult.Clear) clear++;
        return clear;
    }
}
