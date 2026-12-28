using System.Numerics;
using System.Reflection;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.Presentation.Tests.TerrainResidency;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class LandscapeMaterialIntegrationTests
{
    [Fact]
    public void BeltRecordOffsetsAndAllStaticPayloadCountersMatchTheActualUploads()
    {
        var world = TerrainPreparationTests.FlatWorld(0);
        var profile = TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world);
        using var graphics = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(graphics, world, presentationProfile: profile);
        var target = new Vector3(world.WorldBounds.Maximum.X + 1200, 0, world.WorldBounds.Center.Z);
        target.Y = profile.Surroundings!.Height(target.X, target.Z);
        var camera = new RtsCamera(new() { InitialTarget = target, InitialDistance = 120 });
        renderer.Prepare(camera, 1600, 900);
        var context = new RecordContext(); renderer.Render(context, camera);
        var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(1600, 900).ViewProjection);
        int[] expected = profile.Surroundings.Chunks.Select((chunk, index) => (chunk, index))
            .Where(item => frustum.Intersects(item.chunk.Terrain.Bounds)).Select(item => item.index + 1).ToArray();
        Assert.NotEmpty(expected); Assert.Equal(expected, context.Starts);
        int total = profile.Surroundings.Chunks.Length + 1;
        Assert.Equal(total + 1, renderer.LastDiagnostics.UploadedBufferCount);
        Assert.Equal(total, renderer.LastDiagnostics.ControlTextureCount);
        Assert.Equal(total, renderer.LastDiagnostics.TotalChunks);
        Assert.Equal((long)total * 33 * 33 * 48 + (long)context.Indices!.Description.SizeInBytes, renderer.WorkMetrics.ResidentGeometryBytes);
        Assert.Equal((long)total * PreparedTerrainChunk.ControlPayloadBytes, renderer.WorkMetrics.ResidentControlBytes);
        Assert.Equal(renderer.WorkMetrics.ResidentGeometryBytes, renderer.WorkMetrics.GeometryUploadBytes);
        Assert.Equal(renderer.WorkMetrics.ResidentControlBytes, renderer.WorkMetrics.ControlUploadBytes);
        Assert.Equal(0, context.TextureBindings);
    }

    [Fact]
    public void PartialBeltUploadFailureReleasesThePayloadAndPipelines()
    {
        var world = TerrainPreparationTests.FlatWorld(0);
        using var graphics = new TerrainTestDevice(); graphics.Inner.FailBufferCreation = 3;
        Assert.Throws<InvalidOperationException>(() => new TerrainRenderer(graphics, world,
            presentationProfile: TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world)));
        Assert.All(graphics.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
        Assert.All(graphics.Inner.Pipelines, pipeline => Assert.Equal(1, pipeline.DisposeCount));
        Assert.All(graphics.Textures, texture => Assert.Equal(1, texture.DisposeCount));
    }

    private sealed class RecordContext : IGraphicsCommandContext
    {
        public int Width => 1600; public int Height => 900; public int FrameIndex => 0;
        internal List<int> Starts { get; } = []; internal int TextureBindings;
        internal IGraphicsBuffer? Indices;
        public void SetViewport(float x,float y,float width,float height) { } public void SetScissor(int left,int top,int right,int bottom) { }
        public void SetPipeline(IGraphicsPipeline pipeline) { Assert.True(pipeline.Description.MaterialTable); Assert.Equal(0,pipeline.Description.PixelTextureCount); }
        public void SetVertexBuffer(IGraphicsBuffer buffer,int strideInBytes,int offsetInBytes=0,int inputSlot=0) { if(inputSlot==1) Assert.Equal(80,strideInBytes); }
        public void SetIndexBuffer(IGraphicsBuffer buffer,GraphicsIndexFormat format,int offsetInBytes=0) => Indices=buffer;
        public void SetVertexConstants(ReadOnlySpan<float> values) => Assert.Equal(34,values.Length);
        public void SetPixelTexture(int slot,IGraphicsTexture texture) => TextureBindings++;
        public void Draw(int count,int startVertex=0) => throw new NotSupportedException();
        public void DrawIndexed(int count,int startIndex=0,int baseVertex=0) => throw new NotSupportedException();
        public void DrawIndexedInstanced(int count,int instances,int startIndex=0,int baseVertex=0,int startInstance=0) { Assert.Equal(1,instances); Starts.Add(startInstance); }
    }
    [Fact]
    public void ActualTableBeltUpdatesOwnedHazeWithoutChangingMapMaterialsAndRetiresItsEntries()
    {
        var world = TerrainPreparationTests.FlatWorld(0);
        var profile = TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world);
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Landscape Tables", 256, 160));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        int baseline = MaterialCount();
        using (var renderer = new TerrainRenderer(graphics, world, presentationProfile: profile) { DebugChunksEnabled = false })
        {
            var entries = (Dictionary<(IGraphicsMaterial Source, int Channel), IGraphicsMaterial>)typeof(TerrainRenderer)
                .GetField("_landscapeMaterials", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
            Assert.NotEmpty(entries);
            var originals = entries.Keys.Select(key => key.Source).Distinct().ToDictionary(entry => entry, entry => entry.Description);
            Assert.All(entries, pair => Assert.NotEqual(pair.Key.Source.Index, pair.Value.Index));
            Vector3 target = new(world.WorldBounds.Maximum.X + 1200, 0, world.WorldBounds.Center.Z);
            target.Y = profile.Surroundings!.Height(target.X, target.Z);
            var camera = new RtsCamera(new() { InitialTarget = target, InitialDistance = 120 });
            byte[] first = Capture(new(.12345678f, .23456789f, .3456789f));
            byte[] second = Capture(new(.35123456f, .16789123f, .09123456f));
            Assert.NotEqual(first, second); // The clear color is fixed: only actual belt shading changes.
            Assert.Equal(second, Capture(renderer.Haze));
            Assert.All(originals, pair => Assert.Equal(pair.Value, pair.Key.Description));
            Assert.True(renderer.LastDiagnostics.DrawCalls > 0);
            Assert.Equal(renderer.LastDiagnostics.VisibleChunks, renderer.LastDiagnostics.DrawCalls);
            Assert.Equal(0, renderer.LastDiagnostics.TextureBindingsPerDraw);
            Assert.Equal(37, renderer.LastDiagnostics.RootSignatureDwords);
            Assert.True(renderer.WorkMetrics.ResidentGeometryBytes > 33 * 33 * 48);
            Assert.True(renderer.WorkMetrics.ResidentControlBytes > PreparedTerrainChunk.ControlPayloadBytes);
            string output = Path.Combine(Root(), "artifacts/pr652-conflict-repair/native", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            TerrainCaptureImage.WritePng(Path.Combine(output, "landscape-table-haze-warp.png"), graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, second);

            byte[] Capture(Vector3 haze)
            {
                renderer.Haze = haze;
                renderer.Prepare(camera, graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height);
                Assert.All(entries, pair => Assert.Equal(pair.Key.Channel == 0 ? haze.X : pair.Key.Channel == 1 ? haze.Y : haze.Z, pair.Value.Description.Metallic));
                return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => { renderer.Render(context, camera); context.BeginPass(GraphicsFramePass.Overlay); });
            }
        }
        graphics.WaitForIdle();
        Assert.Equal(baseline, MaterialCount());
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        int MaterialCount() => (int)graphics.GetType().GetProperty("MaterialCount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(graphics)!;
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void BeltReservesTheExistingGeometryAndControlCapsBeforeAnyBeltAllocation(bool geometry)
    {
        var world = TerrainPreparationTests.FlatWorld(0);
        var profile = TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world);
        using var graphics = new TerrainTestDevice();
        var budget = new TerrainPreparationSettings
        {
            MaximumGeometryBytes = geometry ? 1 : 128 * 1024 * 1024,
            MaximumControlBytes = geometry ? 8 * 1024 * 1024 : 1
        };
        Assert.Throws<InvalidOperationException>(() => new TerrainRenderer(graphics, world, presentationProfile: profile, preparation: budget));
        Assert.Empty(graphics.Inner.Buffers);
        Assert.All(graphics.Inner.Pipelines, pipeline => Assert.Equal(1, pipeline.DisposeCount));
        Assert.All(graphics.Textures, texture => Assert.Equal(1, texture.DisposeCount));
    }
    private static string Root() { for(var d=new DirectoryInfo(AppContext.BaseDirectory); d is not null; d=d.Parent) if(File.Exists(Path.Combine(d.FullName,"ForgeLine.sln"))) return d.FullName; throw new DirectoryNotFoundException(); }
}
