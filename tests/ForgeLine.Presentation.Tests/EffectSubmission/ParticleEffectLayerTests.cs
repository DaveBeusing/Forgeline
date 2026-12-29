using System.Numerics;
using System.Text.Json;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.EffectSubmission;

public sealed class ParticleEffectLayerTests
{
    private static readonly VfxEffectKind[] Classes =
    [
        VfxEffectKind.ImpactDirt, VfxEffectKind.ExplosionSmall, VfxEffectKind.ExplosionMedium,
        VfxEffectKind.ExplosionVehicle, VfxEffectKind.ExplosionBuilding
    ];

    [Fact]
    public void EveryLayerStaysInsideTheParticleContract()
    {
        foreach (var definition in ParticleEffectDefinitions.All.Where(x => x.Supported))
        {
            Assert.InRange(definition.Layers.Length, 1, 9);
            Assert.Equal(0, definition.Layers[0].Tier);
            foreach (ParticleLayer layer in definition.Layers)
            {
                layer.Descriptor.Validate();
                Assert.InRange(layer.Tier, 0, 2);
                Assert.True(definition.EndSeconds >= layer.EndSeconds);
                Assert.True(definition.Reach >= layer.ReachMeters);
                for (int i = 0; i < 32; i++)
                {
                    Vector3 velocity = ParticleEffectSubmissionTests.Velocity(layer, i * .3f, .3f + i / 31f * .7f, Quaternion.Identity);
                    Assert.True(velocity.Length() * layer.Descriptor.LifetimeSeconds <= layer.ReachMeters + .001f);
                }
            }
        }
    }

    [Fact]
    public void FiveSizeClassesGrowInWidthAndDuration()
    {
        float lastSize = 0, lastEnd = 0;
        foreach (VfxEffectKind kind in Classes)
        {
            var definition = ParticleEffectDefinitions.All[(int)kind];
            float size = definition.Layers.Where(x => x.Descriptor.Visual is not ParticleVisualKind.GroundShadow)
                .Max(x => x.Descriptor.RadiusMeters);
            Assert.True(size > lastSize * 1.2f, kind.ToString());
            Assert.True(definition.EndSeconds > lastEnd, kind.ToString());
            (lastSize, lastEnd) = (size, definition.EndSeconds);
        }
        // Artillery throws earth, a vehicle burns: the two differ in kind and not only in size.
        Assert.Equal(ParticleVisualKind.Dust, Dominant(VfxEffectKind.ExplosionMedium));
        Assert.Equal(ParticleVisualKind.Explosion, Dominant(VfxEffectKind.ExplosionVehicle));

        static ParticleVisualKind Dominant(VfxEffectKind kind) => ParticleEffectDefinitions.All[(int)kind].Layers
            .Where(x => x.Tier == 0).MaxBy(x => x.Descriptor.Count * x.Descriptor.RadiusMeters * x.Descriptor.RadiusMeters).Descriptor.Visual;
    }

    [Fact]
    public void ExplosionStartsWithTheFlashAndEndsWithSmoke()
    {
        var submission = ParticleEffectSubmissionTests.Create(ParticleQuality.High);
        RenderInstance effect = ParticleEffectSubmissionTests.Effect(1, VfxEffectKind.ExplosionVehicle);
        var world = ParticleEffectSubmissionTests.World([effect]);
        var camera = ParticleEffectSubmissionTests.Camera();
        submission.Prepare(world, camera, 1280, 720, 0, false);
        Assert.Contains(Visuals(submission), x => x == ParticleVisualKind.Flash);
        Assert.DoesNotContain(Visuals(submission), x => x == ParticleVisualKind.Smoke);
        for (int i = 0; i < 10; i++) submission.Prepare(world, camera, 1280, 720, .1, false);
        int early = Visuals(submission).Count(x => x == ParticleVisualKind.Smoke);
        Assert.DoesNotContain(Visuals(submission), x => x == ParticleVisualKind.Flash);
        Assert.Contains(Visuals(submission), x => x == ParticleVisualKind.Explosion);
        for (int i = 0; i < 30; i++) submission.Prepare(world, camera, 1280, 720, .1, false);
        Assert.True(Visuals(submission).Count(x => x == ParticleVisualKind.Smoke) > early && early > 0);
        Assert.DoesNotContain(Visuals(submission), x => x == ParticleVisualKind.Explosion);
        for (int i = 0; i < 100; i++) submission.Prepare(world, camera, 1280, 720, .1, false);
        Assert.Empty(submission.Particles.ToArray());
    }

