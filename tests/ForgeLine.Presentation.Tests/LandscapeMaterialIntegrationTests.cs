using System.Numerics;
using System.Reflection;
using ForgeLine.Graphics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.Presentation.Tests.TerrainResidency;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class LandscapeMaterialIntegrationTests
{
    [Fact]
    public void VisibleBeltExtendedWaterAndRealFoliageContributeToTheSameBorderFrame()
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
        var original = map.CreateTerrain(map.Battlefield);
        MapWater river = MapWater.Create(map.Battlefield, original)!;
        var profile = AuthoredGroundDetail.CreateTerrainProfile(map.Battlefield, original).WithSurroundings(river.Ground);
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(Root(), "assets/runtime"));
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Border Coexistence", 640, 360));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        // Pixel omission witnesses have no temporal jitter/history or time-varying vegetation/water.
        graphics.ConfigurePostProcessing(new() { Antialiasing = AntialiasingMode.Disabled });
        using var terrain = new TerrainRenderer(graphics, river.Ground, presentationProfile: profile, runtimeAssets: catalog) { DebugChunksEnabled = false };
        using var instances = new SimpleInstanceRenderer(graphics, catalog, vegetationMotion: false);
        using var particles = new ParticleVfxRenderer(graphics, null);
        using var water = new WaterRenderer(graphics, river, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, false, profile.Surroundings);
        float z = original.WorldBounds.Minimum.Z - 250;
        float x = river.Course.At(original.WorldBounds.Minimum.Z).Position.X;
        ForestModel model = ForestCatalog.Get("oak_a");
        Vector3 place = new(x + 65, 0, z - 10);
        place.Y = profile.Surroundings!.Height(place.X, place.Z);
        var plant = new RenderInstance(new(7, 1), new(place, Quaternion.Identity, ForestPalette.Size(model, 12)), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.VegetationBroadleaf, WorldPresentationKind.Vegetation, default, false))
            { Decoration = new(7, model.AssetId, ForestPalette.PivotHeight(model), 1) };
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new(1), TimeSpan.FromMilliseconds(50), 1, new[] { plant }));
        var world = new RenderWorld(); Assert.True(world.Update(snapshots));
        var camera = new RtsCamera(new() { InitialTarget = new(x + 20, river.Level(original.WorldBounds.Minimum.Z) + 10, z), InitialDistance = 120 });
        int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
        var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(width, height).ViewProjection);
        Assert.DoesNotContain(river.Ground.Chunks, chunk => frustum.Intersects(chunk.Bounds));
        byte[] full = Capture(true, true);
        Assert.True(terrain.LastDiagnostics.DrawCalls > 0); // With no playable chunks in view these are actual belt draws.
        Assert.True(water.Diagnostics.DrawCalls > 0); // The original map river is behind the camera: this is extended water.
        Assert.InRange(instances.LastDiagnostics.RuntimeMeshInstances, 1, 2);
        Assert.Equal(0, instances.LastDiagnostics.FallbackMeshInstances);
        byte[] noWater = Capture(false, true), noForest = Capture(true, false);
        Assert.NotEqual(full, noWater); Assert.NotEqual(full, noForest);
        Assert.Equal(full, Capture(true, true));
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        string output = Path.Combine(Root(), "artifacts/pr652-conflict-repair/native", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        TerrainCaptureImage.WritePng(Path.Combine(output, "border-belt-water-foliage-warp.png"), width, height, full);
        TerrainCaptureImage.WritePng(Path.Combine(output, "border-water-omitted-warp.png"), width, height, noWater);
        TerrainCaptureImage.WritePng(Path.Combine(output, "border-foliage-omitted-warp.png"), width, height, noForest);

        byte[] Capture(bool drawWater, bool drawForest)
        {
            terrain.Prepare(camera, width, height);
            instances.Prepare(camera, world, new(width, height, 1, null, 0, 3));
            particles.Prepare(world, camera, width, height, 0);
            byte[] result = graphics.CaptureFrame(terrain.Background, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                terrain.Render(context, camera);
                if (drawForest) instances.Render(context, camera, world, 1, 3, particles);
                bool open = drawWater && water.Render(context, camera, world, 3);
                particles.Render(context, camera, open);
                if (open) context.EndParticlePass();
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            instances.Submit(); instances.Retire();
            return result;
        }
    }
    [Fact]
    public void BeltIsOneDrawOfItsVisibleChunksAndCountsAllItsMemory()
    {
        var world = TerrainTestWorlds.Flat(0);
        var profile = TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world);
        using var graphics = new TerrainTestDevice();
        using var renderer = new TerrainRenderer(graphics, world, presentationProfile: profile);
        LandscapeBelt belt = profile.Surroundings!;
        var target = new Vector3(world.WorldBounds.Maximum.X + 1200, 0, world.WorldBounds.Center.Z);
        target.Y = belt.Height(target.X, target.Z);
        var camera = new RtsCamera(new() { InitialTarget = target, InitialDistance = 120 });
        renderer.Prepare(camera, 1600, 900);
        var context = new TerrainTestContext(); renderer.Render(context, camera);
        var frustum = ViewFrustum.FromViewProjection(camera.GetMatrices(1600, 900).ViewProjection);
        LandscapeBelt.Chunk[] expected = [.. belt.Chunks.Where(chunk => frustum.Intersects(chunk.Terrain.Bounds))];
        var draw = Assert.Single(context.Draws);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Length * 4, draw.Patches.Length);
        Assert.Equal(expected.Length, renderer.LastDiagnostics.VisibleChunks);
        Assert.Equal(belt.Chunks.Length + 1, renderer.LastDiagnostics.TotalChunks);
        long textures = graphics.Textures.Where(texture => texture.Description.Width > 1).Sum(texture => texture.Data.Mips.Sum(mip => (long)mip.Pixels.Length));
        Assert.Equal(textures + TerrainPatch.Indices * sizeof(uint), renderer.WorkMetrics.ResidentGeometryBytes + renderer.WorkMetrics.ResidentControlBytes);
        Assert.Equal(renderer.WorkMetrics.ResidentGeometryBytes, renderer.WorkMetrics.GeometryUploadBytes);
        Assert.Equal(renderer.WorkMetrics.ResidentControlBytes, renderer.WorkMetrics.ControlUploadBytes);
    }

    [Fact]
    public void BeltTilesKeepTheVerticesOfTheBelt()
    {
        var world = TerrainTestWorlds.Create(4, 4, TerrainTestWorlds.Hills);
        LandscapeBelt belt = TerrainPresentationProfile.CreateCentralDivide().WithSurroundings(world).Surroundings!;
        float range = belt.Heights.Y - belt.Heights.X;
        int hazy = 0, walls = 0;
        foreach (LandscapeBelt.Chunk chunk in belt.Chunks)
        {
            (byte[] surface, byte[] work) = LandscapeBelt.CreateTiles(chunk, belt.Heights.X, range);
            var (west, east, south, north) = belt.Borders(chunk.Terrain);
            if (west || east || south || north) walls++;
            for (int at = 0; at < chunk.Vertices.Length; at += 7)
            {
                var vertex = chunk.Vertices[at];
                Assert.Equal(vertex.Position.Y, belt.Heights.X + TerrainTexels.ReadHeight(surface.AsSpan(at * 4)) * range, .01f);
                TerrainWork read = TerrainTexels.ReadWork(work.AsSpan(at * 4));
                Assert.Equal(vertex.Ground.X, read.Brightness, .005f);
                if (vertex.Ground.W < -1) { Assert.Equal((-1 - vertex.Ground.W) / 8, read.Haze, .005f); hazy++; }
                else Assert.Equal(vertex.Ground.W, read.Wet, .005f);
            }
        }
        Assert.True(hazy > 0);
        Assert.Equal(8, walls); // two chunks of 512 m along each border
    }

    [Fact]
    public void ActualTableBeltUpdatesOwnedHazeWithoutChangingMapMaterialsAndRetiresItsEntries()
    {
        var world = TerrainTestWorlds.Flat(0);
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
            Assert.Equal(1, renderer.LastDiagnostics.DrawCalls);
            Assert.Equal(0, renderer.LastDiagnostics.TextureBindingsPerDraw);
            Assert.Equal(47, renderer.LastDiagnostics.RootSignatureDwords);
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

    private static string Root() { for(var d=new DirectoryInfo(AppContext.BaseDirectory); d is not null; d=d.Parent) if(File.Exists(Path.Combine(d.FullName,"ForgeLine.sln"))) return d.FullName; throw new DirectoryNotFoundException(); }
}
