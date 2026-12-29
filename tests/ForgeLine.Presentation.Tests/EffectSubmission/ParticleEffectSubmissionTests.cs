using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests.EffectSubmission;

public sealed class ParticleEffectSubmissionTests
{
    [Fact]
    public void OverlappingEmittersStayInBatchesAsTheirParticlesMove()
    {
        var source = World([
            Effect(1, VfxEffectKind.MuzzleTankCannon, position: new(0, 0, -.1f)),
            Effect(2, VfxEffectKind.MuzzleTankCannon, position: new(0, 0, .1f))]);
        var submission = Create();
        var camera = Camera(120);
        submission.Prepare(source, camera, 1280, 720, 0, false);
        submission.Prepare(source, camera, 1280, 720, .1, false);
        GraphicsParticle[] particles = submission.Particles.ToArray();
        Assert.Equal(20, particles.Length);
        Assert.Equal(16, particles.Count(particle => particle.Shape.Z == (float)ParticleVisualKind.Muzzle));
        Assert.Equal(4, particles.Count(particle => particle.Shape.Z == (float)ParticleVisualKind.Smoke));
        Assert.All(particles[..10], particle => Assert.Equal(particles[0].OriginAge.Z, particle.OriginAge.Z));
        Assert.All(particles[10..], particle => Assert.Equal(particles[10].OriginAge.Z, particle.OriginAge.Z));
        Assert.NotEqual(particles[0].OriginAge.Z, particles[10].OriginAge.Z);
    }

    [Fact]
    public void CopiedProjectileTrailHasBoundedGeometryFadesAndLosesAuthorizationImmediately()
    {
        RenderInstance effect = Effect(42, VfxEffectKind.ProjectileSmokeTrail) with
            { Transform = new(Vector3.Zero, Quaternion.Identity, new(.18f, .18f, 12)) };
        var submission = Create();
        var camera = Camera();
        var world = World([effect]);
        submission.Prepare(world, camera, 1280, 720, .1, false);
        GraphicsParticle ribbon = Assert.Single(submission.Particles.ToArray());
        Assert.Equal((float)ParticleVisualKind.Ribbon, ribbon.Shape.Z);
        Assert.Equal(12, new Vector3(ribbon.VelocityLife.X, ribbon.VelocityLife.Y, ribbon.VelocityLife.Z).Length(), 4);
        Assert.Equal(3, ribbon.VelocityLife.W);
        submission.Prepare(world, camera, 1280, 720, 1, true);
        Assert.Equal(ribbon, Assert.Single(submission.Particles.ToArray()));
        submission.Prepare(World([effect with { Visibility = RenderVisibilityMask.Debug }]), camera, 1280, 720, .1, false);
        Assert.Empty(submission.Particles.ToArray());
        Assert.Equal(0, submission.RetainedEmitterCount);

        submission = Create();
        for (int frame = 0; frame < 32; frame++) submission.Prepare(world, camera, 1280, 720, .1, false);
        Assert.Empty(submission.Particles.ToArray());
    }

    [Fact]
    public void OffscreenSourcesCannotExcludeALaterVisibleEventAtTheOldEmitterBoundary()
    {
        RenderInstance[] effects = Enumerable.Range(1, 2048)
            .Select(i => Effect((uint)i, VfxEffectKind.PersistentHeavySmoke, true, new(1000000, 0, 1000000)))
            .Append(Effect(4095, VfxEffectKind.MuzzleTankCannon)).ToArray();
        var submission = Create();
        submission.Prepare(World(effects), Camera(), 1280, 720, .1, false);
        Assert.Equal(8, submission.Diagnostics.ByType.Muzzle);
        Assert.Equal(1, submission.Diagnostics.ActiveEmitters);
        Assert.Equal(1, submission.RetainedEmitterCount);
        Assert.Equal(0, submission.Diagnostics.SuppressedEffects);
    }

