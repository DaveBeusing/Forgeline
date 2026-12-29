using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Simulation.Benchmarks;

/// <summary>40 anti-tank teams in front of 40 tanks that hold their fire, with all teams steering missiles and with none.</summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 1, iterationCount: 5, invocationCount: 1)]
public class GuidedMissileBenchmarks
{
    private const int Pairs = 40, Ticks = 40;
    private MatchRuntime? _match;
    private Vector3 _middle;

    [Params(false, true)]
    public bool Fires { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) });
        _middle = FindOpenGround(_match);
        EntityRegistry entities = _match.Simulation.Entities;
        for (int pair = 0; pair < Pairs; pair++)
        {
            float z = (pair - Pairs / 2) * 5;
            EntityId team = Unit(UnitIds.AntiTankTeam, -90, z, 1);
            entities.SetComponent(team, entities.GetComponent<GroundMovementState>(team) with { HeadingRadians = MathF.PI / 2 });
            if (!Fires) entities.SetComponent(team, new FirePolicyState(FirePolicy.HoldFire));
            EntityId tank = Unit(UnitIds.MainBattleTank, 90, z, 2);
            entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
            if (pair % 5 == 0) entities.SetComponent(Unit(UnitIds.ScoutVehicle, 0, z, 1), new FirePolicyState(FirePolicy.HoldFire));
        }
        int most = 0;
        for (int tick = 0; tick < 400 && most < Pairs / 2; tick++)
        {
            _match.Simulation.RunTicks(1);
            if (!Fires && tick > 100) break;
            most = 0;
            foreach (EntityId _ in entities.Query<GuidedMissile>()) most++;
        }
        if (Fires && most < Pairs / 2) throw new InvalidOperationException($"Only {most} missiles fly at once.");
    }

    [Benchmark(OperationsPerInvoke = Ticks)]
    public ulong Tick()
    {
        _match!.Simulation.RunTicks(Ticks);
        return _match.Simulation.CurrentTick.Value;
    }

    [IterationCleanup]
    public void Cleanup() { _match?.Dispose(); _match = null; }

    private EntityId Unit(UnitId kind, float x, float z, ulong side)
    {
        Vector3 place = _middle + new Vector3(x, 0, z);
        _match!.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
        return _match.UnitFactory.Create(_match.Services.UnitDefinitions[kind], place, new PlayerId(side));
    }

    internal static Vector3 FindOpenGround(MatchRuntime match)
    {
        for (float z = 400; z < 2800; z += 30)
            for (float x = 400; x < 2600; x += 30)
            {
                if (!match.Terrain.TrySampleHeight(x, z, out float height) || match.Battlefield.StaticNavigationObstacles.Any(solid =>
                    x + 110 > solid.Minimum.X && x - 110 < solid.Maximum.X && z + 110 > solid.Minimum.Z && z - 110 < solid.Maximum.Z)) continue;
                bool level = true;
                for (int side = -100; side <= 100 && level; side += 20)
                    for (int along = -100; along <= 100 && level; along += 20)
                        level = match.Terrain.TrySampleHeight(x + along, z + side, out float there) && MathF.Abs(there - height) < 4;
                if (level) return new(x, height, z);
            }
        throw new InvalidOperationException("No open level ground.");
    }
}