    [Fact]
    public void CrowdedBattleKeepsEveryFireballBeforeAnyDetail()
    {
        var submission = ParticleEffectSubmissionTests.Create(ParticleQuality.Low);
        RenderInstance[] effects = Enumerable.Range(1, 60)
            .Select(i => ParticleEffectSubmissionTests.Effect((uint)i, VfxEffectKind.ExplosionVehicle, position: new(i - 30, 0, 0))).ToArray();
        var world = ParticleEffectSubmissionTests.World(effects);
        for (int i = 0; i < 12; i++) submission.Prepare(world, ParticleEffectSubmissionTests.Camera(280), 1280, 720, i == 0 ? 0 : .1, false);
        Assert.Equal(60, submission.Diagnostics.ActiveEmitters);
        Assert.Equal(0, submission.Diagnostics.SuppressedEffects);
        // Fewer clouds stand for all of them, but no fireball is missing.
        Assert.InRange(Visuals(submission).Count(x => x == ParticleVisualKind.Explosion), 60, 60 * 4);
        Assert.Equal(0UL, submission.Diagnostics.DroppedParticles);
    }

    [Fact]
    public void FewerCloudsStandForAsManyAndTheirNumberGrowsBackSlowly()
    {
        var submission = ParticleEffectSubmissionTests.Create(ParticleQuality.Medium);
        RenderInstance[] clouds = [.. Enumerable.Range(1, 60).Select(i =>
            ParticleEffectSubmissionTests.Effect((uint)i, VfxEffectKind.SmokeScreen, true, new(i % 10 * 3 - 15, 0, i / 10 * 3 - 9)) with
                { Transform = new(new(i % 10 * 3 - 15, 0, i / 10 * 3 - 9), Quaternion.Identity, new(10)) })];
        var camera = ParticleEffectSubmissionTests.Camera(40);
        for (int i = 0; i < 20; i++) submission.Prepare(ParticleEffectSubmissionTests.World(clouds), camera, 1280, 720, .1, false);
        float crowded = submission.Diagnostics.SmokeShare;
        Assert.InRange(crowded, .01f, .8f);
        foreach (ref readonly ParticleBatch batch in submission.Batches)
        {
            if (batch.Layers == 0) continue;
            Assert.Equal(batch.Count, batch.Layers * batch.Kept, .01f);
            (int stride, int count) = (batch.Stride, batch.Count);
            Assert.Equal(count, Enumerable.Range(0, count).Select(i => i * stride % count).Distinct().Count());
        }
        // The other clouds are gone, and what is left must not change at once.
        var few = ParticleEffectSubmissionTests.World(clouds[..1]);
        float last = crowded;
        for (int i = 0; i < 120; i++)
        {
            submission.Prepare(few, camera, 1280, 720, 1 / 60.0, false);
            Assert.InRange(submission.Diagnostics.SmokeShare, last, last + .1f);
            last = submission.Diagnostics.SmokeShare;
        }
        Assert.InRange(last, .99f, 1);
    }

    [Fact]
    public void EarthTakesTheGroundColorAndLargeCloudsDarkenTheSlope()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        SceneLightingSettings lighting = SceneLightingSettings.Default;
        var ground = new ParticleGround(terrain, TerrainPresentationProfile.CreateCentralDivide(), lighting);
        Vector3 position = new(1536, 0, 1536);
        Assert.True(ground.TrySample(position, out ParticleGroundSample sample));
        position.Y = sample.Height + 1;
        bool[] available = Enumerable.Repeat(true, ParticleEffectDefinitions.All.Length).ToArray();
        var submission = new ParticleEffectSubmission(new(ParticleQuality.High), available, ground, lighting.DirectionToLight);
        var camera = new RtsCamera(new() { InitialTarget = position, InitialDistance = 420 });
        var world = ParticleEffectSubmissionTests.World([ParticleEffectSubmissionTests.Effect(1, VfxEffectKind.ExplosionMedium, position: position)]);
        for (int i = 0; i < 5; i++) submission.Prepare(world, camera, 1280, 720, .1, false);

        GraphicsParticle[] earth = submission.Particles.ToArray().Where(x => ParticlePicture.TryRead(x.Shape.Z, out var picture) && picture.StandsOnGround && VisualOf(x.Shape.Z) == ParticleVisualKind.Dust).ToArray();
        Assert.NotEmpty(earth);
        ParticleLayer layer = ParticleEffectDefinitions.All[(int)VfxEffectKind.ExplosionMedium].Layers
            .First(x => x.Descriptor.Visual == ParticleVisualKind.Dust && x.Tier == 0);
        Assert.All(earth, x => Assert.Equal(new Vector4(sample.Color * layer.GroundGain, layer.Tint.W), x.Color));

