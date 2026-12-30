using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>A dense map with 10,000 places beside cover.</summary>
[MemoryDiagnoser]
public class CoverSpotBenchmarks
{
    private const int Obstacles = 1250, SpotsEach = 8;
    private readonly CoverMap _cover = new(TacticalAreaSet.Empty);
    private readonly Vector3[] _squads = new Vector3[1000];
    private readonly List<CoverSpot> _found = [];
    private readonly CoverSpot[] _crater = [new(new(500, 0, 500), Vector2.Zero, CoverKind.Crater, 1)];
    private bool _there;

    [GlobalSetup]
    public void Setup()
    {
        for (int i = 0; i < Obstacles; i++)
        {
            var middle = new Vector3(i % 36 * 28 + 14, 0, i / 36 * 28 + 14);
            var spots = new CoverSpot[SpotsEach];
            for (int spot = 0; spot < SpotsEach; spot++)
            {
                (float sin, float cos) = MathF.SinCos(spot * MathF.Tau / SpotsEach);
                spots[spot] = new(middle + new Vector3(cos, 0, sin) * 8, new(-cos, -sin), CoverKind.House, 8);
            }
            _cover.SetSpots((1, (uint)i), spots);
        }
        for (int i = 0; i < _squads.Length; i++) _squads[i] = new(i * 37 % 1000, 0, i * 61 % 960);
    }

    [Benchmark]
    public double ThousandHits()
    {
        double sum = 0;
        foreach (Vector3 squad in _squads) sum += _cover.ProtectionAt(squad, Vector3.UnitX).DamageMultiplier;
        return sum;
    }

    /// <summary>As many searches as one tick allows.</summary>
    [Benchmark]
    public int Searches()
    {
        int count = 0;
        for (int i = 0; i < 48; i++) { _cover.FindSpots(_squads[i], 30, _found); count += _found.Count; }
        return count;
    }

    /// <summary>One crater appears or goes while the picture still uses the state before.</summary>
    [Benchmark]
    public int OneChange()
    {
        _cover.Freeze();
        _cover.SetSpots((5, 0), _there ? [] : _crater);
        _there = !_there;
        return _cover.SpotCount;
    }
}
