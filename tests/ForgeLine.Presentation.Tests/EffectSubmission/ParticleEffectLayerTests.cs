using System.Numerics;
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
            Assert.InRange(definition.Layers.Length, 1, 8);
            Assert.Equal(0, definition.Layers[0].Tier);
            foreach (ParticleLayer layer in definition.Layers)
            {
                layer.Descriptor.Validate();
                Assert.InRange(layer.Tier, 0, 2);
                Assert.True(definition.EndSeconds >= layer.EndSeconds);
                Assert.True(definition.Reach >= layer.ReachMeters);
                for (int i = 0; i < 32; i++)
                {
                    Vector3 velocity = layer.InitialVelocity(i * .3f, .3f + i / 31f * .7f, Quaternion.Identity);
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
        RenderInstance[] effects = Enumerable.Range(1, 30)
            .Select(i => ParticleEffectSubmissionTests.Effect((uint)i, VfxEffectKind.ExplosionVehicle, position: new(i * 2 - 30, 0, 0))).ToArray();
        var world = ParticleEffectSubmissionTests.World(effects);
        for (int i = 0; i < 6; i++) submission.Prepare(world, ParticleEffectSubmissionTests.Camera(), 1280, 720, i == 0 ? 0 : .1, false);
        Assert.True(submission.Diagnostics.DroppedParticles > 0);
        Assert.Equal(30, submission.Diagnostics.ActiveEmitters);
        Assert.Equal(0, submission.Diagnostics.SuppressedEffects);
        Assert.Equal(30 * 7, Visuals(submission).Count(x => x == ParticleVisualKind.Explosion));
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

        GraphicsParticle[] earth = submission.Particles.ToArray().Where(x => x.Shape.Z == (float)ParticleVisualKind.Dust && x.Shape.Y < -5).ToArray();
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
        submission.Particles.ToArray().Select(x => (ParticleVisualKind)(int)x.Shape.Z).ToArray();
}