    [Fact]
    public void VisibleImpactCompetesAheadOfDecorativeDensityAcrossTheCompleteSnapshot()
    {
        RenderInstance[] effects = Enumerable.Range(1, 4095)
            .Select(i => Effect((uint)i, VfxEffectKind.PersistentHeavySmoke, true))
            .Append(Effect(4096, VfxEffectKind.ImpactMetal)).ToArray();
        var forward = Create(ParticleQuality.Low);
        var reversed = Create(ParticleQuality.Low);
        forward.Prepare(World(effects), Camera(120), 1280, 720, .1, false);
        reversed.Prepare(World(effects.Reverse().ToArray()), Camera(120), 1280, 720, .1, false);
        Assert.Equal(4, forward.Diagnostics.ByType.Sparks);
        Assert.Equal(forward.Particles.ToArray(), reversed.Particles.ToArray());
        Assert.Equal(forward.Diagnostics.SuppressedEffects, reversed.Diagnostics.SuppressedEffects);
        Assert.True(forward.Diagnostics.SuppressedEffects > 0);
        Assert.InRange(forward.Diagnostics.ActiveParticles, 1, new ParticleSettings(ParticleQuality.Low).Capacity);
        Assert.InRange(forward.Diagnostics.ScreenCoverage, 0, 1.5f);
    }

    [Fact]
    public void FallbackAdmissionUsesEventPriorityAndStableIdentityWithoutSnapshotOrderBias()
    {
        RenderInstance impact = Effect(900, VfxEffectKind.ImpactArmor);
        RenderInstance[] effects = Enumerable.Range(1, 600)
            .Select(i => Effect((uint)i, VfxEffectKind.DestructionSmokePlume, true)).Append(impact).ToArray();
        var forward = Create(ParticleQuality.Disabled);
        var reverse = Create(ParticleQuality.Disabled);
        forward.Prepare(World(effects), Camera(), 1280, 720, 0, false);
        reverse.Prepare(World(effects.Reverse().ToArray()), Camera(), 1280, 720, 0, false);
        Assert.False(forward.Replaces(impact));
        Assert.Equal(128, forward.Diagnostics.FallbackEffects);
        Assert.Equal(473, forward.Diagnostics.SuppressedEffects);
        foreach (RenderInstance effect in effects) Assert.Equal(forward.Replaces(effect), reverse.Replaces(effect));
    }

    [Fact]
    public void NearbyOffscreenFallbacksCannotConsumeTheVisibleFallbackBudget()
    {
        var camera = Camera();
        RenderInstance visible = Effect(900, VfxEffectKind.PersistentHeavySmoke, true);
        RenderInstance[] effects = Enumerable.Range(1, 512)
            .Select(i => Effect((uint)i, VfxEffectKind.PersistentHeavySmoke, true, camera.Position + new Vector3(100, 0, 0)))
            .Append(visible).ToArray();
        var submission = Create(ParticleQuality.Disabled);
        submission.Prepare(World(effects), camera, 1280, 720, 0, false);
        Assert.Equal(1, submission.Diagnostics.FallbackEffects);
        Assert.False(submission.Replaces(visible));
        Assert.All(effects[..^1], effect => Assert.True(submission.Replaces(effect)));
    }

    [Fact]
    public void PausedPreparationRetainsParticleBytesAndHiddenSourcesRetireImmediately()
    {
        RenderInstance source = Effect(1, VfxEffectKind.PersistentHeavySmoke, true);
        var submission = Create();
        var world = World([source]);
        var camera = Camera();
        submission.Prepare(world, camera, 1280, 720, .1, false);
        submission.Prepare(world, camera, 1280, 720, .1, false);
        GraphicsParticle[] before = submission.Particles.ToArray();
        ulong emitted = submission.Diagnostics.EmittedParticles;
        submission.Prepare(world, camera, 1280, 720, 10, true);
        Assert.Equal(before, submission.Particles.ToArray());
        Assert.Equal(emitted, submission.Diagnostics.EmittedParticles);
        submission.Prepare(World([source with { Visibility = RenderVisibilityMask.Debug }]), camera, 1280, 720, .1, false);
        Assert.Empty(submission.Particles.ToArray());
        Assert.False(submission.Replaces(source));
        Assert.Equal(0, submission.RetainedEmitterCount);
    }

    [Fact]
    public void SessionReplacementAndTickRewindRestartOnlyCosmeticState()
    {
        RenderInstance source = Effect(1, VfxEffectKind.PersistentFire, true);
        var submission = Create();
        var camera = Camera();
        submission.Prepare(World([source], tick: 10), camera, 1280, 720, .1, false);
        GraphicsParticle[] initial = submission.Particles.ToArray();
        submission.Prepare(World([source], tick: 11), camera, 1280, 720, .1, false);
        Assert.NotEqual(initial, submission.Particles.ToArray());
        submission.Prepare(World([source], tick: 1), camera, 1280, 720, .1, false);
        Assert.Equal(initial, submission.Particles.ToArray());
        submission.Prepare(World([source], session: 2, tick: 12), camera, 1280, 720, .1, false);
        Assert.Equal(initial, submission.Particles.ToArray());
        Assert.Equal(8UL, submission.Diagnostics.EmittedParticles);
    }

