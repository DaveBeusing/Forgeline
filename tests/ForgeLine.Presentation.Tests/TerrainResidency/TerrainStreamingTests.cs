using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.TerrainResidency.TerrainPatchTests;
using static ForgeLine.Presentation.Tests.TerrainResidency.TerrainTestWorlds;

namespace ForgeLine.Presentation.Tests.TerrainResidency;

[Collection("Terrain preparation allocations")]
public sealed class TerrainStreamingTests
{
    [Fact]
    public void ChunksArriveInSmallStepsAndTheGroundStaysClosed()
    {
        TerrainWorld world = Create(9, 9, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world, residency: new(true, 40));
        RtsCamera camera = Look(world, new(1100, 1200), 200);
        int resident = 0, mixed = 0;
        for (int step = 0; step < 400; step++)
        {
            renderer.PrepareStep(camera, 1600, 900, 1);
            Assert.InRange(renderer.WorkMetrics.ResidentChunks - resident, 0, 1);
            resident = renderer.WorkMetrics.ResidentChunks;
            bool complete = resident == renderer.WorkMetrics.RequiredChunks;
            if (step % 7 != 0 && !complete) continue;
            DrawnGround ground = Draw(device, renderer, camera, prepare: false);
            ground.AssertNoGaps();
            AssertCovers(world, camera, ground, step);
            TerrainPatch[] near = [.. ground.Patches.Where(p => !p.Flags.HasFlag(TerrainPatchFlags.Coarse))];
            if (near.Any(p => p.Missing is not (0 or uint.MaxValue))) mixed++;
            if (complete && near.All(p => p.Missing == 0)) return;
            Thread.Sleep(10);
        }
        Assert.Fail($"The chunks never became complete: {resident} of {renderer.WorkMetrics.RequiredChunks}, {mixed} pictures in between.");
    }

