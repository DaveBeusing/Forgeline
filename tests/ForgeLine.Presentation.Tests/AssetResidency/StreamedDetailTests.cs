using System.Diagnostics;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using Xunit;

namespace ForgeLine.Presentation.Tests.AssetResidency;

// Holds the whole content in full beside the streamed one, about 5 GB, so nothing else may draw at the same time.
[Collection("Native scene output")]
public sealed class StreamedDetailTests
{
    private const long Megabyte = 1024 * 1024;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithRoomForEverythingThePictureBecomesTheFullOne(bool card)
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer full = stage.CreateRenderer(null, card), streamed = stage.CreateRenderer(1024 * Megabyte, card);
        var battle = new SelectionBattle(1500, half: 120);
        battle.Tick();
        RtsCamera camera = Camera(Vector3.Zero, 45);
        byte[] expected = stage.Draw(full, camera, battle), first = stage.Draw(streamed, camera, battle);
        Assert.False(expected.AsSpan().SequenceEqual(first));
        Assert.Equal(full.LastDiagnostics.FallbackMeshInstances, streamed.LastDiagnostics.FallbackMeshInstances);
        Assert.Equal(full.LastDiagnostics.RuntimeMeshInstances, streamed.LastDiagnostics.RuntimeMeshInstances);
        long base1 = streamed.StreamingDiagnostics!.Value.ResidentBytes;

        streamed.SettleDetail(TimeSpan.FromSeconds(60));
        Assert.True(streamed.DetailSettled);
        byte[] actual = stage.Draw(streamed, camera, battle);
        Assert.True(streamed.StreamingDiagnostics!.Value.ResidentBytes > base1);
        // What the picture needs is there now. Single texels may still come from the level below.
        Assert.True(Difference(expected, actual) < Difference(expected, first) / 8, $"{Difference(expected, actual)} instead of {Difference(expected, first)}");

