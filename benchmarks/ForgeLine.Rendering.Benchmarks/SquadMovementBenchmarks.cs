using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Presentation;
using ForgeLine.Presentation.Squads;
using ForgeLine.World;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>The places of 1,600 soldiers in one completed tick, among 400 walls and 200 roads.</summary>
[MemoryDiagnoser]
public class SquadMovementBenchmarks
{
    private const int Squads = 400, Columns = 20;
    private const float Apart = 40;
    private readonly SquadSoldiers?[] _soldiers = new SquadSoldiers?[Squads];
    private readonly Vector3[] _positions = new Vector3[Squads];
    private SquadSurroundings _surroundings = null!;
    private int _tick;

    /// <summary>Whether the squads march or stand behind their walls.</summary>
    [Params(false, true)]
    public bool Marching { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        AxisAlignedBounds[] walls = [.. Enumerable.Range(0, Squads).Select(static i => new AxisAlignedBounds(
            new(i % Columns * Apart - 6, 0, i / Columns * Apart - 3), new(i % Columns * Apart + 6, 3, i / Columns * Apart - 2)))];
        (Vector2, Vector2, float)[] roads = [.. Enumerable.Range(0, 200).Select(static i => (new Vector2(i * 4, 0), new Vector2(i * 4, 800), 3f))];
        _surroundings = new(null, walls, roads);
        for (int i = 0; i < Squads; i++) _positions[i] = new(i % Columns * Apart, 0, i / Columns * Apart);
        for (int tick = 0; tick < 100; tick++) OneTick();
    }

    [Benchmark]
    public int OneTick()
    {
        const double step = .05;
        _tick++;
        // They march back and forth, so that they never leave the map.
        Vector2 way = !Marching ? default : new(_tick / 200 % 2 == 0 ? .2f : -.2f, 0);
        var input = new InfantryActionInput(true, false, false, false, false, 0, false, InfantryPosture.Standing);
        for (int i = 0; i < Squads; i++)
        {
            Vector3 before = _positions[i];
            _positions[i] = before + new Vector3(way.X, 0, way.Y);
            _soldiers[i] = SquadMovement.Advance(_soldiers[i], before, Quaternion.Identity,
                new(_positions[i], Quaternion.Identity, way, _tick * step, step, SquadSoldiers.Count, (uint)i, input, double.PositiveInfinity), _surroundings);
        }
        return _tick;
    }
}
