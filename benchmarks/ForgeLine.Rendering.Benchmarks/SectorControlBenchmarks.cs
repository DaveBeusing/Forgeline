using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Presentation;
using ForgeLine.World;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>One evaluation of all sector states and the front line. A match runs it twice per second.</summary>
[MemoryDiagnoser]
public class SectorControlBenchmarks
{
    private static readonly FactionId Faction = new(1);
    private readonly SectorControlTracker _tracker = new();
    private readonly List<Vector2> _own = [];
    private readonly bool[] _present = new bool[BattlefieldSectors.MaximumSectors];
    private readonly int[] _troops = new int[BattlefieldSectors.MaximumSectors];
    private BattlefieldSectors _sectors = null!;
    private FactionIntelligenceSnapshot _intelligence = null!;
    private Flat _terrain = null!;

    [Params(20, 200)]
    public int UnitsPerSide { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        BattlefieldDefinition map = CentralDivideBattlefield.Create();
        var bounds = new AxisAlignedBounds(new(0, -64, 0), new(map.Metadata.WidthMeters, 128, map.Metadata.HeightMeters));
        _sectors = BattlefieldSectors.Create(map, bounds);
        _terrain = new(bounds);
        var store = new FactionIntelligenceStore();
        store.BeginTick(new(1));
        for (int i = 0; i < UnitsPerSide; i++)
        {
            var own = new Vector2(300 + i * 37 % 1100, 200 + i * 97 % 2700);
            _own.Add(own);
            int sector = _sectors.Find(own.X, own.Y);
            _present[sector] = true;
            _troops[sector]++;
            store.MarkVisibleCircle(Faction, new(own.X, 0, own.Y), 200);
            store.Observe(Faction, new((uint)i + 1, 1), new(new(2), 5), new(1650 + i * 41 % 1100, 0, 200 + i * 89 % 2700),
                IntelligenceState.Identified, new(1));
        }
        _intelligence = store.Capture(Faction, bounds);
    }

    [Benchmark]
    public SectorControlSnapshot Evaluate() => _tracker.Update(new(1), new(1), new(1), 20, _sectors, _terrain,
        _own, _present, _troops, _intelligence);

    private sealed class Flat(AxisAlignedBounds bounds) : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => bounds;
        public bool TrySampleHeight(float x, float z, out float height) { height = 0; return true; }
        public bool TrySampleNormal(float x, float z, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