        GraphicsParticle shadow = Assert.Single(submission.Particles.ToArray(), x => x.Shape.Z == (float)ParticleVisualKind.GroundShadow);
        Assert.Equal(sample.Normal, new Vector3(shadow.VelocityLife.X, shadow.VelocityLife.Y, shadow.VelocityLife.Z));
        // It lies on the ground, on the side that faces away from the sun, and draws before the cloud.
        Assert.InRange(shadow.OriginAge.Y, sample.Height - 6, sample.Height + 6);
        Assert.True((shadow.OriginAge.X - position.X) * lighting.DirectionToLight.X < 0);
        Assert.True((shadow.OriginAge.Z - position.Z) * lighting.DirectionToLight.Z < 0);
        Assert.Equal(Vector3.Zero, new Vector3(shadow.Color.X, shadow.Color.Y, shadow.Color.Z));
    }

    [Fact]
    public void BurstsStayPublishedUntilTheirLastLayerEnds()
    {
        var pool = new VfxEffectPool();
        Assert.True(pool.TrySpawn(VfxEffectKind.ExplosionBuilding, new(Vector3.Zero, Quaternion.Identity, Vector3.One), new(1)));
        float end = ParticleEffectDefinitions.All[(int)VfxEffectKind.ExplosionBuilding].EndSeconds;
        Assert.True((pool.Slots[0].ExpiresAtTick.Value - 1) * .05f >= end);

        // Without particles the mesh keeps its own short life instead of standing in the smoke.
        var meshes = ParticleEffectSubmissionTests.Create(ParticleQuality.Disabled);
        RenderInstance effect = ParticleEffectSubmissionTests.Effect(1, VfxEffectKind.ExplosionBuilding) with
        { VfxFeature = new(VfxEffectKind.ExplosionBuilding, 1, 1, false, 1) };
        meshes.Prepare(ParticleEffectSubmissionTests.World([effect], tick: 5), ParticleEffectSubmissionTests.Camera(), 1280, 720, 0, false);
        Assert.False(meshes.Replaces(effect));
        meshes.Prepare(ParticleEffectSubmissionTests.World([effect], tick: 40), ParticleEffectSubmissionTests.Camera(), 1280, 720, 0, false);
        Assert.True(meshes.Replaces(effect));
        Assert.Equal(0, meshes.Diagnostics.FallbackEffects);
    }

    private static ParticleVisualKind[] Visuals(ParticleEffectSubmission submission) =>
        submission.Particles.ToArray().Select(x => VisualOf(x.Shape.Z)).ToArray();

    /// <summary>What a drawn particle shows, whether it is drawn by formula or plays the sheet.</summary>
    internal static ParticleVisualKind VisualOf(float kind) => ParticlePicture.TryRead(kind, out ParticlePicture picture)
        ? ExplosionSheet.Clips.Last(clip => clip.FirstFrame <= picture.FirstFrame) switch
        {
            var clip when clip == ExplosionSheet.Fireball => ParticleVisualKind.Explosion,
            var clip when clip == ExplosionSheet.Smoke => ParticleVisualKind.Smoke,
            var clip when clip == ExplosionSheet.Sparks => ParticleVisualKind.Spark,
            var clip when clip == ExplosionSheet.Debris => ParticleVisualKind.Debris,
            _ => ParticleVisualKind.Dust
        }
        : (ParticleVisualKind)(int)kind;

    [Fact]
    public void ThreeEqualExplosionsNextToEachOtherLookDifferent()
    {
        foreach (VfxEffectKind kind in Classes.Skip(1).Append(VfxEffectKind.ExplosionAmmunitionSecondary))
        for (uint start = 1; start < 200; start += 3)
        {
            var submission = ParticleEffectSubmissionTests.Create(ParticleQuality.High);
            RenderInstance[] effects = [.. Enumerable.Range(0, 3).Select(i => ParticleEffectSubmissionTests.Effect(start + (uint)i, kind, position: new(i * 12 - 12, 0, 0)))];
            var world = ParticleEffectSubmissionTests.World(effects);
            for (int i = 0; i < 4; i++) submission.Prepare(world, ParticleEffectSubmissionTests.Camera(), 1280, 720, .1, false);
            // The large clouds decide how an explosion looks: which picture, turned how far, mirrored or not.
            string[] looks = [.. effects.Select(effect => string.Join(' ', submission.Particles.ToArray()
                .Where(x => ParticlePicture.TryRead(x.Shape.Z, out var picture) && picture.StandsOnGround && Math.Abs(x.OriginAge.X - effect.Transform.Position.X) < .01f)
                .Select(x => (x.Shape.Z, MathF.Round(x.Shape.W * 20))).Order()))];
            Assert.All(looks, x => Assert.NotEmpty(x));
            Assert.Equal(3, looks.Distinct().Count());
        }
    }

    [Fact]
    public void LowShowsTheSameExplosionWithFewerLayers()
    {
        RenderInstance effect = ParticleEffectSubmissionTests.Effect(1, VfxEffectKind.ExplosionMedium);
        ParticleVisualKind[] low = Early(ParticleQuality.Low), high = Early(ParticleQuality.High);
        Assert.True(low.Length < high.Length);
        Assert.Equal(high.Distinct().Order(), low.Distinct().Order());
        Assert.All(ParticleEffectDefinitions.All.Where(x => x.Supported), x => Assert.False(x.Layers[0].Extra));

        ParticleVisualKind[] Early(ParticleQuality quality)
        {
            var submission = ParticleEffectSubmissionTests.Create(quality);
            for (int i = 0; i < 3; i++) submission.Prepare(ParticleEffectSubmissionTests.World([effect]), ParticleEffectSubmissionTests.Camera(), 1280, 720, i == 0 ? 0 : .05, false);
            return Visuals(submission);
        }
    }

    [Fact]
    public void DustFollowsThePathOfItsClod()
    {
        ParticleLayer[] layers = ParticleEffectDefinitions.All[(int)VfxEffectKind.ExplosionMedium].Layers;
        ParticleLayer trail = Assert.Single(layers, x => x.Trail > 0), clods = Assert.Single(layers, x => x.Descriptor.Visual == ParticleVisualKind.Debris);
        Assert.Equal(clods.Descriptor.Count, trail.Descriptor.Count / trail.Trail);
        Assert.Equal((clods.Descriptor.SpeedMetersPerSecond, clods.Descriptor.Gravity, clods.Rise, clods.Drag, clods.Descriptor.LifetimeSeconds),
            (trail.Descriptor.SpeedMetersPerSecond, trail.Descriptor.Gravity, trail.Rise, trail.Drag, trail.Descriptor.LifetimeSeconds));
        Assert.True(trail.TrailSeconds > 0);
    }

    [Fact]
    public void SheetMatchesTheRecipeAndItsExports()
    {
        string root = Path.Combine(FindRepository(), "assets", "source", "vfx", "authoring");
        using JsonDocument recipe = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "explosions.sheet.json")));
        using JsonDocument exports = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "explosions.exports.json")));
        int frame = 0;
        foreach (var group in recipe.RootElement.GetProperty("clips").EnumerateArray().GroupBy(x => x.GetProperty("kind").GetString()))
        {
            SheetClip clip = Assert.Single(ExplosionSheet.Clips, x => x.Kind == group.Key);
            int count = recipe.RootElement.GetProperty("defaults").GetProperty(clip.Kind).GetProperty("frames").GetInt32();
            Assert.Equal((frame, count, group.Count()), (clip.FirstFrame, clip.FrameCount, clip.Variants));
            for (int i = 0; i < clip.Variants; i++)
            {
                Assert.True(ParticlePicture.TryRead(clip.KindOf(i), out ParticlePicture picture));
                Assert.Equal(new(frame + i * count, count, clip.Lies, clip.Stands), picture);
            }
            frame += count * clip.Variants;
        }
        Assert.Equal(ParticlePicture.SheetColumns * ParticlePicture.SheetColumns, frame);
        Assert.Equal(ParticlePicture.SheetColumns, recipe.RootElement.GetProperty("columns").GetInt32());
        Assert.Equal(exports.RootElement.GetProperty("fireBrightness").EnumerateArray().Select(x => x.GetSingle()), ExplosionSheet.FireBrightness);
    }

    [Fact]
    public void CameraShakesNearVisibleExplosionsAndComesToRest()
    {
        var camera = new RtsCamera(new() { InitialTarget = Vector3.Zero, InitialDistance = 120 });
        RenderInstance effect = ParticleEffectSubmissionTests.Effect(1, VfxEffectKind.ExplosionBuilding) with
        { VfxFeature = new(VfxEffectKind.ExplosionBuilding, 1, 1, false, 100) };
        float strongest = Enumerable.Range(101, 8).Max(tick => Shake(effect, (ulong)tick));
        Assert.InRange(strongest, .05f, camera.Distance * CameraShake.MaximumShare * 1.5f);
        Assert.Equal(0, Shake(effect, 140));
        // Hidden events, distant ones and lasting fires leave the picture alone.
        Assert.Equal(0, Enumerable.Range(101, 8).Max(tick => Shake(effect with { Visibility = RenderVisibilityMask.Debug }, (ulong)tick)));
        Assert.Equal(0, Enumerable.Range(101, 8).Max(tick => Shake(effect with { Transform = effect.Transform with { Position = new(400, 0, 0) } }, (ulong)tick)));
        Vector3 before = camera.Target;
        camera.Shake = Vector3.UnitX;
        Assert.Equal(before, camera.Target);

        float Shake(RenderInstance instance, ulong tick) => CameraShake.Offset(ParticleEffectSubmissionTests.World([instance], tick: tick), camera, 0).Length();
    }

    private static string FindRepository()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "ForgeLine.sln"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException();
    }
}
