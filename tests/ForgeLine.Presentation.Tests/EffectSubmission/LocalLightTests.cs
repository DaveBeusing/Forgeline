using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.EffectSubmission;

[Collection("Native scene output")]
public sealed class LocalLightTests
{
    private static readonly SceneLightingSettings Night = SceneLightingSettings.Default with { DirectionalIntensity = .3f, AmbientIntensity = .1f };

    [Fact]
    public void QualityProfilesBoundTheLightsAndNeedShadows()
    {
        Assert.Equal([0, 48, 96, 128], Enum.GetValues<RenderQuality>().Select(q => Resolve(new() { Quality = q })));
        Assert.Equal(0, Resolve(new() { Quality = RenderQuality.High, LocalLights = false }));
        Assert.Equal(0, Resolve(new() { Quality = RenderQuality.High, Shadows = DirectionalShadowQuality.Disabled }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsLocalLightSettings(129).Validate());
        static int Resolve(RenderQualitySettings settings) => settings.Resolve(true, false, 1920, 1080, 3).LocalLights.Capacity;
    }

    [Fact]
    public void OnlyVisibleSourcesGiveLight()
    {
        RenderInstance fire = Effect(1, VfxEffectKind.PersistentFire, Vector3.Zero, true);
        Assert.Equal(1, Prepare([fire]).Count);
        Assert.Equal(0, Prepare([fire with { Visibility = RenderVisibilityMask.Debug }]).Count);
        Assert.Equal(0, Prepare([Effect(1, VfxEffectKind.PersistentHeavySmoke, Vector3.Zero, true)]).Count);
        // Nothing remains of a fire that the next snapshot no longer shows.
        var submission = new LocalLightSubmission(new(48), Night);
        submission.Prepare(World([fire]), Camera(), 1920, 1080, 0, 0, true);
        submission.Prepare(World([]), Camera(), 1920, 1080, 0, 0, true);
        Assert.Equal(0, submission.Frame.Count);
        Assert.All(submission.Frame.Cells.ToArray(), x => Assert.Equal(0, x));
    }

    [Fact]
    public void BurstsFadeAndWreckFiresBurnDown()
    {
        RenderInstance blast = Effect(1, VfxEffectKind.ExplosionMedium, Vector3.Zero, false);
        Assert.True(Strength(blast, 0) > Strength(blast, .2f));
        Assert.True(Strength(blast, .2f) > Strength(blast, .4f));
        Assert.Equal(0, Strength(blast, .6f));
        RenderInstance fire = Effect(1, VfxEffectKind.DestructionPersistentFire, Vector3.Zero, true);
        Assert.Equal(Strength(fire, 0), Strength(fire, 15));
        Assert.InRange(Strength(fire, 29.9f), 0, .01f);
        for (int i = 0; i < 200; i++)
        {
            Assert.True(LocalLightSubmission.TryEffect(fire, 0, i * .05, false, out var light));
            Assert.InRange(light.Color.X / Strength(fire, 0), .8f, 1);
        }
        static float Strength(RenderInstance x, float age) => LocalLightSubmission.TryEffect(x, age, 0, true, out var light) ? light.Color.X : 0;
    }

    [Fact]
    public void LampsAreOnlyLitAtNightAndOnlyWithPower()
    {
        Assert.Equal(0, LocalLightSubmission.LampStrength(SceneLightingSettings.Default));
        Assert.Equal(1, LocalLightSubmission.LampStrength(Night));
        Assert.Equal(1, Prepare([Building(BuildingIds.Barracks, BuildingPresentationState.Operational)]).Count);
        Assert.Equal(0, Prepare([Building(BuildingIds.Barracks, BuildingPresentationState.Unpowered)]).Count);
        Assert.Equal(0, Prepare([Building(BuildingIds.Barracks, BuildingPresentationState.Destroyed)]).Count);
        Assert.Equal(0, Prepare([Building(BuildingIds.Barracks, BuildingPresentationState.Operational)], SceneLightingSettings.Default).Count);
        Assert.Equal(1, Prepare([Building(BuildingIds.Smelter, BuildingPresentationState.Operational)], SceneLightingSettings.Default).Count);
        Assert.Equal(0, Prepare([Building(BuildingIds.Smelter, BuildingPresentationState.Idle)], SceneLightingSettings.Default).Count);
    }

    [Theory]
    [InlineData(60, 48)]
    [InlineData(900, 48)]
    [InlineData(900, 128)]
    public void CrowdedBattlesStayInsideEveryLimit(int fires, int capacity)
    {
        var instances = Enumerable.Range(0, fires).Select(i => Effect((uint)i + 1, VfxEffectKind.PersistentFire,
            new(i % 30 * 7 - 100, 0, i / 30 * 7 - 100), true)).ToArray();
        GraphicsLocalLightFrame frame = Prepare(instances, capacity: capacity);
        Assert.InRange(frame.Count, 8, capacity);
        // Every light stands in all the cells that it touches, so no cell edge can cut it.
        for (int i = 0; i < frame.Count; i++)
        for (int z = 0; z < 32; z++)
        for (int x = 0; x < 32; x++)
            Assert.Equal(frame.Touches(frame.Lights[i], x, z), frame.Cells.Slice((z * 32 + x) * 8, 8).Contains((byte)(i + 1)));
    }

    [Fact]
    public void LightThatLosesItsPlaceFadesInsteadOfPopping()
    {
        // One fire moves away from the camera while the budget is full.
        var others = Enumerable.Range(0, 12).Select(i => Effect((uint)i + 2, VfxEffectKind.PersistentFire, new(i * 60 - 330, 0, 120), true)).ToArray();
        float last = -1;
        int seen = 0;
        for (int step = 0; step < 400; step++)
        {
            var moving = Effect(1, VfxEffectKind.PersistentFire, new(0, 0, -200 + step * 2), true);
            GraphicsLocalLightFrame frame = Prepare([moving, .. others], capacity: 4, distance: 420);
            float strength = 0;
            foreach (var light in frame.Lights) if (MathF.Abs(light.Position.Z - moving.Transform.Position.Z) < .01f && light.Position.X == 0) strength = light.Color.X;
            if (last >= 0) Assert.InRange(MathF.Abs(strength - last), 0, 2.5f);
            if (strength > 0) seen++;
            last = strength;
        }
        Assert.InRange(seen, 1, 400);
    }

    [Fact]
    public void WarmedPreparationDoesNotAllocate()
    {
        var submission = new LocalLightSubmission(new(48), Night);
        var world = World(Enumerable.Range(0, 200).Select(i => Effect((uint)i + 1, VfxEffectKind.PersistentFire, new(i % 20 * 9 - 90, 0, i / 20 * 9), true)).ToArray());
        var camera = Camera();
        for (int i = 0; i < 40; i++) submission.Prepare(world, camera, 1920, 1080, 0, i, false);
        long allocated = long.MaxValue;
        // Another thread can trigger a collection that charges its rounding to this one, so take the best of a few.
        for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) submission.Prepare(world, camera, 1920, 1080, 0, i, false);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void FireLightsTheGroundAroundItAndNothingElseChanges()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Local Light Test", 320, 200));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
        Assert.Throws<NotSupportedException>(() => graphics.ConfigureLocalLights(new(48)));
        graphics.ConfigureSceneOutput(new(true, 1.15f, true));
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        var terrain = DevelopmentTerrainFactory.CreateRepresentativeWorld(chunkRadius: 1);
        Assert.True(terrain.TrySampleHeight(0, 0, out float height));
        var camera = new RtsCamera(new RtsCameraSettings { InitialTarget = new(0, height, 0), InitialDistance = 120, MaximumDistance = 2000 });
        RenderInstance fire = Effect(1, VfxEffectKind.PersistentFire, new(0, height + 1, 0), true);
        byte[] off = Capture(0, [fire]);
        byte[] dark = Capture(48, []);
        byte[] lit = Capture(48, [fire]);
        Assert.Equal(off, dark);
        Assert.Equal(1, graphics.Diagnostics.LocalLights.SubmittedLights);
        int center = (100 * 320 + 160) * 4, corner = (4 * 320 + 4) * 4;
        Assert.True(lit[center] + lit[center + 1] + lit[center + 2] > dark[center] + dark[center + 1] + dark[center + 2] + 30);
        Assert.Equal(dark[corner..(corner + 4)], lit[corner..(corner + 4)]);
        // The frame after the fire must not keep its light.
        Assert.Equal(dark, Capture(48, []));

        byte[] Capture(int capacity, RenderInstance[] instances)
        {
            graphics.WaitForIdle();
            graphics.ConfigureLocalLights(new(capacity));
            var lighting = Night;
            using var ground = new TerrainRenderer(graphics, terrain, lighting: lighting) { DebugChunksEnabled = false };
            var lights = new LocalLightRenderer(graphics, lighting) { Steady = true };
            var world = World(instances);
            var shadow = DirectionalShadowProjection.Create(camera.CaptureState(), lighting, graphics.DirectionalShadows)[0];
            ground.Prepare(camera, 320, 200, shadow);
            void Draw(IGraphicsCommandContext context)
            {
                context.BeginDirectionalShadowPass(shadow);
                context.EndDirectionalShadowPass();
                lights.Render(context, world, camera, 0, 0);
                ground.Render(context, camera);
                context.BeginPass(GraphicsFramePass.Overlay);
            }
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, Draw);
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, Draw);
        }
    }

    private static GraphicsLocalLightFrame Prepare(RenderInstance[] instances, SceneLightingSettings? lighting = null, int capacity = 48, float distance = 160)
    {
        var submission = new LocalLightSubmission(new(capacity), lighting ?? Night);
        submission.Prepare(World(instances), Camera(distance), 1920, 1080, 0, 0, true);
        return submission.Frame;
    }

    private static RtsCamera Camera(float distance = 160) => new(new() { InitialTarget = Vector3.Zero, InitialDistance = distance, MaximumDistance = 2000 });

    private static RenderWorld World(RenderInstance[] instances)
    {
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new SimulationTick(100), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        return world;
    }

    private static RenderInstance Building(BuildingId id, BuildingPresentationState state) => new(new EntityId(1, 1),
        new(new(0, 6, 0), Quaternion.Identity, new(20, 12, 20)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
        BuildingFeature: new(id, state));

    private static RenderInstance Effect(uint id, VfxEffectKind kind, Vector3 position, bool continuous) => new(new EntityId(id, 1),
        new(position, Quaternion.Identity, VfxPresentationCatalog.Get(kind).BaseScale), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
        VfxFeature: new(kind, id, 1, continuous));
}
