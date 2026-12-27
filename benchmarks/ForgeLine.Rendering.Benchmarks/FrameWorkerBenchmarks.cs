using System.Diagnostics;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>What a frame with shadows costs the render thread, depending on the number of threads that prepare it.</summary>
[MemoryDiagnoser]
public class FrameWorkerBenchmarks : IDisposable
{
    private const int MaximumCasters = 8192, MaximumShadowDraws = 256;
    private PresentationBenchmarks.NullGraphicsDevice _graphics = null!;
    private WorkerTeam _team = null!;
    private SimpleInstanceRenderer _renderer = null!;
    private RenderWorld _world = null!;
    private RtsCamera _camera = null!;
    private GraphicsShadowCascades _shadow;
    private readonly PresentationBenchmarks.NullGraphicsCommandContext _context = new();
    private int _frame;

    [Params(10_000)]
    public int Objects { get; set; }

    [Params(1, 4, 8)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _graphics = new() { DirectionalShadows = new(DirectionalShadowQuality.High) };
        _team = new(Threads - 1);
        _renderer = new(_graphics, PresentationBenchmarks.LoadRuntimeAssets(), workers: _team);
        _world = InstanceSubmissionScalingBenchmarks.CreateWorld(Objects, lowVisibility: false, mixed: true);
        _camera = new(new() { InitialTarget = new(650, 0, 520), InitialDistance = 420, MaximumDistance = 1200 });
        _shadow = DirectionalShadowProjection.Create(_camera.CaptureState(), SceneLightingSettings.Default, _graphics.DirectionalShadows);
        for (int i = 0; i < 16; i++) Frame();
        if (_renderer.LastDiagnostics.VisibleInstances != Objects) throw new InvalidOperationException("The camera must see every object.");
    }

    [Benchmark]
    public int Frame()
    {
        float alpha = (_frame++ & 7) / 8f;
        _renderer.Prepare(_camera, _world, new(_context.Width, _context.Height, alpha, _shadow, MaximumCasters, alpha));
        for (int cascade = 0; cascade < _shadow.Count; cascade++)
            _renderer.RenderShadow(_context, _camera, _world, alpha, _shadow[cascade], MaximumCasters, MaximumShadowDraws, alpha);
        _renderer.Render(_context, _camera, _world, alpha, alpha);
        _renderer.Submit();
        _renderer.Retire();
        return _renderer.LastDiagnostics.VisibleInstances;
    }

    /// <summary>Writes the distribution over single frames, because slow frames disappear in the mean of many.</summary>
    internal static void RunDistribution(string outputPath, int frames = 1024)
    {
        var runs = new List<object>();
        foreach (int threads in new[] { 1, 4, 8 })
        {
            using var benchmark = new FrameWorkerBenchmarks { Objects = 10_000, Threads = threads };
            benchmark.Setup();
            for (int i = 0; i < 128; i++) benchmark.Frame();
            var milliseconds = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                long start = Stopwatch.GetTimestamp();
                benchmark.Frame();
                milliseconds[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            Array.Sort(milliseconds);
            double Percentile(double share) => milliseconds[(int)Math.Ceiling(share * frames) - 1];
            runs.Add(new { threads, objects = benchmark.Objects, frames, p50 = Percentile(.5), p95 = Percentile(.95), p99 = Percentile(.99) });
        }
        File.WriteAllText(outputPath, JsonSerializer.Serialize(new { schemaVersion = 1, processors = Environment.ProcessorCount, unit = "ms", runs }));
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _renderer?.Dispose();
        _team?.Dispose();
        _graphics?.Dispose();
        GC.SuppressFinalize(this);
    }
}
