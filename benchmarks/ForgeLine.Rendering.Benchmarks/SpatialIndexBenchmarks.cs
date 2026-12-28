using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Core;
using ForgeLine.Presentation;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Simulation;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>What a new snapshot costs the reader, depending on the share of instances that moved.</summary>
[MemoryDiagnoser]
public class SpatialIndexBenchmarks
{
    private const int Ticks = 64;
    private readonly PresentationSnapshot[] _snapshots = new PresentationSnapshot[Ticks];
    private readonly ViewFrustum[] _views = new ViewFrustum[5];
    private readonly SpatialSubmissionIndex _index = new();
    private PresentationSnapshotBuffer _buffer = new();
    private RenderWorld _world = new();
    private int _tick;

    [Params(20_000)]
    public int Count { get; set; }

    [Params(0, 5, 100)]
    public int MovingPercent { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var builder = new InstanceListBuilder();
        var random = new Random(593);
        Vector3[] places = [.. Enumerable.Range(0, Count).Select(_ => new Vector3(random.Next(4096), 0, random.Next(4096)))];
        for (int tick = 0; tick < Ticks; tick++)
        {
            builder.Begin(tick);
            for (int i = 0; i < Count; i++)
            {
                if (i % 100 < MovingPercent) places[i].X += tick < Ticks / 2 ? .4f : -.4f;
                builder.Add(new RenderInstance(new EntityId((uint)i + 1, 1), new(places[i], Quaternion.Identity, new(4)), new(1),
                    RenderMaterialHandle.Default, RenderVisibilityMask.World, (uint)i + 1));
            }
            var (instances, changes) = builder.Finish();
            _snapshots[tick] = new(new SimulationTick((ulong)tick + 1), TimeSpan.FromMilliseconds(50), Count, instances) { Changes = changes };
        }
        for (int i = 0; i < _views.Length; i++)
        {
            var camera = new RtsCamera(new() { InitialTarget = new(2048 + i * 60, 0, 2048), InitialDistance = 300 + i * 200, MaximumDistance = 8000 });
            _views[i] = ViewFrustum.FromViewProjection(camera.GetMatrices(1600, 900).ViewProjection);
        }
        FollowSnapshots();
    }

    [Benchmark]
    public int Update()
    {
        FollowSnapshots();
        return _index.UpdatedRoots;
    }

    [Benchmark]
    public int QueryFiveViews()
    {
        _index.Query(_views, Count);
        return _index.RejectedRootsOf(0);
    }

    private void FollowSnapshots()
    {
        // The recorded ticks repeat, and going back starts a new world.
        if (_tick == Ticks) { _tick = 0; _buffer = new(); _world = new(); }
        do
        {
            _buffer.Publish(_snapshots[_tick]);
            _world.Update(_buffer);
            _index.Update(_world);
        }
        while (_tick++ == 0);
    }
}
