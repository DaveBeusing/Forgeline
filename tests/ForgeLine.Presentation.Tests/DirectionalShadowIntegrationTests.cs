using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class DirectionalShadowIntegrationTests
{
    [Fact]
    public void DenseAuthorizedCastersStopAtTheQualityBudget()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Shadow Caster Budget Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        var camera = new RtsCamera();
        var instances = new RenderInstance[10_000];
        for (int i = 0; i < instances.Length; i++) instances[i] = new(new EntityId((uint)i + 1, 1),
            new(new Vector3(0, 4, 0), Quaternion.Identity, new Vector3(6)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        using var objects = new SimpleInstanceRenderer(graphics) { SelectsOnCard = false };
        var frame = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows)[0];
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            context.BeginDirectionalShadowPass(frame);
            objects.RenderShadow(context, camera, world, 1, frame, 1024, 256);
            context.EndDirectionalShadowPass();
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        graphics.WaitForIdle();
        Assert.Equal(1024, graphics.Diagnostics.DirectionalShadows!.Value.SubmittedCasters);
        Assert.Equal(1, graphics.Diagnostics.DirectionalShadows.Value.DrawCalls);
        Assert.Equal(10_000, world.InstanceCount);
    }

    [Theory]
    [InlineData(DirectionalShadowQuality.Medium)]
    [InlineData(DirectionalShadowQuality.High)]
    public void LeavingOutObjectsThatAnEarlierViewShowsDoesNotChangeThePicture(DirectionalShadowQuality quality)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Shadow View Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        graphics.ConfigureDirectionalShadows(new(quality));
        var camera = new RtsCamera(new() { InitialDistance = 120, InitialYawRadians = 0.5f });
        var instances = new RenderInstance[400];
        for (int i = 0; i < instances.Length; i++) instances[i] = new(new EntityId((uint)i + 1, 1),
            new(new Vector3(i % 20 * 16 - 160, 4, i / 20 * 16 - 160), Quaternion.Identity, new Vector3(5)), new(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World);
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        using var terrain = new TerrainRenderer(graphics, DevelopmentTerrainFactory.CreateRepresentativeWorld(chunkRadius: 1)) { DebugChunksEnabled = false };
        using var objects = new SimpleInstanceRenderer(graphics);
        GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera, 320, 240, SceneLightingSettings.Default, graphics.DirectionalShadows);

        byte[] separate = Capture(false);
        int separateCasters = graphics.Diagnostics.DirectionalShadows!.Value.SubmittedCasters;
        byte[] prepared = Capture(true);
        Assert.Equal(separate, prepared);
        Assert.InRange(graphics.Diagnostics.DirectionalShadows!.Value.SubmittedCasters, instances.Length / 4, separateCasters - 20);

        byte[] Capture(bool prepare)
        {
            terrain.Prepare(camera, 320, 240);
            if (prepare) objects.Prepare(camera, world, new(320, 240, 1, shadow));
            byte[] picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginDirectionalShadowPass(shadow);
                Assert.Throws<ArgumentOutOfRangeException>(() => context.SelectShadowCascade(shadow.Count));
                for (int view = 0; view < shadow.Count; view++)
                {
                    if (view > 0) context.SelectShadowCascade(view);
                    terrain.RenderShadow(context, shadow[view], 128);
                    objects.RenderShadow(context, camera, world, 1, shadow[view], 4096, 128);
                }
                context.EndDirectionalShadowPass();
                Assert.Throws<InvalidOperationException>(() => context.SelectShadowCascade(1));
                terrain.Render(context, camera);
                objects.Render(context, camera, world, 1);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            graphics.WaitForIdle();
            return picture;
        }
    }

    [Theory]
    [InlineData(DirectionalShadowQuality.Low)]
    [InlineData(DirectionalShadowQuality.Medium)]
    public void AHillsideThatTurnsAwayFromALowSunShowsNoStripes(DirectionalShadowQuality quality)
    {
        // Falls by 18 degrees away from a sun that stands 25 degrees high. Nothing on it can cast a shadow.
        TerrainWorld hillside = TerrainResidency.TerrainTestWorlds.Create(4, 4, static (x, _) => x * .325f, -2, -2);
        SceneLightingSettings lighting = SceneLightingSettings.Default with { DirectionToLight = Vector3.Normalize(new(.906f, .423f, 0)) };
        var camera = new RtsCamera(new() { InitialDistance = 300, InitialYawRadians = .5f });
        byte[] open = Capture(DirectionalShadowQuality.Disabled), shaded = Capture(quality);
        int striped = 0;
        for (int i = 0; i < open.Length; i += 4) if (Math.Abs(open[i + 1] - shaded[i + 1]) > 4) striped++;
        Assert.InRange(striped, 0, open.Length / 4 / 200);

        byte[] Capture(DirectionalShadowQuality shadows)
        {
            using var platform = new WindowsPlatform();
            using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Hillside Shadow Test", 320, 240));
            using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
            { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
            graphics.ConfigureDirectionalShadows(new(shadows));
            using var terrain = new TerrainRenderer(graphics, hillside, lighting: lighting) { DebugChunksEnabled = false };
            GraphicsShadowCascades views = shadows == DirectionalShadowQuality.Disabled ? default :
                DirectionalShadowProjection.Create(camera, 320, 240, lighting, graphics.DirectionalShadows);
            terrain.Prepare(camera, 320, 240);
            byte[] picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                if (views.Count > 0)
                {
                    context.BeginDirectionalShadowPass(views);
                    for (int view = 0; view < views.Count; view++)
                    {
                        if (view > 0) context.SelectShadowCascade(view);
                        terrain.RenderShadow(context, views[view], 128);
                    }
                    context.EndDirectionalShadowPass();
                }
                terrain.Render(context, camera);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            graphics.WaitForIdle();
            return picture;
        }
    }

    [Fact]
    public void FlatGroundDressingCastsNoShadow()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Flat Dressing Shadow Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        var camera = new RtsCamera();
        var body = new RenderInstance(new EntityId(1, 1), new(new Vector3(0, 4, 0), Quaternion.Identity, new Vector3(6)), new(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World);
        RenderInstance[] instances = [body,
            body with { Entity = new(2, 1), WorldFeature = new(WorldVisualId.DecalOilStain, WorldPresentationKind.Decal, default, false) },
            body with { Entity = new(3, 1), InfrastructureFeature = new(InfrastructurePresentationKind.RoadSegment, InfrastructurePresentationState.Operational) }];
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        using var objects = new SimpleInstanceRenderer(graphics);
        var frame = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows)[0];
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
        {
            context.BeginDirectionalShadowPass(frame);
            objects.RenderShadow(context, camera, world, 1, frame, 1024, 256);
            context.EndDirectionalShadowPass();
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        graphics.WaitForIdle();
        Assert.Equal(1, graphics.Diagnostics.DirectionalShadows!.Value.SubmittedCasters);
    }

    [Theory]
    [InlineData(false, 25f, 1f)]
    [InlineData(true, 25f, 1f)]
    [InlineData(false, 120f, 1f)]
    [InlineData(false, 120f, 1.5f)]
    [InlineData(false, 120f, 2f)]
    [InlineData(false, 420f, 1f)]
    [InlineData(false, 420f, 1.5f)]
    [InlineData(false, 420f, 2f)]
    [InlineData(false, 1000f, 1f)]
    [InlineData(false, 1000f, 1.5f)]
    [InlineData(false, 1000f, 2f)]
    public void ProductionShadowsChangeGroundPreserveHiddenInformationAndRetire(bool linear, float distance, float rasterScale)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Directional Shadow Test", (int)(512 * rasterScale), (int)(320 * rasterScale)));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        var terrain = DevelopmentTerrainFactory.CreateRepresentativeWorld(chunkRadius: 1);
        var camera = new RtsCamera(new RtsCameraSettings { InitialDistance = distance, MaximumDistance = 2000 });
        var visible = new RenderInstance(new EntityId(1, 1), new RenderTransform(new Vector3(0, distance >= 120 ? 13 : 4, 0), Quaternion.Identity, new Vector3(distance >= 120 ? 24 : 6)),
            new RenderMeshHandle(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
        var hidden = visible with { Entity = new EntityId(2, 1), Transform = new(new Vector3(8, 5, 0), Quaternion.Identity, new Vector3(12)), Visibility = RenderVisibilityMask.Debug };
        graphics.ConfigureSceneOutput(new(linear, 1.15f, true));
        byte[] baseline = Capture(false, false);
        byte[] shadowed = Capture(true, false);
        Assert.True(graphics.CaptureShadowDepth.IsEmpty);
        Assert.NotNull(graphics.CaptureInputFingerprint);
        Assert.Equal(shadowed, Capture(true, false));
        byte[] withHidden = Capture(true, true);
        Assert.Equal(shadowed, withHidden);
        if (distance == 25)
        {
            Assert.Equal(shadowed, Capture(true, false, captureShadowDepth: true));
            Assert.Equal(1024 * 1024 * sizeof(float), graphics.CaptureShadowDepth.Length);
            // The view fits the visible ground so closely that terrain fills all of it.
            float nearest = 1, farthest = 0;
            foreach (float depthValue in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(graphics.CaptureShadowDepth.Span))
            {
                nearest = MathF.Min(nearest, depthValue); farthest = MathF.Max(farthest, depthValue);
            }
            Assert.True(nearest > 0 && nearest < farthest);
            byte[] withoutContact = Capture(true, false, 0);
            Assert.True(graphics.CaptureShadowDepth.IsEmpty);
            Assert.True(shadowed.Where((value, index) => value != withoutContact[index]).Any());
            for (int i = 0; i < shadowed.Length; i++) Assert.InRange(shadowed[i], 0, withoutContact[i] + 1);
        }
        Assert.True(baseline.Where((value, index) => value != shadowed[index]).Any());
        string? captureDirectory = Environment.GetEnvironmentVariable("FORGELINE_SHADOW_CAPTURE_DIRECTORY");
        if (!string.IsNullOrEmpty(captureDirectory) && !linear && distance == 25 && rasterScale == 1)
        {
            Directory.CreateDirectory(captureDirectory);
            Export("directional-disabled.ppm", baseline);
            Export("directional-low.ppm", shadowed);
        }
        var diagnostics = graphics.Diagnostics.DirectionalShadows!.Value;
        Assert.True(diagnostics.DrawCalls > 0);
        Assert.InRange(diagnostics.SubmittedCasters, 1, 1024);
        Assert.Equal(4L * 1024 * 1024, diagnostics.TexturePayloadBytes);
        Assert.Equal(1, diagnostics.ShaderResourceDescriptors);
        if (graphics.Diagnostics.GpuTimingAvailable) Assert.NotNull(diagnostics.GpuMilliseconds);
        ulong submitted = graphics.Diagnostics.Surface.SubmittedFrameCount;
        graphics.Resize(0, 0);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, _ => throw new InvalidOperationException());
        Assert.Equal(submitted, graphics.Diagnostics.Surface.SubmittedFrameCount);
        graphics.Resize(400, 300);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        Capture(true, true);
        graphics.ConfigureDirectionalShadows(default);
        Assert.Equal(0, graphics.Diagnostics.DirectionalShadows!.Value.TexturePayloadBytes);
        // The material table keeps its empty texture.
        Assert.Equal(linear ? 2 : 1, graphics.Diagnostics.Resources.ShaderResourceDescriptorsUsed);

        byte[] Capture(bool enabled, bool includeHidden, float contactStrength = 0.12f, bool captureShadowDepth = false)
        {
            graphics.ConfigureDirectionalShadows(new(enabled ? DirectionalShadowQuality.Low : DirectionalShadowQuality.Disabled));
            using var renderer = new TerrainRenderer(graphics, terrain) { DebugChunksEnabled = false };
            using var objects = new SimpleInstanceRenderer(graphics);
            var snapshots = new PresentationSnapshotBuffer();
            snapshots.Publish(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1,
                includeHidden ? [visible, hidden] : [visible]));
            var world = new RenderWorld();
            Assert.True(world.Update(snapshots));
            renderer.Prepare(camera, graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height);
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                if (enabled)
                {
                    var frame = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows)[0]
                        with { ContactStrength = contactStrength };
                    context.BeginDirectionalShadowPass(frame);
                    int draws = renderer.RenderShadow(context, frame, 128);
                    objects.RenderShadow(context, camera, world, 1, frame, 1024 - draws, 256 - draws);
                    context.EndDirectionalShadowPass();
                }
                renderer.Render(context, camera);
                objects.Render(context, camera, world, 1);
                context.BeginPass(GraphicsFramePass.Overlay);
            }, captureShadowDepth);
        }

        void Export(string name, byte[] data)
        {
            byte[] rgb = new byte[data.Length / 4 * 3];
            for (int i = 0; i < data.Length / 4; i++) data.AsSpan(i * 4, 3).CopyTo(rgb.AsSpan(i * 3));
            using var stream = File.Create(Path.Combine(captureDirectory!, name));
            stream.Write(System.Text.Encoding.ASCII.GetBytes("P6\n512 320\n255\n"));
            stream.Write(rgb);
        }
    }
}
