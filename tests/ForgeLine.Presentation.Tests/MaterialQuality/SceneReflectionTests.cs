using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.MaterialQuality;

[Collection("Native scene output")]
public sealed class SceneReflectionTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(.75f, true)]
    [InlineData(1, false)]
    public void TheRiverAndThePuddlesOfItsBanksMirrorAWall(float scale, bool river)
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey);
        TerrainWorld original = map.CreateTerrain(map.Battlefield);
        MapWater course = MapWater.Create(map.Battlefield, original)!;
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(map.Battlefield, original);
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Reflections", 640, 360));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false, scale));
        var camera = new RtsCamera(new() { InitialTarget = new(river ? 1536 : 1557, course.Level(960), 960), InitialDistance = 40 });
        // Its front faces the camera.
        Vector3 away = Vector3.Normalize((camera.Target - camera.Position) with { Y = 0 });
        var wall = new RenderInstance(new(7, 1), new(camera.Target + away * 9 + new Vector3(0, 5, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(away.X, away.Z)), new(8, 14, 2)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World);
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new(1), TimeSpan.FromMilliseconds(50), 1, new[] { wall }));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        int width = 0, height = 0;

        byte[] sky = Capture(false, out int none), scene = Capture(true, out int patches);
        Assert.Equal(0, none);
        Assert.True(patches > 0);
        int changed = 0, darker = 0, outside = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int at = (y * width + x) * 4, before = sky[at] + sky[at + 1] + sky[at + 2], after = scene[at] + scene[at + 1] + scene[at + 2];
            if (Math.Abs(before - after) <= 12) continue;
            changed++;
            if (after < before) darker++;
            // The reflection stands in front of the wall, which is as wide as an eighth of the picture.
            if (Math.Abs(x - width / 2) > width / 12 || y < height / 4 || y > height * 2 / 3) outside++;
        }
        Assert.True(changed > (river ? 1500 : 700), $"Only {changed} pixels mirror the wall.");
        Assert.True(darker > changed * .9f, $"{darker} of {changed} pixels became darker, as the wall is.");
        Assert.InRange(outside, 0, 20);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);

        byte[] Capture(bool reflections, out int patches)
        {
            graphics.ConfigureSceneReflections(reflections);
            Assert.Equal(reflections, graphics.SceneReflections);
            using var terrain = new TerrainRenderer(graphics, course.Ground, presentationProfile: profile) { DebugChunksEnabled = false };
            using var instances = new SimpleInstanceRenderer(graphics, null, vegetationMotion: false);
            using var particles = new ParticleVfxRenderer(graphics, null);
            using var water = new WaterRenderer(graphics, river ? course : null, SceneLightingSettings.Default, TerrainSurfaceDetailSettings.Default, false);
            (width, height) = (graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height);
            terrain.Prepare(camera, width, height);
            instances.Prepare(camera, world, new(width, height, 1, null, 0, 3));
            byte[] result = graphics.CaptureFrame(terrain.Background, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                terrain.Render(context, camera);
                instances.Render(context, camera, world, 1, 3, particles);
                bool open = terrain.RenderReflections(context, camera);
                open |= water.Render(context, camera, world, 3, open);
                if (open) context.EndParticlePass();
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            instances.Submit(); instances.Retire();
            patches = terrain.ReflectingPatches;
            return result;
        }
    }
}
