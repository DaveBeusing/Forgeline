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
        Assert.Equal([0, 1024, 1024, 1024], Enum.GetValues<RenderQuality>().Select(q => Resolve(new() { Quality = q }).Capacity));
        Assert.Equal([0, 4, 8, 8], Enum.GetValues<RenderQuality>().Select(q => Resolve(new() { Quality = q }).Shadows));
        Assert.False(Resolve(new() { Quality = RenderQuality.High, LocalLights = false }).Enabled);
        Assert.False(Resolve(new() { Quality = RenderQuality.High, Shadows = DirectionalShadowQuality.Disabled }).Enabled);
        static GraphicsLocalLightSettings Resolve(RenderQualitySettings settings) => settings.Resolve(true, false, 1920, 1080, 3).LocalLights;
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
    }

    [Fact]
    public void CalmVehiclesDriveWithLightsAtNight()
    {
        RenderInstance calm = Vehicle(open: true);
        Assert.Equal(1, Prepare([calm]).Count);
        Assert.Equal(0, Prepare([calm], SceneLightingSettings.Default).Count);
        Assert.Equal(0, Prepare([Vehicle(open: false)]).Count);
        Assert.Equal(0, Prepare([calm with { Visibility = RenderVisibilityMask.Debug }]).Count);
        Assert.Equal(0, Prepare([calm with { UnitFeature = calm.UnitFeature with { DamageState = UnitPresentationDamageState.Wreck } }]).Count);
        Assert.Equal(0, Prepare([calm with { UnitFeature = new(UnitIds.RifleSquad, UnitPresentationDamageState.Intact), MechanicalPose = default }]).Count);
        // The light goes along between two ticks and stays ahead of the bow.
        var submission = new LocalLightSubmission(new(48), Night);
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(Snapshot(1, calm));
        Assert.True(world.Update(buffer));
        buffer.Publish(Snapshot(2, calm with { Transform = calm.Transform with { Position = new(1, 0, 4) } }));
        Assert.True(world.Update(buffer));
        submission.Prepare(world, Camera(), 1920, 1080, .5f, 0, true);
        Assert.InRange(submission.Frame.Lights[0].Position.Z, 2 + 2.6f, 2 + 10);
        Assert.Equal(.5f, submission.Frame.Lights[0].Position.X, 3);

        static PresentationSnapshot Snapshot(ulong tick, RenderInstance instance) => new(new(tick), TimeSpan.FromMilliseconds(50), 1, [instance]);
        static RenderInstance Vehicle(bool open) => new(new EntityId(1, 1), new(Vector3.Zero, Quaternion.Identity, new(3, 2.4f, 5.2f)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            UnitFeature: new(UnitIds.ScoutVehicle, UnitPresentationDamageState.Intact),
            MechanicalPose: new MechanicalPose(true, 0, 0, 0, -1, 0, 0) { Vehicle = new(Vehicles.VehicleBody.AtRest(default, 1.2f) with { Hatch = open ? 1 : 0 }) });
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
            Assert.True(LocalLightSubmission.TryEffect(fire, 0, i * .05, false, out var light, out _));
            Assert.InRange(light.Color.X / Strength(fire, 0), .8f, 1);
        }
        static float Strength(RenderInstance x, float age) => LocalLightSubmission.TryEffect(x, age, 0, true, out var light, out _) ? light.Color.X : 0;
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
    [InlineData(3000, 1024)]
    public void CrowdedBattlesStayInsideEveryLimit(int fires, int capacity)
    {
        int side = (int)MathF.Ceiling(MathF.Sqrt(fires));
        var instances = Enumerable.Range(0, fires).Select(i => Effect((uint)i + 1, VfxEffectKind.PersistentFire,
            new(i % side * 5 - side * 2.5f, 0, i / side * 5 - side * 2.5f), true)).ToArray();
        GraphicsLocalLightFrame frame = Prepare(instances, capacity: capacity);
        Assert.InRange(frame.Count, 8, capacity);
        // The work of one pixel stays bounded: only so many lights reach a place.
        for (float z = -100; z <= 100; z += 9)
        for (float x = -100; x <= 100; x += 9)
            Assert.InRange(frame.Lights.ToArray().Count(l => Vector2.Distance(new(x, z), new(l.Position.X, l.Position.Z)) < l.Radius), 0, 24);
    }

    [Fact]
    public void FarLightsStandTogetherWithoutLosingBrightness()
    {
        // Two fires in one square and one alone. The camera moves away until they are only a few pixels high.
        RenderInstance[] fires = [Effect(1, VfxEffectKind.PersistentFire, new(4, 0, 4), true), Effect(2, VfxEffectKind.PersistentFire, new(24, 0, 20), true),
            Effect(3, VfxEffectKind.PersistentFire, new(-90, 0, 0), true)];
        Assert.Equal(3, Prepare(fires, distance: 300).Count);
        GraphicsLocalLightFrame far = Prepare(fires, distance: 1800);
        Assert.Equal(2, far.Count);
        GraphicsLocalLight alone = far.Lights.ToArray().Single(l => l.Position.X < -80), pair = far.Lights.ToArray().Single(l => l.Position.X > 0);
        Assert.Equal(new Vector2(-90, 0), new Vector2(alone.Position.X, alone.Position.Z));
        Assert.True(pair.Radius > alone.Radius);
        Assert.Equal(14, pair.Position.X, 2);
        float last = -1;
        for (float distance = 500; distance < 1500; distance *= 1.01f)
        {
            float light = 0;
            foreach (GraphicsLocalLight l in Prepare(fires, distance: distance).Lights) light += l.Color.X * l.Radius * l.Radius;
            if (last >= 0) Assert.InRange(light / last, .97f, 1.03f);
            last = light;
        }
    }

    [Fact]
    public void AGroupThatChangesDoesNotJump()
    {
        // While the camera moves back, the light at each place has to change in small steps.
        var fires = Enumerable.Range(0, 40).Select(i => Effect((uint)i + 1, i % 3 == 0 ? VfxEffectKind.DestructionPersistentFire : VfxEffectKind.PersistentFire,
            new(i * 37 % 200 - 100, 0, i * 53 % 160 - 80), true)).ToArray();
        float[]? before = null;
        for (float distance = 400; distance < 1500; distance *= 1.01f)
        {
            GraphicsLocalLight[] lights = Prepare(fires, distance: distance, capacity: 1024).Lights.ToArray();
            float[] now = [.. Enumerable.Range(0, 100).Select(i => lights.Sum(l => At(l, new(i % 10 * 20 - 100, 0, i / 10 * 16 - 80))))];
            if (before is not null) for (int i = 0; i < now.Length; i++) Assert.InRange(MathF.Abs(now[i] - before[i]), 0, .5f);
            before = now;
        }
        static float At(GraphicsLocalLight light, Vector3 place)
        {
            float share = Vector3.DistanceSquared(light.Position, place) / (light.Radius * light.Radius), window = MathF.Max(0, 1 - share * share);
            return light.Color.X * window * window / (1 + 16 * share);
        }
    }

    [Fact]
    public void OnlyTheMostImportantLastingLightsCastShadowsAndOnlyInTheDark()
    {
        var fires = Enumerable.Range(0, 12).Select(i => Effect((uint)i + 1, VfxEffectKind.PersistentFire, new(i % 4 * 30 - 45, 0, i / 4 * 30 - 30), true)).ToArray();
        RenderInstance house = Building(BuildingIds.Barracks, BuildingPresentationState.Unpowered) with { Transform = new(new(-30, 6, -15), Quaternion.Identity, new(12, 12, 12)) };
        GraphicsLocalLightFrame frame = Prepare([.. fires, house], shadows: 4);
        Assert.Equal(12, frame.Count);
        Assert.InRange(frame.ShadowCount, 1, 4);
        Assert.Equal(frame.ShadowCount, frame.Lights.ToArray().Count(l => l.Shadow > 0));
        Assert.Equal(0, Prepare([.. fires, house], SceneLightingSettings.Default, shadows: 4).ShadowCount);
        Assert.Equal(0, Prepare([.. fires, house]).ShadowCount);
        // A muzzle flash is gone before anybody could look at its shadow.
        Assert.Equal(0, Prepare([Effect(1, VfxEffectKind.MuzzleTankCannon, new(-45, 1, -15), false), house], shadows: 4).ShadowCount);
        Assert.Equal(1, Prepare([Effect(1, VfxEffectKind.PersistentFire, new(-45, 1, -15), true), house], shadows: 4).ShadowCount);
        // What the player does not see throws no shadow either, and the wreck around a fire does not swallow it.
        Assert.Equal(0, Prepare([Effect(1, VfxEffectKind.PersistentFire, new(-45, 1, -15), true), house with { Visibility = RenderVisibilityMask.Debug }], shadows: 4).ShadowCount);
        Assert.Equal(0, Prepare([Effect(1, VfxEffectKind.PersistentFire, new(-30, 1, -15), true), house], shadows: 4).ShadowCount);
    }

    [Fact]
    public void AShadowThatLosesItsPlaceFadesOut()
    {
        RenderInstance house = Building(BuildingIds.Barracks, BuildingPresentationState.Unpowered) with { Transform = new(new(0, 6, 0), Quaternion.Identity, new(8, 12, 8)) };
        RenderInstance[] fires = [Effect(1, VfxEffectKind.PersistentFire, new(-9, 0, 0), true), Effect(2, VfxEffectKind.PersistentFire, new(9, 0, 0), true)];
        // The camera moves over from one fire to the other, and there is room for one shadow only.
        float[]? before = null;
        for (float x = -120; x <= 120; x += .25f)
        {
            // A light that comes into the picture may bring its shadow along.
            float[] now = [-1, -1];
            foreach (GraphicsLocalLight light in Prepare([.. fires, house], shadows: 1, distance: 60, target: new(x, 0, 0)).Lights)
                now[light.Position.X < 0 ? 0 : 1] = light.Shadow > 0 ? light.Shadow - (MathF.Ceiling(light.Shadow) - 1) : 0;
            Assert.False(now[0] > 0 && now[1] > 0);
            if (before is not null) for (int i = 0; i < 2; i++) if (now[i] >= 0 && before[i] >= 0) Assert.InRange(MathF.Abs(now[i] - before[i]), 0, .2f);
            before = now;
        }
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
        var submission = new LocalLightSubmission(new(1024, 8), Night);
        var world = World(Enumerable.Range(0, 1500).Select(i => Effect((uint)i + 1, VfxEffectKind.PersistentFire, new(i % 40 * 9 - 180, 0, i / 40 * 9), true))
            .Append(Building(BuildingIds.Barracks, BuildingPresentationState.Operational)).ToArray());
        var camera = Camera(500);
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

    private static GraphicsLocalLightFrame Prepare(RenderInstance[] instances, SceneLightingSettings? lighting = null, int capacity = 48, float distance = 160, int shadows = 0, Vector3 target = default)
    {
        var submission = new LocalLightSubmission(new(capacity, shadows), lighting ?? Night);
        submission.Prepare(World(instances), Camera(distance, target), 1920, 1080, 0, 0, true);
        return submission.Frame;
    }

    private static RtsCamera Camera(float distance = 160, Vector3 target = default) => new(new() { InitialTarget = target, InitialDistance = distance, MaximumDistance = 2000 });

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
