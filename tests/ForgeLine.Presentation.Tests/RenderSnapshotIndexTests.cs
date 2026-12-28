using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Presentation.RenderSubmission;
using ForgeLine.Simulation;
using ForgeLine.Game;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RenderSnapshotIndexTests
{
    [Fact]
    public void SweptBoxesNeverRejectVisibleInterpolatedActorsDuringPanAndRotation()
    {
        var camera = new RtsCamera();
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        var first = Enumerable.Range(1, 96).Select(i => Instance((uint)i, new Vector3(i * 5 - 240, 0, 0), new Vector3(2, 8, 20))).ToArray();
        Publish(first, 1);
        var second = first.Select(i => i with { Transform = i.Transform with { Position = i.Transform.Position + new Vector3(160, 0, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) } }).ToArray();
        Publish(second, 2);
        var index = new SpatialSubmissionIndex();
        index.Update(world);
        foreach (float alpha in new[] { 0, .25f, .5f, .75f, 1 })
        {
            var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(1600, 900).ViewProjection);
            index.Query(frustum, world.InstanceCount);
            for (int i = 0; i < world.InstanceCount; i++)
                if (frustum.Intersects(PresentationBounds.ResolveAxisAlignedBounds(world.GetInterpolatedInstance(i, alpha))))
                    Assert.True(index.IsCandidate(i));
        }
        void Publish(RenderInstance[] instances, uint tick)
        {
            buffer.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances));
            Assert.True(world.Update(buffer));
        }
    }

    [Fact]
    public void PreviousMatchesRespectGenerationRemovalAndInsertion()
    {
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        buffer.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 2,
            new[] { Instance(1, Vector3.Zero, Vector3.One), Instance(3, Vector3.Zero, Vector3.One) }));
        world.Update(buffer);
        buffer.Publish(new(new SimulationTick(2), TimeSpan.FromMilliseconds(50), 3,
            new[] { Instance(1, new Vector3(10, 0, 0), Vector3.One), Instance(2, new Vector3(20, 0, 0), Vector3.One),
                Instance(3, new Vector3(30, 0, 0), Vector3.One) with { Entity = new(3, 2) } }));
        world.Update(buffer);
        Assert.Equal(5, world.GetInterpolatedInstance(0, .5f).Transform.Position.X);
        Assert.Equal(20, world.GetInterpolatedInstance(1, .5f).Transform.Position.X);
        Assert.Equal(30, world.GetInterpolatedInstance(2, .5f).Transform.Position.X);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++) _ = world.GetInterpolatedInstance(i % 3, .5f);
        Assert.Equal(bytes, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void OffscreenInstancesAreRejectedAndInvalidBoundsFailOpen()
    {
        var camera = new RtsCamera();
        var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(1600, 900).ViewProjection);
        var instances = Enumerable.Range(1, 32).Select(i => Instance((uint)i, new Vector3(1_000_000), Vector3.One)).ToArray();
        Assert.Empty(Candidates(instances, null, frustum));
        instances[12] = instances[12] with { Transform = instances[12].Transform with { Position = new(float.NaN) } };
        Assert.Equal([12], Candidates(instances, null, frustum));
    }

    [Fact]
    public void CurrentReadabilityMetadataBoundsPreviousScaleAndRotations()
    {
        var camera = new RtsCamera();
        var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(1600, 900).ViewProjection);
        for (int x = 0; x < 1600; x += 20)
        {
            var prior = Enumerable.Range(1, 32).Select(i => Instance((uint)i, new Vector3(x, 0, 0), new Vector3(1, 1, 400)) with
                { Transform = new(new Vector3(x, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new Vector3(1, 1, 400)) }).ToArray();
            var current = prior.Select(i => i with { Transform = i.Transform with { Scale = Vector3.One },
                UnitFeature = new(UnitIds.MobileArtillery, UnitPresentationDamageState.Intact) }).ToArray();
            var interpolated = current[0] with { Transform = prior[0].Transform };
            if (frustum.Intersects(PresentationBounds.ResolveAxisAlignedBounds(interpolated))) Assert.Contains(0, Candidates(current, prior, frustum));
        }
    }

    private static int[] Candidates(RenderInstance[] current, RenderInstance[]? prior, ViewFrustum frustum)
    {
        var buffer = new PresentationSnapshotBuffer(); var world = new RenderWorld(); var index = new SpatialSubmissionIndex();
        if (prior is not null) { buffer.Publish(new(new SimulationTick(1), TimeSpan.Zero, prior.Length, prior)); world.Update(buffer); }
        buffer.Publish(new(new SimulationTick(2), TimeSpan.Zero, current.Length, current)); world.Update(buffer);
        index.Update(world); index.Query(frustum, current.Length);
        return [.. Enumerable.Range(0, current.Length).Where(index.IsCandidate)];
    }

    private static RenderInstance Instance(uint id, Vector3 position, Vector3 scale) =>
        new(new EntityId(id, 1), new(position, Quaternion.Identity, scale), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
}
