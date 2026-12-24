using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Navigation.Benchmarks;

/// <summary>Cost of field defences on Central Divide with the settings of a real match.</summary>
[MemoryDiagnoser]
public class FortificationBenchmarks
{
    private const float Cell = 16;
    private static readonly PlayerId Player = new(1);
    private readonly FortificationRouteCheck _check = new();
    private MatchRuntime _match = null!;
    private AxisAlignedBounds[] _obstacles = [];
    private AxisAlignedBounds[] _walls = [];
    private NavigationSectorSettings _sectors = null!;
    private Vector3 _start, _end;

    /// <summary>Two players with as many walls as the limit allows.</summary>
    [Params(0, 2 * Fortification.MaximumPerPlayer)]
    public int Walls { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _match = CentralDivideScenario.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 4209) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
        });
        _match.Simulation.AdvanceOneTick();
        _obstacles = [.. _match.Battlefield.StaticNavigationObstacles];
        _sectors = new NavigationSectorSettings { SectorSizeCells = 8 };
        Vector3 home = _match.Battlefield.Starts[0].Position;
        _start = home + new Vector3(-120, 0, 80);
        _end = _start + new Vector3((Fortification.MaximumLineSegments - 1) * Cell, 0, 0);
        _walls = new AxisAlignedBounds[Walls];
        for (int wall = 0; wall < Walls; wall++)
        {
            var center = new Vector3((20 + wall % 32) * Cell + Cell / 2, 0, (40 + wall / 32 * 2) * Cell);
            _walls[wall] = new(center - new Vector3(7.45f, 0, 1.45f), center + new Vector3(7.45f, 2.6f, 1.45f));
        }
    }

    [GlobalCleanup]
    public void Cleanup() => _match.Dispose();

    /// <summary>Runs once in the tick in which any building or wall appears or disappears.</summary>
    [Benchmark]
    public NavigationWorld RebuildNavigation() =>
        NavigationWorld.Build(_match.Terrain, _obstacles, _match.Services.Navigation.World.Grid.Settings, _sectors, walls: _walls);

    /// <summary>Runs in every tick while the player drags a line of the greatest length.</summary>
    [Benchmark]
    public int LinePreview() => _match.Services.BuildingPlacement
        .CreateLinePreview(_match.Simulation.Entities, Player, BuildingIds.BarrierWall, _start, _end, default).Count;

    /// <summary>Runs when the dragged line changes, and once a second while it stays the same.</summary>
    [Benchmark]
    public FortificationRouteImpact RouteCheck() => _check.Evaluate(_match.Simulation.Entities, Player, _match.GetBase(Player).CommandCore,
        _match.Services.Navigation.World.Grid, _match.Logistics,
        _match.Services.BuildingPlacement.CreateLinePreview(_match.Simulation.Entities, Player, BuildingIds.BarrierWall, _start, _end, default),
        _match.Services.BuildingDefinitions[BuildingIds.BarrierWall]);
}