    [Fact]
    public void ExpiredBurstsDoNotReserveParticleOrCoverageBudget()
    {
        RenderInstance expired = Effect(1, VfxEffectKind.ExplosionBuilding) with
        { VfxFeature = new(VfxEffectKind.ExplosionBuilding, 1, 1, false, 1) };
        RenderInstance fresh = Effect(2, VfxEffectKind.ExplosionBuilding) with
        { VfxFeature = new(VfxEffectKind.ExplosionBuilding, 2, 1, false, 400) };
        var submission = Create(ParticleQuality.Low);
        var alone = Create(ParticleQuality.Low);
        submission.Prepare(World([expired, fresh], tick: 400), Camera(), 1280, 720, .1, false);
        alone.Prepare(World([fresh], tick: 400), Camera(), 1280, 720, .1, false);
        Assert.NotEmpty(submission.Particles.ToArray());
        Assert.Equal(alone.Particles.ToArray(), submission.Particles.ToArray());
        Assert.Equal(alone.Diagnostics.EmittedParticles, submission.Diagnostics.EmittedParticles);
        Assert.Equal(1, submission.Diagnostics.ActiveEmitters);
        Assert.Equal(1, submission.RetainedEmitterCount);
        Assert.True(submission.Replaces(expired));
    }

    [Fact]
    public void FullDormantEmitterPoolAdmitsTheCurrentVisibleGroupWithoutGrowing()
    {
        const int groupSize = 32;
        RenderInstance[] effects = Enumerable.Range(0, 65 * groupSize)
            .Select(i => Effect((uint)i + 1, VfxEffectKind.PersistentHeavySmoke, true,
                new(i / groupSize * 4000, 0, i % groupSize))).ToArray();
        var world = World(effects);
        var submission = Create();
        for (int group = 0; group < 65; group++)
        {
            var camera = new RtsCamera(new() { InitialTarget = new(group * 4000, 0, 16), InitialDistance = 420, MaximumDistance = 2000 });
            submission.Prepare(world, camera, 1280, 720, 0, false);
            Assert.Equal(groupSize, submission.Diagnostics.ActiveEmitters);
            Assert.Equal(Math.Min(2048, (group + 1) * groupSize), submission.RetainedEmitterCount);
            Assert.All(submission.Particles.ToArray(), p => Assert.Equal(group * 4000, p.OriginAge.X));
        }
        Assert.Equal(2048, submission.RetainedEmitterCount);
        Assert.Equal(0, submission.Diagnostics.SuppressedEffects);
    }

    [Theory]
    [InlineData(ParticleQuality.Low)]
    [InlineData(ParticleQuality.Medium)]
    [InlineData(ParticleQuality.High)]
    public void RepeatedFullBurstReplacementRemainsBounded(ParticleQuality quality)
    {
        var submission = Create(quality);
        var settings = new ParticleSettings(quality);
        var camera = Camera();
        for (int frame = 0; frame < 24; frame++)
        {
            RenderInstance[] effects = Enumerable.Range(1, 4096).Select(i => Effect((uint)i, VfxEffectKind.ExplosionMedium) with
            { VfxFeature = new(VfxEffectKind.ExplosionMedium, (uint)i, (uint)frame + 1, false) }).ToArray();
            submission.Prepare(World(effects, tick: (ulong)frame + 1), camera, 1280, 720, .05, false);
            Assert.InRange(submission.Diagnostics.ActiveParticles, 1, settings.Capacity);
            // Soft clouds always have a limit of their own.
            Assert.InRange(submission.Diagnostics.ScreenCoverage, 0, settings.MaximumScreenCoverage + settings.MaximumSmokeCoverage);
            Assert.InRange(submission.RetainedEmitterCount, 1, 2048);
            Assert.Equal(0, submission.Diagnostics.FallbackEffects);
            Assert.True(submission.Replaces(effects[^1]));
        }
        submission.Prepare(World([]), camera, 1280, 720, 0, false);
        Assert.Equal(0, submission.RetainedEmitterCount);
        Assert.Equal(0, submission.Diagnostics.ActiveParticles);
    }