    [Fact]
    public void MemoryStaysWithinItsBudgetOnEveryPath()
    {
        TerrainWorld world = Create(20, 20);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world, residency: new(true, 24));
        long first = renderer.WorkMetrics.ResidentGeometryBytes, evicted = 0;
        for (int lap = 0; lap < 2; lap++)
        for (int at = 1; at < 20; at += 2)
        {
            RtsCamera camera = Look(world, new(at * 256, (20 - at) * 256), 150);
            renderer.PrepareStep(camera, 1600, 900);
            renderer.Prepare(camera, 1600, 900);
            Assert.InRange(renderer.WorkMetrics.ResidentChunks, 1, 24);
            Assert.Equal(first + renderer.WorkMetrics.ResidentChunks * 65L * 65 * 4, renderer.WorkMetrics.ResidentGeometryBytes);
            Draw(device, renderer, camera, prepare: false).AssertNoGaps();
            Assert.True(renderer.LastDiagnostics.ChunkEvictions >= evicted);
            evicted = renderer.LastDiagnostics.ChunkEvictions;
        }
        Assert.True(evicted > 0);
        Assert.Equal(400, renderer.WorkMetrics.MeshBuilds); // Nothing is worked out twice.
        Assert.Equal(renderer.WorkMetrics.ResidentGeometryBytes, renderer.WorkMetrics.GeometryUploadBytes - renderer.WorkMetrics.GeometryEvictionBytes);
        Assert.Equal(renderer.WorkMetrics.ResidentControlBytes, renderer.WorkMetrics.ControlUploadBytes - renderer.WorkMetrics.ControlEvictionBytes);
    }

    [Fact]
    public void AMapOfTwiceTheSideNeedsHalfAsMuchMemoryMore()
    {
        long small = Bytes(16), large = Bytes(32);
        Assert.InRange(large, small, small * 3 / 2);

        static long Bytes(int chunks)
        {
            using var device = new TerrainTestDevice();
            TerrainWorld world = Create(chunks, chunks, Hills);
            using var renderer = new TerrainRenderer(device, world, TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world),
                residency: TerrainResidencySettings.Default.ForGameplay(world.Chunks.Count));
            renderer.Prepare(Look(world, new(2000), 1000), 1920, 1080);
            long textures = device.Textures.Where(t => t.DisposeCount == 0 && t.Description.Width > 1).Sum(t => t.Data.Mips.Sum(mip => (long)mip.Pixels.Length));
            long bytes = renderer.WorkMetrics.ResidentGeometryBytes + renderer.WorkMetrics.ResidentControlBytes;
            Assert.Equal(textures + TerrainPatch.Indices * sizeof(uint), bytes);
            TestContext.Current.TestOutputHelper?.WriteLine($"{chunks * 256} m: {bytes} bytes, {renderer.WorkMetrics.ResidentChunks} chunks, {renderer.WorkMetrics.MeshMilliseconds:F0} + {renderer.WorkMetrics.SplatMilliseconds:F0} ms");
            return bytes;
        }
    }

    [Fact]
    public void AFailedUploadLeavesTheWholeGroundAndCanBeRepeated()
    {
        TerrainWorld world = Create(5, 5, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world, residency: new(true, 16));
        RtsCamera camera = Look(world, new(600), 80);
        device.FailTextureCreation = device.Textures.Count + 5;
        Assert.Throws<InvalidOperationException>(() => renderer.Prepare(camera, 1600, 900));
        Assert.Equal(1, renderer.WorkMetrics.ResidentChunks);
        DrawnGround ground = Draw(device, renderer, camera, prepare: false);
        ground.AssertNoGaps(); AssertCovers(world, camera, ground, 1);
        device.FailTextureCreation = 0;
        Assert.All(Draw(device, renderer, camera).Patches.Where(p => p.Level < 1), patch => Assert.Equal(0u, patch.Missing));
    }

    [Fact]
    public void OnlyThePreparingThreadOutsideAFrameMayPrepare()
    {
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, Flat(1), residency: new(true, 4));
        var camera = new RtsCamera();
        Assert.False(renderer.IsPrepared);
        device.Recording = true;
        Assert.Throws<InvalidOperationException>(() => renderer.Prepare(camera, 1600, 900));
        device.Recording = false;
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.PrepareStep(camera, 1600, 900, 0));
        using (new AssetPreparationScope(() => true)) Assert.Throws<OperationCanceledException>(() => renderer.Prepare(camera, 1600, 900));
        using (new AssetPreparationScope(() => true)) Assert.Throws<OperationCanceledException>(() => new TerrainRenderer(device, Flat(1)));
        renderer.Prepare(camera, 1600, 900);
        Assert.True(renderer.IsPrepared);
        Assert.Throws<InvalidOperationException>(() => device.RenderFrame(default, context => { renderer.Render(context, camera); throw new InvalidOperationException("Abort."); }));
        device.RenderFrame(default, context => renderer.Render(context, camera));
    }

    [Fact]
    public void KeptShadowsAreDrawnAgainWhenTheirGroundChanges()
    {
        TerrainWorld world = Create(6, 6, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world, residency: new(true, 20));
        RtsCamera camera = Look(world, new(700), 100);
        var shadow = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, device.DirectionalShadows)[^1];
        renderer.PrepareStep(camera, 1600, 900, 1);
        renderer.RenderShadow(new TerrainTestContext(), shadow, 1000, kept: true);
        Assert.True(renderer.KeepsShadow(shadow));
        renderer.Prepare(camera, 1600, 900);
        Assert.False(renderer.KeepsShadow(shadow));
        renderer.RenderShadow(new TerrainTestContext(), shadow, 1000, kept: true);
        renderer.Prepare(camera, 1600, 900);
        Assert.True(renderer.KeepsShadow(shadow));
    }

    [Fact]
    public void EverythingIsReleasedOnce()
    {
        using var device = new TerrainTestDevice();
        TerrainWorld world = Create(6, 6, Hills);
        var profile = TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world);
        var renderer = new TerrainRenderer(device, world, profile, residency: new(true, 9));
        foreach (float x in new[] { 200f, 1300 }) Draw(device, renderer, Look(world, new(x, 700), 60));
        renderer.Dispose(); renderer.Dispose();
        Assert.All(device.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
        Assert.All(device.Textures, texture => Assert.Equal(1, texture.DisposeCount));
        Assert.All(device.Inner.Pipelines, pipeline => Assert.Equal(1, pipeline.DisposeCount));

        // So is a renderer that could not be completed.
        int total = device.Textures.Count;
        for (int failing = total + 1; failing < total * 2; failing += 37)
        {
            using var partial = new TerrainTestDevice { FailTextureCreation = failing - total };
            Assert.Throws<InvalidOperationException>(() => new TerrainRenderer(partial, world, profile));
            Assert.All(partial.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
            Assert.All(partial.Textures, texture => Assert.Equal(1, texture.DisposeCount));
            Assert.All(partial.Inner.Pipelines, pipeline => Assert.Equal(1, pipeline.DisposeCount));
        }
    }

    [Theory]
    [InlineData(100)] [InlineData(12)]
    public void AStillCameraAllocatesNothing(int budget)
    {
        TerrainWorld world = Create(8, 8, Hills);
        using var device = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(device, world, residency: new(true, budget));
        RtsCamera camera = Look(world, new(1000), 260);
        for (int i = 0; i < 64; i++) renderer.Prepare(camera, 1600, 900);
        long uploads = renderer.LastDiagnostics.ChunkUploads, before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 512; i++) renderer.PrepareStep(camera, 1600, 900);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(uploads, renderer.LastDiagnostics.ChunkUploads);
    }
}

[CollectionDefinition("Terrain preparation allocations", DisableParallelization = true)]
public sealed class TerrainPreparationAllocationGroup;