        long started = Stopwatch.GetTimestamp();
        while (!expected.AsSpan().SequenceEqual(actual) && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(90)) actual = stage.Draw(streamed, camera, battle);
        Assert.True(expected.AsSpan().SequenceEqual(actual), $"{Difference(expected, actual)} after {streamed.StreamingDiagnostics}");
        Assert.Null(full.StreamingDiagnostics);
    }

    [Fact]
    public void ASmallBudgetIsKeptAndNothingIsMissing()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer full = stage.CreateRenderer(null, card: true);
        // What always stays, and very little more.
        long always;
        using (SimpleInstanceRenderer probe = stage.CreateRenderer(Megabyte, card: true)) always = probe.StreamingDiagnostics!.Value.BaseBytes;
        using SimpleInstanceRenderer streamed = stage.CreateRenderer(always + 3 * Megabyte, card: true);
        var battle = new SelectionBattle(3000, half: 400);
        var random = new Random(608);
        for (int place = 0; place < 8; place++)
        {
            battle.Tick();
            RtsCamera camera = Camera(new(random.NextSingle() * 600 - 300, 0, random.NextSingle() * 600 - 300), 20 + place % 4 * 60);
            stage.Draw(full, camera, battle);
            for (int picture = 0; picture < 3; picture++)
            {
                stage.Draw(streamed, camera, battle);
                AssetStreamingDiagnostics now = streamed.StreamingDiagnostics!.Value;
                Assert.True(now.ResidentBytes <= now.BudgetBytes, now.ToString());
            }
            // The counts of the graphics card arrive a few pictures later, so both stand still for a while.
            for (int picture = 0; picture < 6; picture++) { stage.Draw(full, camera, battle); stage.Draw(streamed, camera, battle); }
            Assert.Equal(full.LastDiagnostics.RuntimeMeshInstances, streamed.LastDiagnostics.RuntimeMeshInstances);
            Assert.Equal(full.LastDiagnostics.FallbackMeshInstances, streamed.LastDiagnostics.FallbackMeshInstances);
            streamed.SettleDetail(TimeSpan.FromSeconds(20));
            Assert.True(streamed.DetailSettled);
        }
        AssetStreamingDiagnostics end = streamed.StreamingDiagnostics!.Value;
        Assert.True(end is { Loaded: > 0, Dropped: > 0 }, end.ToString());
    }

    [Fact]
    public void ACameraThatComesBackFindsItsDetailHoweverMuchAlwaysStays()
    {
        using var stage = new Stage();
        // The budget alone has no room for any detail.
        using SimpleInstanceRenderer streamed = stage.CreateRenderer(Megabyte, card: true, detail: 192 * Megabyte);
        AssetStreamingDiagnostics start = streamed.StreamingDiagnostics!.Value;
        Assert.Equal(start.BaseBytes + 192 * Megabyte, start.BudgetBytes);
        var battle = new SelectionBattle(3000, half: 400);
        battle.Tick();
        for (int round = 0; round < 2; round++)
        {
            foreach (float distance in (float[])[20, 120, 420])
            {
                RtsCamera camera = Camera(new(distance, 0, -distance), distance);
                for (int picture = 0; picture < 10; picture++) stage.Draw(streamed, camera, battle);
                streamed.SettleDetail(TimeSpan.FromSeconds(20));
                Assert.True(streamed.DetailSettled);
            }
        }
        AssetStreamingDiagnostics end = streamed.StreamingDiagnostics!.Value;
        // With room for everything nothing leaves, so nothing is loaded twice.
        Assert.True(end is { Loaded: > 0, Dropped: 0, Bias: 0 }, end.ToString());
        Assert.True(end.ResidentBytes <= end.BudgetBytes, end.ToString());
    }

    [Fact]
    public void TenMatchesLeaveNothingBehind()
    {
        using var stage = new Stage();
        var battle = new SelectionBattle(1200, half: 100);
        battle.Tick();
        // What always stays grows with every new model, so the room for detail is counted on top of it.
        long always;
        using (SimpleInstanceRenderer probe = stage.CreateRenderer(Megabyte, card: true)) always = probe.StreamingDiagnostics!.Value.BaseBytes;
        var baseline = stage.Memory();
        for (int match = 0; match < 10; match++)
        {
            using (SimpleInstanceRenderer renderer = stage.CreateRenderer(always + 24 * Megabyte, card: true))
            {
                stage.Draw(renderer, Camera(new(match * 10, 0, 0), 40), battle);
                renderer.SettleDetail(TimeSpan.FromSeconds(20));
                stage.Draw(renderer, Camera(new(match * 10, 0, 0), 40), battle);
                Assert.True(renderer.StreamingDiagnostics!.Value.Loaded > 0, renderer.StreamingDiagnostics.Value.ToString());
            }
            Assert.Equal(baseline, stage.Memory());
        }
    }

    [Fact]
    public void TheBudgetFollowsTheQualityAndTheFreeMemory()
    {
        Assert.Equal(512 * Megabyte, AssetStreamingSettings.For(RenderQuality.Medium, null).BudgetBytes);
        Assert.Equal(2048 * Megabyte, AssetStreamingSettings.For(RenderQuality.Ultra, 16_000 * (ulong)Megabyte).BudgetBytes);
        Assert.Equal(300 * Megabyte, AssetStreamingSettings.For(RenderQuality.Ultra, 900 * (ulong)Megabyte).BudgetBytes);
        Assert.Equal(AssetStreamingSettings.SmallestBudget, AssetStreamingSettings.For(RenderQuality.Low, 0).BudgetBytes);
        Assert.Equal(192 * Megabyte, AssetStreamingSettings.For(RenderQuality.Low, null).DetailBytes);
        Assert.Equal(150 * Megabyte, AssetStreamingSettings.For(RenderQuality.Ultra, 900 * (ulong)Megabyte).DetailBytes);
    }

    private static RtsCamera Camera(Vector3 target, float distance)
    {
        var camera = new RtsCamera(new() { InitialDistance = distance });
        camera.ApplyState(camera.CaptureState() with { Target = target });
        return camera;
    }

    private static long Difference(byte[] left, byte[] right)
    {
        long sum = 0;
        for (int i = 0; i < left.Length; i++) sum += Math.Abs(left[i] - right[i]);
        return sum;
    }

    private sealed class Stage : IDisposable
    {
        private const int Width = 480, Height = 270;
        private readonly WindowsPlatform _platform = new();
        private readonly IWindow _window;
        private readonly IGraphicsDevice _graphics;
        private readonly WorkerTeam _workers = new(2, "ForgeLine Test");

        internal Stage()
        {
            _window = _platform.CreateWindow(new("FORGELINE Streamed Detail Test", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            _graphics.ConfigureSceneOutput(new(true, 1, false));
            _graphics.ConfigureParticleDepth(true);
            // Device-owned material-table infrastructure outlives every match; establish it before the first-match baseline.
            using (var pixel = _graphics.CreateTexture(new(new(1, 1, GraphicsTextureFormat.Rgba8Unorm, GraphicsTextureColorSpace.Linear, 1), [new(1, 1, 4, new byte[4])])))
            using (_graphics.CreateMaterial(new(pixel, pixel, pixel, pixel))) { }
            _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => context.BeginPass(GraphicsFramePass.Overlay));
            _graphics.WaitForIdle();
        }

        internal SimpleInstanceRenderer CreateRenderer(long? budget, bool card, long detail = 0)
        {
            AssetStreamingSettings.Configure(_graphics, budget is { } bytes ? new(bytes, detail) : null);
            return new(_graphics, CardSelectionTests.Assets.Value, workers: _workers) { SelectsOnCard = card, WritesFromTables = true };
        }

        internal byte[] Draw(SimpleInstanceRenderer renderer, RtsCamera camera, SelectionBattle battle)
        {
            renderer.Prepare(camera, battle.World, new(Width, Height, 1, null, 0, 0));
            bool recorded = false;
            ulong submitted = _graphics.Diagnostics.Surface.SubmittedFrameCount;
            byte[] result = _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                recorded = true;
                renderer.Render(context, camera, battle.World, 1, 0);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            Assert.True(recorded);
            Assert.Equal(submitted + 1, _graphics.Diagnostics.Surface.SubmittedFrameCount);
            Assert.False(_graphics.Diagnostics.Surface.IsOccluded);
            Assert.True(renderer.LastDiagnostics.RuntimeMeshInstances > 0);
            renderer.Submit(); renderer.Retire();
            return result;
        }

        internal (int Count, long Bytes, long LiveCount, long LiveBytes, long RetiringCount, long RetiringBytes, int Meshes, int FrameBuffers, int Descriptors, ulong Pending) Memory()
        {
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => context.BeginPass(GraphicsFramePass.Overlay));
            _graphics.WaitForIdle();
            GraphicsResourceDiagnostics resources = _graphics.Diagnostics.Resources;
            var memory = ((IGraphicsRenderTelemetry)_graphics).ResourceMemory;
            var pools = _graphics.Diagnostics.MemoryUse;
            return (resources.LoadedTextureCount, resources.ResidentTextureBytes, memory.LiveResourceCount, memory.LiveResourceBytes, memory.RetiringResourceCount, memory.RetiringResourceBytes, pools.Meshes.PlacedResources, pools.FrameData.PlacedResources, resources.ShaderResourceDescriptorsUsed, memory.PendingUploadBytes);
        }

        public void Dispose() { _workers.Dispose(); _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