    [Fact]
    public void WarmProductionPreparationAllocatesNoManagedBytes()
    {
        var submission = Create(ParticleQuality.High);
        var camera = Camera();
        var world = World(Enumerable.Range(1, 512).Select(i => Effect((uint)i, VfxEffectKind.PersistentHeavySmoke, true,
            new((i % 16 - 8) * 2, 0, (i / 16 - 16) * 2))).ToArray());
        for (int i = 0; i < 64; i++) submission.Prepare(world, camera, 1280, 720, 0, false);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 128; i++) submission.Prepare(world, camera, 1280, 720, 0, false);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        long controlBefore = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(new byte[4096]);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - controlBefore >= 4096);
    }

    [Fact]
    public void CachedDescriptorsPreserveSeededInitialConditionsAndPalette()
    {
        var source = Effect(123, VfxEffectKind.ExplosionBuilding);
        var submission = Create();
        var camera = Camera();
        submission.Prepare(World([source]), camera, 1280, 720, .1, false);
        // At the start only the layers without a delay are visible.
        var layers = ParticleEffectDefinitions.All[(int)VfxEffectKind.ExplosionBuilding].Layers.Where(x => x.DelaySeconds == 0).ToArray();
        Assert.Equal(layers.Sum(x => x.StaggerSeconds > 0 ? 1 : x.Descriptor.Count), submission.Particles.Length);
        var expected = new List<(Vector4 Velocity, Vector4 Color, float Visual, float Phase)>();
        foreach (var layer in layers)
        for (int i = 0; i < layer.Descriptor.Count; i++)
        {
            uint seed = unchecked(123U ^ 747796405U ^ (uint)source.VfxFeature.Kind * 2891336453U ^ (uint)i * 277803737U);
            seed ^= seed >> 16;
            seed = unchecked(seed * 2246822519U);
            seed ^= seed >> 13;
            float angle = (seed & 65535) / 65535f * MathF.Tau;
            float spread = .3f + ((seed >> 16) & 255) / 255f * .7f;
            Vector3 velocity = Velocity(layer, angle, spread, Quaternion.Identity);
            float visual = (float)layer.Descriptor.Visual;
            if (layer.Clip is { } clip)
            {
                if (clip.Lies) velocity = Vector3.UnitY;
                visual = clip.KindOf((123 + 1 + i) % clip.Variants);
                angle = (angle / MathF.Tau * 2 - 1) * clip.Turn + ((seed >> 24 & 1) == 0 ? 0 : ParticlePicture.Mirrored);
            }
            expected.Add((new(velocity, layer.Descriptor.LifetimeSeconds), layer.Tint, visual, angle));
        }
        foreach (GraphicsParticle particle in submission.Particles)
            Assert.Contains((particle.VelocityLife, particle.Color, particle.Shape.Z, particle.Shape.W), expected);
    }

    /// <summary>The speed with which a particle of a layer leaves, including the wind.</summary>
    internal static Vector3 Velocity(in ParticleLayer layer, float angle, float spread, Quaternion rotation) => layer.Drift + ParticleMotion.Launch(
        new() { Rise = layer.Rise, Speed = layer.Descriptor.SpeedMetersPerSecond, Turn = new(rotation.X, rotation.Y, rotation.Z, rotation.W) }, layer.Launch, angle, spread);

    internal static ParticleEffectSubmission Create(ParticleQuality quality = ParticleQuality.Medium)
    {
        bool[] available = Enumerable.Repeat(true, Enum.GetValues<VfxEffectKind>().Max(x => (int)x) + 1).ToArray();
        return new(new(quality), available);
    }

    internal static RtsCamera Camera(float distance = 420) => new(new() { InitialTarget = Vector3.Zero, InitialDistance = distance, MaximumDistance = 2000 });

    internal static RenderInstance Effect(uint id, VfxEffectKind kind, bool continuous = false, Vector3 position = default) =>
        new(new(id, 1), new(position, Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, VfxFeature: new(kind, id, 1, continuous));

    internal static RenderWorld World(RenderInstance[] effects, ulong session = 1, ulong tick = 1)
    {
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), 0, effects, sessionId: new(session)));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        return world;
    }
}
