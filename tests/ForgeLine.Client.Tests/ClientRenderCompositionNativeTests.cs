using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;
using ForgeLine.Game;
using ForgeLine.Assets;
using System.Numerics;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class ClientRenderCompositionNativeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WaterSharesDepthWithEmptyParticlesThroughTemporalOcclusionAndCapture(bool populated)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Water Composition", 160, 90));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Temporal });
        graphics.ConfigureAmbientOcclusion(new(AmbientOcclusionQuality.Low));
        MatchComposition map = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
        var original = map.CreateTerrain(map.Battlefield);
        MapWater river = MapWater.Create(map.Battlefield, original)!;
        using var terrain = new TerrainRenderer(graphics, river.Ground, presentationProfile: AuthoredGroundDetail.CreateTerrainProfile(map.Battlefield, original).WithSurroundings(river.Ground)) { DebugChunksEnabled = false };
        using var instances = new SimpleInstanceRenderer(graphics);
        // Empty/disabled particles normally release readable depth. Water must reopen it after construction.
        using var particles = new ParticleVfxRenderer(graphics, populated ? RuntimeAssetCatalog.Load(Path.Combine(Root(), "assets/runtime")) : null);
        using var water = new WaterRenderer(graphics, river, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, true);
        Assert.True(graphics.ParticleDepthEnabled);
        var world = new RenderWorld();
        var snapshots = new PresentationSnapshotBuffer();
        var effect = new RenderInstance(new(1,1), new(new(1024, river.Level(1300) + 1, 1300), Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, VfxFeature: new(VfxEffectKind.ExplosionBuilding, 1));
        snapshots.Publish(new(new(1), TimeSpan.FromMilliseconds(50), populated ? 1 : 0, populated ? new[] { effect } : Array.Empty<RenderInstance>()));
        Assert.True(world.Update(snapshots));
        var camera = new RtsCamera(new() { InitialTarget = new(1024, river.Level(1300), 1300), InitialDistance = 60 });
        var lights = new LocalLightRenderer(graphics);
        for (int frame = 0; frame < 2; frame++) { Prepare(); graphics.RenderFrame(terrain.Background, Record); }
        Prepare();
        byte[] captured = graphics.CaptureFrame(terrain.Background, Record);
        Assert.Equal(graphics.Diagnostics.Surface.Width * graphics.Diagnostics.Surface.Height * 4, captured.Length);
        Assert.Equal(1, water.Diagnostics.DrawCalls);
        Assert.Equal(populated ? 1 : 0, particles.Diagnostics.DrawCalls);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        string captureRoot = Path.Combine(Root(), "artifacts/pr651-conflict-repair/native", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(captureRoot);
        ReferenceCaptureImage.WritePng(Path.Combine(captureRoot, populated ? "water-particles-warp.png" : "water-empty-particles-warp.png"),
            graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, captured);

        void Prepare()
        {
            int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
            terrain.Prepare(camera, width, height);
            instances.Prepare(camera, world, new(width, height, 1, null, 0, 3));
            particles.Prepare(world, camera, width, height, .1);
        }
        static string Root() { for(var d=new DirectoryInfo(AppContext.BaseDirectory); d is not null; d=d.Parent) if(File.Exists(Path.Combine(d.FullName,"ForgeLine.sln"))) return d.FullName; throw new DirectoryNotFoundException(); }
        void Record(IGraphicsCommandContext context)
        {

            var recorder = new ClientWorldPassRecorder(terrain, instances, particles, lights, world, camera, 1, 3, water: water);
            ClientWorldPassSequence.Record(context, null, null, graphics.DirectionalShadows, ref recorder,
                GraphicsAmbientOcclusionView.From(camera.GetMatrices(context.Width, context.Height).Projection, camera.Distance),
                ClientTemporalView.From(graphics, camera, world, context.Width, context.Height));
            instances.Submit(); instances.Retire();
        }
    }
    [Fact]
    public void WarpCompositionReconfiguresScaledTargetsAndRetiresParticleDepthAcrossSuspendAndResize()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new("FORGELINE Composition Lifecycle", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
        {
            ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false
        });
        var surface = new ClientRenderSurface(320, 240, false);
        foreach (float scale in new[] { 1f, .75f, 1f })
        {
            var configuration = ClientRenderConfiguration.Resolve(graphics, new()
            {
                Quality = RenderQuality.Ultra, ResolutionScale = scale
            }, surface.Width, surface.Height, SceneLightingSettings.Default, GraphicsAtmosphereSettings.Default);
            configuration.Apply(graphics);
            Assert.Equal(RenderQuality.Low, configuration.Profile.Active);
            graphics.ConfigureParticleDepth(graphics.SupportsParticleRendering);
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => context.BeginPass(GraphicsFramePass.Overlay));
            graphics.WaitForIdle();
            var plan = graphics.Diagnostics.Frame!.Value.Plan;
            Assert.Equal(surface.Width, plan.Output.Width);
            Assert.Equal((int)Math.Ceiling(surface.Width * (double)configuration.Profile.ResolutionScale), plan.Depth.Width);
            Assert.False(surface.Update(graphics, 0, 0, true, out _));
            bool recorded = false;
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, _ => recorded = true);
            Assert.False(recorded);
            Assert.True(surface.Update(graphics, 400, 300, false, out _));
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => context.BeginPass(GraphicsFramePass.Overlay));
            graphics.WaitForIdle();
            Assert.Equal(400, graphics.Diagnostics.Frame!.Value.Plan.Output.Width);
            ClientRenderConfiguration.Reset(graphics);
            Assert.False(graphics.ParticleDepthEnabled);
        }
    }
}
