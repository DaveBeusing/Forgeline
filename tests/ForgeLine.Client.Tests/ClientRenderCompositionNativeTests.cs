using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;
using ForgeLine.Game;
using ForgeLine.Assets;
using ForgeLine.Presentation.EffectSubmission;
using System.Numerics;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class ClientRenderCompositionNativeTests
{
    [Theory]
    [InlineData(TextureDetailQuality.Full, false)]
    [InlineData(TextureDetailQuality.Full, true)]
    [InlineData(TextureDetailQuality.Quarter, false)]
    public void CompiledExplosionSheetsPlayWithWaterKeptDepthAndBackground(TextureDetailQuality detail, bool streaming)
    {
        byte[] image = CaptureCompiledSheets(detail, streaming);
        if (streaming) Assert.True(image.AsSpan().SequenceEqual(CaptureCompiledSheets(detail, false)), "Settled streamed Full must match the same eager Full view.");
    }

    private static byte[] CaptureCompiledSheets(TextureDetailQuality detail, bool streaming)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Compiled Explosion Sheets", 640, 360));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Medium));
        graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Disabled });
        graphics.KeepsShadowsInCaptures = true; // Qualification only; normal captures remain history-independent.
        MatchComposition map = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
        var original = map.CreateTerrain(map.Battlefield);
        MapWater river = MapWater.Create(map.Battlefield, original)!;
        var profile = AuthoredGroundDetail.CreateTerrainProfile(map.Battlefield, original).WithSurroundings(river.Ground);
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(Repository(), "assets/runtime"));
        int[] widths = [2048, 2048, 1024], mipCounts = [5, 5, 4];
        long sheetBytes = 0;
        for (int index = 0; index < ExplosionSheet.TextureIds.Count; index++)
        {
            RuntimeTextureData data = RuntimeTextureData.FromPayload(catalog.Read(AssetId.Parse(ExplosionSheet.TextureIds[index])).Payload);
            Assert.Equal(RuntimeTextureFormat.Bc7Unorm, data.Format);
            Assert.Equal(RuntimeTextureColorSpace.Linear, data.ColorSpace);
            Assert.Equal(widths[index], data.Width); Assert.Equal(widths[index], data.Height);
            Assert.Equal(mipCounts[index], data.Mips.Count);
            sheetBytes += data.Mips.Skip(detail == TextureDetailQuality.Quarter ? 1 : 0).Sum(mip => (long)mip.Pixels.Length);
        }
        Assert.Equal(detail == TextureDetailQuality.Full ? 12_566_528L : 3_129_344L, sheetBytes);
        AssetStreamingSettings.Configure(graphics, streaming ? new(512L * 1024 * 1024) : null);
        using var terrain = new TerrainRenderer(graphics, river.Ground, presentationProfile: profile, runtimeAssets: catalog) { DebugChunksEnabled = false };
        using var instances = new SimpleInstanceRenderer(graphics, catalog, vegetationMotion: false);
        int texturesBefore = graphics.Diagnostics.Resources.LoadedTextureCount;
        long bytesBefore = graphics.Diagnostics.Resources.ResidentTextureBytes;
        using var particles = new ParticleVfxRenderer(graphics, catalog, new(ParticleQuality.Low), SceneLightingSettings.Default, river.Ground, profile, detail);
        Assert.Equal(texturesBefore + 3, graphics.Diagnostics.Resources.LoadedTextureCount);
        Assert.Equal(bytesBefore + sheetBytes, graphics.Diagnostics.Resources.ResidentTextureBytes);
        using var water = new WaterRenderer(graphics, river, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, false, profile.Surroundings);
        float z = original.WorldBounds.Minimum.Z - 250, x = river.Course.At(original.WorldBounds.Minimum.Z).Position.X;
        float level = river.Level(original.WorldBounds.Minimum.Z);
        var item = new RenderInstance(new(1, 1), new(new(x + 50, profile.Surroundings!.Height(x + 50, z) + 10, z), Quaternion.Identity, new(10, 20, 10)),
            new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false));
        var effect = new RenderInstance(new(2, 1), new(new(x + 10, level + 3, z), Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, VfxFeature: new(VfxEffectKind.ExplosionBuilding, 17, 1, false, 1));
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new(1), TimeSpan.FromMilliseconds(50), 2, new[] { item, effect }));
        var world = new RenderWorld(); Assert.True(world.Update(snapshots));
        var camera = new RtsCamera(new() { InitialTarget = new(x + 20, level + 10, z), InitialDistance = 120 });
        var lights = new LocalLightRenderer(graphics);
        var kept = new KeptShadows();
        GraphicsShadowCascades shadows = default;
        bool publishedAfterTerrainPrepare = false;
        for (int frame = 0; frame < 3; frame++) { Prepare(.1); Draw(capture: false); }
        if (streaming)
        {
            instances.SettleDetail(TimeSpan.FromSeconds(30));
            Assert.True(instances.DetailSettled);
            Assert.True(publishedAfterTerrainPrepare);
            Assert.True(instances.StreamingDiagnostics!.Value.Loaded > 0);
            Prepare(0); Draw(capture: false);
        }
        Assert.True(kept.Renewals > 0 && kept.Reuses > 0);
        Prepare(0);
        byte[] image = Draw(capture: true)!;
        Assert.NotEmpty(terrain.CapturePostFrameIntent(new GraphicsPostFrameRoster()));
        Assert.Contains(particles.Particles.ToArray(), particle => ParticlePicture.TryRead(particle.Shape.Z, out _));
        Assert.InRange(particles.Diagnostics.ActiveParticles, 1, 512);
        Assert.Equal(0, particles.Diagnostics.FallbackEffects);
        Assert.Equal(1, particles.Diagnostics.DrawCalls);
        Assert.True(terrain.LastDiagnostics.DrawCalls > 0);
        Assert.True(instances.LastDiagnostics.RuntimeMeshInstances > 0);
        Assert.Equal(1, water.Diagnostics.DrawCalls);
        Assert.Equal(1, graphics.Diagnostics.Frame!.Value.BackgroundDrawCalls);
        Prepare(0);
        Assert.True(image.AsSpan().SequenceEqual(Draw(capture: true)!));
        Prepare(.1);
        byte[] advanced = Draw(capture: true)!;
        Assert.False(image.AsSpan().SequenceEqual(advanced)); // Only particle playback advanced; water, camera and lighting stay fixed.
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        string output = Path.Combine(Repository(), "artifacts/pr657-conflict-repair/native", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        ReferenceCaptureImage.WritePng(Path.Combine(output, $"explosion-{detail}-streaming-{streaming}-warp.png"), graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, image);
        ReferenceCaptureImage.WritePng(Path.Combine(output, $"explosion-{detail}-streaming-{streaming}-advanced-warp.png"), graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, advanced);
        File.WriteAllText(Path.Combine(output, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { detail, streaming, presentationSeconds = 3, particleSeconds = .3, antialiasing = "Disabled", keepsShadowsInCaptures = true }));
        int loaded = graphics.Diagnostics.Resources.LoadedTextureCount;
        long resident = graphics.Diagnostics.Resources.ResidentTextureBytes;
        particles.Dispose(); graphics.WaitForIdle();
        Assert.Equal(loaded - 3, graphics.Diagnostics.Resources.LoadedTextureCount);
        Assert.Equal(resident - sheetBytes, graphics.Diagnostics.Resources.ResidentTextureBytes);
        return image;

        void Prepare(double delta)
        {
            int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
            shadows = DirectionalShadowProjection.Create(camera, width, height, SceneLightingSettings.Default, graphics.DirectionalShadows, steady: true);
            terrain.Prepare(camera, width, height, shadows);
            if (streaming && !publishedAfterTerrainPrepare && instances.LastDiagnostics.RuntimeMeshInstances > 0)
            {
                long loadedBefore = instances.StreamingDiagnostics!.Value.Loaded;
                instances.SettleDetail(TimeSpan.FromSeconds(30));
                Assert.True(instances.StreamingDiagnostics.Value.Loaded > loadedBefore);
                var derived = (Dictionary<(IGraphicsMaterial Source, int Channel), IGraphicsMaterial>)typeof(TerrainRenderer)
                    .GetField("_landscapeMaterials", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(terrain)!;
                Assert.NotEmpty(derived);
                foreach (var pair in derived)
                {
                    Assert.Same(pair.Key.Source.Description.BaseColor, pair.Value.Description.BaseColor);
                    Assert.Same(pair.Key.Source.Description.Normal, pair.Value.Description.Normal);
                    Assert.Same(pair.Key.Source.Description.Orm, pair.Value.Description.Orm);
                    Assert.Same(pair.Key.Source.Description.Emissive, pair.Value.Description.Emissive);
                }
                publishedAfterTerrainPrepare = true;
            }
            particles.Prepare(world, camera, width, height, delta, paused: delta == 0);
            instances.Prepare(camera, world, new(width, height, 1, shadows, graphics.DirectionalShadows.MaximumCasters, 3) { KeepsShadows = true }, particles);
        }
        byte[]? Draw(bool capture)
        {
            bool recorded = false;
            ulong submitted = graphics.Diagnostics.Surface.SubmittedFrameCount;
            byte[]? result = null;
            if (capture) result = graphics.CaptureFrame(terrain.Background, Record);
            else graphics.RenderFrame(terrain.Background, Record);
            instances.Submit(); instances.Retire(); graphics.WaitForIdle();
            Assert.True(recorded);
            Assert.Equal(submitted + 1, graphics.Diagnostics.Surface.SubmittedFrameCount);
            Assert.False(graphics.Diagnostics.Surface.IsOccluded);
            return result;
            void Record(IGraphicsCommandContext context)
            {
                recorded = true;
                var recorder = new ClientWorldPassRecorder(terrain, instances, particles, lights, world, camera, 1, 3, water: water, keptShadows: kept);
                ClientWorldPassSequence.Record(context, null, shadows, graphics.DirectionalShadows, ref recorder);
            }
        }
        static string Repository() { for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName; throw new DirectoryNotFoundException(); }
    }

    [Fact]
    public void KeptShadowsWaterAndTheLandscapeBackgroundShareTheActualClientFrame()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Kept Water Composition", 640, 360));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, new()
            { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Medium));
        graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Disabled });
        // Qualification only: the final picture witnesses the cache that the ordinary frames actually reused.
        graphics.KeepsShadowsInCaptures = true;
        MatchComposition map = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
        var original = map.CreateTerrain(map.Battlefield);
        MapWater river = MapWater.Create(map.Battlefield, original)!;
        var profile = AuthoredGroundDetail.CreateTerrainProfile(map.Battlefield, original).WithSurroundings(river.Ground);
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(Repository(), "assets/runtime"));
        using var terrain = new TerrainRenderer(graphics, river.Ground, presentationProfile: profile, runtimeAssets: catalog) { DebugChunksEnabled = false };
        using var instances = new SimpleInstanceRenderer(graphics, catalog, vegetationMotion: false);
        using var particles = new ParticleVfxRenderer(graphics, null);
        using var water = new WaterRenderer(graphics, river, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, false, profile.Surroundings);
        float z = original.WorldBounds.Minimum.Z - 250, x = river.Course.At(original.WorldBounds.Minimum.Z).Position.X;
        var item = new RenderInstance(new(1, 1), new(new(x + 50, profile.Surroundings!.Height(x + 50, z) + 10, z), Quaternion.Identity, new(10, 20, 10)),
            new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false));
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new(1), TimeSpan.FromMilliseconds(50), 1, new[] { item }));
        var world = new RenderWorld(); Assert.True(world.Update(snapshots));
        var camera = new RtsCamera(new() { InitialTarget = new(x + 20, river.Level(original.WorldBounds.Minimum.Z) + 10, z), InitialDistance = 120 });
        var lights = new LocalLightRenderer(graphics);
        var kept = new KeptShadows();
        GraphicsShadowCascades shadows = default;
        for (int frame = 0; frame < 3; frame++) { Prepare(); Draw(capture: false); }
        Assert.True(kept.Renewals > 0 && kept.Reuses > 0);
        long reuses = kept.Reuses;
        Prepare();
        byte[] image = Draw(capture: true)!;
        Assert.True(kept.Reuses > reuses);
        Assert.True(terrain.LastDiagnostics.DrawCalls > 0);
        Assert.True(instances.LastDiagnostics.RuntimeMeshInstances > 0);
        Assert.Equal(1, water.Diagnostics.DrawCalls);
        Assert.Equal(0, particles.Diagnostics.DrawCalls);
        Assert.True(graphics.Diagnostics.DirectionalShadows!.Value.DrawCalls > 0);
        Assert.Equal(1, graphics.Diagnostics.Frame!.Value.BackgroundDrawCalls);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        string output = Path.Combine(Repository(), "artifacts/pr656-conflict-repair/native", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        ReferenceCaptureImage.WritePng(Path.Combine(output, "kept-water-background-warp.png"), graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, image);

        void Prepare()
        {
            int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
            shadows = DirectionalShadowProjection.Create(camera, width, height, SceneLightingSettings.Default, graphics.DirectionalShadows, steady: true);
            terrain.Prepare(camera, width, height, shadows);
            particles.Prepare(world, camera, width, height, 0);
            instances.Prepare(camera, world, new(width, height, 1, shadows, graphics.DirectionalShadows.MaximumCasters, 3) { KeepsShadows = true });
        }
        byte[]? Draw(bool capture)
        {
            bool recorded = false;
            ulong submitted = graphics.Diagnostics.Surface.SubmittedFrameCount;
            byte[]? result = null;
            if (capture) result = graphics.CaptureFrame(terrain.Background, Record);
            else graphics.RenderFrame(terrain.Background, Record);
            instances.Submit(); instances.Retire(); graphics.WaitForIdle();
            Assert.True(recorded);
            Assert.Equal(submitted + 1, graphics.Diagnostics.Surface.SubmittedFrameCount);
            Assert.False(graphics.Diagnostics.Surface.IsOccluded);
            return result;
            void Record(IGraphicsCommandContext context)
            {
                recorded = true;
                var recorder = new ClientWorldPassRecorder(terrain, instances, particles, lights, world, camera, 1, 3, water: water, keptShadows: kept);
                ClientWorldPassSequence.Record(context, null, shadows, graphics.DirectionalShadows, ref recorder);
            }
        }
        static string Repository() { for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent) if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName; throw new DirectoryNotFoundException(); }
    }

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
