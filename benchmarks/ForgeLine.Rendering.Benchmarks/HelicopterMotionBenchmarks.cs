using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>Twelve helicopters that fly in circles low above the ground: what the processor does for their movement and their effects.</summary>
[MemoryDiagnoser]
public class HelicopterMotionBenchmarks
{
    private const int Count = 12;
    private readonly HelicopterReferenceScene.Course[] _courses = new HelicopterReferenceScene.Course[Count];
    private RtsCamera _camera = null!;
    private RenderWorld _world = null!;
    private RotorDiscs _discs = null!;
    private Downwash _downwash = null!;
    private DownwashDust _dust = null!;
    private ulong _tick;

    [GlobalSetup]
    public void Setup()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        var ground = new ParticleGround(terrain, TerrainPresentationProfile.CreateCentralDivide(), SceneLightingSettings.Default);
        for (int i = 0; i < Count; i++) _courses[i] = new(terrain, (uint)i + 1);
        for (int i = 0; i < 80; i++) Tick();
        _camera = new(new() { InitialTarget = new(650, 6, 520), InitialDistance = 140 });
        _world = new();
        _world.Replace(new PresentationSnapshot(new SimulationTick(_tick), TimeSpan.FromSeconds(.05), 0, [.. _courses.Select(static course => course.Show(new PlayerId(1)))]));
        (_discs, _downwash, _dust) = (new(ParticleQuality.Medium, ground), new(terrain), new(ParticleQuality.Medium, ground));
        if (Effects() < Count * 2 + 40) throw new InvalidOperationException("The helicopters have no effects.");
    }

    /// <summary>One tick of the simulation, 20 times per second.</summary>
    [Benchmark]
    public void Tick()
    {
        _tick++;
        for (int i = 0; i < Count; i++)
        {
            float angle = _tick * .05f + i;
            _courses[i].Advance(_tick, new(620 + i % 4 * 20 + MathF.Cos(angle) * 16, 495 + i / 4 * 24 + MathF.Sin(angle) * 16), -angle, 12);
        }
    }

    /// <summary>The discs and the dust of one picture.</summary>
    [Benchmark]
    public int Effects()
    {
        _discs.Prepare(_world, _camera, 1920, 1080, .5f);
        _dust.Prepare(_downwash.Update(_world.CurrentSnapshot, _camera.Target, _tick * .05), .016);
        return _discs.Particles.Length + _dust.Particles.Length;
    }
}
